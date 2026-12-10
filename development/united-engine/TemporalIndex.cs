using Microsoft.Data.Sqlite;
namespace MisioFlix.United.Development;

// One earliest future boundary per root, across all current timed definitions.
// Null removes the root's deadline. Complete replacement requires reconciliation.
internal sealed record DeadlineEdit(Guid Root,long? DueMs);
internal sealed record TemporalUpdate(bool Complete,IReadOnlyList<DeadlineEdit> Edits);
internal sealed record DueRoots(PlanStatus Status,IReadOnlyList<Guid> Roots,long? NextCheck);

internal sealed partial class EngineStore
{
    internal const string TemporalFirst="SELECT due_ms FROM united_temporal_due WHERE server=$s AND scope=$p ORDER BY due_ms,root LIMIT 1";
    internal const string TemporalDue="SELECT root FROM united_temporal_due WHERE server=$s AND scope=$p AND due_ms<=$now ORDER BY due_ms,root LIMIT $limit";
    private static bool TemporalCovered(SqliteConnection db,SqliteTransaction tx,Scope scope,State state)
    {
        using var c=Command(db,tx,"SELECT 1 FROM united_temporal_coverage WHERE server=$s AND scope=$p AND generation=$g AND cursor=$cursor",
            Args(scope,("$g",state.Generation),("$cursor",state.Cursor)));
        return c.ExecuteScalar() is not null;
    }
    private static void ClearTemporalCoverage(SqliteConnection db,SqliteTransaction tx,Scope scope)
        =>Run(db,tx,"DELETE FROM united_temporal_coverage WHERE server=$s AND scope=$p",Args(scope));
    private static void ApplyTemporal(SqliteConnection db,SqliteTransaction tx,Batch batch,
        TemporalUpdate? temporal,long generation)
    {
        if(temporal is null)
        {
            // Legacy/test writer did not attest coverage. Never reuse old index.
            ClearTemporalCoverage(db,tx,batch.Scope);return;
        }
        if(temporal.Complete)
            Run(db,tx,"DELETE FROM united_temporal_due WHERE server=$s AND scope=$p",Args(batch.Scope));
        foreach(var edit in temporal.Edits)
        {
            var args=Args(batch.Scope,("$root",edit.Root.ToString("N")));
            if(edit.DueMs is long due)
                Run(db,tx,"INSERT INTO united_temporal_due(server,scope,root,due_ms) VALUES($s,$p,$root,$due) ON CONFLICT(server,scope,root) DO UPDATE SET due_ms=excluded.due_ms",
                    [..args,("$due",due)]);
            else Run(db,tx,"DELETE FROM united_temporal_due WHERE server=$s AND scope=$p AND root=$root",args);
        }
        Run(db,tx,"INSERT INTO united_temporal_coverage(server,scope,generation,cursor) VALUES($s,$p,$g,$cursor) ON CONFLICT(server,scope) DO UPDATE SET generation=excluded.generation,cursor=excluded.cursor",
            Args(batch.Scope,("$g",generation),("$cursor",batch.Base.Head)));
    }
    // Read due roots using the same captured revision, not a scan of all items.
    // The full producer must establish index completeness; marker is not a
    // checksum against arbitrary database tampering. No source authorization.
    internal DueRoots ReadDueRoots(Batch batch,DateTimeOffset now,CancellationToken cancel=default)
    {
        Validate(batch.Scope);cancel.ThrowIfCancellationRequested();
        if(batch.Scope.IsShared||batch.Reconcile)return new(PlanStatus.Reconcile,[],null);
        try
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:true);
            if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded,[],null);
            RequirePlanCoverage(db,tx,batch);
            if(!TemporalCovered(db,tx,batch.Scope,batch.Base))throw new PlanCoverageException();
            long? next;
            using(var c=Command(db,tx,TemporalFirst,Args(batch.Scope)))
                next=c.ExecuteScalar() is long ms?ms:null;
            var roots=new List<Guid>();
            using(var c=Command(db,tx,TemporalDue,Args(batch.Scope,("$now",now.ToUnixTimeMilliseconds()),("$limit",PlanFamilyLimit+1))))
            using(var r=c.ExecuteReader())while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();
                roots.Add(PlanId(r.GetString(0)));
                if(roots.Count>PlanFamilyLimit)throw new PlanCoverageException();
            }
            cancel.ThrowIfCancellationRequested();
            return new(PlanStatus.Ready,roots.AsReadOnly(),next);
        }
        catch(PlanCoverageException)
        {
            cancel.ThrowIfCancellationRequested();
            return new(EscalatePlan(batch).Status,[],null);
        }
    }
}
