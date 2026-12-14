using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
namespace MisioFlix.United.Development;
internal static class ProjectionViewTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"projection-view.db");
        var store=new EngineStore(path,32);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());
        var root=Guid.NewGuid();var season=Guid.NewGuid();var movie=Guid.NewGuid();var box=Guid.NewGuid();var lib=Guid.NewGuid();var collectionLib=Guid.NewGuid();var source=Guid.NewGuid();
        var key="custom:"+Guid.NewGuid().ToString("N");var emptyKey="custom:"+Guid.NewGuid().ToString("N");
        var genre=global::Jellyfin.Plugin.MisioFlix.Services.UnitedCarouselText.SingleGenreKey("fantasy");
        var now=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("View read: "+label);Console.WriteLine("PASS view read: "+label);}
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
            id=id.ToString("N"),type,title,genres=new[]{"Fantasy"},pl_audio=true,parent_series_id=type=="Season"?root.ToString("N"):null,
            library_ids=new[]{library.ToString("N")},shelf_ids=new[]{library.ToString("N")},
            collection_ids=boxes.Select(x=>x.ToString("N")).ToArray(),member_ids=type=="BoxSet"?members.Select(x=>x.ToString("N")).ToArray():null,
            date_added=id==movie?"2026-01-01T00:00:00Z":id==root?"2025-01-01T00:00:00Z":"2024-01-01T00:00:00Z",
            facts=new{watch_status="started",last_played=id==movie?"2026-01-01T00:00:00Z":null,remaining=type=="Series"?3:(int?)null,completed_count=2},
            history=type is "Movie" or "Series"?new{id=id.ToString("N"),type,lastPlayed=id==movie?"2026-01-01T00:00:00Z":null}:null,
            card=new{title,progress=0,anime=false}});
        // Non-collections must not have a member_ids field at all.
        JsonElement Media(Guid id,string type,string title,Guid[] boxes)
        {
            var n=JsonNode.Parse(Row(id,type,title,lib,boxes,[]).GetRawText())!.AsObject();n.Remove("member_ids");
            if(id==movie)n["watch"]=JsonSerializer.SerializeToNode(new{anime=true,malId=101,resuming=true});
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
            carouselRules=new{genreOrder=new[]{genre},genres=new[]{"Fantasy"},genreLanguages=new Dictionary<string,string[]>{{genre,new[]{"pl_audio"}}},
                customCarousels=new object[]{new{key,status="started",ranges=new{days=new[]{2,3}}},new{key=emptyKey,status="completed"}}},
            malAccount=1001,malConnection=new{connected=true,malUserId=1001,username="fixture"},mal=Archive(progress),
            resume=new{items=Array.Empty<object>(),hidden=Array.Empty<object>()},
            pendingMal=new{items=Array.Empty<object>(),count=0,unknown=1,connected=true}});
        FullSourceObservation CaptureFull(Scope s,bool complete=true)=>new(store.Capture(s,true)!,complete,cps,
            [new(Domain.Metadata,source,root,new string('b',64))],[new(DependencyKind.Family,source,root,false)]);
        FullProfileObservation Observe(Scope s,JsonElement[] data,int progress=1,bool complete=true)=>new(CaptureFull(s,complete),Header(s,progress),data,new Dictionary<Guid,int>{{movie,1}});
        store.Initialize();Sql(ProductionRowFixture.DatabaseDdl);
        store.Register(a);store.Register(b);
        Check(store.ReconcileShared(CaptureFull(a.Shared))==CommitResult.Committed,"shared setup");
        var extra=Enumerable.Range(0,1000).Select(i=>{
            var n=JsonNode.Parse(Media(Guid.NewGuid(),"Movie","Unrelated "+i,[]).GetRawText())!.AsObject();
            n["date_added"]=new DateTimeOffset(2025,2,1,0,0,0,TimeSpan.Zero).AddMinutes(i).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            n["history"]!["lastPlayed"]=n["date_added"]!.DeepClone();n["facts"]!["last_played"]=n["date_added"]!.DeepClone();
            return JsonSerializer.SerializeToElement(n);
        }).ToArray();
        var all=rows.Concat(extra).ToArray();
        var built=store.ReconcileProfile(Observe(a,all),()=>now);
        Check(built.Status==CommitResult.Committed&&Count(a)=="1004","prepared 1004 rows");
        var foreignId=Guid.NewGuid();var foreign=Media(foreignId,"Movie","Only other profile",[]);
        Check(store.ReconcileProfile(Observe(b,rows.Append(foreign).ToArray()),()=>now).Status==CommitResult.Committed,"sibling setup");
        var aState=store.GetState(a);var bState=store.GetState(b);var revision=Rev(a);
        var library="library:"+lib.ToString("N");var collections="library:collections";
        string ViewJson(Scope s,string k)=>Scalar("SELECT members_json FROM profile_carousel_views WHERE "+ScopeWhere(s)+" AND view_key='"+k+"'");
        var expected=all.Where(r=>r.GetProperty("type").GetString() is "Movie" or "Series")
            .Select(r=>r.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).Select(x=>Guid.ParseExact(x,"N")).ToArray();
        Check(ViewJson(a,library).StartsWith("\"b1:",StringComparison.Ordinal),"dense view uses production bitset");
        Check(ViewJson(a,collections).StartsWith("[",StringComparison.Ordinal),"small view uses explicit IDs");
        int checks=0,guards=0;
        var auth=new ViewAuthorization(a,(candidate,ct)=>{
            ct.ThrowIfCancellationRequested();checks++;
            Check(candidate.Scope==a&&candidate.MalAccount==1001,"exact profile and account");
            return Task.FromResult(true);
        },()=>{guards++;return true;});
        ProjectionViewPage? Read(ViewAuthorization session,string k,int offset=0,int limit=16,string? rev=null,DateTimeOffset? at=null)
            =>store.ReadAuthorizedViewPageAsync(session,k,offset,limit,rev,()=>at??now).GetAwaiter().GetResult();
        var page=Read(auth,library);
        Check(page is not null&&page.Revision==revision&&page.Rows.Select(r=>r.Id).SequenceEqual(expected.Take(16))&&
            page.NextOffset==16&&!page.ReconciliationPending&&checks==1&&guards==2,"first dense page exact and bounded");
        var rankedAuth=auth with {LatestPreview=true};
        var top=Read(rankedAuth,library,0,10,revision);
        var rankExpected=all.Where(r=>r.GetProperty("type").GetString() is "Movie" or "Series")
            .OrderByDescending(r=>r.GetProperty("date_added").GetString(),StringComparer.Ordinal)
            .ThenBy(r=>r.GetProperty("id").GetString(),StringComparer.Ordinal).Select(r=>Guid.ParseExact(r.GetProperty("id").GetString()!,"N")).Take(10);
        Check(top is not null&&top.Rows.Select(r=>r.Id).SequenceEqual(rankExpected)&&top.NextOffset is null,"ranked top ten uses date then ID without continuation");
        Check(Scalar("SELECT length(ids) FROM united_view_latest WHERE "+ScopeWhere(a)+" AND view_key='"+library+"'")=="800","rank cache stores only 25 IDs");
        Check(Read(rankedAuth,library,0,10) is null&&Read(rankedAuth,library,1,10,revision) is null&&
            Read(rankedAuth,library,0,26,revision) is null&&Read(rankedAuth,key,0,10,revision) is null,"ranked preview request bounds");
        Check(Read(rankedAuth,genre,0,10,revision) is {Rows.Count:10,NextOffset:null} proposal&&
            proposal.Rows.Select(r=>r.Id).SequenceEqual(rankExpected),"large genre ranked prefix");
        Check(Read(rankedAuth,"genre-lang:"+genre,0,10,revision) is {Rows.Count:10} language&&
            language.Rows.Select(r=>r.Id).SequenceEqual(rankExpected),"large genre saved language prefix");
        Check(Read(rankedAuth with {IncludeMalFrames=true},genre,0,10,revision) is {MalFrames:{Count:1}} malPage&&
            malPage.MalFrames[101]=="watching","ranked proposal includes only selected MAL status");
        Check(Read(rankedAuth,genre,0,10,revision) is {MalFrames:null},"ordinary rank omits MAL status");
        var recent=auth with {HistoryMode="recent"};
        var expectedRecent=all.Where(r=>r.GetProperty("history").ValueKind==JsonValueKind.Object&&r.GetProperty("history").GetProperty("lastPlayed").ValueKind==JsonValueKind.String)
            .OrderByDescending(r=>r.GetProperty("history").GetProperty("lastPlayed").GetString(),StringComparer.Ordinal)
            .Take(10).Select(r=>Guid.ParseExact(r.GetProperty("id").GetString()!,"N")).ToArray();
        Check(Read(recent,genre,0,10,revision) is {Rows.Count:10,NextOffset:null} recentPage&&
            recentPage.Rows.Select(r=>r.Id).SequenceEqual(expectedRecent),"large actual playback history rank");
        Check(Read(auth with {HistoryMode="finish"},genre,0,10,revision) is {Rows.Count:1} finish&&finish.Rows[0].Id==root,"finish selects started native series with remaining episodes");
        Check(Read(recent,"genre-lang:"+genre,0,10,revision) is {Rows.Count:10},"history respects saved language membership");
        Check(Read(recent,library,0,10,revision) is null&&Read(recent,genre,0,10) is null&&
            Read(recent with {HistoryMode="rewatches"},genre,0,10,revision) is null,"history mode and revision bounds");
        Check(Read(recent with {RequireWholeView=true},genre,0,10,revision) is null&&
            Read(recent with {VerifyAsync=(p,c)=>Task.FromResult(false)},genre,0,10,revision) is null,"history rank requires live unrestricted authorization");
        const string seed="0123456789abcdef0123456789abcdef";
        // Compare the bounded heap with the previous exact ranking at the
        // real maximum membership size; report allocations, not a flaky
        // wall-clock threshold. No new database or durable ranking index.
        var largeIds=Enumerable.Range(1,EngineStore.RandomMemberLimit).Select(i=>new Guid(i,0,0,new byte[8])).ToArray();
        Guid[] Previous()=>largeIds.Select(id=>(Id:id,Rank:EngineStore.RandomRank(seed,id)))
            .OrderBy(x=>x.Rank,StringComparer.Ordinal).ThenBy(x=>x.Id.ToString("N"),StringComparer.Ordinal)
            .Take(25).Select(x=>x.Id).ToArray();
        _=Previous();_=EngineStore.SelectRandomPrefix(largeIds,seed,25,CancellationToken.None);
        long before=GC.GetAllocatedBytesForCurrentThread();var sw=System.Diagnostics.Stopwatch.StartNew();
        var reference=Previous();sw.Stop();double oldSeconds=sw.Elapsed.TotalSeconds;
        long oldBytes=GC.GetAllocatedBytesForCurrentThread()-before;
        before=GC.GetAllocatedBytesForCurrentThread();sw.Restart();
        var bounded=EngineStore.SelectRandomPrefix(largeIds,seed,25,CancellationToken.None);sw.Stop();double newSeconds=sw.Elapsed.TotalSeconds;
        long newBytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Check(reference.SequenceEqual(bounded)&&EngineStore.SelectRandomPrefix(largeIds.Reverse(),seed,10,CancellationToken.None)
            .SequenceEqual(reference.Take(10)),"bounded random prefix exact at maximum membership");
        Check(EngineStore.SelectRandomPrefix(Array.Empty<Guid>(),seed,10,CancellationToken.None).Length==0&&
            EngineStore.SelectRandomPrefix(largeIds.Take(3),seed,25,CancellationToken.None).Length==3,"bounded random empty and short membership");
        using(var cancelled=new CancellationTokenSource())
        {
            cancelled.Cancel();bool rejected=false;
            try{EngineStore.SelectRandomPrefix(largeIds,seed,25,cancelled.Token);}catch(OperationCanceledException){rejected=true;}
            Check(rejected,"bounded random observes cancellation");
        }
        Check(newBytes<oldBytes,"bounded random allocates less than old rank materialization");
        Console.WriteLine("MF_RANDOM_PREFIX_BENCH "+JsonSerializer.Serialize(new{members=largeIds.Length,limit=25,oldSeconds,newSeconds,oldBytes,newBytes}));
        var randomAuth=auth with {RandomSeed=seed};
        var expectedRandom=expected.OrderBy(id=>EngineStore.RandomRank(seed,id),StringComparer.Ordinal)
            .ThenBy(id=>id.ToString("N"),StringComparer.Ordinal).Take(25).ToArray();
        Check(Read(randomAuth,genre,0,25,revision) is {Rows.Count:25,NextOffset:null} randomPage&&
            randomPage.Rows.Select(r=>r.Id).SequenceEqual(expectedRandom),"random prefix ranks entire large membership, not first ID block");
        Check(Read(randomAuth,"genre-lang:"+genre,0,10,revision) is {Rows.Count:10} rp&&
            rp.Rows.Select(r=>r.Id).SequenceEqual(expectedRandom.Take(10)),"same seed preserves order across language subset");
        Check(Read(randomAuth with {RandomSeed="abcdef0123456789abcdef0123456789"},genre,0,10,revision) is {Rows.Count:10} otherRandom&&
            !otherRandom.Rows.Select(r=>r.Id).SequenceEqual(expectedRandom.Take(10)),"different seed changes prefix");
        Check(Read(randomAuth,library,0,10,revision) is null&&Read(randomAuth,genre,1,10,revision) is null&&
            Read(randomAuth,genre,0,26,revision) is null&&Read(randomAuth,genre,0,10) is null,"random request bounds");
        Check(Read(randomAuth with {RandomSeed="bad"},genre,0,10,revision) is null&&
            Read(randomAuth with {RequireWholeView=true},genre,0,10,revision) is null&&
            Read(randomAuth with {LatestPreview=true},genre,0,10,revision) is null,"random seed and mode validation");
        Check(Read(randomAuth with {VerifyAsync=(p,c)=>Task.FromResult(false)},genre,0,10,revision) is null,"random requires live authorization");
        Check(Read(rankedAuth with {RequireWholeView=true},genre,0,10,revision) is null,"restricted proposal prefix refused");
        Check(Read(rankedAuth with {RequireWholeView=true},library,0,10,revision) is null,"rank mode cannot replace restricted whole view");
        Check(Read(rankedAuth with {VerifyAsync=(p,c)=>Task.FromResult(false)},library,0,10,revision) is null,"rank preview requires authorization");
        Check(Read(rankedAuth,library,0,10,revision,now.AddDays(2)) is null,"expired rank preview refused");
        var second=Read(auth,library,16,16,revision);
        Check(second is not null&&second.Rows.Select(r=>r.Id).SequenceEqual(expected.Skip(16).Take(16))&&second.NextOffset==32,"second page pinned to revision");
        var crossing=Read(auth,library,250,32,revision);
        Check(crossing is not null&&crossing.Rows.Select(r=>r.Id).SequenceEqual(expected.Skip(250).Take(32)),"page across ordinal blocks");
        var tail=Read(auth,library,expected.Length-2,16,revision);
        Check(tail is not null&&tail.Rows.Select(r=>r.Id).SequenceEqual(expected.TakeLast(2))&&tail.NextOffset is null,"partial last page");
        var exactEnd=Read(auth,library,expected.Length-2,2,revision);
        Check(exactEnd?.NextOffset==expected.Length&&Read(auth,library,expected.Length,2,revision) is {Rows.Count:0,NextOffset:null},"exact final page followed by authorized empty page");
        Check(Read(auth,collections) is {Rows.Count:1,NextOffset:null} c&&c.Rows[0].Id==box,"explicit ID collection view");
        Check(Read(auth,key) is {Rows.Count:0,NextOffset:null},"known empty custom view");
        var originalContextHash=Scalar("SELECT payload_hash FROM united_startup_read WHERE "+ScopeWhere(a));
        var scopedAuth=auth with {RequireAccessContext=true,VerifyAsync=(p,c)=>Task.FromResult(p.AccessContext is not null&&p.AccessContext.Contains("carouselRules"))};
        Check(Read(scopedAuth,key) is {Rows.Count:0,AccessContext:null},"empty view authorizes private context and strips it");
        Check(Read(scopedAuth with {VerifyAsync=(p,c)=>{
            Sql("UPDATE united_startup_read SET payload_hash='bad' WHERE "+ScopeWhere(a));
            return Task.FromResult(true);
        }},library) is null,"context change during view authorization refused");
        Check(Read(scopedAuth,library) is null,"corrupt context refused");
        Sql("UPDATE united_startup_read SET payload_hash='"+originalContextHash+"' WHERE "+ScopeWhere(a));
        Check(Read(scopedAuth,library) is not null,"restore view context without changing revision");
        var relationAuth=auth with {RequireAccessRelations=true,VerifyAsync=(p,c)=>Task.FromResult(
            p.AccessRows is not null&&p.AccessRows.Select(r=>r.Id).ToHashSet().SetEquals([box,movie]))};
        Check(Read(relationAuth,collections) is {Rows.Count:1,AccessRows:null},"collection page authorizes member closure without returning it");
        Check(Read(relationAuth with {VerifyAsync=(p,c)=>Task.FromResult(p.AccessRows is {Count:0})},key) is {Rows.Count:0},
            "empty view relation closure empty");
        var wholeAuth=relationAuth with {RequireWholeView=true,VerifyAsync=(p,c)=>Task.FromResult(
            p.AccessViewRows is not null&&p.AccessRows is not null)};
        Check(Read(wholeAuth,library) is null,"oversized whole-view authorization refused before exposing a page");
        Check(Read(wholeAuth,key) is {Rows.Count:0,NextOffset:null,AccessViewRows:null},"whole empty view authorized without metadata leak");
        var wholeSibling=wholeAuth with {Scope=b,VerifyAsync=(p,c)=>Task.FromResult(p.AccessViewRows is {Count:3}&&
            p.AccessRows is {Count:4})};
        var smallPage=Read(wholeSibling,library,0,1,Rev(b));
        Check(smallPage is {Rows.Count:1,NextOffset:1,AccessViewRows:null,AccessRows:null},"whole small view verified before first page");
        Check(Read(wholeSibling,library,2,1,Rev(b)) is {Rows.Count:1,NextOffset:null},"exact final page hides speculative continuation");
        Check(Read(wholeSibling with {VerifyAsync=(p,c)=>Task.FromResult(false)},library,2,1,Rev(b)) is null,"off-page denial refuses last page");
        Check(Read(wholeSibling,library,4,1,Rev(b)) is null,"offset beyond verified view refused");
        var oldChecks=checks;
        Check(Read(auth,"missing-view") is null&&checks==oldChecks,"unknown view is not an empty view");
        Check(Read(auth,library,16) is null&&Read(auth,library,-1) is null&&Read(auth,library,0,129) is null&&
            Read(auth,library,0,16,new string('d',64)) is null&&checks==oldChecks,"pagination bounds and revision");
        Check(Read(auth with {VerifyAsync=(p,c)=>Task.FromResult(false)},library) is null&&
            Read(auth with {VerifyAsync=(p,c)=>Task.FromResult(false)},key) is null,"denial includes empty pages");
        Check(Read(auth with {VerifyAsync=(p,c)=>Task.FromResult(p.MalAccount==9)},library) is null,"changed MAL account refused");
        var sibling=Read(auth with {Scope=b,VerifyAsync=(p,c)=>Task.FromResult(p.Scope==b)},library,0,128);
        Check(sibling is not null&&sibling.Rows.Any(r=>r.Id==foreignId)&&sibling.Rows.Count==3&&
            !page!.Rows.Any(r=>r.Id==foreignId),"same view key isolated by profile");
        Check(store.GetState(a)==aState&&store.GetState(b)==bState,"reads leave states unchanged");
        Sql("UPDATE united_view_latest SET receipt='bad' WHERE "+ScopeWhere(a)+" AND view_key='"+library+"'");
        Check(Read(rankedAuth,library,0,10,revision) is null&&Read(auth,library) is not null,"rank corruption does not damage ordinary view");
        Check(store.ReconcileProfile(Observe(a,all),()=>now).Status==CommitResult.Committed,"repair ranked cache");
        Check(Read(rankedAuth with {VerifyAsync=(p,c)=>{Sql("UPDATE united_view_latest SET ids='' WHERE "+ScopeWhere(a)+" AND view_key='"+library+"'");return Task.FromResult(true);}},library,0,10,revision) is null,"rank mutation during authorization refused");
        Check(store.ReconcileProfile(Observe(a,all),()=>now).Status==CommitResult.Committed,"repair rank after race");
        // Break an unused block. First page must not load it. Later page
        // requiring the block must fail closed.
        Sql("UPDATE united_view_id_block SET block_hash='bad' WHERE "+ScopeWhere(a)+" AND block_no=3");
        Check(Read(auth,library) is not null,"first page does not load unrelated ordinal block");
        Check(Read(rankedAuth,library,0,10,revision) is not null,"ranked first page independent of ordinal blocks");
        Check(Read(auth,library,expected.Length-2,16,revision) is null,"corrupted requested block refused");
        Check(store.ReconcileProfile(Observe(a,all),()=>now).Status==CommitResult.Committed,"repair block");
        Sql("UPDATE profile_carousel_views SET members_json='[]' WHERE "+ScopeWhere(a)+" AND view_key='"+library+"'");
        Check(Read(auth,library) is null&&Read(auth,collections) is not null,"view checksum checked without reading unrelated views");
        Check(store.ReconcileProfile(Observe(a,all),()=>now).Status==CommitResult.Committed,"repair view");
        var pending=Read(auth,library,at:now.AddDays(2));
        Check(pending is {ReconciliationPending:true},"expired temporal view marked pending");
        int ticket=1;
        Check(Read(auth with {StillCurrent=()=>ticket==1,VerifyAsync=(p,c)=>{ticket=2;return Task.FromResult(true);}},library) is null,"access change during authorization");
        Check(Read(auth with {VerifyAsync=(p,c)=>{
            Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,movie))==AppendResult.Added,"write during view auth");
            return Task.FromResult(true);
        }},library) is null,"changed state during auth refused");
        Check(Read(auth,library) is {ReconciliationPending:true},"pending view read with mandatory authorization");
        var oldState=store.GetState(a);var oldRev=Rev(a);
        Sql("CREATE TRIGGER reject_view_read_state BEFORE UPDATE ON united_view_read_state BEGIN SELECT RAISE(ABORT,'view index fault'); END;");
        bool failed=false;try{store.ReconcileProfile(Observe(a,rows,2),()=>now);}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==oldState&&Rev(a)==oldRev&&Read(auth,library)?.Rows.Count==16,"read index failure rolls back projection and receipts");
        Sql("DROP TRIGGER reject_view_read_state;");
        var changed=store.ReconcileProfile(Observe(a,rows,2),()=>now);
        Check(changed.Status==CommitResult.Committed&&changed.Header!.Revision!=oldRev&&Read(auth,library,16,16,oldRev) is null,"new universe invalidates old page continuation");
        Check(Read(auth,library) is {Rows.Count:2,NextOffset:null}&&
            Scalar("SELECT count(*) FROM united_view_id_block WHERE "+ScopeWhere(a))=="1","new small universe and obsolete blocks removed");
        Check(Read(rankedAuth,library,0,10,oldRev) is null&&Read(rankedAuth,library,0,10,Rev(a)) is {Rows.Count:2},"rank atomically follows new universe and revision");
        Check(store.GetState(b)==bState&&Read(auth with {Scope=b,VerifyAsync=(p,c)=>Task.FromResult(p.Scope==b)},library)?.Rows.Count==3,"sibling unchanged after universe replacement");
        Sql("UPDATE united_view_read_state SET stamp_hash='bad' WHERE "+ScopeWhere(a));
        Check(Read(auth,library) is null,"corrupted view stamp refused");
        Console.WriteLine("All C# projection view tests passed.");
    }
}
