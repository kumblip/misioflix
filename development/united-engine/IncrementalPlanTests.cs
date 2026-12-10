using Microsoft.Data.Sqlite;
namespace MisioFlix.United.Development;

internal static class IncrementalPlanTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"incremental-plan.db");
        var store=new EngineStore(path,4096);var server=Guid.NewGuid();
        var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());
        var other=new Scope(Guid.NewGuid(),Guid.NewGuid());
        var oldRoot=Guid.NewGuid();var newRoot=Guid.NewGuid();var episode=Guid.NewGuid();
        var hidden=Guid.NewGuid();var view=Guid.NewGuid();var bView=Guid.NewGuid();
        var mal=MalSourceKey.Encode(123,456);
        var checkpoints=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Plan: "+label);Console.WriteLine("PASS plan: "+label);}
        void Reconcile(Scope s,IReadOnlyList<DependencyEdit>? deps=null)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,newRoot)];
            Check(store.Commit(batch,new Prepared(delta,checkpoints,Dependencies:deps),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        void All(){Reconcile(a.Shared);Reconcile(a);Reconcile(b);}
        void Sql(string sql)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var c=db.CreateCommand();
            c.CommandText=sql;c.ExecuteNonQuery();
        }
        store.Initialize();store.Register(a);store.Register(b);store.Register(other);
        var ingress=new EventIngress(store,server);ingress.Start();
        Reconcile(a.Shared,[new(DependencyKind.Family,episode,oldRoot,false)]);
        Reconcile(a,[new(DependencyKind.View,oldRoot,view,false),new(DependencyKind.Mal,mal,oldRoot,false)]);
        Reconcile(b,[new(DependencyKind.View,oldRoot,bView,false),new(DependencyKind.Mal,mal,hidden,false)]);
        Reconcile(other.Shared);Reconcile(other);
        var b0=store.GetState(b);var other0=store.GetState(other);
        // A large unrelated index must not enlarge the work set.
        Sql("WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<50000) "+
            "INSERT INTO united_dependency(server,scope,kind,source_id,dependent_id) "+
            "SELECT '"+a.S+"','"+a.P+"',4,printf('%032x',i),printf('%032x',i+50000) FROM n;");
        using(var db=new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="EXPLAIN QUERY PLAN "+EngineStore.PlanDependencies;
            cmd.Parameters.AddWithValue("$s",a.S);cmd.Parameters.AddWithValue("$p",a.P);cmd.Parameters.AddWithValue("$kind",4);
            cmd.Parameters.AddWithValue("$id",oldRoot.ToString("N"));cmd.Parameters.AddWithValue("$limit",4097);
            using var r=cmd.ExecuteReader();var detail=new List<string>();while(r.Read())detail.Add(r.GetString(3));
            Check(detail.Any(x=>x.Contains("SEARCH",StringComparison.OrdinalIgnoreCase))&&!detail.Any(x=>x.Contains("SCAN",StringComparison.OrdinalIgnoreCase)),"50k unrelated dependencies use indexed lookup");
            Console.WriteLine("PLAN SQL: "+string.Join("; ",detail));
        }
        var ep=new ItemAddress(ItemAddressKind.Episode,episode,newRoot);
        Check(ingress.Native(a.Profile,ep)==IngressResult.Recorded&&ingress.Native(a.Profile,ep)==IngressResult.Recorded,"repeated episode signals");
        var batch=store.Capture(a)!;int calls=0;
        var result=store.PlanIncremental(batch,(s,d,id,h,c)=>
        {
            calls++;Check(s==a&&d==Domain.NativeUser&&id==episode&&h.SequenceEqual([newRoot]),"resolver receives exact source scope");
            return [newRoot];
        });
        var plan=result.Plan!;
        Check(result.Status==PlanStatus.Ready&&calls==1&&plan.Sources.Count==1&&plan.Families.ToHashSet().SetEquals([oldRoot,newRoot])&&
            plan.PreviousViews.SequenceEqual([view])&&!plan.TemporalDue,"move includes old and new families, no other user's views");
        Check(store.GetState(a)==batch.Base&&store.GetState(b)==b0&&store.GetState(other)==other0,"planning is read-only");
        // Source disappears: keep historical dependents, never infer deleting a whole family.
        result=store.PlanIncremental(batch,(s,d,id,h,c)=>[]);
        Check(result.Status==PlanStatus.Ready&&result.Plan!.Families.ToHashSet().SetEquals([oldRoot,newRoot])&&result.Plan.Sources[0].CurrentRoots.Count==0,"confirmed absence preserves old work");
        result=store.PlanIncremental(batch,(s,d,id,h,c)=>{ingress.Native(a.Profile,ep);return [newRoot];});
        Check(result.Status==PlanStatus.Superseded&&store.GetState(a).Head==batch.Base.Head+1&&!store.GetState(a).Gap,"new event supersedes plan");
        Reconcile(a);
        Check(store.Append(a,new(Guid.NewGuid(),Domain.Mal,EventKind.Invalidate,newRoot,mal))==AppendResult.Added,"MAL signal");
        batch=store.Capture(a)!;
        result=store.PlanIncremental(batch,(s,d,id,h,c)=>[newRoot]);
        Check(result.Status==PlanStatus.Ready&&result.Plan!.Families.ToHashSet().SetEquals([oldRoot,newRoot])&&!result.Plan.Families.Contains(hidden),"MAL lookup stays in profile");
        result=store.PlanIncremental(batch,(s,d,id,h,c)=>null);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"unknown current mapping records private gap");
        Reconcile(a);
        var now=DateTimeOffset.UtcNow;var state=store.GetState(a);
        Check(ingress.CarouselDue(a.Profile,state,now.ToUnixTimeMilliseconds(),now)==IngressResult.Recorded,"temporal event");
        result=store.PlanIncremental(store.Capture(a)!,(s,d,id,h,c)=>throw new Exception("time is not a family"));
        Check(result.Status==PlanStatus.Ready&&result.Plan!.TemporalDue&&result.Plan.Families.Count==0&&result.Plan.Sources.Count==0,"temporal event does not read media source");
        Reconcile(a);
        Check(ingress.Native(a.Profile,ep)==IngressResult.Recorded,"bounded resolver");
        result=store.PlanIncremental(store.Capture(a)!,(s,d,id,h,c)=>Enumerable.Range(0,257).Select(_=>Guid.NewGuid()).ToArray());
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"excessive family scope escalates");
        Reconcile(a);
        Check(ingress.Native(a.Profile,ep)==IngressResult.Recorded,"cancellation setup");
        batch=store.Capture(a)!;using(var cts=new CancellationTokenSource())
        {
            cts.Cancel();bool cancelled=false;try{store.PlanIncremental(batch,(s,d,id,h,c)=>[newRoot],cts.Token);}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled&&store.GetState(a)==batch.Base,"cancelled planning changes nothing");
        }
        Reconcile(a);
        Check(ingress.Library(ep)==IngressResult.Recorded,"shared source");
        batch=store.Capture(a.Shared)!;
        result=store.PlanIncremental(batch,(s,d,id,h,c)=>null);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a.Shared).Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"unknown shared mapping records server-wide gap");
        All();
        Check(store.GetState(other)==other0,"server isolation after all paths");
        ingress.Stop();
        Console.WriteLine("All C# incremental planning tests passed.");
    }
}
