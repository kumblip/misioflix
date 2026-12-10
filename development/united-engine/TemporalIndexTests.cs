using Microsoft.Data.Sqlite;
namespace MisioFlix.United.Development;
internal static class TemporalIndexTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"temporal-index.db");
        var store=new EngineStore(path,32);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());
        var root=Guid.NewGuid();var second=Guid.NewGuid();var third=Guid.NewGuid();
        var now=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        long Ms(int days)=>now.AddDays(days).ToUnixTimeMilliseconds();
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Temporal: "+label);Console.WriteLine("PASS temporal: "+label);}
        void Sql(string sql){using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        void Reconcile(Scope s,TemporalUpdate? temporal=null)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,root)];
            Check(store.Commit(batch,new Prepared(delta,cps,Temporal:temporal),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        Batch Signal(Scope s)
        {
            Check(store.Append(s,new(Guid.NewGuid(),Domain.Carousel,EventKind.Invalidate,CarouselTimeAddress.View))==AppendResult.Added,"time signal");
            return store.Capture(s)!;
        }
        store.Initialize();store.Register(a);store.Register(b);
        Reconcile(a.Shared);Reconcile(a,new(true,[new(root,Ms(0)),new(second,Ms(1)),new(third,Ms(2))]));Reconcile(b,new(true,[new(root,Ms(-1))]));
        var b0=store.GetState(b);var batch=Signal(a);
        // Add 50k future deadlines to this fixture, not 50k media rows.
        Sql("WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<50000) INSERT INTO united_temporal_due(server,scope,root,due_ms) SELECT '"+a.S+"','"+a.P+"',printf('%032x',i),"+Ms(10)+" FROM n;");
        using(var db=new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();using var c=db.CreateCommand();c.CommandText="EXPLAIN QUERY PLAN "+EngineStore.TemporalDue;
            c.Parameters.AddWithValue("$s",a.S);c.Parameters.AddWithValue("$p",a.P);c.Parameters.AddWithValue("$now",Ms(0));c.Parameters.AddWithValue("$limit",257);
            using var r=c.ExecuteReader();var detail=new List<string>();while(r.Read())detail.Add(r.GetString(3));
            Check(detail.Any(x=>x.Contains("SEARCH")&&x.Contains("united_temporal_order"))&&!detail.Any(x=>x.Contains("SCAN")),"50k future deadlines use range index");
            Console.WriteLine("TEMPORAL SQL: "+string.Join("; ",detail));
        }
        var result=store.ReadDueRoots(batch,now);
        Check(result.Status==PlanStatus.Ready&&result.Roots.SequenceEqual([root])&&result.NextCheck==Ms(0),"only due root, other profile ignored");
        Check(store.Commit(batch,new Prepared([],cps,Temporal:new(false,[new(root,null)])),(db,tx)=>{})==CommitResult.Committed,"remove expired deadline atomically");
        Check(store.ReadDueRoots(batch,now).Status==PlanStatus.Superseded,"stale revision refused");
        batch=Signal(a);result=store.ReadDueRoots(batch,now);
        Check(result.Status==PlanStatus.Ready&&result.Roots.Count==0&&result.NextCheck==Ms(1),"next unaffected global deadline retained");
        Sql("CREATE TRIGGER reject_deadline BEFORE UPDATE ON united_temporal_due BEGIN SELECT RAISE(ABORT,'test fault'); END;");
        var before=store.GetState(a);bool failed=false;
        try{store.Commit(batch,new Prepared([new(DeltaKind.View,CarouselTimeAddress.View)],cps,Temporal:new(false,[new(second,Ms(3))])),(db,tx)=>{});}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==before&&store.ReadDueRoots(batch,now).NextCheck==Ms(1),"failed deadline write rolls back revision and cursor");
        Sql("DROP TRIGGER reject_deadline;");
        Check(store.Commit(batch,new Prepared([],cps,Temporal:new(false,[new(second,Ms(3))])),(db,tx)=>{})==CommitResult.Committed,"replace deadline");
        batch=Signal(a);result=store.ReadDueRoots(batch,now);
        Check(result.NextCheck==Ms(2),"next root after moving earliest forward");
        Check(store.Commit(batch,new Prepared([],cps),(db,tx)=>{})==CommitResult.Committed,"legacy commit without coverage");
        batch=Signal(a);
        Check(store.ReadDueRoots(batch,now).Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&store.GetState(b)==b0,"missing coverage is not empty index");
        Reconcile(a,new(true,[]));batch=Signal(a);
        Check(store.ReadDueRoots(batch,now).Status==PlanStatus.Ready&&store.ReadDueRoots(batch,now).NextCheck is null,"explicit complete empty index");
        Check(store.Commit(batch,new Prepared([],cps,Temporal:new(false,[])),(db,tx)=>{})==CommitResult.Committed,"no deadline change retains coverage");
        store.MarkGap(a,GapReason.Unknown);
        Reconcile(a,new(true,Enumerable.Range(0,257).Select(_=>new DeadlineEdit(Guid.NewGuid(),Ms(0))).ToArray()));
        batch=Signal(a);
        Check(store.ReadDueRoots(batch,now).Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"bounded overdue backlog escalates");
        Reconcile(a,new(true,[new(root,Ms(1))]));
        batch=Signal(a);
        store.InvalidateProjection(a);
        Check(store.ReadDueRoots(batch,now).Status==PlanStatus.Superseded,"reset invalidates capture");
        Reconcile(a);batch=Signal(a);
        Check(store.ReadDueRoots(batch,now).Status==PlanStatus.Reconcile,"reset cannot recover old deadlines");
        Check(store.GetState(b)==b0,"sibling profile unchanged");
        Console.WriteLine("All C# temporal index tests passed.");
    }
}
