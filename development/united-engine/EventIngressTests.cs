using Microsoft.Data.Sqlite;

namespace MisioFlix.United.Development;

internal static class EventIngressTests
{
    internal static void Run(string directory)
    {
        string path=Path.Combine(directory,"event-ingress.db");
        var store=new EngineStore(path,32);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());
        var other=new Scope(Guid.NewGuid(),Guid.NewGuid());
        var series=Guid.NewGuid();var season=Guid.NewGuid();var episode=Guid.NewGuid();var movie=Guid.NewGuid();
        var ep=new ItemAddress(ItemAddressKind.Episode,episode,series);
        var se=new ItemAddress(ItemAddressKind.Season,season,series);
        var mov=new ItemAddress(ItemAddressKind.Movie,movie,Guid.Empty);
        var checkpoints=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool ok,string label){if(!ok)throw new Exception("Ingress: "+label);Console.WriteLine("PASS ingress: "+label);}
        void NoWrite(SqliteConnection db,SqliteTransaction tx){}
        void Reconcile(Scope scope)
        {
            var batch=store.Capture(scope,true)??throw new Exception("Expected reconciliation batch");
            var delta=batch.Base.Prepared?Array.Empty<Delta>():new[]{new Delta(DeltaKind.Reset,movie)};
            Check(store.Commit(batch,new Prepared(delta,checkpoints),NoWrite)==CommitResult.Committed,"reconciliation setup");
        }
        void ReconcileAll(){Reconcile(a.Shared);Reconcile(a);Reconcile(b);}
        void Sql(string sql){using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        store.Initialize();store.Register(a);store.Register(b);store.Register(other);
        ReconcileAll();Reconcile(other.Shared);Reconcile(other);
        var otherBefore=store.GetState(other);var preStart=store.GetState(a);
        var ingress=new EventIngress(store,server);
        Check(ingress.Native(a.Profile,ep)==IngressResult.Offline,"not recording before startup barrier");
        Check(ingress.CaptureObservationGuard() is null,"no observation guard before startup");
        ingress.Start();
        Check(ingress.Status==IngressState.Capturing&&store.GetState(a).Gap&&store.GetState(b).Gap&&store.GetState(a.Shared).Gap&&store.GetState(other)==otherBefore,"startup isolates server and marks continuity gap");
        Check(store.GetState(a).Generation==preStart.Generation,"startup preserves projection generation");
        ReconcileAll();
        // A callback must invalidate the guard even while blocked by another
        // SQLite writer. Holding that transaction models reconciliation's
        // final guard check without waiting on the callback's owner lock.
        var observation=ingress.CaptureObservationGuard()??throw new Exception("Missing live observation");
        Check(observation(),"quiet ingress guard current");
        Task<IngressResult> waiting;
        using(var blocker=new SqliteConnection($"Data Source={path};Pooling=False;Default Timeout=10"))
        {
            blocker.Open();using var tx=blocker.BeginTransaction(deferred:false);
            waiting=Task.Run(()=>ingress.Native(a.Profile,ep));
            Check(SpinWait.SpinUntil(()=>!observation(),TimeSpan.FromSeconds(3)),"queued callback invalidates observation before SQLite write");
            Check(!waiting.IsCompleted&&ingress.CaptureObservationGuard() is null,"no guard while ingress operation waits for writer");
            tx.Rollback();
        }
        Check(waiting.GetAwaiter().GetResult()==IngressResult.Recorded&&!observation()&&ingress.CaptureObservationGuard()?.Invoke()==true,
            "completed event never revives old guard; fresh capture available");
        Reconcile(a);
        var key=Guid.NewGuid();
        Check(ingress.Native(a.Profile,ep,key)==IngressResult.Recorded,"episode notification");
        Check(ingress.Native(a.Profile,ep,key)==IngressResult.Duplicate,"replay with stable ID");
        Check(ingress.Native(a.Profile,ep)==IngressResult.Recorded,"another update of same episode is not duplicate");
        Check(ingress.Native(a.Profile,se)==IngressResult.Recorded,"season notification");
        var batch=store.Capture(a)!;
        Check(batch.Entries.Count==3&&batch.Entries.All(e=>e.Change.Root==series&&e.Change.Kind==EventKind.Invalidate&&e.Change.Domain==Domain.NativeUser),"private family scope and invalidate semantics");
        Check(batch.Entries[0].Change.SourceId==episode&&batch.Entries[2].Change.SourceId==season,"exact child identities preserved");
        Check(store.Capture(b)==null&&store.GetState(other)==otherBefore,"profile isolation");
        Check(ingress.Native(a.Profile,se,key)==IngressResult.Gap&&store.GetState(a).Gap&&!store.GetState(b).Gap,"same event ID with different source is conflict");
        Reconcile(a);
        Check(ingress.Library(ep)==IngressResult.Recorded,"library event on child");
        var shared=store.Capture(a.Shared)!;
        Check(shared.Entries.Count==1&&shared.Entries[0].Change.Root==series&&shared.Entries[0].Change.SourceId==episode&&shared.Entries[0].Change.Domain==Domain.Metadata&&shared.Entries[0].Change.Kind==EventKind.Invalidate,"child removal cannot delete whole series");
        Check(store.Capture(a)==null,"pending shared notification blocks private capture");
        ReconcileAll();
        Check(ingress.Native(a.Profile,default)==IngressResult.Gap&&store.GetState(a).Gap&&!store.GetState(b).Gap&&!store.GetState(a.Shared).Gap,"unknown item affects only known profile");
        Reconcile(a);
        Check(ingress.Native(Guid.Empty,ep)==IngressResult.Gap&&store.GetState(a).Gap&&store.GetState(b).Gap&&store.GetState(a.Shared).Gap,"unknown profile cannot become shared user data");
        ReconcileAll();
        Check(ingress.Library(new ItemAddress(ItemAddressKind.Episode,episode,Guid.Empty))==IngressResult.Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"unresolved episode parent marks all scopes");
        ReconcileAll();
        Check(ingress.Uncertain()==IngressResult.Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"unknown policy/collection coverage invalidates all profiles");
        Reconcile(a.Shared);
        Check(store.GetState(a).Gap&&store.GetState(b).Gap,"shared no-op cannot clear private uncertainty");
        ReconcileAll();
        var results=new IngressResult[12];
        Parallel.For(0,results.Length,i=>results[i]=ingress.Native(a.Profile,mov));
        batch=store.Capture(a)!;
        Check(results.All(r=>r==IngressResult.Recorded)&&batch.Entries.Count==12&&batch.Entries.Select(e=>e.Change.EventId).Distinct().Count()==12&&batch.Entries.Zip(batch.Entries.Skip(1),(x,y)=>y.Sequence==x.Sequence+1).All(x=>x),"concurrent callbacks serialize into contiguous journal");
        Check(ingress.Native(a.Profile,mov)==IngressResult.Recorded&&store.Commit(batch,new Prepared([],checkpoints),NoWrite)==CommitResult.Superseded,"new callback supersedes captured batch");
        Reconcile(a);
        for(int i=0;i<32;i++)Check(ingress.Library(mov)==IngressResult.Recorded,"shared journal capacity");
        Check(ingress.Library(mov)==IngressResult.Gap&&store.GetState(a.Shared).Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"shared overflow marks all scopes atomically");
        Check(store.GetState(other)==otherBefore,"overflow does not affect other server");
        ReconcileAll();
        long head=store.GetState(a).Head;
        Sql("CREATE TRIGGER reject_intake BEFORE INSERT ON united_change_log BEGIN SELECT RAISE(ABORT,'test fault'); END;");
        var beforeFault=ingress.CaptureObservationGuard()??throw new Exception("Missing pre-fault guard");
        Check(ingress.Native(a.Profile,mov)==IngressResult.Faulted&&ingress.Status==IngressState.Faulted&&store.GetState(a).Head==head&&store.GetState(a).Gap&&store.GetState(b).Gap,"failed insert is not acknowledged, all scopes uncertain");
        Check(!beforeFault()&&ingress.CaptureObservationGuard() is null,"faulted ingress cannot authorize an observation");
        Sql("DROP TRIGGER reject_intake;");
        Check(ingress.Native(a.Profile,mov)==IngressResult.Faulted&&store.GetState(a).Head==head,"fault is sticky after DB recovers");
        ingress.Stop();
        var fresh=new EventIngress(store,server);fresh.Start();ReconcileAll();
        // Both journaling and recording the recovery gap can fail (e.g. unavailable storage).
        Sql("CREATE TRIGGER reject_intake BEFORE INSERT ON united_change_log BEGIN SELECT RAISE(ABORT,'test fault'); END; CREATE TRIGGER reject_gap BEFORE UPDATE ON united_engine_state BEGIN SELECT RAISE(ABORT,'test fault'); END;");
        Check(fresh.Native(a.Profile,mov)==IngressResult.Faulted&&fresh.Status==IngressState.Faulted&&fresh.Counters.Failures==2,"failure to persist gap must keep host faulted");
        Sql("DROP TRIGGER reject_intake; DROP TRIGGER reject_gap;");
        fresh.Stop();
        var last=new EventIngress(store,server);last.Start();ReconcileAll();
        var beforeStop=last.CaptureObservationGuard()??throw new Exception("Missing pre-stop guard");last.Stop();
        Check(!beforeStop()&&last.CaptureObservationGuard() is null,"stop revokes observation guard");
        Check(last.Status==IngressState.Stopped&&store.GetState(a).Gap&&last.Native(a.Profile,mov)==IngressResult.Offline,"stop barrier and late callbacks");
        Check(store.GetState(other)==otherBefore,"all failure paths isolate server");
        try{last.Start();throw new Exception("ingress restarted");}catch(InvalidOperationException){}
        // Schema 1 belongs to the discarded A.2 test fixture, never migrate it silently.
        var oldPath=Path.Combine(directory,"old-test-schema.db");
        using(var db=new SqliteConnection($"Data Source={oldPath};Pooling=False"))
        {db.Open();using var c=db.CreateCommand();c.CommandText=EngineSql.Schema.Replace("CHECK(version=4)","CHECK(version=1)").Replace("VALUES(1,4)","VALUES(1,1)").Replace("root TEXT NOT NULL, source_id TEXT NOT NULL,","root TEXT NOT NULL,");c.ExecuteNonQuery();}
        try{new EngineStore(oldPath).Initialize();throw new Exception("old schema accepted");}catch(InvalidOperationException){}
        // Compile the actual host's source clock into the executable test
        // suite, not a build-only fixture with development flags disabled.
        var clockProfile=Guid.NewGuid();
        Check(Jellyfin.Plugin.MisioFlix.Services.UnitedSourceClock.CaptureEngineObservationGuard() is null,"inactive source clock has no observation");
        Jellyfin.Plugin.MisioFlix.Services.UnitedSourceClock.SetActive(true);
        var sourceGuard=Jellyfin.Plugin.MisioFlix.Services.UnitedSourceClock.CaptureEngineObservationGuard()??throw new Exception("Missing source guard");
        foreach(var reason in new[]{"united-prepared","united-background","carousel-time"})
            Jellyfin.Plugin.MisioFlix.Services.UnitedSourceClock.NotifyProfile(clockProfile,reason);
        Check(sourceGuard(),"derived publications do not invalidate source observation");
        Jellyfin.Plugin.MisioFlix.Services.UnitedSourceClock.NotifyProfile(clockProfile,"mal");
        Check(!sourceGuard(),"MAL notice invalidates captured source observation");
        var sharedGuard=Jellyfin.Plugin.MisioFlix.Services.UnitedSourceClock.CaptureEngineObservationGuard()??throw new Exception("Missing shared guard");
        Jellyfin.Plugin.MisioFlix.Services.UnitedSourceClock.TouchShared("nfo-file");
        Check(!sharedGuard(),"shared NFO notice invalidates captured source observation");
        var stopGuard=Jellyfin.Plugin.MisioFlix.Services.UnitedSourceClock.CaptureEngineObservationGuard()??throw new Exception("Missing stop guard");
        Jellyfin.Plugin.MisioFlix.Services.UnitedSourceClock.SetActive(false);
        Check(!stopGuard()&&Jellyfin.Plugin.MisioFlix.Services.UnitedSourceClock.CaptureEngineObservationGuard() is null,"source clock stop revokes observation");
        Console.WriteLine("All C# ingress tests passed.");
    }
}
