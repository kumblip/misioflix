using Microsoft.Data.Sqlite;
namespace MisioFlix.United.Development;
internal static class PreparationSourceReceiptTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"preparation-receipt.db");var store=new EngineStore(path);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());
        var hash=new string('a',64);var rev=new string('b',64);
        SqliteConnection Open(){var db=new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");db.Open();return db;}
        void Sql(string sql){using var db=Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        long Scalar(string sql){using var db=Open();using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
        void Check(bool yes,string label){if(!yes)throw new Exception("Preparation receipt: "+label);Console.WriteLine("PASS preparation receipt: "+label);}
        store.Initialize();store.Register(a);store.Register(b);
        Sql(ProductionRowFixture.DatabaseDdl);
        Sql("CREATE TABLE IF NOT EXISTS united_view_read_state(server TEXT NOT NULL,profile TEXT NOT NULL,revision TEXT NOT NULL,PRIMARY KEY(server,profile));");
        foreach(var s in new[]{a,b})
            Sql($"INSERT INTO profiles(server,profile,revision,header_json,row_count) VALUES('{s.S}','{s.P}','{rev}','{{}}',0); INSERT INTO united_view_read_state(server,profile,revision) VALUES('{s.S}','{s.P}','{rev}');");
        PreparationJournalState Journal(Scope s){using var db=Open();using var tx=db.BeginTransaction(deferred:true);return EngineStore.CapturePreparationJournal(db,tx,s);}
        PreparationSourceReceipt Compose(Scope s,string revision= "",Scope? sourceScope=null)
        {
            var producerScope=sourceScope??s;
            var owned=new OwnedSourceObservation(s,[new(Domain.History,0,hash),new(Domain.Watchlist,1,hash),new(Domain.Preferences,1,hash)]);
            var producer=new ProducerSourceObservation(producerScope,new(producerScope,1,0,hash),new(producerScope,0,0,0,hash),
                new(producerScope,0,0,0,0,0,0,0,hash),new(producerScope,new(0,0,hash),new(0,false,hash),hash),hash);
            return EngineStore.ComposePreparationReceipt(Journal(s),revision.Length==0?rev:revision,0,owned,new(0,null),new(s,0,0,hash),producer);
        }
        void Write(PreparationSourceReceipt r,Func<bool>? guard=null,bool commit=true)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:false);
            EngineStore.WritePreparationReceipt(db,tx,r,CancellationToken.None,guard??(()=>true));
            if(commit)tx.Commit();
        }
        bool Refused(Action action){try{action();return false;}catch(InvalidDataException){return true;}}
        var first=Compose(a);var second=Compose(b);
        Check(first.Sources.Length==11&&Refused(()=>Compose(a,sourceScope:b)),"eleven distinct inputs bound to correct scope");
        Check(store.ReadMatchingPreparationReceipt(a) is null,"no receipt before explicit preparation");
        Write(first);Write(second);
        Check(store.ReadMatchingPreparationReceipt(a)?.Sources.SequenceEqual(first.Sources)==true&&store.ReadMatchingPreparationReceipt(b) is not null,"durable receipts isolated by profile");
        Check(store.GetState(a)==first.Journal.Private&&store.GetState(a.Shared)==first.Journal.Shared&&
            Scalar("SELECT count(*) FROM united_source_checkpoint")==0,"receipt does not advance journal or create checkpoints");
        var movie=Guid.NewGuid();var series=Guid.NewGuid();var episode=Guid.NewGuid();
        var inventory=SharedFamilyInventory.Create(a.Shared,3,[new(movie,ItemAddressKind.Movie,movie),new(series,ItemAddressKind.Series,series),new(episode,ItemAddressKind.Episode,series)])!;
        SharedFamilyStageSummary Stage(SharedFamilyInventory input,Func<bool>? guard=null,bool commit=true,State? expected=null)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:false);
            var result=EngineStore.StageSharedFamilyInventory(db,tx,input,expected??first.Journal.Shared,
                new Dictionary<Guid,string>{{a.Profile,rev},{b.Profile,rev}},CancellationToken.None,guard??(()=>true));
            if(commit)tx.Commit();return result;
        }
        var staged=Stage(inventory);
        Check(staged is {Movies:1,Series:1,Episodes:1,Profiles:2,UnprojectedRoots:2}&&
            Scalar("SELECT count(*) FROM united_preparation_family_map")==3,"global inventory retains roots absent from every profile");
        Check(Scalar("SELECT count(*) FROM united_dependency")==0&&Scalar("SELECT count(*) FROM united_source_checkpoint")==0,
            "family staging is not authoritative dependency publication");
        var empty=SharedFamilyInventory.Create(a.Shared,0,[])!;
        int stageCalls=0;
        Check(Refused(()=>Stage(empty,()=>++stageCalls<3))&&Scalar("SELECT count(*) FROM united_preparation_family_map")==3,
            "late global guard loss rolls back map replacement");
        Stage(empty,commit:false);
        Check(Scalar("SELECT count(*) FROM united_preparation_family_map")==3,"global map rollback preserves previous generation");
        Check(Refused(()=>Write(Compose(a,new string('c',64)))),"different catalog revision refused");
        int calls=0;
        var replacement=first with{Sources=first.Sources.Select(x=>x with{Fingerprint=new string('d',64)}).ToArray()};
        Check(Refused(()=>Write(replacement,()=>++calls==1))&&store.ReadMatchingPreparationReceipt(a)?.Sources.SequenceEqual(first.Sources)==true,
            "late guard loss rolls back receipt replacement");
        Write(replacement,commit:false);
        Check(store.ReadMatchingPreparationReceipt(a)?.Sources.SequenceEqual(first.Sources)==true,"transaction rollback preserves previous receipt");
        store.MarkGap(a,GapReason.Unknown);
        Check(Refused(()=>Stage(inventory)),"stale profile receipt blocks global staging");
        Check(store.ReadMatchingPreparationReceipt(a) is null&&store.ReadMatchingPreparationReceipt(b) is not null&&Refused(()=>Write(first)),
            "private journal change invalidates only its matching receipt");
        var refreshed=Compose(a);Write(refreshed);store.MarkServerGap(a.Server,GapReason.Unknown);
        Check(store.ReadMatchingPreparationReceipt(a) is null&&store.ReadMatchingPreparationReceipt(b) is null,"shared journal change invalidates both");
        Write(Compose(a));Write(Compose(b));
        Sql($"UPDATE united_preparation_receipt SET payload_hash='{hash}' WHERE profile='{a.P}';");
        Check(store.ReadMatchingPreparationReceipt(a) is null&&store.ReadMatchingPreparationReceipt(b) is not null,"corrupted receipt rejected");
        Write(Compose(a));
        Sql($"UPDATE profiles SET revision='{hash}' WHERE profile='{a.P}';");
        Check(store.ReadMatchingPreparationReceipt(a) is null,"changed durable projection refuses receipt");
        store.MarkServerRestart(a.Server);
        Check(store.ReadMatchingPreparationReceipt(b) is null,"restart invalidates matching receipt");
        Console.WriteLine("All C# preparation source receipt tests passed.");
    }
}
