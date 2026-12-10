using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace MisioFlix.United.Development;

internal sealed partial class EngineStore
{
    // Only the pure shared backlog path. Private pending events are handled
    // separately (mixed path). Receipt roots are mandatory, never an ACL.
    private static bool ValidSharedPlan(SqliteConnection db,SqliteTransaction tx,IncrementalPlan plan)
    {
        var batch=plan.Batch;
        if(batch.Scope.IsShared||batch.Reconcile||batch.Base.Head!=batch.Base.Cursor||
           batch.Entries.Count!=0||batch.Base.SharedGeneration>=batch.Shared.Generation||
           plan.TemporalDue||plan.Sources.Count!=0||!plan.Domains.SequenceEqual([Domain.Metadata])||
           plan.Families.Count>PlanFamilyLimit||plan.Families.Contains(Guid.Empty)||
           plan.Families.Distinct().Count()!=plan.Families.Count)return false;
        var changes=ReadSharedChanges(db,tx,batch.Scope,CancellationToken.None);
        return changes.Status==PlanStatus.Ready&&changes.Private==batch.Base&&changes.Shared==batch.Shared&&
            changes.Roots.Count>0&&changes.Roots.All(plan.Families.Contains);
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
        if(batch.Scope.IsShared||batch.Reconcile||!observation.Complete||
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
