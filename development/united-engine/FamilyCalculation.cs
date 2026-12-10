using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MisioFlix.United.Development;

// Complete family of FULL current United rows, not partial fields. Null from a
// reader means unknown; a positively verified empty family is a valid result.
// Readers are trusted internal adapters, not client input or an access grant.
internal sealed record FamilyProjection(Scope Scope,Guid Root,IReadOnlyList<JsonElement> Rows);
internal delegate FamilyProjection? ReadFamily(Scope scope,Guid root,CancellationToken cancel);
internal sealed record ProjectedRow(Guid Id,Guid Root,string Json,string Hash);
internal sealed record FamilyRowPatch(IncrementalPlan Plan,IReadOnlyList<ProjectedRow> Upserts,
    IReadOnlyList<Guid> Removed,IReadOnlyList<Delta> Delta,int PreviousCount,int CurrentCount,
    IReadOnlyList<ProjectedRow> PreviousRows,IReadOnlyList<ProjectedRow> CurrentRows);
internal sealed record CalculationResult(PlanStatus Status,FamilyRowPatch? Patch=null);

internal sealed partial class EngineStore
{
    internal const int CalculationRowLimit=4096;
    internal const long CalculationBytesLimit=64L*1024*1024;
    private static string? RowText(JsonElement row,string key)
        =>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    private static Guid RowId(JsonElement row,string key)
    {
        var value=RowText(row,key);
        if(value is null||!Guid.TryParseExact(value,"N",out var id)||id==Guid.Empty||id.ToString("N")!=value)
            throw new PlanCoverageException();
        return id;
    }
    private static Guid[] RowIds(JsonElement row,string key,bool required)
    {
        if(!row.TryGetProperty(key,out var values))
        {
            if(required)throw new PlanCoverageException();
            return [];
        }
        if(values.ValueKind!=JsonValueKind.Array||values.GetArrayLength()>CalculationRowLimit)
            throw new PlanCoverageException();
        var result=new List<Guid>();var seen=new HashSet<Guid>();
        foreach(var value in values.EnumerateArray())
        {
            if(value.ValueKind!=JsonValueKind.String||value.GetString() is not string text||
               !Guid.TryParseExact(text,"N",out var id)||id==Guid.Empty||id.ToString("N")!=text||!seen.Add(id))
                throw new PlanCoverageException();
            result.Add(id);
        }
        return result.ToArray();
    }
    // Same object ordering / forbidden field rule as UnitedCatalogStore.Canonical.
    // Unknown legitimate fields are deliberately preserved, array order is meaningful.
    private static string CanonicalFamilyRow(JsonElement row,int byteLimit=1024*1024)
    {
        using var buffer=new MemoryStream();
        using(var writer=new Utf8JsonWriter(buffer,new JsonWriterOptions{MaxDepth=48}))Write(row,writer);
        if(buffer.Length>byteLimit)throw new PlanCoverageException();
        return Encoding.UTF8.GetString(buffer.ToArray());
        static void Write(JsonElement e,Utf8JsonWriter w)
        {
            switch(e.ValueKind)
            {
                case JsonValueKind.Object:
                    w.WriteStartObject();var keys=new HashSet<string>(StringComparer.Ordinal);
                    foreach(var p in e.EnumerateObject().OrderBy(x=>x.Name,StringComparer.Ordinal))
                    {
                        if(!keys.Add(p.Name)||p.Name.ToLowerInvariant() is
                            "token" or "accesstoken" or "access_token" or "authorization" or
                            "refreshtoken" or "refresh_token" or "path" or "mediapath" or "password" or "secret")
                            throw new PlanCoverageException();
                        w.WritePropertyName(p.Name);Write(p.Value,w);
                    }
                    w.WriteEndObject();break;
                case JsonValueKind.Array:
                    w.WriteStartArray();foreach(var v in e.EnumerateArray())Write(v,w);w.WriteEndArray();break;
                case JsonValueKind.Undefined:throw new PlanCoverageException();
                default:e.WriteTo(w);break;
            }
        }
    }
    private sealed record CheckedRow(ProjectedRow Row,Guid[] Collections,string Type);
    private static void AddFamily(FamilyProjection? family,Scope scope,Guid root,
        Dictionary<Guid,CheckedRow> target,ref long bytes,CancellationToken cancel)
    {
        if(family is null||family.Scope!=scope||family.Root!=root||
            family.Rows.Count>CalculationRowLimit-target.Count)
            throw new PlanCoverageException();
        string? rootType=null;bool hasSeason=false;
        foreach(var json in family.Rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(json.ValueKind!=JsonValueKind.Object)throw new PlanCoverageException();
            var id=RowId(json,"id");var type=RowText(json,"type");
            if(type is not ("Movie" or "Series" or "Season")||RowText(json,"title") is null)
                throw new PlanCoverageException();
            if(id==root)
            {
                if(type=="Season"||rootType is not null)throw new PlanCoverageException();
                rootType=type;
            }
            else
            {
                if(type!="Season"||RowId(json,"parent_series_id")!=root)throw new PlanCoverageException();
                hasSeason=true;
            }
            var libraries=RowIds(json,"library_ids",true);
            if(!RowIds(json,"shelf_ids",false).All(libraries.Contains)||json.TryGetProperty("member_ids",out _))
                throw new PlanCoverageException();
            var collections=RowIds(json,"collection_ids",false);
            string canonical=CanonicalFamilyRow(json);
            bytes+=Encoding.UTF8.GetByteCount(canonical);
            if(bytes>CalculationBytesLimit)throw new PlanCoverageException();
            var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
            if(!target.TryAdd(id,new(new(id,root,canonical,hash),collections,type)))throw new PlanCoverageException();
        }
        if(family.Rows.Count>0&&(rootType is null||hasSeason&&rootType!="Series"))
            throw new PlanCoverageException();
    }

