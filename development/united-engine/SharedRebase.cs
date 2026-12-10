using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace MisioFlix.United.Development;

internal sealed partial class EngineStore
{
    // Shared receipt roots and exact private journal entries are mandatory.
    // The trusted resolver's current roots are not authorization.
    private JournalEntry[]? ReadMixedEntries(SqliteConnection db,SqliteTransaction tx,Scope scope,State state)
    {
        if(state.Head<state.Cursor||state.Head-state.Cursor>_pendingLimit)return null;
        var entries=new List<JournalEntry>();
        using var c=Command(db,tx,EngineSql.Pending,Args(scope,("$cursor",state.Cursor),("$limit",_pendingLimit+1)));
        using var r=c.ExecuteReader();
        while(r.Read())
        {
            if(!Guid.TryParseExact(r.GetString(1),"N",out var eventId)||
               !Guid.TryParseExact(r.GetString(4),"N",out var root)||
               !Guid.TryParseExact(r.GetString(5),"N",out var source))return null;
            var change=new Change(eventId,(Domain)r.GetInt32(2),(EventKind)r.GetInt32(3),root,source);
            if(!Supported(scope,change)||
               r.GetInt64(0)!=state.Cursor+entries.Count+1)return null;
            entries.Add(new(r.GetInt64(0),change));
        }
        return entries.Count==state.Head-state.Cursor?entries.ToArray():null;
    }
    private bool ValidSharedPlan(SqliteConnection db,SqliteTransaction tx,IncrementalPlan plan,bool requireShared=true,bool allowTemporal=false)
    {
        var batch=plan.Batch;
        if(batch.Scope.IsShared||batch.Reconcile||(requireShared?batch.Base.SharedGeneration>=batch.Shared.Generation:batch.Base.SharedGeneration!=batch.Shared.Generation)||
           (plan.TemporalDue&&!allowTemporal)||plan.Families.Count>PlanFamilyLimit||plan.Families.Contains(Guid.Empty)||
           plan.Families.Distinct().Count()!=plan.Families.Count)return false;
        var changes=ReadSharedChanges(db,tx,batch.Scope,CancellationToken.None);
        if(changes.Status!=PlanStatus.Ready||changes.Private!=batch.Base||changes.Shared!=batch.Shared||
            (requireShared&&changes.Roots.Count==0)||!changes.Roots.All(plan.Families.Contains))return false;
        var entries=ReadMixedEntries(db,tx,batch.Scope,batch.Base);
        if(entries is null||!entries.SequenceEqual(batch.Entries))return false;
        var groups=entries.Where(e=>e.Change.Domain!=Domain.Carousel).GroupBy(e=>(e.Change.Domain,e.Change.SourceId)).ToArray();
        if(entries.Any(e=>e.Change.Domain==Domain.Carousel)&&!plan.TemporalDue)return false;
        var domains=entries.Select(e=>e.Change.Domain);
        if(requireShared)domains=domains.Append(Domain.Metadata);
        if(plan.TemporalDue)domains=domains.Append(Domain.Carousel);
        if(plan.Sources.Count!=groups.Length||
           !plan.Domains.SequenceEqual(domains.Distinct().Order()))
            return false;
        var families=plan.Families.ToHashSet();
        foreach(var group in groups)
        {
            var work=plan.Sources.Where(w=>w.Domain==group.Key.Domain&&w.Source==group.Key.SourceId).ToArray();
            if(work.Length!=1)return false;
            var w=work[0];var previous=new HashSet<Guid>();
            try{ReadPrevious(db,tx,batch.Scope,w.Domain,w.Source,previous);}catch(PlanCoverageException){return false;}
            if(!w.Hints.SequenceEqual(Ordered(group.Select(e=>e.Change.Root)))||
               !w.PreviousRoots.SequenceEqual(Ordered(previous))||
               !w.Hints.Concat(w.PreviousRoots).Concat(w.CurrentRoots).All(families.Contains)||
               w.CurrentRoots.Count>PlanFamilyLimit||w.CurrentRoots.Distinct().Count()!=w.CurrentRoots.Count)
                return false;
        }
        return true;
    }

    internal PlanResult PlanSharedRebase(Scope scope,CancellationToken cancel=default)
    {
        Validate(scope);if(scope.IsShared)throw new ArgumentException("Profile required");
        cancel.ThrowIfCancellationRequested();
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        var changes=ReadSharedChanges(db,tx,scope,cancel);
        if(changes.Status!=PlanStatus.Ready||changes.Roots.Count==0||
           changes.Private.Head!=changes.Private.Cursor||
           ReadProjectionSeal(db,tx,scope,allowPending:false,allowSharedLag:true) is null)
            return new(PlanStatus.Reconcile);
        var views=new HashSet<Guid>();
        try
        {
            foreach(var root in changes.Roots)
            {
                cancel.ThrowIfCancellationRequested();
                ReadTargets(db,tx,scope,DependencyKind.View,root,views,PlanViewLimit);
            }
            var batch=new Batch(scope,changes.Private,changes.Shared,[],false);
            return new(PlanStatus.Ready,new(batch,[],changes.Roots,Array.AsReadOnly(Ordered(views)),false,[Domain.Metadata]));
        }
        catch(PlanCoverageException){return new(PlanStatus.Reconcile);}
    }

    // Trusted producer must project every root under the current profile
    // policy, returning an explicit complete empty family for confirmed
    // absence. Fresh full checkpoints include Access. This is not a live ACL
    // check: no producer is wired yet. Old seal cannot authorize new content.
    internal ProjectionCommit CommitSharedRebase(ProjectionObservation observation,JsonElement previous,
        Func<DateTimeOffset> clock,CancellationToken cancel=default)
    {
        var plan=observation.Draft.Plan;var batch=plan.Batch;
        cancel.ThrowIfCancellationRequested();
        if(batch.Scope.IsShared||batch.Reconcile||batch.Entries.Count!=0||!observation.Complete||
            !ReferenceEquals(observation.Rows.Plan,plan)||!ValidCheckpointSet(observation.Checkpoints))
            return new(CommitResult.Ineligible);
        using(var db=Open())
        using(var tx=db.BeginTransaction(deferred:true))
        {
            if(!SameBatch(db,tx,batch))return new(CommitResult.Superseded);
            if(!ValidSharedPlan(db,tx,plan)||
                ReadProjectionSeal(db,tx,batch.Scope,allowPending:false,allowSharedLag:true) is null)
                return new(CommitResult.Ineligible);
        }
        // Keep the generic commit path closed for stale shared generations.
        // CommitCore rechecks receipts and both states under its write lock.
        return CommitProjectionCore(observation,previous,clock,true,cancel);
    }
}
