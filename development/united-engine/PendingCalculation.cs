using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MisioFlix.United.Development;

internal sealed record PendingIdentity(Guid Root,string Type);
internal delegate PendingIdentity? PendingIdentityLookup(Scope scope,Guid id,bool current);
internal sealed record PendingObservation(Scope Scope,int Account,bool Complete,
    IReadOnlyList<Guid> CoveredRoots,JsonElement Report,IReadOnlyDictionary<Guid,int> UnknownByRoot);
internal sealed record PendingHeaderPatch(IncrementalPlan Plan,string ReportJson,bool Changed,
    IReadOnlyDictionary<Guid,int> UnknownByRoot,string BaseHeaderHash);
internal sealed record PendingCalculation(PlanStatus Status,PendingHeaderPatch? Patch=null);

internal sealed partial class EngineStore
{
    private const int PendingReportLimit=30_000;
    private const int PendingReportBytes=4*1024*1024;
    private sealed record PendingRow(Guid Id,Guid Root,string Title,string Json);
    private sealed record CheckedPending(bool Connected,Dictionary<Guid,PendingRow> Rows,
        Dictionary<Guid,int> Unknown);
    private static int PendingInt(JsonElement e,string key)
    {
        var v=CGet(e,key);
        return v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)&&n>=0?n:throw new PlanCoverageException();
    }
    private static PendingIdentity PendingItem(Scope scope,Guid id,bool current,PendingIdentityLookup lookup)
    {
        var identity=lookup(scope,id,current);
        if(identity is null||identity.Root==Guid.Empty||
           identity.Type is not ("Movie" or "Season" or "Series")||
           ((identity.Type=="Season")==(identity.Root==id)))
            throw new PlanCoverageException();
        return identity;
    }
    private static CheckedPending CheckPending(Scope scope,JsonElement report,
        IReadOnlyDictionary<Guid,int> unknown,bool current,PendingIdentityLookup lookup,
        HashSet<Guid>? allowed,CancellationToken cancel)
    {
        if(report.ValueKind!=JsonValueKind.Object||
           Encoding.UTF8.GetByteCount(report.GetRawText())>PendingReportBytes||
           report.EnumerateObject().Count()!=4||
           !report.EnumerateObject().Select(p=>p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(["items","count","unknown","connected"]))
            throw new PlanCoverageException();
        var connected=CGet(report,"connected");
        if(connected.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw new PlanCoverageException();
        var items=CGet(report,"items");
        if(items.ValueKind!=JsonValueKind.Array||items.GetArrayLength()>PendingReportLimit||
           PendingInt(report,"count")!=items.GetArrayLength()||unknown.Count>PendingReportLimit)
            throw new PlanCoverageException();
        var rows=new Dictionary<Guid,PendingRow>();
        foreach(var row in items.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            var id=ResumeId(row,"id");var target=ResumeId(row,"scopeId");
            var editor=PendingItem(scope,id,current,lookup);var identity=PendingItem(scope,target,current,lookup);
            var title=RowText(row,"title");var type=RowText(row,"type");
            // Current production sends the exact Movie/Season editor and scope ID,
            // not a parent-series surrogate or an inferred MAL mapping.
            if(id!=target||type is not ("Movie" or "Season")||editor!=identity||type!=editor.Type||
               title is null||PendingInt(row,"malId")==0||
               CGet(row,"local").ValueKind!=JsonValueKind.Object||CGet(row,"remote").ValueKind!=JsonValueKind.Object||
               CGet(row,"reasons").ValueKind!=JsonValueKind.Array||
               CGet(row,"reasons").GetArrayLength()==0||
               CGet(row,"reasons").EnumerateArray().Any(x=>x.ValueKind!=JsonValueKind.String)||
               (allowed is not null&&!allowed.Contains(identity.Root)))
                throw new PlanCoverageException();
            if(!rows.TryAdd(target,new(target,identity.Root,title,CanonicalFamilyRow(row))))throw new PlanCoverageException();
        }
        var counts=new Dictionary<Guid,int>();long total=0;
        foreach(var (root,n) in unknown)
        {
            cancel.ThrowIfCancellationRequested();
            var identity=PendingItem(scope,root,current,lookup);
            if(identity.Root!=root||n<=0||(allowed is not null&&!allowed.Contains(root)))
                throw new PlanCoverageException();
            total+=n;if(total>int.MaxValue)throw new PlanCoverageException();
            counts.Add(root,n);
        }
        if(total!=PendingInt(report,"unknown")||(!connected.GetBoolean()&&(rows.Count!=0||total!=0)))
            throw new PlanCoverageException();
        return new(connected.GetBoolean(),rows,counts);
    }

    // Merge the exact existing PendingMalReport after the scoped producer has
    // calculated its complete results. No MAL HTTP, no invented unknown counts,
    // no scan of catalogue records. Old unknown evidence is a trusted committed
    // input; a later writer must persist it in the same revision as the report.
    internal PendingCalculation CalculatePending(IncrementalPlan plan,JsonElement oldHeader,
        IReadOnlyDictionary<Guid,int> previousUnknown,PendingObservation observation,
        PendingIdentityLookup lookup,CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(lookup);var batch=plan.Batch;
        Validate(batch.Scope);cancel.ThrowIfCancellationRequested();
        if(batch.Scope.IsShared||batch.Reconcile)return new(PlanStatus.Reconcile);
        try
        {
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
            }
            var roots=plan.Families.ToHashSet();
            if(!HeaderScope(oldHeader,batch.Scope)||observation.Scope!=batch.Scope||!observation.Complete||
               PendingInt(oldHeader,"malAccount")!=observation.Account||roots.Count>PlanFamilyLimit||
               roots.Contains(Guid.Empty)||roots.Count!=plan.Families.Count||
               observation.CoveredRoots.Count!=roots.Count||!roots.SetEquals(observation.CoveredRoots))
                throw new PlanCoverageException();
            var oldReport=CGet(oldHeader,"pendingMal");
            var old=CheckPending(batch.Scope,oldReport,previousUnknown,false,lookup,null,cancel);
            var next=CheckPending(batch.Scope,observation.Report,observation.UnknownByRoot,true,lookup,roots,cancel);
            if(old.Connected!=next.Connected||next.Connected!=(observation.Account>0))
                throw new PlanCoverageException();
            var rows=new Dictionary<Guid,PendingRow>();
            foreach(var row in old.Rows.Values.Where(r=>!roots.Contains(r.Root)))
            {
                cancel.ThrowIfCancellationRequested();
                // Unaffected rows must still refer to the same current family.
                var identity=PendingItem(batch.Scope,row.Id,true,lookup);
                using var doc=JsonDocument.Parse(row.Json);
                if(identity.Root!=row.Root||identity.Type!=RowText(doc.RootElement,"type"))
                    throw new PlanCoverageException();
                rows.Add(row.Id,row);
            }
            foreach(var row in next.Rows.Values)
                if(!rows.TryAdd(row.Id,row))throw new PlanCoverageException();
            var counts=new Dictionary<Guid,int>();
            foreach(var (root,n) in old.Unknown.Where(x=>!roots.Contains(x.Key)))
            {
                if(PendingItem(batch.Scope,root,true,lookup).Root!=root)throw new PlanCoverageException();
                counts.Add(root,n);
            }
            foreach(var (root,n) in next.Unknown)counts.Add(root,n);
            long total=counts.Values.Sum(x=>(long)x);
            if(total>int.MaxValue||rows.Count>PendingReportLimit||counts.Count>PendingReportLimit)
                throw new PlanCoverageException();
            // Same order as ReadPendingMalAsync and existing family patch.
            var comparer=StringComparer.Create(CultureInfo.CurrentCulture,true);
            using var buffer=new MemoryStream();
            using(var writer=new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();writer.WriteBoolean("connected",next.Connected);
                writer.WriteNumber("count",rows.Count);writer.WritePropertyName("items");writer.WriteStartArray();
                foreach(var row in rows.Values.OrderBy(r=>r.Title,comparer).ThenBy(r=>r.Id))
                {
                    cancel.ThrowIfCancellationRequested();writer.WriteRawValue(row.Json);
                }
                writer.WriteEndArray();writer.WriteNumber("unknown",total);writer.WriteEndObject();
            }
            if(buffer.Length>PendingReportBytes)throw new PlanCoverageException();
            var json=Encoding.UTF8.GetString(buffer.ToArray());
            using var result=JsonDocument.Parse(json);
            bool changed=!JsonElement.DeepEquals(oldReport,result.RootElement);
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
            }
            cancel.ThrowIfCancellationRequested();
            return new(PlanStatus.Ready,new(plan,json,changed,new System.Collections.ObjectModel.ReadOnlyDictionary<Guid,int>(counts),HeaderBaseHash(oldHeader)));
        }
        catch(PlanCoverageException)
        {
            cancel.ThrowIfCancellationRequested();return new(EscalatePlan(batch).Status);
        }
    }
}
