using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace MisioFlix.United.Development;

internal sealed partial class EngineStore
{
    // One captured private journal and shared receipt range. No synthetic
    // events are appended and no cursor is advanced during planning.
    internal PlanResult PlanMixedShared(Scope scope,ResolveRoots resolve,CancellationToken cancel=default)
    {
        Validate(scope);ArgumentNullException.ThrowIfNull(resolve);
        if(scope.IsShared)throw new ArgumentException("Profile required");
        cancel.ThrowIfCancellationRequested();
        Batch batch;IReadOnlyList<Guid> sharedRoots;
        using(var db=Open())
        using(var tx=db.BeginTransaction(deferred:true))
        {
            var changes=ReadSharedChanges(db,tx,scope,cancel);
            if(changes.Status!=PlanStatus.Ready||changes.Roots.Count==0||
               ReadProjectionSeal(db,tx,scope,allowPending:true,allowSharedLag:true) is null)
                return new(PlanStatus.Reconcile);
            var entries=ReadMixedEntries(db,tx,scope,changes.Private);
            if(entries is null||entries.Length==0)return new(PlanStatus.Reconcile);
            batch=new(scope,changes.Private,changes.Shared,Array.AsReadOnly(entries),false);
            sharedRoots=changes.Roots;
        }
        var result=PlanIncremental(batch,resolve,cancel);
        if(result.Status!=PlanStatus.Ready)return result;
        var plan=result.Plan!;
        try
        {
            var roots=new HashSet<Guid>();
            foreach(var root in sharedRoots.Concat(plan.Families))AddBounded(roots,root,PlanFamilyLimit);
            var views=plan.PreviousViews.ToHashSet();
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
                foreach(var root in sharedRoots)
                {
                    cancel.ThrowIfCancellationRequested();
                    ReadTargets(db,tx,scope,DependencyKind.View,root,views,PlanViewLimit);
                }
                plan=plan with {Families=Array.AsReadOnly(Ordered(roots)),PreviousViews=Array.AsReadOnly(Ordered(views)),
                    Domains=Array.AsReadOnly(plan.Domains.Append(Domain.Metadata).Distinct().Order().ToArray())};
                if(!ValidSharedPlan(db,tx,plan,allowTemporal:true))throw new PlanCoverageException();
            }
            cancel.ThrowIfCancellationRequested();
            return new(PlanStatus.Ready,plan);
        }
        catch(PlanCoverageException){cancel.ThrowIfCancellationRequested();return EscalatePlan(batch);}
    }

    // Existing bounded row/header/view writers run once for the union.
    // All fresh source checkpoints, including Access, are still the trusted
    // producer's obligation. Time events require the next mixed path.
    internal ProjectionCommit CommitMixedShared(ProjectionObservation observation,JsonElement previous,
        Func<DateTimeOffset> clock,CancellationToken cancel=default)
    {
        var plan=observation.Draft.Plan;var batch=plan.Batch;
        cancel.ThrowIfCancellationRequested();
        if(batch.Scope.IsShared||batch.Reconcile||batch.Entries.Count==0||!observation.Complete||
            !ReferenceEquals(observation.Rows.Plan,plan)||!ValidCheckpointSet(observation.Checkpoints))
            return new(CommitResult.Ineligible);
        using(var db=Open())
        using(var tx=db.BeginTransaction(deferred:true))
        {
            if(!SameBatch(db,tx,batch))return new(CommitResult.Superseded);
            if(!ValidSharedPlan(db,tx,plan)||
                ReadProjectionSeal(db,tx,batch.Scope,allowPending:true,allowSharedLag:true) is null)
                return new(CommitResult.Ineligible);
        }
        return CommitProjectionCore(observation,previous,clock,true,cancel);
    }
}
