using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace MisioFlix.United.Development;

internal sealed partial class EngineStore
{
    // Expand BEFORE reading/projecting families. A due deadline can coexist
    // with a source event even if the scheduler could not enqueue a signal.
    internal PlanResult ExpandTemporalPlan(IncrementalPlan plan,DateTimeOffset now,CancellationToken cancel=default)
    {
        var batch=plan.Batch;cancel.ThrowIfCancellationRequested();
        if(batch.Scope.IsShared||batch.Reconcile)return new(PlanStatus.Reconcile);
        var due=ReadDueRoots(batch,now,cancel);
        if(due.Status!=PlanStatus.Ready)return new(due.Status);
        if(due.Roots.Count==0)return plan.TemporalDue?new(PlanStatus.Reconcile):new(PlanStatus.Ready,plan);
        try
        {
            var roots=new HashSet<Guid>();var views=plan.PreviousViews.ToHashSet();
            foreach(var root in plan.Families.Concat(due.Roots))AddBounded(roots,root,PlanFamilyLimit);
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
                foreach(var root in due.Roots)
                {
                    cancel.ThrowIfCancellationRequested();
                    ReadTargets(db,tx,batch.Scope,DependencyKind.View,root,views,PlanViewLimit);
                }
            }
            return new(PlanStatus.Ready,plan with {Families=Array.AsReadOnly(Ordered(roots)),
                PreviousViews=Array.AsReadOnly(Ordered(views)),TemporalDue=true,
                Domains=Array.AsReadOnly(plan.Domains.Append(Domain.Carousel).Distinct().Order().ToArray())});
        }
        catch(PlanCoverageException){cancel.ThrowIfCancellationRequested();return EscalatePlan(batch);}
    }

    // The global earliest deadline establishes the old evaluation instant.
    // Verify every due root is covered and every affected old deadline matches
    // the canonical predicates. A missing deadline cannot be silently ignored.
    private static long MixedFirst(SqliteConnection db,SqliteTransaction tx,IncrementalPlan plan,
        JsonElement header,DateTimeOffset now,CancellationToken cancel)
    {
        var batch=plan.Batch;var scope=batch.Scope;
        if(!TemporalCovered(db,tx,scope,batch.Base))throw new PlanCoverageException();
        var due=CGet(header,"carouselNextCheck");
        if(due.ValueKind!=JsonValueKind.Number||!due.TryGetInt64(out long first)||
           first<=DateTimeOffset.MinValue.ToUnixTimeMilliseconds()||first>now.ToUnixTimeMilliseconds())
            throw new PlanCoverageException();
        using(var c=Command(db,tx,TemporalFirst,Args(scope)))
            if(c.ExecuteScalar() is not long stored||stored!=first)throw new PlanCoverageException();
        var roots=plan.Families.ToHashSet();int count=0;
        using(var c=Command(db,tx,TemporalDue,Args(scope,("$now",now.ToUnixTimeMilliseconds()),("$limit",PlanFamilyLimit+1))))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(++count>PlanFamilyLimit||!roots.Contains(PlanId(r.GetString(0))))throw new PlanCoverageException();
        }
        if(count==0)throw new PlanCoverageException();
        return first;
    }

    private static void VerifyMixedOldDeadlines(SqliteConnection db,SqliteTransaction tx,IncrementalPlan plan,
        IReadOnlyDictionary<Guid,long> calculated,CancellationToken cancel)
    {
        foreach(var root in plan.Families)
        {
            cancel.ThrowIfCancellationRequested();
            using var c=Command(db,tx,"SELECT due_ms FROM united_temporal_due WHERE server=$s AND scope=$p AND root=$root",
                Args(plan.Batch.Scope,("$root",root.ToString("N"))));
            long? stored=c.ExecuteScalar() is long ms?ms:null;
            long? expected=calculated.TryGetValue(root,out var value)?value:null;
            if(stored!=expected)throw new PlanCoverageException();
        }
    }

    internal ProjectionCommit CommitMixedTemporal(ProjectionObservation observation,JsonElement previous,
        Func<DateTimeOffset> clock,CancellationToken cancel=default)
    {
        var plan=observation.Draft.Plan;var batch=plan.Batch;cancel.ThrowIfCancellationRequested();
        bool rebase=batch.Base.SharedGeneration<batch.Shared.Generation;
        if(batch.Scope.IsShared||batch.Reconcile||!plan.TemporalDue||
           (!rebase&&plan.Sources.Count==0)||!observation.Complete||
           !ReferenceEquals(observation.Rows.Plan,plan)||!ValidCheckpointSet(observation.Checkpoints))
            return new(CommitResult.Ineligible);
        using(var db=Open())
        using(var tx=db.BeginTransaction(deferred:true))
        {
            if(!SameBatch(db,tx,batch))return new(CommitResult.Superseded);
            if(!ValidSharedPlan(db,tx,plan,requireShared:rebase,allowTemporal:true)||
                ReadProjectionSeal(db,tx,batch.Scope,allowPending:true,allowSharedLag:rebase) is null)
                return new(CommitResult.Ineligible);
        }
        return CommitProjectionCore(observation,previous,clock,rebase,cancel,mixedTemporal:true);
    }
}
