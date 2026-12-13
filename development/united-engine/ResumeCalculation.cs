using System.Text;
using System.Text.Json;

namespace MisioFlix.United.Development;

internal enum ResumeStatus { Ready, Expand, Superseded, Reconcile }
internal sealed record ResumeObservation(Scope Scope,bool Complete,JsonElement Resume);
// Lookup against the exact old/current authorized projection, not a global ID
// lookup. Return Movie/Series only for a proven visible root in this scope.
// This callback is a trusted internal contract, not live authorization.
internal delegate string? ResumeRootType(Scope scope,Guid root,bool current);
internal sealed record ResumeHeaderPatch(IncrementalPlan Plan,string ResumeJson,bool Changed,
    IReadOnlyList<Guid> ChangedRoots,string BaseHeaderHash);
internal sealed record ResumeCalculation(ResumeStatus Status,ResumeHeaderPatch? Patch=null,
    IReadOnlyList<Guid>? RequiredFamilies=null);

internal sealed partial class EngineStore
{
    private const int ResumeBytesLimit=4*1024*1024;
    private const int ResumeCountLimit=30_000;
    private sealed record ResumeEntry(bool Hidden,string Json);
    private sealed record CheckedResume(string Json,Dictionary<Guid,ResumeEntry> Entries);
    private static Guid ResumeId(JsonElement e,string key)
        =>Guid.TryParse(RowText(e,key),out var id)&&id!=Guid.Empty?id:throw new PlanCoverageException();
    private static CheckedResume CheckResume(JsonElement resume,Scope scope,bool current,
        ResumeRootType rootType,CancellationToken cancel)
    {
        if(resume.ValueKind!=JsonValueKind.Object||
            Encoding.UTF8.GetByteCount(resume.GetRawText())>ResumeBytesLimit)
            throw new PlanCoverageException();
        // Existing ResumeResponse has exactly two ordered arrays.
        var properties=resume.EnumerateObject().Select(p=>p.Name).ToArray();
        if(properties.Length!=2||!properties.ToHashSet(StringComparer.Ordinal).SetEquals(["items","hidden"]))
            throw new PlanCoverageException();
        var result=new Dictionary<Guid,ResumeEntry>();
        using var buffer=new MemoryStream();
        using(var writer=new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            // Canonical object ordering only; preserve the exact list order.
            foreach(var name in new[]{"hidden","items"})
            {
                var entries=CGet(resume,name);
                if(entries.ValueKind!=JsonValueKind.Array||entries.GetArrayLength()>ResumeCountLimit-result.Count)
                    throw new PlanCoverageException();
                writer.WritePropertyName(name);writer.WriteStartArray();
                foreach(var e in entries.EnumerateArray())
                {
                    cancel.ThrowIfCancellationRequested();
                    var root=ResumeId(e,"catalog_id");var item=ResumeId(e,"id");
                    var type=RowText(e,"resume_type");
                    var rootKind=rootType(scope,root,current);
                    if(type is not ("Movie" or "Episode")||
                       (type=="Movie"?(rootKind!="Movie"||item!=root):(rootKind!="Series"||item==root))||
                       CGet(e,"next_up").ValueKind is not (JsonValueKind.True or JsonValueKind.False)||
                       CGet(e,"position_ticks").ValueKind!=JsonValueKind.Number||
                       !CGet(e,"position_ticks").TryGetInt64(out long ticks)||ticks<0||
                       CGet(e,"progress_percent").ValueKind!=JsonValueKind.Number||
                       !CGet(e,"progress_percent").TryGetDouble(out double progress)||!double.IsFinite(progress)||progress<0||progress>100||
                       RowText(e,"last_played") is null)
                        throw new PlanCoverageException();
                    foreach(var part in new[]{"season","episode"})
                    {
                        var v=CGet(e,part);
                        if(v.ValueKind!=JsonValueKind.Null&&
                            (v.ValueKind!=JsonValueKind.Number||!v.TryGetInt32(out int n)||n<=0))
                            throw new PlanCoverageException();
                    }
                    var canonical=CanonicalFamilyRow(e);
                    if(!result.TryAdd(root,new(name=="hidden",canonical)))throw new PlanCoverageException();
                    writer.WriteRawValue(canonical);
                }
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        if(buffer.Length>ResumeBytesLimit)throw new PlanCoverageException();
        return new(Encoding.UTF8.GetString(buffer.ToArray()),result);
    }

    // Preparation-only proof of the exact ordered output consumed by the
    // catalogue header. The source observation and producer calculation are
    // separate: this audit deliberately does not claim independent replay of
    // raw native/history/visibility inputs.
    private static bool ValidResumeOutput(ResumeOutputAudit audit,int rows)
        =>audit.SourceRows is >=0 and <=ResumeCountLimit&&audit.VisibleRows>=0&&audit.HiddenRows>=0&&
          audit.ExcludedRows>=0&&(long)audit.VisibleRows+audit.HiddenRows+audit.ExcludedRows==audit.SourceRows&&
          (long)audit.VisibleRows+audit.HiddenRows<=rows&&ReceiptHash(audit.Fingerprint);

    internal static ResumeOutputAudit VerifyResumeOutput(Scope scope,JsonElement consumed,JsonElement header,
        IReadOnlyDictionary<Guid,string> authorizedRoots,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            if(scope.IsShared||!HeaderScope(header,scope)||consumed.ValueKind!=JsonValueKind.Object||
               Encoding.UTF8.GetByteCount(consumed.GetRawText())>ResumeBytesLimit||
               consumed.EnumerateObject().Count()!=2||
               !consumed.EnumerateObject().Select(x=>x.Name).ToHashSet(StringComparer.Ordinal).SetEquals(["items","hidden"]))
                throw new PlanCoverageException();
            var roots=new HashSet<Guid>();var visible=new List<JsonElement>();var hidden=new List<JsonElement>();
            foreach(var name in new[]{"items","hidden"})
            {
                var entries=CGet(consumed,name);
                if(entries.ValueKind!=JsonValueKind.Array||entries.GetArrayLength()>ResumeCountLimit-roots.Count)
                    throw new PlanCoverageException();
                foreach(var entry in entries.EnumerateArray())
                {
                    cancel.ThrowIfCancellationRequested();
                    var root=ResumeId(entry,"catalog_id");
                    if(!roots.Add(root))throw new PlanCoverageException();
                    if(authorizedRoots.ContainsKey(root))(name=="items"?visible:hidden).Add(entry);
                }
            }
            var expected=JsonSerializer.SerializeToElement(new{items=visible,hidden});
            string? Kind(Scope s,Guid id,bool current)=>s==scope?authorizedRoots.GetValueOrDefault(id):null;
            var checkedExpected=CheckResume(expected,scope,true,Kind,cancel);
            var actual=CheckResume(CGet(header,"resume"),scope,true,Kind,cancel);
            if(checkedExpected.Json!=actual.Json)throw new PlanCoverageException();
            return new(roots.Count,visible.Count,hidden.Count,roots.Count-visible.Count-hidden.Count,ReceiptDigest(actual.Json));
        }
        catch(PlanCoverageException){throw new InvalidDataException("United projected resume differs from observed output");}
    }

    private static void VerifyStoredResumeOutput(Scope scope,JsonElement header,IReadOnlyDictionary<Guid,string> authorizedRoots,
        ResumeOutputAudit audit,CancellationToken cancel)
    {
        var actual=VerifyResumeOutput(scope,CGet(header,"resume"),header,authorizedRoots,cancel);
        if(actual.ExcludedRows!=0||actual.VisibleRows!=audit.VisibleRows||actual.HiddenRows!=audit.HiddenRows||
           actual.Fingerprint!=audit.Fingerprint)
            throw new InvalidDataException("United projected resume differs from observed output");
    }

    // Compare the complete existing ordered ResumeResponse, after the existing
    // producer has applied native Resume/NextUp, local rounds, hidden/removed
    // rules and profile filtering. This module never invents or sorts entries.
    // Unknown/incomplete observations cannot clear a previously valid header.
    // The full resume read is still required: optimizing it is separate work.
    internal ResumeCalculation CalculateResume(IncrementalPlan plan,JsonElement oldHeader,
        ResumeObservation observed,ResumeRootType rootType,CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(rootType);var batch=plan.Batch;
        Validate(batch.Scope);cancel.ThrowIfCancellationRequested();
        if(batch.Scope.IsShared||batch.Reconcile)return new(ResumeStatus.Reconcile);
        try
        {
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(ResumeStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
            }
            if(!HeaderScope(oldHeader,batch.Scope)||observed.Scope!=batch.Scope||!observed.Complete||
                plan.Families.Count>PlanFamilyLimit||plan.Families.Any(x=>x==Guid.Empty)||
                plan.Families.Distinct().Count()!=plan.Families.Count)
                throw new PlanCoverageException();
            var before=CheckResume(CGet(oldHeader,"resume"),batch.Scope,false,rootType,cancel);
            var after=CheckResume(observed.Resume,batch.Scope,true,rootType,cancel);
            var changed=before.Entries.Keys.Concat(after.Entries.Keys).Distinct().Where(id=>
                !before.Entries.TryGetValue(id,out var old)||!after.Entries.TryGetValue(id,out var next)||old!=next)
                .Order().ToArray();
            var required=plan.Families.Concat(changed).Distinct().Order().ToArray();
            if(required.Length>PlanFamilyLimit)throw new PlanCoverageException();
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(ResumeStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
            }
            cancel.ThrowIfCancellationRequested();
            // Changes to other roots must extend the plan BEFORE calculating
            // facts/rows. Order-only changes need a header edit, not row work.
            if(required.Length!=plan.Families.Count)
                return new(ResumeStatus.Expand,RequiredFamilies:Array.AsReadOnly(required));
            return new(ResumeStatus.Ready,new(plan,after.Json,before.Json!=after.Json,Array.AsReadOnly(changed),HeaderBaseHash(oldHeader)));
        }
        catch(PlanCoverageException)
        {
            cancel.ThrowIfCancellationRequested();
            return new(EscalatePlan(batch).Status==PlanStatus.Superseded?ResumeStatus.Superseded:ResumeStatus.Reconcile);
        }
    }
}
