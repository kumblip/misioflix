using Microsoft.Data.Sqlite;

namespace MisioFlix.United.Development;

internal enum PlanStatus { Ready, Superseded, Reconcile }
internal sealed record SourceWork(Domain Domain,Guid Source,IReadOnlyList<Guid> Hints,
    IReadOnlyList<Guid> PreviousRoots,IReadOnlyList<Guid> CurrentRoots);
internal sealed record IncrementalPlan(Batch Batch,IReadOnlyList<SourceWork> Sources,
    IReadOnlyList<Guid> Families,IReadOnlyList<Guid> PreviousViews,bool TemporalDue,
    IReadOnlyList<Domain> Domains);
internal sealed record PlanResult(PlanStatus Status,IncrementalPlan? Plan=null);

// Resolver must read current authoritative identity/dependencies for this exact
// scope and source; null means incomplete. An empty set means positively
// confirmed absence of current roots, never a failed query or unauthorized read.
internal delegate IReadOnlyCollection<Guid>? ResolveRoots(Scope scope,Domain domain,Guid source,
    IReadOnlyList<Guid> hints,CancellationToken cancel);

internal sealed partial class EngineStore
{
    internal const int PlanFamilyLimit=256;
    internal const int PlanViewLimit=4096;
    private sealed class PlanCoverageException : Exception {}
    private static Guid PlanId(string value)
        =>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty?id:throw new PlanCoverageException();
    private static bool SameBatch(SqliteConnection db,SqliteTransaction tx,Batch batch)
    {
        var current=Read(db,tx,batch.Scope);
        var shared=batch.Scope.IsShared?current:Read(db,tx,batch.Scope.Shared);
        return current==batch.Base&&shared==batch.Shared;
    }
    private static void RequirePlanCoverage(SqliteConnection db,SqliteTransaction tx,Batch batch)
    {
        if(!HasCheckpointCoverage(db,tx,batch.Scope,batch.Base)||
           (!batch.Scope.IsShared&&!HasCheckpointCoverage(db,tx,batch.Scope.Shared,batch.Shared)))
            throw new PlanCoverageException();
    }
    private PlanResult EscalatePlan(Batch batch)
    {
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);
        if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
        if(batch.Scope.IsShared||!HasCheckpointCoverage(db,tx,batch.Scope.Shared,batch.Shared))
            Run(db,tx,EngineSql.ServerGap,("$s",batch.Scope.S),("$reason",(int)GapReason.Unknown));
        else MarkGap(db,tx,batch.Scope,GapReason.Unknown);
        tx.Commit();return new(PlanStatus.Reconcile);
    }
    private static void AddBounded(HashSet<Guid> set,Guid id,int limit)
    {
        if(id==Guid.Empty)throw new PlanCoverageException();
        set.Add(id);if(set.Count>limit)throw new PlanCoverageException();
    }
    private static Guid[] Ordered(IEnumerable<Guid> ids)=>ids.Distinct().Order().ToArray();
    // Exact index prefix (server,scope,kind,source_id), no global catalogue scan.
    // Also bounded on the SQL side, not just after materialization.
    internal const string PlanDependencies="SELECT dependent_id FROM united_dependency WHERE server=$s AND scope=$p AND kind=$kind AND source_id=$id ORDER BY dependent_id LIMIT $limit";
    private static void ReadTargets(SqliteConnection db,SqliteTransaction tx,Scope scope,DependencyKind kind,
        Guid source,HashSet<Guid> result,int limit)
    {
        using var cmd=Command(db,tx,PlanDependencies,Args(scope,("$kind",(int)kind),("$id",source.ToString("N")),("$limit",limit+1)));
        using var r=cmd.ExecuteReader();
        while(r.Read())AddBounded(result,PlanId(r.GetString(0)),limit);
    }
    private static void ReadPrevious(SqliteConnection db,SqliteTransaction tx,Scope scope,Domain domain,
        Guid source,HashSet<Guid> roots)
    {
        using(var cmd=Command(db,tx,"SELECT root FROM united_source_fingerprint WHERE server=$s AND scope=$p AND domain=$domain AND source_id=$id",
            Args(scope,("$domain",(int)domain),("$id",source.ToString("N")))))
        using(var r=cmd.ExecuteReader())if(r.Read())AddBounded(roots,PlanId(r.GetString(0)),PlanFamilyLimit);
        var kind=domain switch
        {
            Domain.Metadata or Domain.NativeUser=>DependencyKind.Family,
            Domain.Mal=>DependencyKind.Mal,
            Domain.History or Domain.Watchlist=>DependencyKind.Source,
            _=>throw new PlanCoverageException()
        };
        ReadTargets(db,tx,scope,kind,source,roots,PlanFamilyLimit);
        // Only native item identity may use the common family index.
        // Never consult another user's MAL, history, watchlist or views.
        if(domain==Domain.NativeUser&&!scope.IsShared)
            ReadTargets(db,tx,scope.Shared,DependencyKind.Family,source,roots,PlanFamilyLimit);
    }
    private static bool Supported(Scope scope,Change c)
    {
        if(c.Root==Guid.Empty||c.SourceId==Guid.Empty||c.EventId==Guid.Empty||c.Kind!=EventKind.Invalidate)return false;
        return c.Domain switch
        {
            Domain.Metadata=>scope.IsShared,
            Domain.NativeUser or Domain.History or Domain.Watchlist=>!scope.IsShared,
            Domain.Mal=>!scope.IsShared&&MalSourceKey.TryDecode(c.SourceId,out _,out _),
            Domain.Carousel=>!scope.IsShared&&c.Root==CarouselTimeAddress.View&&c.SourceId==CarouselTimeAddress.View,
            _=>false
        };
    }

    // Only plans work, never writes projections or acknowledges journal entries.
    // Completeness of the committed dependency index and live resolver is a
    // producer obligation. This is not an authorization or freshness proof.
    internal PlanResult PlanIncremental(Batch batch,ResolveRoots resolve,CancellationToken cancel=default)
    {
        Validate(batch.Scope);ArgumentNullException.ThrowIfNull(resolve);
        if(batch.Reconcile)return new(PlanStatus.Reconcile);
        cancel.ThrowIfCancellationRequested();
        try
        {
            if(batch.Entries.Count==0||batch.Entries.Count>_pendingLimit||
               batch.Entries.Count!=batch.Base.Head-batch.Base.Cursor||
               batch.Entries.Where((x,i)=>x.Sequence!=batch.Base.Cursor+i+1||!Supported(batch.Scope,x.Change)).Any())
                throw new PlanCoverageException();
            bool temporal=batch.Entries.Any(e=>e.Change.Domain==Domain.Carousel);
            var groups=batch.Entries.Select(e=>e.Change).Where(c=>c.Domain!=Domain.Carousel)
                .GroupBy(c=>(c.Domain,c.SourceId)).OrderBy(g=>g.Key.Domain).ThenBy(g=>g.Key.SourceId).ToArray();
            var old=new Dictionary<(Domain,Guid),Guid[]>();
            // Old mappings must belong to exactly the captured revision.
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
                foreach(var group in groups)
                {
                    cancel.ThrowIfCancellationRequested();
                    var roots=new HashSet<Guid>();
                    ReadPrevious(db,tx,batch.Scope,group.Key.Domain,group.Key.SourceId,roots);
                    old.Add(group.Key,Ordered(roots));
                }
            }
            // Source reads outside SQLite transaction. New events supersede this
            // plan and, ultimately, Commit's compare-and-swap rejects stale writes.
            var families=new HashSet<Guid>();var work=new List<SourceWork>();
            foreach(var group in groups)
            {
                cancel.ThrowIfCancellationRequested();
                var hints=Ordered(group.Select(c=>c.Root));var previous=old[group.Key];
                foreach(var id in hints.Concat(previous))AddBounded(families,id,PlanFamilyLimit);
                var current=resolve(batch.Scope,group.Key.Domain,group.Key.SourceId,Array.AsReadOnly(hints),cancel);
                if(current is null||current.Count>PlanFamilyLimit)throw new PlanCoverageException();
                var currentRoots=Ordered(current);
                foreach(var id in currentRoots)AddBounded(families,id,PlanFamilyLimit);
                work.Add(new(group.Key.Domain,group.Key.SourceId,Array.AsReadOnly(hints),
                    Array.AsReadOnly(previous),Array.AsReadOnly(currentRoots)));
            }
            var views=new HashSet<Guid>();
            // Prior view membership may be removed; producer must separately
            // evaluate all applicable current definitions for newly matching rows.
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
                foreach(var root in families)
                {
                    cancel.ThrowIfCancellationRequested();
                    ReadTargets(db,tx,batch.Scope,DependencyKind.View,root,views,PlanViewLimit);
                }
            }
            cancel.ThrowIfCancellationRequested();
            return new(PlanStatus.Ready,new(batch,work.AsReadOnly(),Array.AsReadOnly(Ordered(families)),
                Array.AsReadOnly(Ordered(views)),temporal,Array.AsReadOnly(batch.Entries.Select(e=>e.Change.Domain).Distinct().Order().ToArray())));
        }
        catch(PlanCoverageException)
        {
            cancel.ThrowIfCancellationRequested();
            return EscalatePlan(batch);
        }
    }
}
