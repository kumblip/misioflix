using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MisioFlix.United.Development;

internal static class MalSourceTests
{
    internal static void Run(string directory)
    {
        string path=Path.Combine(directory,"mal-source.db");
        var store=new EngineStore(path,3);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());
        var first=Guid.NewGuid();var second=Guid.NewGuid();
        var all=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        const int account=101,otherAccount=202,entry=888,otherEntry=999;
        var at=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        string Revision()=>Guid.NewGuid().ToString("N");
        string Meta(int ac,string rev,int offset=0,bool complete=true,int floorOffset=0,string username="test")=>
            JsonSerializer.Serialize(new{Account=ac,Complete=complete,AsOf=at.AddMinutes(offset),Username=username,FullReadStarted=at.AddMinutes(floorOffset),BaseAsOf=at,Revision=rev});
        string Entry(int id,int watched)=>JsonSerializer.Serialize(new{node=new{id},list_status=new{status="watching",num_episodes_watched=watched}});
        string DomainName(Scope s,int ac)=>"mal-archive:"+s.P+":"+ac;
        void Check(bool yes,string label){if(!yes)throw new Exception("MAL source: "+label);Console.WriteLine("PASS MAL: "+label);}
        void Sql(string sql)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();
        }
        string? Read(Scope s,int ac,string key)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var c=db.CreateCommand();c.CommandText="SELECT json FROM source_records WHERE domain=$d AND owner=$p AND record_key=$k";
            c.Parameters.AddWithValue("$d",DomainName(s,ac));c.Parameters.AddWithValue("$p",s.P);c.Parameters.AddWithValue("$k",key);
            return c.ExecuteScalar() as string;
        }
        void Seed(Scope s,int ac,string revision)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var tx=db.BeginTransaction();
            using(var c=db.CreateCommand())
            {
                c.Transaction=tx;c.CommandText="INSERT INTO source_migrations VALUES($d)";c.Parameters.AddWithValue("$d",DomainName(s,ac));c.ExecuteNonQuery();
            }
            foreach(var (key,json) in new[]{("meta",Meta(ac,revision)),(entry.ToString(),Entry(entry,1)),(otherEntry.ToString(),Entry(otherEntry,7))})
            {
                using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="INSERT INTO source_records VALUES($d,$p,$k,$json)";
                c.Parameters.AddWithValue("$d",DomainName(s,ac));c.Parameters.AddWithValue("$p",s.P);c.Parameters.AddWithValue("$k",key);c.Parameters.AddWithValue("$json",json);c.ExecuteNonQuery();
            }
            tx.Commit();
        }
        void Reconcile(Scope scope)
        {
            var batch=store.Capture(scope,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,first)];
            Check(store.Commit(batch,new Prepared(delta,all),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        store.Initialize();
        Sql("CREATE TABLE source_migrations(domain TEXT PRIMARY KEY) WITHOUT ROWID; CREATE TABLE source_records(domain TEXT NOT NULL, owner TEXT NOT NULL, record_key TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY(domain,owner,record_key)) WITHOUT ROWID;");
        store.Register(a);store.Register(b);
        string rev1=Revision(),rev2=Revision(),rev3=Revision(),rev4=Revision(),otherRev=Revision(),bRev=Revision();
        Seed(a,account,rev1);Seed(a,otherAccount,otherRev);Seed(b,account,bRev);
        MalPublicationMaterial? Material(Scope scope,MalLinkObservation link,MalPublicationTarget[] targets)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var tx=db.BeginTransaction(deferred:true);
            return EngineStore.ReadMalPublicationMaterial(db,tx,scope,link,targets,default);
        }
        var linked=new MalLinkObservation(account,"test");
        MalPublicationTarget[] targets=[new(entry,first),new(entry,second),new(entry,first),new(777,second)];
        var material=Material(a,linked,targets)!;
        Check(material.Keys.Count==3&&material.Observed.Records==2&&material.Fingerprints.Count==2&&material.Dependencies.Count==3&&
            material.Keys.Single(x=>x.Source==MalSourceKey.Encode(account,entry)).Roots.Count==2&&
            !material.Keys.Single(x=>x.Source==MalSourceKey.Encode(account,777)).Present&&
            material.Keys.Single(x=>x.Source==MalSourceKey.Encode(account,otherEntry)).Roots.Count==0,
            "MAL producer retains exact fanout, explicit missing entry and unmapped archive record");
        Check(Material(a,new(0,null),[]) is {Keys.Count:0}&&Material(a,new(0,null),targets) is null&&
            Material(a.Shared,linked,targets) is null&&Material(a,new(404,"test"),[]) is null,
            "MAL producer ignores disconnected archives and refuses invalid scope or missing migration");
        Check(Material(a,linked,[new(entry,Guid.Empty)]) is null&&
            Material(a,new(otherAccount,"test"),targets)!.Keys.All(x=>MalSourceKey.TryDecode(x.Source,out var id,out _)&&id==otherAccount)&&
            Material(b,linked,targets)!.Keys[0].Fingerprint!=material.Keys[0].Fingerprint,
            "MAL producer binds account and profile, rejects empty root");
        var ingress=new EventIngress(store,server);ingress.Start();Reconcile(a.Shared);Reconcile(a);Reconcile(b);
        var b0=store.GetState(b);var a0=store.GetState(a);
        Check(MalSourceKey.TryDecode(MalSourceKey.Encode(account,entry),out int ac,out int id)&&ac==account&&id==entry&&MalSourceKey.Encode(otherAccount,entry)!=MalSourceKey.Encode(account,entry),"reversible account-specific source identity");
        Check(ingress.SaveMalEntry(a.Profile,account,entry,rev1,Entry(entry,2),Meta(account,rev2,1),[first,second])==IngressResult.Recorded,"single MAL entry transaction");
        var changedMaterial=Material(a,linked,targets)!;
        Check(changedMaterial.Keys.Single(x=>x.Source==MalSourceKey.Encode(account,entry)).Fingerprint!=
            material.Keys.Single(x=>x.Source==MalSourceKey.Encode(account,entry)).Fingerprint&&
            changedMaterial.Keys.Where(x=>x.Source!=MalSourceKey.Encode(account,entry)).Select(x=>x.Fingerprint).SequenceEqual(
                material.Keys.Where(x=>x.Source!=MalSourceKey.Encode(account,entry)).Select(x=>x.Fingerprint)),
            "MAL producer detects same-count entry changes without changing other fingerprints");
        var batch=store.Capture(a)!;
        Check(batch.Entries.Count==2&&batch.Entries.All(e=>e.Change.Domain==MisioFlix.United.Development.Domain.Mal&&e.Change.SourceId==MalSourceKey.Encode(account,entry))&&batch.Entries.Select(e=>e.Change.Root).ToHashSet().SetEquals([first,second]),"exact MAL source and all affected roots");
        Check(Read(a,account,entry.ToString())==Entry(entry,2)&&Read(a,account,"meta")==Meta(account,rev2,1)&&Read(a,account,otherEntry.ToString())==Entry(otherEntry,7),"other entries retained");
        Check(Read(a,otherAccount,"meta")==Meta(otherAccount,otherRev)&&Read(b,account,"meta")==Meta(account,bRev)&&store.GetState(b)==b0,"account and profile isolation");
        Check(ingress.SaveMalEntry(a.Profile,account,entry,rev1,Entry(entry,3),Meta(account,rev3,2),[first])==IngressResult.Superseded&&store.GetState(a).Head==a0.Head+2,"stale revision rejected");
        Check(ingress.SaveMalEntry(a.Profile,account,entry,rev2,Entry(entry,2),Meta(account,rev2,1),[first])==IngressResult.Unchanged&&store.GetState(a).Head==a0.Head+2,"identical archive is no-op");
        Check(ingress.SaveMalEntry(a.Profile,account,entry,rev2,Entry(entry,3),Meta(account,rev3,2),[first,second])==IngressResult.Gap&&store.GetState(a).Head==a0.Head+2&&store.GetState(a).GapReason==(int)GapReason.Overflow&&Read(a,account,entry.ToString())==Entry(entry,3),"overflow stores exact entry plus gap without partial root batch");
        Reconcile(a);
        Check(ingress.SaveMalEntry(a.Profile,account,entry,rev3,Entry(entry,4),Meta(account,rev4,3))==IngressResult.Gap&&store.GetState(a).Gap&&Read(a,account,"meta")==Meta(account,rev4,3),"unknown mapping stores archive with private gap");
        Reconcile(a);
        var before=store.GetState(a);
        Sql("CREATE TRIGGER reject_mal_journal BEFORE INSERT ON united_change_log BEGIN SELECT RAISE(ABORT,'test fault'); END;");
        Check(ingress.SaveMalEntry(a.Profile,account,entry,rev4,Entry(entry,5),Meta(account,Revision(),4),[first])==IngressResult.Faulted&&Read(a,account,entry.ToString())==Entry(entry,4)&&Read(a,account,"meta")==Meta(account,rev4,3)&&store.GetState(a).Head==before.Head,"failed journal rolls back entry and metadata");
        Sql("DROP TRIGGER reject_mal_journal;");
        ingress.Stop();
        var next=new EventIngress(store,server);next.Start();Reconcile(a.Shared);Reconcile(a);
        Check(next.SaveMalEntry(a.Profile,account,entry,rev4,Entry(entry,5),Meta(account,Revision(),5,floorOffset:1),[first])==IngressResult.Faulted&&Read(a,account,"meta")==Meta(account,rev4,3),"partial write cannot change full observation floor");
        next.Stop();
        var last=new EventIngress(store,server);last.Start();Reconcile(a.Shared);Reconcile(a);
        Check(last.SaveMalEntry(a.Profile,account,entry,rev4,Entry(entry,5),Meta(otherAccount,Revision(),4),[first])==IngressResult.Faulted&&Read(a,otherAccount,"meta")==Meta(otherAccount,otherRev),"wrong account metadata rejected");
        last.Stop();
        // Confirmed manual edit before the first full pull: incomplete only,
        // compare-and-swap absence, private atomic gap and preserved other rows.
        const int initialAccount=303;
        Sql("INSERT INTO source_migrations VALUES('"+DomainName(a,initialAccount)+"');");
        var firstPartial=new EventIngress(store,server);firstPartial.Start();
        Reconcile(a.Shared);Reconcile(a);Reconcile(b);var untouched=store.GetState(b);
        var initialRev=Revision();
        var initialMeta=JsonSerializer.Serialize(new{Account=initialAccount,Complete=false,AsOf=at,Username="test",FullReadStarted=DateTimeOffset.MinValue,BaseAsOf=at,Revision=initialRev});
        Check(firstPartial.SaveMalEntry(a.Profile,initialAccount,entry,"absent",Entry(entry,1),initialMeta)==IngressResult.Gap&&Read(a,initialAccount,"meta")==initialMeta&&Read(a,initialAccount,entry.ToString())==Entry(entry,1),"first confirmed partial creates incomplete archive plus gap");
        Check(firstPartial.SaveMalEntry(a.Profile,initialAccount,entry,"absent",Entry(entry,2),initialMeta)==IngressResult.Superseded&&Read(a,initialAccount,entry.ToString())==Entry(entry,1)&&store.GetState(b)==untouched,"first partial compare and swap and isolation");
        firstPartial.Stop();
        Check(Read(a,account,otherEntry.ToString())==Entry(otherEntry,7)&&Read(b,account,entry.ToString())==Entry(entry,1),"other entries and other profile survive all failure paths");
        Console.WriteLine("All C# MAL source tests passed.");
    }
}
