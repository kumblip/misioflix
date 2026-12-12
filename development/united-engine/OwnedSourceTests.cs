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
