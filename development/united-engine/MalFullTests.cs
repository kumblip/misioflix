using System.Text.Json;
using Microsoft.Data.Sqlite;
namespace MisioFlix.United.Development;
internal static class MalFullTests
{
    internal static void Run(string directory)
    {
        string path=Path.Combine(directory,"mal-full.db");
        var store=new EngineStore(path,3);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());
        var root=Guid.NewGuid();var root2=Guid.NewGuid();
        var checkpoints=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        var at=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        const int account=101,other=202;
        string Rev()=>Guid.NewGuid().ToString("N");
        string Meta(int ac,string rev,int minute,bool complete=true,string username="test")
        {
            var time=at.AddMinutes(minute);
            return JsonSerializer.Serialize(new{Account=ac,Complete=complete,AsOf=time,Username=username,FullReadStarted=time,BaseAsOf=time,Revision=rev});
        }
        string Entry(int id,int watched)=>JsonSerializer.Serialize(new{node=new{id},list_status=new{status="watching",num_episodes_watched=watched}});
        Dictionary<int,string> Rows(params (int,int)[] rows)=>rows.ToDictionary(x=>x.Item1,x=>Entry(x.Item1,x.Item2));
        Dictionary<int,IReadOnlyCollection<Guid>> Map(params (int,Guid[])[] rows)=>rows.ToDictionary(x=>x.Item1,x=>(IReadOnlyCollection<Guid>)x.Item2);
        string Name(Scope s,int ac)=>"mal-archive:"+s.P+":"+ac;
        void Check(bool yes,string label){if(!yes)throw new Exception("MAL full: "+label);Console.WriteLine("PASS MAL full: "+label);}
        void Sql(string sql){using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        string? Read(Scope s,int ac,string key)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var c=db.CreateCommand();
            c.CommandText="SELECT json FROM source_records WHERE domain=$d AND owner=$p AND record_key=$k";
            c.Parameters.AddWithValue("$d",Name(s,ac));c.Parameters.AddWithValue("$p",s.P);c.Parameters.AddWithValue("$k",key);
            return c.ExecuteScalar() as string;
        }
        void Reconcile(Scope s)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,root)];
            Check(store.Commit(batch,new Prepared(delta,checkpoints),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        store.Initialize();
        Sql("CREATE TABLE source_migrations(domain TEXT PRIMARY KEY) WITHOUT ROWID; CREATE TABLE source_records(domain TEXT NOT NULL, owner TEXT NOT NULL, record_key TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY(domain,owner,record_key)) WITHOUT ROWID;");
        foreach(var (s,ac) in new[]{(a,account),(a,other),(b,account)})
            Sql("INSERT INTO source_migrations VALUES('"+Name(s,ac)+"');");
        store.Register(a);store.Register(b);
        var ingress=new EventIngress(store,server);ingress.Start();Reconcile(a.Shared);Reconcile(a);Reconcile(b);
        var r1=Rev();var r2=Rev();var r3=Rev();var r4=Rev();var r5=Rev();var rb=Rev();var ro=Rev();
        Check(ingress.SaveMalFull(a.Profile,account,"absent",Meta(account,r1,0),Rows((1,1),(2,2),(3,3)))==IngressResult.Gap&&Read(a,account,"1")==Entry(1,1),"first complete import requires reconciliation");
        Check(ingress.SaveMalFull(a.Profile,other,"absent",Meta(other,ro,0),Rows((1,7)))==IngressResult.Gap,"other account seed");
        Check(ingress.SaveMalFull(b.Profile,account,"absent",Meta(account,rb,0),Rows((1,9)))==IngressResult.Gap,"other profile seed");
        Reconcile(a);Reconcile(b);var b0=store.GetState(b);var a0=store.GetState(a);
        Check(ingress.SaveMalFull(a.Profile,account,r1,Meta(account,r2,1),Rows((1,1),(2,2),(3,3)))==IngressResult.Unchanged&&store.GetState(a)==a0&&Read(a,account,"meta")==Meta(account,r1,0),"identical full pull retains revision and observation floor");
        var equivalent=Rows((1,1),(2,2),(3,3));equivalent[1]="{\"list_status\":{\"num_episodes_watched\":1,\"status\":\"watching\"},\"node\":{\"id\":1}}";
        Check(ingress.SaveMalFull(a.Profile,account,r1,Meta(account,r2,1),equivalent)==IngressResult.Unchanged,"semantic JSON equality");
        Check(ingress.SaveMalFull(a.Profile,account,r1,Meta(account,r2,1),Rows((1,2),(3,3),(4,4)),Map((1,[root]),(2,[root2]),(4,[root])))==IngressResult.Recorded,"changed added removed entries");
        var batch=store.Capture(a)!;
        Check(batch.Entries.Count==3&&batch.Entries.All(e=>e.Change.Kind==EventKind.Invalidate&&e.Change.Domain==Domain.Mal)&&batch.Entries.Select(e=>e.Change.SourceId).ToHashSet().SetEquals([MalSourceKey.Encode(account,1),MalSourceKey.Encode(account,2),MalSourceKey.Encode(account,4)]),"exact source identities including deletion");
        Check(Read(a,account,"2")==null&&Read(a,account,"3")==Entry(3,3)&&Read(a,account,"4")==Entry(4,4),"only actual changed records updated");
        Check(ingress.SaveMalFull(a.Profile,account,r1,Meta(account,r3,2),Rows((9,9)))==IngressResult.Superseded&&Read(a,account,"4")==Entry(4,4),"stale full import rejected");
        Check(ingress.SaveMalFull(a.Profile,account,r2,Meta(account,r3,0),Rows((9,9)))==IngressResult.Superseded,"older observation rejected");
        Check(ingress.SaveMalFull(a.Profile,account,r2,Meta(account,r3,2),Rows((1,3),(3,3),(4,4)),Map((1,[root])))==IngressResult.Gap&&store.GetState(a).Head==batch.Base.Head&&store.GetState(a).GapReason==(int)GapReason.Overflow,"overflow commits all archive changes with gap");
        Reconcile(a);
        Check(ingress.SaveMalFull(a.Profile,account,r3,Meta(account,r4,3),Rows((1,4),(3,3),(4,4)))==IngressResult.Gap&&Read(a,account,"1")==Entry(1,4),"missing mapping requires private reconciliation");
        Reconcile(a);
        var before=store.GetState(a);
        Sql("CREATE TRIGGER reject_full BEFORE INSERT ON united_change_log BEGIN SELECT RAISE(ABORT,'test fault'); END;");
        Check(ingress.SaveMalFull(a.Profile,account,r4,Meta(account,r5,4),Rows((3,3),(4,4)),Map((1,[root])))==IngressResult.Faulted&&Read(a,account,"1")==Entry(1,4)&&Read(a,account,"meta")==Meta(account,r4,3)&&store.GetState(a).Head==before.Head,"rollback of deletion and header if journal fails");
        Sql("DROP TRIGGER reject_full;");ingress.Stop();
        var next=new EventIngress(store,server);next.Start();Reconcile(a.Shared);Reconcile(a);Reconcile(b);b0=store.GetState(b);
        Check(next.MalAccountChanged(a.Profile)==IngressResult.Gap&&store.GetState(a).Gap&&store.GetState(b)==b0&&Read(a,other,"1")==Entry(1,7),"account link notification preserves all archives");
        Reconcile(a);
        Check(next.SaveMalFull(a.Profile,account,r4,Meta(account,r5,5),Rows(),Map((1,[root]),(3,[root]),(4,[root])))==IngressResult.Recorded&&Read(a,account,"1")==null&&Read(a,account,"3")==null&&Read(a,account,"4")==null,"confirmed complete empty list removes only its entries");
        Check(Read(a,other,"1")==Entry(1,7)&&Read(b,account,"1")==Entry(1,9)&&store.GetState(b)==b0,"other archives untouched");
        Reconcile(a);
        Check(next.SaveMalFull(a.Profile,account,r5,Meta(account,Rev(),6,false),Rows((9,9)))==IngressResult.Faulted&&Read(a,account,"meta")==Meta(account,r5,5)&&Read(a,account,"9")==null,"incomplete pull never replaces archive");
        next.Stop();
        Console.WriteLine("All C# MAL full tests passed.");
    }
}
