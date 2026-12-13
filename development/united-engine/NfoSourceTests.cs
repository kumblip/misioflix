namespace MisioFlix.United.Development;

internal static class NfoSourceTests
{
    internal static void Run(string directory)
    {
        var store=new EngineStore(Path.Combine(directory,"nfo-source.db"),3);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());var other=new Scope(Guid.NewGuid(),Guid.NewGuid());
        var first=Guid.NewGuid();var second=Guid.NewGuid();var series=Guid.NewGuid();var episode=Guid.NewGuid();
        var movie=new ItemAddress(ItemAddressKind.Movie,first,Guid.Empty);
        var child=new ItemAddress(ItemAddressKind.Episode,episode,series);
        var newMovie=new ItemAddress(ItemAddressKind.Movie,second,Guid.Empty);
        var checkpoints=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("NFO: "+label);Console.WriteLine("PASS NFO: "+label);}
        void Reconcile(Scope s)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,first)];
            Check(store.Commit(batch,new Prepared(delta,checkpoints),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        void All(){Reconcile(a.Shared);Reconcile(a);Reconcile(b);}
        store.Initialize();store.Register(a);store.Register(b);store.Register(other);Reconcile(other.Shared);Reconcile(other);
        var otherBefore=store.GetState(other);var ingress=new EventIngress(store,server);
        var oldPath=Path.Combine(directory,"old.nfo");var newPath=Path.Combine(directory,"new.NFO");var missing=Path.Combine(directory,"missing.nfo");
        var adapter=new NfoNotifications(ingress,p=>p==oldPath?[movie,child]:p==newPath?[newMovie,child]:p==missing?null:throw new IOException("resolver failed"));
        Check(adapter.Changed(oldPath)==IngressResult.Offline,"offline cannot record");
        ingress.Start();All();
        Check(adapter.Changed(newPath,oldPath)==IngressResult.Recorded,"rename covers both paths");
        var batch=store.Capture(a.Shared)!;
        Check(batch.Entries.Count==3&&batch.Entries.All(e=>e.Change.Domain==Domain.Metadata&&e.Change.Kind==EventKind.Invalidate)&&
            batch.Entries.Select(e=>e.Change.Root).ToHashSet().SetEquals([first,second,series])&&batch.Entries.Any(e=>e.Change.SourceId==episode&&e.Change.Root==series),"deduplicated exact families and child source");
        Check(store.Capture(a)==null,"pending shared change prevents private capture");
        Check(adapter.Changed(oldPath)==IngressResult.Gap&&store.GetState(a.Shared).Head==batch.Base.Head&&store.GetState(a).Gap&&store.GetState(b).Gap,"overflow never appends partial batch");
        All();
        Check(adapter.Changed(newPath,missing)==IngressResult.Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"unknown old rename dependency");
        All();
        Check(adapter.Changed("relative.nfo")==IngressResult.Gap,"relative path not trusted");
        All();
        Check(adapter.Changed(Path.Combine(directory,"exception.nfo"))==IngressResult.Gap,"resolver exception is coverage loss");
        All();
        Check(adapter.CoverageLost()==IngressResult.Gap&&store.GetState(a.Shared).Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"watcher error invalidates all scopes");
        All();
        var watchDir=Path.Combine(directory,"nfo-watch");Directory.CreateDirectory(watchDir);
        using(var watcher=new NfoWatchAdapter(adapter))
        {
            watcher.Start([watchDir]);
            Check(store.GetState(a).Gap,"watch set startup continuity barrier");
            All();
        }
        Check(store.GetState(a).Gap&&store.GetState(b).Gap,"watch set disposal continuity barrier");
        All();
        using(var watcher=new NfoWatchAdapter(adapter))
        {
            bool failed=false;try{watcher.Start([Path.Combine(directory,"nonexistent")]);}catch(DirectoryNotFoundException){failed=true;}
            Check(failed&&store.GetState(a).Gap,"missing configured root not silently ignored");
        }
        Check(store.GetState(other)==otherBefore,"all gaps isolate server");
        All();
        var deliveryBefore=store.GetState(a);
        Check(ingress.ObserveNfoDelivery(NfoDeliveryKind.Created)==IngressResult.Gap&&
            store.NfoDeliveryCount(server,NfoDeliveryKind.Created)==1&&store.GetState(a).Serial>deliveryBefore.Serial&&store.GetState(b).Gap,
            "actual delivery counter and all-scope gap committed together");
        Check(ingress.ObserveNfoDelivery(NfoDeliveryKind.Renamed)==IngressResult.Gap&&
            store.NfoDeliveryCount(server,NfoDeliveryKind.Renamed)==1&&store.NfoDeliveryCount(server,NfoDeliveryKind.Created)==1,
            "rename is separately retained");
        Check(store.NfoDeliveryCount(other.Server,NfoDeliveryKind.Created)==0&&store.GetState(other)==otherBefore,
            "delivery accounting isolated by server");
        // Synthetic staging map, not a published dependency baseline.
        var dbPath=Path.Combine(directory,"nfo-source.db");
        using var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Pooling=False");db.Open();
        void Sql(string sql){using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        var keyA=new string('a',64);var keyB=new string('b',64);var keyC=new string('c',64);
        Sql("CREATE TABLE united_preparation_external_map(server TEXT,kind INTEGER,source_key TEXT,root_id TEXT);");
        Sql($"INSERT INTO united_preparation_external_map VALUES('{a.S}',1,'{keyA}','{first:N}'),('{a.S}',1,'{keyB}','{second:N}'),('{a.S}',1,'{keyC}','{Guid.Empty:N}');");
        NfoDeliveryAudit Audit(){using var tx=db.BeginTransaction(deferred:true);return EngineStore.ReadNfoDeliveryAudit(db,tx,a.Shared);}
        var prior=Audit();
        Check(prior is {Total:2,Classified:2,Legacy:0,Unmapped:2},"delivery classification covers earlier callbacks without keys");
        Check(ingress.ObserveNfoDelivery(NfoDeliveryKind.Changed,keyA)==IngressResult.Gap&&Audit().StagedMatches==1,
            "known staging key remains conservative gap");
        Check(ingress.ObserveNfoDelivery(NfoDeliveryKind.Renamed,keyB,keyA)==IngressResult.Gap&&Audit().StagedMatches==2,
            "rename matches both staged keys");
        Check(ingress.ObserveNfoDelivery(NfoDeliveryKind.Renamed,keyB,new string('d',64))==IngressResult.Gap&&Audit().Unmapped==3,
            "rename with missing old key remains unmapped");
        Check(ingress.ObserveNfoDelivery(NfoDeliveryKind.Changed,keyC)==IngressResult.Gap&&Audit().Unmapped==4,
            "empty family root never matches");
        Check(ingress.ObserveNfoDelivery(NfoDeliveryKind.Renamed,keyA,boundary:true)==IngressResult.Gap&&Audit().Boundaries==1,
            "extension or directory boundary retained");
        Check(ingress.ObserveNfoDelivery(NfoDeliveryKind.CoverageLost)==IngressResult.Gap&&Audit().CoverageLost==1,
            "watcher coverage loss retained separately");
        var classified=Audit();
        Check(classified.Total==classified.Classified&&classified.Legacy==0&&classified.Fingerprint!=prior.Fingerprint&&store.GetState(b).Gap,
            "audit binds exact classified callbacks without granting authority");
        Sql($"UPDATE united_nfo_delivery SET deliveries=deliveries+1 WHERE server='{a.S}' AND kind=1");
        Check(Audit().Legacy==1,"legacy unclassified count remains explicit");
        Sql($"UPDATE united_nfo_delivery_evidence SET deliveries=deliveries+100 WHERE server='{a.S}' AND kind=1");
        bool corrupt=false;try{_=Audit();}catch(InvalidDataException){corrupt=true;}
        Check(corrupt,"impossible delivery classification rejected");
        ingress.Stop();
        Check(ingress.ObserveNfoDelivery(NfoDeliveryKind.Deleted)==IngressResult.Offline&&store.NfoDeliveryCount(server,NfoDeliveryKind.Deleted)==0,
            "offline delivery cannot claim success");
        Console.WriteLine("All C# NFO source tests passed.");
    }
}
