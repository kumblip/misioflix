using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
namespace MisioFlix.United.Development;
internal static class ProjectionStartupTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"projection-startup.db");
        var store=new EngineStore(path,32);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());
        var root=Guid.NewGuid();var season=Guid.NewGuid();var movie=Guid.NewGuid();var box=Guid.NewGuid();var lib=Guid.NewGuid();var collectionLib=Guid.NewGuid();var source=Guid.NewGuid();
        var key="custom:"+Guid.NewGuid().ToString("N");var emptyKey="custom:"+Guid.NewGuid().ToString("N");
        var now=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Startup read: "+label);Console.WriteLine("PASS startup read: "+label);}
        void Sql(string sql)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");db.Open();
            using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();
        }
        string Scalar(string sql)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");db.Open();
            using var c=db.CreateCommand();c.CommandText=sql;return c.ExecuteScalar()?.ToString()??"";
        }
        string ScopeWhere(Scope s)=>"server='"+s.S+"' AND profile='"+s.P+"'";
        string Rev(Scope s)=>Scalar("SELECT revision FROM profiles WHERE "+ScopeWhere(s));
        string Count(Scope s)=>Scalar("SELECT row_count FROM profiles WHERE "+ScopeWhere(s));
        JsonElement Row(Guid id,string type,string title,Guid library,Guid[] boxes,Guid[] members)=>JsonSerializer.SerializeToElement(new{
            id=id.ToString("N"),type,title,parent_series_id=type=="Season"?root.ToString("N"):null,
            library_ids=new[]{library.ToString("N")},shelf_ids=new[]{library.ToString("N")},
            collection_ids=boxes.Select(x=>x.ToString("N")).ToArray(),member_ids=type=="BoxSet"?members.Select(x=>x.ToString("N")).ToArray():null,
            facts=new{watch_status="started",last_played=id==movie?"2026-01-01T00:00:00Z":null},card=new{title,progress=0}});
        // Non-collections must not have a member_ids field at all.
        JsonElement Media(Guid id,string type,string title,Guid[] boxes)
        {
            var n=JsonNode.Parse(Row(id,type,title,lib,boxes,[]).GetRawText())!.AsObject();n.Remove("member_ids");
            return JsonSerializer.SerializeToElement(n);
        }
        var movieRow=Media(movie,"Movie","Movie",[box]);var rootRow=Media(root,"Series","Series",[]);var seasonRow=Media(season,"Season","Season",[]);
        var boxRow=Row(box,"BoxSet","Collection",collectionLib,[],[movie]);
        JsonElement[] rows=[movieRow,rootRow,seasonRow,boxRow];
        object Entry(int progress)=>new{mal_id=101,status="watching",score=7,episodes_watched=(int?)progress,times_rewatched=(int?)0,is_rewatching=(bool?)false};
        object Archive(int progress)
        {
            var entry=Entry(progress);
            return new{account=1001,complete=true,full=true,asOf=now,count=1,entries=new Dictionary<string,object>{{"101",entry}},
                versions=new Dictionary<string,string>{{"101",Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entry)))}},removed=Array.Empty<int>()};
        }
        JsonElement Header(Scope s,int progress=1)=>JsonSerializer.SerializeToElement(new{schemaVersion=1,server=s.S,profile=s.P,
            languageRevision="fixture",coverage=new[]{"media","cards","collections","search","watch","history","finish","flags","mal","watchlist","resume","localWatchSummary"},
            libraries=new[]{new{id=lib.ToString("N"),name="Media",category="movies"},new{id=collectionLib.ToString("N"),name="Collections",category="collections"}},
            legacyLibraries=Array.Empty<string>(),
            carouselRules=new{customCarousels=new object[]{new{key,status="started",ranges=new{days=new[]{2,3}}},new{key=emptyKey,status="completed"}}},
            malAccount=1001,malConnection=new{connected=true,malUserId=1001,username="fixture"},mal=Archive(progress),
            resume=new{items=Array.Empty<object>(),hidden=Array.Empty<object>()},
            pendingMal=new{items=Array.Empty<object>(),count=0,unknown=1,connected=true}});
        FullSourceObservation CaptureFull(Scope s,bool complete=true)=>new(store.Capture(s,true)!,complete,cps,
            [new(Domain.Metadata,source,root,new string('b',64))],[new(DependencyKind.Family,source,root,false)]);
        FullProfileObservation Observe(Scope s,JsonElement[] data,int progress=1,bool complete=true)=>new(CaptureFull(s,complete),Header(s,progress),data,new Dictionary<Guid,int>{{movie,1}});
        store.Initialize();Sql(ProductionRowFixture.DatabaseDdl);
        store.Register(a);store.Register(b);
        Check(store.ReconcileShared(CaptureFull(a.Shared))==CommitResult.Committed,"shared setup");
        var extra=Enumerable.Range(0,1000).Select(i=>Media(Guid.NewGuid(),"Movie","Unrelated "+i,[])).ToArray();
        var all=rows.Concat(extra).ToArray();
        Guid Id(JsonElement r)=>Guid.ParseExact(r.GetProperty("id").GetString()!,"N");
        var episode=Guid.NewGuid();
        object ResumeEntry(Guid catalog,Guid native,string type)=>new{
            id=native.ToString("N"),catalog_id=catalog.ToString("N"),resume_type=type,
            next_up=false,position_ticks=100L,progress_percent=12.5,
            season=type=="Episode"?(int?)1:null,episode=type=="Episode"?(int?)2:null,last_played=now.ToString("O")};
        var visible=new[]{ResumeEntry(root,episode,"Episode"),ResumeEntry(movie,movie,"Movie")}
            .Concat(extra.Take(16).Select(r=>ResumeEntry(Id(r),Id(r),"Movie"))).ToArray();
        var hiddenId=Id(extra[16]);
        FullProfileObservation WithResume(Scope s,int progress=1,bool large=false)
        {
            var n=JsonNode.Parse(Header(s,progress).GetRawText())!.AsObject();
            n["resume"]=JsonSerializer.SerializeToNode(new{items=visible,hidden=new[]{ResumeEntry(hiddenId,hiddenId,"Movie")}});
            n["carouselRules"]!["genreOrder"]=JsonSerializer.SerializeToNode(new[]{"genre:a","genre:z"});
            if(large)n["carouselRules"]!["fixtureLarge"]=new string('x',EngineStore.StartupMetadataLimit);
            return Observe(s,all,progress) with {Header=JsonSerializer.SerializeToElement(n)};
        }
        var built=store.ReconcileProfile(WithResume(a),()=>now);
        Check(built.Status==CommitResult.Committed&&Count(a)=="1004","prepared 1004 rows");
        var foreignId=Guid.NewGuid();var foreign=Media(foreignId,"Movie","Only other profile",[]);
        Check(store.ReconcileProfile(Observe(b,rows.Append(foreign).ToArray()),()=>now).Status==CommitResult.Committed,"sibling setup");
        var revision=Rev(a);var bState=store.GetState(b);var state=store.GetState(a);
        int checks=0,guards=0;
        var auth=new StartupAuthorization(a,(candidate,ct)=>{
            ct.ThrowIfCancellationRequested();checks++;
            Check(candidate.Scope==a&&candidate.MalAccount==1001,"authorizer receives exact scope/account");
            return Task.FromResult(true);
        },()=>{guards++;return true;});
        ProjectionStartup? Read(StartupAuthorization session,string? expected=null,DateTimeOffset? at=null)
            =>store.ReadAuthorizedStartupAsync(session,expected,()=>at??now).GetAwaiter().GetResult();
        var result=Read(auth,revision);
        Check(result is not null&&result.Revision==revision&&result.ResumeRows.Count==16&&!result.ReconciliationPending&&checks==1&&guards==2,"bounded startup with one authorization");
        using(var d=JsonDocument.Parse(result!.MetadataJson))
        {
            var h=d.RootElement;
            Check(h.GetProperty("libraries").EnumerateArray().Select(x=>x.GetProperty("id").GetString()).SequenceEqual([lib.ToString("N"),collectionLib.ToString("N")]),"complete library metadata and original order");
            Check(h.GetProperty("carouselRules").GetProperty("customCarousels").GetArrayLength()==2&&
                h.GetProperty("carouselRules").GetProperty("genreOrder").EnumerateArray().Select(x=>x.GetString()).SequenceEqual(["genre:a","genre:z"]),"exact accelerator rules retained, not UI order");
            Check(h.GetProperty("resumeHasMore").GetBoolean()&&h.GetProperty("resumeItems").GetArrayLength()==16&&
                h.GetProperty("resumeItems")[0].GetProperty("id").GetString()==episode.ToString("N"),"resume prefix and native episode identity");
            var ids=h.GetProperty("resumeItems").EnumerateArray().Select(x=>Guid.Parse(x.GetProperty("catalog_id").GetString()!));
            Check(result.ResumeRows.Select(x=>x.Id).SequenceEqual(ids)&&result.ResumeRows[0].Id==root&&result.ResumeRows[1].Id==movie,"resume order and root rows preserved");
            Check(!h.TryGetProperty("mal",out _)&&!h.TryGetProperty("pendingMal",out _)&&!h.TryGetProperty("resume",out _)&&
                !h.TryGetProperty("coverage",out _)&&!result.MetadataJson.Contains(hiddenId.ToString("N")),"no full archive, hidden resume, pending or full-coverage claim");
        }
        var metaAuth=auth with {MetadataOnly=true,VerifyAsync=(p,c)=>Task.FromResult(p.ResumeDeferred&&p.ResumeRows.Count==0&&
            !p.MetadataJson.Contains("resumeItems")&&!p.MetadataJson.Contains("resumeHasMore"))};
        Check(Read(metaAuth,revision) is {ResumeDeferred:true,ResumeRows.Count:0},"metadata-only startup explicitly defers resume");
        Check(Read(metaAuth with {VerifyAsync=(p,c)=>Task.FromResult(false)}) is null,"metadata-only startup still requires authorization");
        Check(EngineStore.OrderStartupRails(["genre:a","genre:z","library:x","library:y"],["genre:z","unknown","genre:a"])
            .SequenceEqual(["genre:z","genre:a","library:x","library:y"]),"live preference order and stable unmatched rails");
        Check(EngineStore.OrderStartupRails(["a","b","c"],["a","b","a"]).SequenceEqual(["b","a","c"]),"duplicate preference semantics match JS Map");
        Check(store.GetState(a)==state&&store.GetState(b)==bState,"startup read never mutates state");
        var sibling=Read(auth with {Scope=b,VerifyAsync=(p,c)=>Task.FromResult(p.Scope==b)});
        Check(sibling is not null&&sibling.ResumeRows.Count==0&&sibling.Revision==Rev(b),"profile isolated including empty resume");
        Check(Read(auth with {VerifyAsync=(p,c)=>Task.FromResult(false)}) is null&&
            Read(auth with {Scope=b,VerifyAsync=(p,c)=>Task.FromResult(false)}) is null,"denial includes empty resume");
        int count=checks;
        Check(Read(auth,new string('d',64)) is null&&checks==count,"wrong revision denied before auth");
        Check(Read(auth with {VerifyAsync=(p,c)=>Task.FromResult(p.MalAccount==1002)}) is null,"changed MAL account denied");
        int ticket=1;
        Check(Read(auth with {StillCurrent=()=>ticket==1,VerifyAsync=(p,c)=>{ticket=2;return Task.FromResult(true);}}) is null,"ticket revoked during auth");
        // Unused archive/hidden/row partitions need not be read for startup.
        Sql("UPDATE profile_mal_entries SET entry_json='{}' WHERE "+ScopeWhere(a));
        Sql("UPDATE profile_items SET row_hash='bad' WHERE "+ScopeWhere(a)+" AND item='"+hiddenId.ToString("N")+"'");
        Check(Read(auth) is not null,"startup does not load MAL archive or hidden media row");
        Sql("UPDATE profile_items SET row_hash='bad' WHERE "+ScopeWhere(a)+" AND item='"+root.ToString("N")+"'");
        Check(Read(auth) is null,"requested resume row corruption rejected");
        Check(Read(metaAuth) is {ResumeDeferred:true},"metadata-only does not read corrupt resume row");
        Check(store.ReconcileProfile(WithResume(a),()=>now).Status==CommitResult.Committed,"repair row and archive");
        Sql("UPDATE united_startup_read SET payload_hash='bad' WHERE "+ScopeWhere(a));
        Check(Read(auth) is null,"startup checksum mismatch refused");
        Check(store.ReconcileProfile(WithResume(a),()=>now).Status==CommitResult.Committed,"repair startup fragment");
        Check(Read(auth,at:now.AddDays(2)) is {ReconciliationPending:true},"temporal staleness independent of authorization");
        Check(Read(auth with {VerifyAsync=(p,c)=>{
            Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,movie))==AppendResult.Added,"write during startup authorization");
            return Task.FromResult(true);
        }}) is null,"changed state during auth prevents publication");
        Check(Read(auth) is {ReconciliationPending:true},"known pending work permits authorized stale fragment");
        var oldState=store.GetState(a);var oldRev=Rev(a);
        Sql("CREATE TRIGGER reject_startup BEFORE UPDATE ON united_startup_read BEGIN SELECT RAISE(ABORT,'startup fault'); END;");
        bool failed=false;try{store.ReconcileProfile(WithResume(a,2),()=>now);}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==oldState&&Rev(a)==oldRev&&Read(auth)?.Revision==oldRev,"startup fragment failure rolls back projection and seal");
        Sql("DROP TRIGGER reject_startup;");
        var changed=store.ReconcileProfile(WithResume(a,2),()=>now);
        Check(changed.Status==CommitResult.Committed&&changed.Header!.Revision!=oldRev&&Read(auth,oldRev) is null&&Read(auth)?.Revision==changed.Header.Revision,"startup and revision advance together");
        Check(store.ReconcileProfile(WithResume(a,3,true),()=>now).Status==CommitResult.Committed&&Read(auth) is null,"oversized optional metadata disables startup without truncation");
        Check(store.ReconcileProfile(WithResume(a,4),()=>now).Status==CommitResult.Committed&&Read(auth) is not null,"bounded metadata restores fast path");
        Check(store.GetState(b)==bState&&Read(auth with {Scope=b,VerifyAsync=(p,c)=>Task.FromResult(p.Scope==b)})?.ResumeRows.Count==0,"sibling unchanged");
        // Measure the persisted startup read using a new EngineStore instance,
        // not an already prepared in-memory projection. The authorization
        // callback is synthetic and SQLite/OS caches are not forcibly cleared.
        var largeRows=all.Concat(Enumerable.Range(0,15000-all.Length).Select(i=>Media(Guid.NewGuid(),"Movie","Benchmark "+i,[]))).ToArray();
        void BenchmarkRestart(int n,string expected)
        {
            var init=System.Diagnostics.Stopwatch.StartNew();
            var reopened=new EngineStore(path,32);reopened.Initialize();init.Stop();
            var timer=System.Diagnostics.Stopwatch.StartNew();
            var full=reopened.ReadAuthorizedStartupAsync(auth,expected,()=>now).GetAwaiter().GetResult();timer.Stop();
            Check(full is {ResumeRows.Count:16,ReconciliationPending:false}&&full.Revision==expected,"reopened SQLite startup");
            var meta=System.Diagnostics.Stopwatch.StartNew();
            var minimal=reopened.ReadAuthorizedStartupAsync(metaAuth,expected,()=>now).GetAwaiter().GetResult();meta.Stop();
            Check(minimal is {ResumeDeferred:true,ResumeRows.Count:0}&&minimal.Revision==expected,"reopened SQLite metadata-only startup");
            Console.WriteLine("MF_SERVER_STARTUP_BENCH "+JsonSerializer.Serialize(new{rows=n,initializeMs=init.Elapsed.TotalMilliseconds,startupMs=timer.Elapsed.TotalMilliseconds,metadataOnlyMs=meta.Elapsed.TotalMilliseconds,metadataBytes=System.Text.Encoding.UTF8.GetByteCount(full!.MetadataJson),resumeRows=full.ResumeRows.Count}));
        }
        BenchmarkRestart(all.Length,Rev(a));
        var buildTimer=System.Diagnostics.Stopwatch.StartNew();
        var large=store.ReconcileProfile(WithResume(a,4) with {Rows=largeRows},()=>now);buildTimer.Stop();
        Check(large.Status==CommitResult.Committed&&Count(a)=="15000","large startup fixture persisted");
        Console.WriteLine("MF_SERVER_BUILD_BENCH "+JsonSerializer.Serialize(new{rows=largeRows.Length,ms=buildTimer.Elapsed.TotalMilliseconds}));
        BenchmarkRestart(largeRows.Length,Rev(a));
        Console.WriteLine("All C# projection startup tests passed.");
    }
}
