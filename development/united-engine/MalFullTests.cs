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
        MalArchiveObservation? Observe(Scope scope,int ac,CancellationToken cancel=default)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var tx=db.BeginTransaction(deferred:true);
            return EngineStore.ObserveMalArchive(db,tx,scope,ac,cancel);
        }
        var link=MalLinkObservation.ParseLinkedIdentity("{\"MalUserId\":101,\"MalUsername\":\"test\",\"AccessToken\":\"fixture\"}");
        Check(link==new MalLinkObservation(account,"test")&&
            link==MalLinkObservation.ParseLinkedIdentity("{\"MalUserId\":101,\"MalUsername\":\"test\",\"AccessToken\":\"rotated-fixture\"}"),"link observation excludes credentials");
        Check(MalLinkObservation.ParseLinkedIdentity("{}") is null&&MalLinkObservation.ParseLinkedIdentity("null") is null&&
            MalLinkObservation.ParseLinkedIdentity("{\"MalUserId\":0}") is null&&
            MalLinkObservation.ParseLinkedIdentity("{\"MalUserId\":101,\"MalUserId\":202}") is null,"malformed link is not disconnected");
        JsonElement Header(int ac,string? name,bool connected)=>JsonSerializer.SerializeToElement(new{malAccount=ac,malConnection=new{connected,malUserId=ac==0?(int?)null:ac,username=name}});
        Check(link!.MatchesHeader(Header(account,"test",true))&&!link.MatchesHeader(Header(other,"test",true))&&
            !link.MatchesHeader(Header(account,"different",true))&&!link.MatchesHeader(Header(account,"test",false))&&
            new MalLinkObservation(0,null).MatchesHeader(Header(0,null,false)),"header must match observed account and connection");
        var disconnected=Observe(a,0);
        Check(disconnected is {Records:0,Account:0}&&disconnected==Observe(a,0)&&disconnected!=Observe(b,0)&&
            Observe(a.Shared,0) is null&&Observe(a,-1) is null,"explicit disconnected evidence is private and stable");
        Check(Observe(a,account) is null&&Observe(a,303) is null,"linked archive needs migration and metadata");
        using(var stop=new CancellationTokenSource())
        {
            stop.Cancel();bool cancelled=false;
            try{_=Observe(a,account,stop.Token);}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled,"MAL evidence honors cancellation");
        }
        var ingress=new EventIngress(store,server);ingress.Start();Reconcile(a.Shared);Reconcile(a);Reconcile(b);
        var r1=Rev();var r2=Rev();var r3=Rev();var r4=Rev();var r5=Rev();var rb=Rev();var ro=Rev();
        Check(ingress.SaveMalFull(a.Profile,account,"absent",Meta(account,r1,0),Rows((1,1),(2,2),(3,3)))==IngressResult.Gap&&Read(a,account,"1")==Entry(1,1),"first complete import requires reconciliation");
        Check(ingress.SaveMalFull(a.Profile,other,"absent",Meta(other,ro,0),Rows((1,7)))==IngressResult.Gap,"other account seed");
        Check(ingress.SaveMalFull(b.Profile,account,"absent",Meta(account,rb,0),Rows((1,9)))==IngressResult.Gap,"other profile seed");
        var firstEvidence=Observe(a,account)??throw new Exception("Missing complete archive evidence");
        Check(firstEvidence.Records==3&&firstEvidence.Account==account&&firstEvidence.Fingerprint.Length==64&&
            firstEvidence==Observe(a,account)&&firstEvidence!=Observe(a,other)&&firstEvidence!=Observe(b,account)&&
            disconnected==Observe(a,0),"complete local MAL evidence isolates account and profile; archived lists do not affect disconnected state");
        Sql("INSERT INTO source_records VALUES('"+Name(a,account)+"','"+a.P+"','bad','{}');");
        Check(Observe(a,account) is null,"invalid archive key refuses evidence");
        Sql("DELETE FROM source_records WHERE domain='"+Name(a,account)+"' AND record_key='bad'; INSERT INTO source_records VALUES('"+Name(a,account)+"','"+a.P+"','99','"+Entry(98,1)+"');");
        Check(Observe(a,account) is null,"entry identity mismatch refuses evidence");
        Sql("DELETE FROM source_records WHERE domain='"+Name(a,account)+"' AND record_key='99'; UPDATE source_records SET json='"+Meta(account,r1,0,false)+"' WHERE domain='"+Name(a,account)+"' AND record_key='meta';");
        Check(Observe(a,account) is null,"incomplete archive is not complete evidence");
        Sql("UPDATE source_records SET json='"+Meta(other,r1,0)+"' WHERE domain='"+Name(a,account)+"' AND record_key='meta';");
        Check(Observe(a,account) is null,"metadata account mismatch refuses evidence");
        Sql("UPDATE source_records SET json='"+Meta(account,r1,0)+"' WHERE domain='"+Name(a,account)+"' AND record_key='meta';");
        Check(firstEvidence==Observe(a,account),"restored exact source content restores digest");
        Reconcile(a);Reconcile(b);var b0=store.GetState(b);var a0=store.GetState(a);
        Check(ingress.SaveMalFull(a.Profile,account,r1,Meta(account,r2,1),Rows((1,1),(2,2),(3,3)))==IngressResult.Unchanged&&store.GetState(a)==a0&&Read(a,account,"meta")==Meta(account,r1,0),"identical full pull retains revision and observation floor");
        Check(firstEvidence==Observe(a,account),"identical full pull retains archive evidence");
        var equivalent=Rows((1,1),(2,2),(3,3));equivalent[1]="{\"list_status\":{\"num_episodes_watched\":1,\"status\":\"watching\"},\"node\":{\"id\":1}}";
        Check(ingress.SaveMalFull(a.Profile,account,r1,Meta(account,r2,1),equivalent)==IngressResult.Unchanged,"semantic JSON equality");
        Check(ingress.SaveMalFull(a.Profile,account,r1,Meta(account,r2,1),Rows((1,2),(3,3),(4,4)),Map((1,[root]),(2,[root2]),(4,[root])))==IngressResult.Recorded,"changed added removed entries");
        var changedEvidence=Observe(a,account);
        Check(changedEvidence is {Records:3}&&changedEvidence!=firstEvidence,"changed archive at equal count changes digest");
        var batch=store.Capture(a)!;
        Check(batch.Entries.Count==3&&batch.Entries.All(e=>e.Change.Kind==EventKind.Invalidate&&e.Change.Domain==Domain.Mal)&&batch.Entries.Select(e=>e.Change.SourceId).ToHashSet().SetEquals([MalSourceKey.Encode(account,1),MalSourceKey.Encode(account,2),MalSourceKey.Encode(account,4)]),"exact source identities including deletion");
        Check(Read(a,account,"2")==null&&Read(a,account,"3")==Entry(3,3)&&Read(a,account,"4")==Entry(4,4),"only actual changed records updated");
        Check(ingress.SaveMalFull(a.Profile,account,r1,Meta(account,r3,2),Rows((9,9)))==IngressResult.Superseded&&Read(a,account,"4")==Entry(4,4),"stale full import rejected");
        Check(ingress.SaveMalFull(a.Profile,account,r2,Meta(account,r3,0),Rows((9,9)))==IngressResult.Superseded,"older observation rejected");
        Check(ingress.SaveMalFull(a.Profile,account,r2,Meta(account,r3,2),Rows((1,3),(3,3),(4,4)),Map((1,[root])))==IngressResult.Gap&&store.GetState(a).Head==batch.Base.Head&&store.GetState(a).GapReason==(int)GapReason.Overflow,"overflow commits all archive changes with gap");
        Reconcile(a);
        Check(ingress.SaveMalFull(a.Profile,account,r3,Meta(account,r4,3),Rows((1,4),(3,3),(4,4)))==IngressResult.Gap&&Read(a,account,"1")==Entry(1,4),"missing mapping requires private reconciliation");
        Reconcile(a);
        var before=store.GetState(a);var beforeFault=Observe(a,account);
        Sql("CREATE TRIGGER reject_full BEFORE INSERT ON united_change_log BEGIN SELECT RAISE(ABORT,'test fault'); END;");
        Check(ingress.SaveMalFull(a.Profile,account,r4,Meta(account,r5,4),Rows((3,3),(4,4)),Map((1,[root])))==IngressResult.Faulted&&Read(a,account,"1")==Entry(1,4)&&Read(a,account,"meta")==Meta(account,r4,3)&&store.GetState(a).Head==before.Head,"rollback of deletion and header if journal fails");
        Check(beforeFault is not null&&beforeFault==Observe(a,account),"failed archive transaction preserves evidence");
        Sql("DROP TRIGGER reject_full;");ingress.Stop();
        var next=new EventIngress(store,server);next.Start();Reconcile(a.Shared);Reconcile(a);Reconcile(b);b0=store.GetState(b);
        Check(next.MalAccountChanged(a.Profile)==IngressResult.Gap&&store.GetState(a).Gap&&store.GetState(b)==b0&&Read(a,other,"1")==Entry(1,7),"account link notification preserves all archives");
        Reconcile(a);
        Check(next.SaveMalFull(a.Profile,account,r4,Meta(account,r5,5),Rows(),Map((1,[root]),(3,[root]),(4,[root])))==IngressResult.Recorded&&Read(a,account,"1")==null&&Read(a,account,"3")==null&&Read(a,account,"4")==null,"confirmed complete empty list removes only its entries");
        Check(Observe(a,account) is {Records:0,Account:account} completeEmpty&&completeEmpty!=disconnected&&
            completeEmpty!=firstEvidence,"confirmed empty linked archive differs from disconnected and missing archive");
        Check(Read(a,other,"1")==Entry(1,7)&&Read(b,account,"1")==Entry(1,9)&&store.GetState(b)==b0,"other archives untouched");
        Reconcile(a);
        Check(next.SaveMalFull(a.Profile,account,r5,Meta(account,Rev(),6,false),Rows((9,9)))==IngressResult.Faulted&&Read(a,account,"meta")==Meta(account,r5,5)&&Read(a,account,"9")==null,"incomplete pull never replaces archive");
        next.Stop();
        Console.WriteLine("All C# MAL full tests passed.");
    }
}
