using System.Text.Json;
namespace MisioFlix.United.Development;

internal sealed record TimedViewPatch(Batch Batch,IReadOnlyList<Guid> Roots,
    IReadOnlyList<ViewMembershipEdit> Edits,TemporalUpdate Temporal,long PreviousCheck,
    long? NextCheck,DateTimeOffset EvaluatedAt,IReadOnlyList<ProjectedRow> Rows);
internal sealed record TimedViewResult(PlanStatus Status,TimedViewPatch? Patch=null);

internal sealed partial class EngineStore
{
    internal const string TemporalFuture="SELECT due_ms FROM united_temporal_due WHERE server=$s AND scope=$p AND due_ms>$now ORDER BY due_ms,root LIMIT 1";

    // Read ONLY committed full families from the same captured generation.
    // Time alone cannot change their rows. No live source calls or writes.
    // Completeness of the previous view and deadline indices is a producer
    // obligation. The result is not an access grant or a committed header.
    internal TimedViewResult CalculateTimedViews(Batch batch,JsonElement header,
        ReadFamily committed,DateTimeOffset now,CancellationToken cancel=default)
    {
        Validate(batch.Scope);ArgumentNullException.ThrowIfNull(committed);cancel.ThrowIfCancellationRequested();
        if(batch.Scope.IsShared||batch.Reconcile)return new(PlanStatus.Reconcile);
        try
        {
            // Mixed source/time work cannot acknowledge one half. Until the
            // combined producer exists, deliberately request reconciliation.
            if(batch.Entries.Count==0||batch.Entries.Count!=batch.Base.Head-batch.Base.Cursor||
               batch.Entries.Where((x,i)=>x.Sequence!=batch.Base.Cursor+i+1||
                   !Supported(batch.Scope,x.Change)||x.Change.Domain!=Domain.Carousel).Any())
                throw new PlanCoverageException();
            var due=ReadDueRoots(batch,now,cancel);
            if(due.Status!=PlanStatus.Ready)return new(due.Status);
            var headerDue=CGet(header,"carouselNextCheck");
            if(!HeaderScope(header,batch.Scope)||headerDue.ValueKind!=JsonValueKind.Number||
               !headerDue.TryGetInt64(out long first)||first!=due.NextCheck||
               first<=DateTimeOffset.MinValue.ToUnixTimeMilliseconds()||
               first>now.ToUnixTimeMilliseconds()||due.Roots.Count==0)
                throw new PlanCoverageException();
            var oldTime=DateTimeOffset.FromUnixTimeMilliseconds(first-1);
            var stored=new Dictionary<Guid,long>();
            long? next;
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
                if(!TemporalCovered(db,tx,batch.Scope,batch.Base))throw new PlanCoverageException();
                foreach(var root in due.Roots)
                {
                    cancel.ThrowIfCancellationRequested();
                    using var c=Command(db,tx,"SELECT due_ms FROM united_temporal_due WHERE server=$s AND scope=$p AND root=$root",
                        Args(batch.Scope,("$root",root.ToString("N"))));
                    if(c.ExecuteScalar() is not long ms||ms<first||ms>now.ToUnixTimeMilliseconds())
                        throw new PlanCoverageException();
                    stored.Add(root,ms);
                }
                using(var c=Command(db,tx,TemporalFuture,Args(batch.Scope,("$now",now.ToUnixTimeMilliseconds()))))
                    next=c.ExecuteScalar() is long ms?ms:null;
            }
            var records=new Dictionary<Guid,CheckedRow>();long bytes=0;
            foreach(var root in due.Roots)
            {
                cancel.ThrowIfCancellationRequested();
                AddFamily(committed(batch.Scope,root,cancel),batch.Scope,root,records,ref bytes,cancel);
                if(!records.ContainsKey(root))throw new PlanCoverageException();
            }
            var rows=records.Values.Select(x=>x.Row).ToArray();
            var previousDeadlines=new Dictionary<Guid,long>();
            var before=EvaluateFamilyMembership(header,rows,oldTime,cancel,out _,previousDeadlines);
            // Reject disagreement between the persisted deadline and its
            // canonical calculation. Do not silently drop a missing family.
            if(stored.Count!=previousDeadlines.Count||
               stored.Any(x=>!previousDeadlines.TryGetValue(x.Key,out var ms)||ms!=x.Value))
                throw new PlanCoverageException();
            var currentDeadlines=new Dictionary<Guid,long>();
            var after=EvaluateFamilyMembership(header,rows,now,cancel,out var affectedNext,currentDeadlines);
            if(affectedNext is long at&&(next is null||at<next.Value))next=at;
            var edits=before.Except(after).Select(x=>new ViewMembershipEdit(x.Key,x.Root,true))
                .Concat(after.Except(before).Select(x=>new ViewMembershipEdit(x.Key,x.Root,false)))
                .OrderBy(x=>x.Key,StringComparer.Ordinal).ThenBy(x=>x.Root).ToArray();
            if(edits.Length>CalculationRowLimit)throw new PlanCoverageException();
            var deadlines=due.Roots.Select(id=>new DeadlineEdit(id,currentDeadlines.TryGetValue(id,out var ms)?ms:null)).ToArray();
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
                if(!TemporalCovered(db,tx,batch.Scope,batch.Base))throw new PlanCoverageException();
            }
            cancel.ThrowIfCancellationRequested();
            // The future global header writer must advance carouselNextCheck
            // even if Edits is empty, with a matching revision/manifest.
            return new(PlanStatus.Ready,new(batch,due.Roots,Array.AsReadOnly(edits),
                new(false,Array.AsReadOnly(deadlines)),first,next,now,Array.AsReadOnly(rows)));
        }
        catch(PlanCoverageException)
        {
            cancel.ThrowIfCancellationRequested();
            return new(EscalatePlan(batch).Status);
        }
    }
}
