using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MisioFlix.United.Development;

// Local StartupMal observation, identity/freshness verified by trusted caller.
internal sealed record MalHeaderObservation(Batch Batch,bool Observed,JsonElement Header);
internal delegate IReadOnlyCollection<Guid>? MalHeaderRoots(Scope scope,int account,int malId,bool current,CancellationToken cancel);
internal enum HeaderStatus { Ready, Expand, Superseded, Reconcile }
internal sealed record CoreHeaderDraft(IncrementalPlan Plan,string BaseHeaderHash,string Json,
    bool Changed,IReadOnlyList<int> ChangedMalIds,IReadOnlyDictionary<Guid,int> UnknownByRoot);
internal sealed record HeaderComposition(HeaderStatus Status,CoreHeaderDraft? Draft=null,
    IReadOnlyList<Guid>? RequiredFamilies=null);

internal sealed partial class EngineStore
{
    internal const int CoreHeaderLimit=4*1024*1024;
    private const int MalHeaderCountLimit=100_000;
    // Exact production MalEntry order and types: hashes use the original serializer.
    private sealed record WireMalEntry(int mal_id,string status,int score,int? episodes_watched,
        int? times_rewatched,bool? is_rewatching);
    private sealed record CheckedMal(bool Complete,DateTimeOffset? AsOf,Dictionary<int,string> Versions);
    private static string HeaderBaseHash(JsonElement header)
        =>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalFamilyRow(header,CoreHeaderLimit))));
    private static bool ExactFields(JsonElement e,params string[] names)
        =>e.ValueKind==JsonValueKind.Object&&e.EnumerateObject().Count()==names.Length&&
            e.EnumerateObject().Select(p=>p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(names);
    private static int MalKey(string key)
        =>int.TryParse(key,NumberStyles.None,CultureInfo.InvariantCulture,out int id)&&id>0&&
            id.ToString(CultureInfo.InvariantCulture)==key?id:throw new PlanCoverageException();
    private static int? OptionalCount(JsonElement e,string key)
        =>CGet(e,key).ValueKind==JsonValueKind.Null?null:PendingInt(e,key);
    private static CheckedMal CheckMalHeader(JsonElement mal,int account,CancellationToken cancel)
    {
        if(mal.ValueKind!=JsonValueKind.Object||PendingInt(mal,"account")!=account)
            throw new PlanCoverageException();
        var complete=CGet(mal,"complete");
        if(complete.ValueKind==JsonValueKind.False)
        {
            if(!ExactFields(mal,"account","complete"))throw new PlanCoverageException();
            return new(false,null,new());
        }
        if(complete.ValueKind!=JsonValueKind.True||account<=0||!CTrue(mal,"full")||
           !ExactFields(mal,"account","complete","full","asOf","count","entries","versions","removed")||
           CGet(mal,"asOf").ValueKind!=JsonValueKind.String||
           !CGet(mal,"asOf").TryGetDateTimeOffset(out var asOf)||
           CGet(mal,"removed").ValueKind!=JsonValueKind.Array||CGet(mal,"removed").GetArrayLength()!=0)
            throw new PlanCoverageException();
        var entries=CGet(mal,"entries");var versions=CGet(mal,"versions");int count=PendingInt(mal,"count");
        if(entries.ValueKind!=JsonValueKind.Object||versions.ValueKind!=JsonValueKind.Object||count>MalHeaderCountLimit)
            throw new PlanCoverageException();
        var hashes=new Dictionary<int,string>();
        foreach(var p in versions.EnumerateObject())
        {
            cancel.ThrowIfCancellationRequested();
            var id=MalKey(p.Name);
            if(hashes.Count>=count||p.Value.ValueKind!=JsonValueKind.String||p.Value.GetString() is not string hash||
               hash.Length!=64||hash.Any(c=>c is not (>= '0' and <= '9' or >= 'A' and <= 'F'))||
               !hashes.TryAdd(id,hash))throw new PlanCoverageException();
        }
        if(hashes.Count!=count)throw new PlanCoverageException();
        var seen=new HashSet<int>();
        foreach(var p in entries.EnumerateObject())
        {
            cancel.ThrowIfCancellationRequested();
            var id=MalKey(p.Name);var row=p.Value;
            if(!seen.Add(id)||!hashes.TryGetValue(id,out var expected)||
               !ExactFields(row,"mal_id","status","score","episodes_watched","times_rewatched","is_rewatching")||
               PendingInt(row,"mal_id")!=id||string.IsNullOrWhiteSpace(RowText(row,"status")))
                throw new PlanCoverageException();
            int score=PendingInt(row,"score");if(score>10)throw new PlanCoverageException();
            var rewatch=CGet(row,"is_rewatching");
            if(rewatch.ValueKind is not (JsonValueKind.Null or JsonValueKind.True or JsonValueKind.False))
                throw new PlanCoverageException();
            var entry=new WireMalEntry(id,RowText(row,"status")!,score,OptionalCount(row,"episodes_watched"),
                OptionalCount(row,"times_rewatched"),rewatch.ValueKind==JsonValueKind.Null?null:rewatch.GetBoolean());
            if(Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entry)))!=expected)
                throw new PlanCoverageException();
        }
        if(seen.Count!=count)throw new PlanCoverageException();
        return new(true,asOf,hashes);
    }

    // Draft only. C.3 must rebuild the manifest/deadline and atomically commit
    // all data. No live authorization or journal acknowledgement here.
    internal HeaderComposition ComposeCoreHeader(IncrementalPlan plan,JsonElement previous,
        ResumeHeaderPatch resume,PendingHeaderPatch pending,MalHeaderObservation mal,
        MalHeaderRoots mapping,CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(mapping);var batch=plan.Batch;
        Validate(batch.Scope);cancel.ThrowIfCancellationRequested();
        if(batch.Scope.IsShared||batch.Reconcile)return new(HeaderStatus.Reconcile);
        try
        {
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(HeaderStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
            }
            if(!HeaderScope(previous,batch.Scope)||PendingInt(previous,"schemaVersion")!=1||
                !ReferenceEquals(resume.Plan,plan)||!ReferenceEquals(pending.Plan,plan)||
                !ReferenceEquals(mal.Batch,batch)||!mal.Observed||
                plan.Families.Count>PlanFamilyLimit||plan.Families.Any(x=>x==Guid.Empty)||
                plan.Families.Distinct().Count()!=plan.Families.Count||
                mal.Header.ValueKind!=JsonValueKind.Object||
                Encoding.UTF8.GetByteCount(mal.Header.GetRawText())>CoreHeaderLimit)
                throw new PlanCoverageException();
            var baseHash=HeaderBaseHash(previous);
            if(resume.BaseHeaderHash!=baseHash||pending.BaseHeaderHash!=baseHash)
                throw new PlanCoverageException();
            int account=PendingInt(previous,"malAccount");
            var connection=CGet(previous,"malConnection");
            var connected=CGet(connection,"connected");
            var linked=CGet(connection,"malUserId");
            if(connected.ValueKind is not (JsonValueKind.True or JsonValueKind.False)||
               connected.GetBoolean()!=(account>0)||
               (account>0?linked.ValueKind!=JsonValueKind.Number||!linked.TryGetInt32(out int linkedId)||linkedId!=account:
                linked.ValueKind!=JsonValueKind.Null&&!(linked.ValueKind==JsonValueKind.Number&&linked.TryGetInt32(out int zero)&&zero==0)))
                throw new PlanCoverageException();
            var before=CheckMalHeader(CGet(previous,"mal"),account,cancel);
            var after=CheckMalHeader(mal.Header,account,cancel);
            if(before.Complete!=after.Complete||(before.AsOf.HasValue&&after.AsOf<before.AsOf))
                throw new PlanCoverageException();
            var changed=before.Versions.Keys.Concat(after.Versions.Keys).Distinct().Where(id=>
                !before.Versions.TryGetValue(id,out var old)||!after.Versions.TryGetValue(id,out var next)||old!=next)
                .Order().ToArray();
            if(changed.Length>CalculationRowLimit)throw new PlanCoverageException();
            var required=plan.Families.ToHashSet();
            foreach(int id in changed)
            {
                cancel.ThrowIfCancellationRequested();
                foreach(bool current in new[]{false,true})
                {
                    var roots=mapping(batch.Scope,account,id,current,cancel);
                    if(roots is null||roots.Count>PlanFamilyLimit)throw new PlanCoverageException();
                    foreach(var root in roots)AddBounded(required,root,PlanFamilyLimit);
                }
            }
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(HeaderStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
            }
            cancel.ThrowIfCancellationRequested();
            if(required.Count!=plan.Families.Count)
                return new(HeaderStatus.Expand,RequiredFamilies:Array.AsReadOnly(required.Order().ToArray()));
            var core=JsonNode.Parse(previous.GetRawText())!.AsObject();
            foreach(var key in new[]{"carouselIndex","carouselIndexHash","carouselNextCheck"})core.Remove(key);
            var previousCore=CanonicalFamilyRow(JsonSerializer.SerializeToElement(core),CoreHeaderLimit);
            core["resume"]=JsonNode.Parse(resume.ResumeJson);
            core["pendingMal"]=JsonNode.Parse(pending.ReportJson);
            core["mal"]=JsonNode.Parse(mal.Header.GetRawText());
            var json=CanonicalFamilyRow(JsonSerializer.SerializeToElement(core),CoreHeaderLimit);
            cancel.ThrowIfCancellationRequested();
            return new(HeaderStatus.Ready,new(plan,baseHash,json,previousCore!=json,
                Array.AsReadOnly(changed),pending.UnknownByRoot));
        }
        catch(PlanCoverageException)
        {
            cancel.ThrowIfCancellationRequested();
            return new(EscalatePlan(batch).Status==PlanStatus.Superseded?HeaderStatus.Superseded:HeaderStatus.Reconcile);
        }
    }
}