    // C.2.1 calculates private row deltas only. The existing producer must
    // supply complete committed and freshly projected families, including
    // all authorized variants and previous/current dependencies. No DB writes
    // or journal acknowledgement here. Header, collections, global resume,
    // view evaluation and checkpoint preparation are separate obligations.
    internal CalculationResult CalculateFamilyRows(IncrementalPlan plan,ReadFamily previous,
        ReadFamily project,CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(plan);ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(project);var batch=plan.Batch;
        Validate(batch.Scope);cancel.ThrowIfCancellationRequested();
        // Full private wire rows must never be treated as shared technical data.
        if(batch.Scope.IsShared||batch.Reconcile)return new(PlanStatus.Reconcile);
        try
        {
            if(plan.Families.Count>PlanFamilyLimit||plan.Families.Any(x=>x==Guid.Empty)||
               plan.Families.Distinct().Count()!=plan.Families.Count||
               (plan.Families.Count==0&&!plan.TemporalDue))
                throw new PlanCoverageException();
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
            }
            var old=new Dictionary<Guid,CheckedRow>();var current=new Dictionary<Guid,CheckedRow>();long bytes=0;
            foreach(var root in plan.Families)
            {
                cancel.ThrowIfCancellationRequested();
                AddFamily(previous(batch.Scope,root,cancel),batch.Scope,root,old,ref bytes,cancel);
                cancel.ThrowIfCancellationRequested();
                AddFamily(project(batch.Scope,root,cancel),batch.Scope,root,current,ref bytes,cancel);
            }
            var upserts=new List<ProjectedRow>();var removals=new List<Guid>();
            // Diff across the UNION of families. A season moved between roots
            // is one upsert, not an upsert plus deletion of the same ID.
            foreach(var id in old.Keys.Concat(current.Keys).Distinct().Order())
            {
                cancel.ThrowIfCancellationRequested();
                old.TryGetValue(id,out var before);current.TryGetValue(id,out var after);
                if(before is not null&&after is not null&&before.Row.Json==after.Row.Json)continue;
                // Collection membership/reference changes need the complete
                // cross-family producer; never emit a partial structural edit.
                if(before is null||after is null)
                {
                    if((before??after)!.Collections.Length!=0)throw new PlanCoverageException();
                }
                else if(before.Type!=after.Type||!before.Collections.ToHashSet().SetEquals(after.Collections))
                    throw new PlanCoverageException();
                if(after is null)removals.Add(id);else upserts.Add(after.Row);
                if(upserts.Count+removals.Count>CalculationRowLimit)throw new PlanCoverageException();
            }
            var delta=upserts.Select(r=>new Delta(DeltaKind.Upsert,r.Id))
                .Concat(removals.Select(id=>new Delta(DeltaKind.Remove,id))).ToArray();
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
            }
            cancel.ThrowIfCancellationRequested();
            return new(PlanStatus.Ready,new(plan,upserts.AsReadOnly(),removals.AsReadOnly(),
                Array.AsReadOnly(delta),old.Count,current.Count,
                Array.AsReadOnly(old.Values.Select(x=>x.Row).ToArray()),Array.AsReadOnly(current.Values.Select(x=>x.Row).ToArray())));
        }
        catch(PlanCoverageException)
        {
            cancel.ThrowIfCancellationRequested();
            return new(EscalatePlan(batch).Status);
        }
    }
}
