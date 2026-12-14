using Microsoft.Data.Sqlite;

namespace MisioFlix.United.Development;

internal static class OwnedSourceTests
{
    internal static void Run(string directory)
    {
        string path=Path.Combine(directory,"owned-source.db");
        var store=new EngineStore(path,3);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());
        var first=Guid.NewGuid();var second=Guid.NewGuid();var third=Guid.NewGuid();
        var all=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Owned source: "+label);Console.WriteLine("PASS owned: "+label);}
        void Sql(string sql)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();
        }
        string? Read(string domain,Scope scope,string key)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var c=db.CreateCommand();c.CommandText="SELECT json FROM source_records WHERE domain=$d AND owner=$p AND record_key=$k";
            c.Parameters.AddWithValue("$d",domain);c.Parameters.AddWithValue("$p",scope.P);c.Parameters.AddWithValue("$k",key);
            return c.ExecuteScalar() as string;
        }
        void Reconcile(Scope scope)
        {
            var batch=store.Capture(scope,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,first)];
            Check(store.Commit(batch,new Prepared(delta,all),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        store.Initialize();
        Sql("CREATE TABLE source_migrations(domain TEXT PRIMARY KEY) WITHOUT ROWID; CREATE TABLE source_records(domain TEXT NOT NULL, owner TEXT NOT NULL, record_key TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY(domain,owner,record_key)) WITHOUT ROWID; INSERT INTO source_migrations VALUES('watch-history'),('watchlist'),('home-preferences');");
        store.Register(a);store.Register(b);
        OwnedSourceObservation? Observe(Scope scope,CancellationToken cancel=default)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var tx=db.BeginTransaction(deferred:true);
            return EngineStore.ObserveOwnedSources(db,tx,scope,cancel);
        }
        var empty=Observe(a)??throw new Exception("Missing empty observation");
        Check(empty.Domains.Count==3&&empty.Domains.All(x=>x.Records==0&&x.Fingerprint.Length==64)&&
            empty.Matches(Observe(a)),"migrated empty owned domains have stable distinct evidence");
        Check(empty.Domains.Select(x=>x.Fingerprint).Distinct().Count()==3&&!empty.Matches(Observe(b))&&
            Observe(a.Shared) is null,"evidence binds domain, server and private profile");
        Sql("INSERT INTO source_records VALUES('watchlist','"+b.P+"','state','{}');");
        Check(empty.Matches(Observe(a))&&Observe(b)!.Domains.Single(x=>x.Domain==Domain.Watchlist).Records==1,
            "other profile rows do not alter owned evidence");
        Sql("DELETE FROM source_records WHERE owner='"+b.P+"'; DELETE FROM source_migrations WHERE domain='watchlist';");
        Check(Observe(a) is null,"missing migration refuses all owned evidence");
        Sql("INSERT INTO source_migrations VALUES('watchlist'); INSERT INTO source_records VALUES('watch-history','"+a.P+"','bad','{}');");
        Check(Observe(a) is null,"invalid history identity refuses evidence");
        Sql("DELETE FROM source_records WHERE owner='"+a.P+"'; INSERT INTO source_records VALUES('watchlist','"+a.P+"','state','[]');");
        Check(Observe(a) is null,"invalid source shape refuses evidence");
        Sql("DELETE FROM source_records WHERE owner='"+a.P+"';");
        using(var stop=new CancellationTokenSource())
        {
            stop.Cancel();bool cancelled=false;
            try{_=Observe(a,stop.Token);}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled,"owned evidence honors cancellation");
        }
        // Independently read owned source rows and native family identities.
        var season=Guid.NewGuid();var missing=Guid.NewGuid();
        var family=SharedFamilyInventory.Create(a.Shared,3,[new(first,ItemAddressKind.Movie,first),
            new(second,ItemAddressKind.Series,second),new(season,ItemAddressKind.Season,second)])!;
        var roots=new OwnedPublicationRoots(family,default);
        OwnedPublicationMaterial? Material(Scope scope,CancellationToken cancel=default)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var tx=db.BeginTransaction(deferred:true);
            return EngineStore.ReadOwnedPublicationMaterial(db,tx,scope,roots,cancel);
        }
        Check(Material(a) is {HistoryKeys:0,WatchlistKeys:0,Unresolved:0}&&Material(a.Shared) is null&&
            Material(new Scope(Guid.NewGuid(),a.Profile)) is null,"owned producer input is scoped and verified empty");
        Sql($"INSERT INTO source_records VALUES('watch-history','{a.P}','{first:N}','{{}}');"+
            $"INSERT INTO source_records VALUES('watch-history','{a.P}','{missing:N}','{{}}');"+
            $"INSERT INTO source_records VALUES('watchlist','{a.P}','state','{{\"Entries\":{{\"{first:N}\":1}},\"Dismissed\":[\"{season:N}\"],\"Sources\":{{\"{missing:N}\":{{}}}}}}');"+
            $"INSERT INTO source_records VALUES('home-preferences','{a.P}','state','{{}}');");
        var material=Material(a)!;
        var malSource=MalSourceKey.Encode(101,123);
        var malHash=new string('a',64);
        var mal=new MalPublicationMaterial(a,new(a,101,1,malHash),[],
            [new(Domain.Mal,malSource,first,malHash)],
            [new(DependencyKind.Mal,malSource,first,false),new(DependencyKind.Mal,malSource,second,false)]);
        var combined=EngineStore.MergePrivatePublicationMaterial(material,mal,default);
        Check(combined.Fingerprints.Count==4&&combined.Dependencies.Count==4&&combined.WithinWriterBudget,
            "combined private index preserves both producers and MAL fanout");
        bool RefusedIndex(Action action)
        {try{action();return false;}catch(InvalidDataException){return true;}}
        Check(RefusedIndex(()=>EngineStore.MergePrivatePublicationMaterial(material,mal with{Scope=b},default)),
            "combined index refuses foreign profile");
        Check(RefusedIndex(()=>EngineStore.MergePublicationIndices([..combined.Fingerprints,combined.Fingerprints[0]],combined.Dependencies,default)),
            "combined index refuses duplicate fingerprint identity");
        Check(RefusedIndex(()=>EngineStore.MergePublicationIndices(combined.Fingerprints,[new(DependencyKind.Mal,malSource,first,true)],default)),
            "combined full candidate refuses removal");
        Check(EngineStore.MergePublicationIndices(combined.Fingerprints,[..combined.Dependencies,combined.Dependencies[0]],default).Dependencies.Count==4,
            "combined candidate deduplicates identical edges");
        // Exercise the real writer limit rather than a reduced test limit.
        // Two individually fitting sets may overflow when combined.
        var limit=EngineStore.PublicationIndexLimit;
        var boundary=Enumerable.Range(1,limit+1).Select(i=>new FingerprintEdit(Domain.History,new Guid(i,0,0,new byte[8]),first,malHash)).ToArray();
        Check(EngineStore.MergePublicationIndices(boundary.Take(limit),[],default).WithinWriterBudget,
            "exact writer fingerprint limit accepted");
        var oversized=EngineStore.MergePublicationIndices(boundary.Take(limit/2).Concat(boundary.Skip(limit/2)),[],default);
        Check(!oversized.WithinWriterBudget&&oversized.Fingerprints.Count==limit+1,
            "combined fingerprint overflow reported without truncation");
        var edges=boundary.Select(x=>new DependencyEdit(DependencyKind.Source,x.Source,first,false)).ToArray();
        Check(EngineStore.MergePublicationIndices([],edges.Take(limit),default).WithinWriterBudget&&
            !EngineStore.MergePublicationIndices([],edges,default).WithinWriterBudget,
            "combined dependency budget matches writer");
        Check(material.HistoryKeys==2&&material.WatchlistKeys==3&&material.Unresolved==2&&
            material.Fingerprints.Count==3&&material.Dependencies.Count==2&&
            material.Keys.Single(x=>x.Source==season).Root==second&&
            material.Keys.Where(x=>x.Source==missing).All(x=>x.Root==Guid.Empty),
            "owned producer maps native families, deduplicates edges and retains unknown keys");
        Check(Material(b) is {HistoryKeys:0,WatchlistKeys:0,Unresolved:0},"owned producer does not read another profile");
        Sql($"UPDATE source_records SET json='{{\"Entries\":{{\"{first:N}\":2}},\"Dismissed\":[\"{season:N}\"],\"Sources\":{{\"{missing:N}\":{{}}}}}}' WHERE domain='watchlist' AND owner='{a.P}';");
        var changed=Material(a)!;
        Check(changed.Keys.Single(k=>k.Source==first&&k.Domain==Domain.Watchlist).Fingerprint!=
            material.Keys.Single(k=>k.Source==first&&k.Domain==Domain.Watchlist).Fingerprint&&
            changed.Keys.Where(k=>k.Source!=first||k.Domain!=Domain.Watchlist).SequenceEqual(
                material.Keys.Where(k=>k.Source!=first||k.Domain!=Domain.Watchlist)),
            "same-count source change only alters the changed key");
        Sql("DELETE FROM source_migrations WHERE domain='watchlist';");
        Check(Material(a) is null,"owned producer refuses missing migration");
        Sql("INSERT INTO source_migrations VALUES('watchlist'); DELETE FROM source_records;");
        using(var cancelledSource=new CancellationTokenSource())
        {
            cancelledSource.Cancel();bool cancelled=false;
            try{_=Material(a,cancelledSource.Token);}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled,"owned producer respects cancellation");
        }
        var ingress=new EventIngress(store,server);
        const string one="{\"Count\":1}",two="{\"Count\":2}",three="{\"Count\":3}";
        Check(ingress.SaveHistory(a.Profile,first,one)==IngressResult.Offline&&Read("watch-history",a,first.ToString("N"))==null,"offline source cannot write");
        ingress.Start();Reconcile(a.Shared);Reconcile(a);Reconcile(b);
        var b0=store.GetState(b);var a0=store.GetState(a);
        Check(ingress.SaveHistory(a.Profile,first,one)==IngressResult.Recorded&&Read("watch-history",a,first.ToString("N"))==one,"history upsert");
        var firstObservation=Observe(a)??throw new Exception("Missing history evidence");
        Check(!empty.Matches(firstObservation)&&firstObservation.Domains.Single(x=>x.Domain==Domain.History).Records==1&&
            empty.Domains.Where(x=>x.Domain!=Domain.History).SequenceEqual(firstObservation.Domains.Where(x=>x.Domain!=Domain.History)),
            "history write changes only history digest");
        var batch=store.Capture(a)!;
        Check(batch.Entries.Count==1&&batch.Entries[0].Change.Domain==Domain.History&&batch.Entries[0].Change.Root==first&&batch.Entries[0].Change.SourceId==first,"history event bound to actual source");
        Check(ingress.SaveHistory(a.Profile,first,one)==IngressResult.Unchanged&&store.GetState(a).Head==a0.Head+1,"identical JSON creates no new event");
        Check(ingress.SaveHistory(a.Profile,first,two)==IngressResult.Recorded&&store.Commit(batch,new Prepared([],all),(db,tx)=>throw new Exception("stale writer"))==CommitResult.Superseded,"updated source supersedes previous calculation");
        Check(!firstObservation.Matches(Observe(a)),"history replacement changes evidence at same row count");
        Check(Read("watch-history",b,first.ToString("N"))==null&&store.GetState(b)==b0,"history isolation");
        Reconcile(a);
        Check(ingress.SaveWatchlist(a.Profile,one,[first,second,first])==IngressResult.Recorded,"complete watchlist multi-root batch");
        batch=store.Capture(a)!;
        Check(batch.Entries.Count==2&&batch.Entries.All(e=>e.Change.Domain==Domain.Watchlist)&&batch.Entries.Select(e=>e.Change.Root).ToHashSet().SetEquals([first,second]),"exact unique roots");
        Check(ingress.SaveWatchlist(a.Profile,two,[first,second,third])==IngressResult.Gap&&Read("watchlist",a,"state")==two&&store.GetState(a).Gap&&store.GetState(a).Head==batch.Base.Head,"overflow commits source plus gap, no partial batch");
        Check(store.GetState(a).GapReason==(int)GapReason.Overflow&&store.GetState(b)==b0,"overflow remains private");
        Reconcile(a);
        Check(ingress.SaveWatchlist(a.Profile,three)==IngressResult.Gap&&Read("watchlist",a,"state")==three&&store.GetState(a).Gap,"unknown watchlist roots commit explicit gap");
        Reconcile(a);
        Check(ingress.SavePreferences(a.Profile,one)==IngressResult.Gap&&Read("home-preferences",a,"state")==one&&store.GetState(a).Gap,"preferences conservatively invalidate profile");
        Reconcile(a);
        var allOwned=Observe(a)??throw new Exception("Missing populated evidence");
        Check(allOwned.Domains.All(x=>x.Records==1),"all three actual owned domains observed");
        Check(ingress.SavePreferences(a.Profile,one)==IngressResult.Unchanged&&!store.GetState(a).Gap,"identical preferences do not invalidate");
        Check(allOwned.Matches(Observe(a)),"unchanged source write preserves digest");
        var before=store.GetState(a);
        Sql("CREATE TRIGGER reject_owned_journal BEFORE INSERT ON united_change_log BEGIN SELECT RAISE(ABORT,'test fault'); END;");
        Check(ingress.SaveHistory(a.Profile,first,three)==IngressResult.Faulted&&Read("watch-history",a,first.ToString("N"))==two&&store.GetState(a).Head==before.Head,"failed journal rolls back source write");
        Check(ingress.Status==IngressState.Faulted&&store.GetState(a).Gap&&store.GetState(b).Gap,"host failure barrier");
        Sql("DROP TRIGGER reject_owned_journal;");
        ingress.Stop();
        var fresh=new EventIngress(store,server);fresh.Start();Reconcile(a.Shared);Reconcile(a);Reconcile(b);
        Sql("DELETE FROM source_migrations WHERE domain='watchlist';");
        Check(fresh.SaveWatchlist(a.Profile,one,[first])==IngressResult.Faulted&&Read("watchlist",a,"state")==three,"missing migration blocks source mutation");
        fresh.Stop();
        var last=new EventIngress(store,server);last.Start();Reconcile(a.Shared);Reconcile(a);
        Check(last.SaveHistory(a.Profile,first,"[]")==IngressResult.Faulted&&Read("watch-history",a,first.ToString("N"))==two,"invalid JSON shape cannot overwrite history");
        last.Stop();
        Check(Read("watch-history",a,first.ToString("N"))==two&&Read("watch-history",b,first.ToString("N"))==null,"all previous source data preserved");
        Console.WriteLine("All C# owned source tests passed.");
    }
}
