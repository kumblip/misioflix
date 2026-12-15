using System.Text.Json;
using Microsoft.Data.Sqlite;
using Jellyfin.Plugin.MisioFlix.Services;

internal static class UnitedCatalogFixtures
{
    private static SqliteConnection Open(string path){var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();return db;}
    private static void RunSql(string path,string sql){using var db=Open(path);using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();}
    private static int Count(string path,string sql){using var db=Open(path);using var cmd=db.CreateCommand();cmd.CommandText=sql;return Convert.ToInt32(cmd.ExecuteScalar());}
    private static string Text(string path,string sql){using var db=Open(path);using var cmd=db.CreateCommand();cmd.CommandText=sql;return (string)cmd.ExecuteScalar()!;}
    private sealed record Probe(long EstimatedBytes=128):IUnitedCatalogProof;
    private static async Task VerifyLatestPage(string directory)
    {
        var store=new UnitedCatalogStore(Path.Combine(directory,"united-page-fixture"));var server=Guid.NewGuid();
        var a=new UnitedCatalogScope(server,Guid.NewGuid());var b=new UnitedCatalogScope(server,Guid.NewGuid());
        var library=Guid.NewGuid();var otherLibrary=Guid.NewGuid();var collections=Guid.NewGuid();var lib=library.ToString("N");var other=otherLibrary.ToString("N");var boxes=collections.ToString("N");
        const int n=2400;
        var genre=UnitedCarouselText.SingleGenreKey("drama");var custom="custom:"+Guid.NewGuid().ToString("N");
        var rules=JsonSerializer.SerializeToElement(new{genreOrder=new[]{genre,custom},genres=new[]{"Drama"},genreLanguages=new Dictionary<string,string[]>(),customCarousels=new[]{new{key=custom,name="Own",sort="latest",kinds=new[]{"movie"},status="all",genres=new{and=new[]{"drama"}}}}});
        UnitedCatalogProjection Project(UnitedCatalogScope scope,int rating)
        {
            var header=JsonSerializer.SerializeToElement(new{schemaVersion=1,server=server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=0,languageRevision="1",coverage=new[]{"media"},legacyLibraries=Array.Empty<string>(),carouselRules=rules,libraries=new[]{new{id=lib,name="Film",category="movies"},new{id=other,name="Inne",category="movies"},new{id=boxes,name="Kolekcje",category="collections"}}});
            var rows=Enumerable.Range(1,n).Select(i=>{
                var id=new Guid(i,0,0,new byte[8]).ToString("N");var membership=i%2==0?lib:other;
                return JsonSerializer.SerializeToElement(new{id,type="Movie",nativeType="Movie",anime=false,title="Film "+i,date_added=new DateTime(2020,1,1).AddMinutes(i).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),library_ids=new[]{membership},shelf_ids=new[]{membership},genres=new[]{"Drama"},rating,facts=new{rating},card=new{id,type="Movie",title="Film "+i,anime=false,userRating=rating}});
            }).ToArray();
            var boxRows=Enumerable.Range(1,12).Select(i=>{
                var id=new Guid(i+10000,0,0,new byte[8]).ToString("N");
                var membership=i%2==0?new[]{boxes}:Array.Empty<string>();
                return JsonSerializer.SerializeToElement(new{id,type="BoxSet",nativeType="BoxSet",anime=false,title="Kolekcja "+i,date_added=new DateTime(2020,1,1).AddMinutes(i).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),library_ids=membership,shelf_ids=membership,card=new{id,type="BoxSet",title="Kolekcja "+i,anime=false,collectionCount=i}});
            });
            return new(scope,header,rows.Concat(boxRows).ToArray(),new Probe());
        }
        void Check(bool success,string error){if(!success)throw new Exception("United latest page: "+error);}
        var full=await store.ExchangeAsync(a,1,null,_=>Task.FromResult(Project(a,7)),default);
        await store.ExchangeAsync(b,1,null,_=>Task.FromResult(Project(b,9)),default);
        store.ClearBaselines();
        var expected=full.Changed.Where(e=>{using var doc=JsonDocument.Parse(e.Json);return doc.RootElement.GetProperty("shelf_ids").EnumerateArray().Any(x=>x.GetString()==lib);})
            .OrderByDescending(e=>{using var doc=JsonDocument.Parse(e.Json);return doc.RootElement.GetProperty("date_added").GetString();},StringComparer.Ordinal).ThenBy(e=>e.Id,StringComparer.Ordinal).ToArray();
        var sw=System.Diagnostics.Stopwatch.StartNew();var page=store.ReadLatestLibraryPage(a,library,10,default);sw.Stop();double seconds=sw.Elapsed.TotalSeconds;
        Check(page is not null&&page.Revision==full.Revision&&page.HasMore&&page.Rows.Length==11&&page.Rows.SequenceEqual(expected.Take(11)),"exact first page plus lookahead");
        var expanded=store.ReadLatestLibraryPage(a,library,25,default);
        Check(expanded is not null&&expanded.Rows.SequenceEqual(expected.Take(26))&&expanded.Rows.Take(10).SequenceEqual(page!.Rows.Take(10)),"exact extension");
        var globalExpected=full.Changed.Where(e=>{using var doc=JsonDocument.Parse(e.Json);return doc.RootElement.GetProperty("type").GetString()=="BoxSet";})
            .OrderByDescending(e=>{using var doc=JsonDocument.Parse(e.Json);return doc.RootElement.GetProperty("date_added").GetString();},StringComparer.Ordinal).ThenBy(e=>e.Id,StringComparer.Ordinal).ToArray();
        var globalPage=store.ReadLatestLibraryPage(a,null,10,default);
        Check(globalPage is not null&&globalPage.HasMore&&globalPage.Rows.SequenceEqual(globalExpected.Take(11)),"global collections page");
        var physicalPage=store.ReadLatestLibraryPage(a,collections,10,default);
        Check(physicalPage is not null&&!physicalPage.HasMore&&physicalPage.Rows.SequenceEqual(globalExpected.Where(e=>{using var doc=JsonDocument.Parse(e.Json);return doc.RootElement.GetProperty("shelf_ids").EnumerateArray().Any(x=>x.GetString()==boxes);})),"physical collections page");
        // The canonical projection is now the sole source of proposal members.
        // Verify both its packed and explicit encodings against all movie roots.
        var ordered=full.Changed.Select(e=>e.Id).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
        var roots=full.Changed.Where(e=>{using var doc=JsonDocument.Parse(e.Json);return doc.RootElement.GetProperty("type").GetString()=="Movie";}).Select(e=>e.Id).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
        foreach(var key in new[]{genre,custom})
        {
            var raw=full.CarouselViews!.Single(v=>v.Key==key).MembersJson;
            using var members=JsonDocument.Parse(raw);
            string[] ids;
            if(members.RootElement.ValueKind==JsonValueKind.Array)
                ids=members.RootElement.EnumerateArray().Select(v=>v.GetString()!).ToArray();
            else
            {
                var packed=members.RootElement.GetString()!;
                Check(packed.StartsWith("b1:",StringComparison.Ordinal),"packed membership prefix");
                var encoded=packed[3..].Replace('-','+').Replace('_','/');
                var bits=Convert.FromBase64String(encoded.PadRight((encoded.Length+3)/4*4,'='));
                Check(bits.Length==(ordered.Length+7)/8,"packed membership length");
                ids=ordered.Where((id,i)=>(bits[i/8]&(1<<(i%8)))!=0).ToArray();
            }
            Check(ids.Distinct().Count()==n&&ids.OrderBy(id=>id,StringComparer.Ordinal).SequenceEqual(roots),"canonical genre/custom membership");
            var dbPath=Path.Combine(directory,"united-page-fixture",UnitedCatalogStore.DatabaseName);
            Check(Text(dbPath,$"SELECT members_json FROM profile_carousel_views WHERE profile='{a.Profile:N}' AND view_key='{key.Replace("'","''")}'")==raw,"persisted canonical membership");
            Check(Count(dbPath,$"SELECT count(*) FROM profile_carousel_views WHERE profile='{Guid.NewGuid():N}'")==0,"unknown profile has no member views");
        }
        var privatePage=store.ReadLatestLibraryPage(b,library,10,default);
        Check(privatePage is not null&&privatePage.Rows.All(e=>{using var row=JsonDocument.Parse(e.Json);return row.RootElement.GetProperty("rating").GetInt32()==9;}),"private profile");
        Check(store.ReadLatestLibraryPage(a,Guid.NewGuid(),10,default) is null&&store.ReadLatestLibraryPage(new(server,Guid.NewGuid()),library,10,default) is null&&store.ReadLatestLibraryPage(a,library,26,default) is null,"unknown scope and bounds");
        var path=Path.Combine(directory,"united-page-fixture",UnitedCatalogStore.DatabaseName);
        // Damaging an unrelated record does not make the reader scan every
        // profile row; damaging a selected record refuses that page.
        var unrelated=new Guid(1,0,0,new byte[8]).ToString("N");
        RunSql(path,$"UPDATE profile_items SET personal_json='{{}}' WHERE profile='{a.Profile:N}' AND item='{unrelated}'");
        Check(store.ReadLatestLibraryPage(a,library,10,default)?.Rows.SequenceEqual(expected.Take(11))==true,"unrelated row not hydrated");
        RunSql(path,$"UPDATE profile_items SET row_hash='{new string('0',64)}' WHERE profile='{a.Profile:N}' AND item='{expected[0].Id}'");
        Check(store.ReadLatestLibraryPage(a,library,10,default) is null,"selected damaged row refused");
        Console.WriteLine("MF_CLEAN_SQLITE_PAGE "+JsonSerializer.Serialize(new{rows=n,libraryRows=expected.Length,hydrated=11,seconds}));
    }
    public static async Task Verify(string directory)
    {
        var store = new UnitedCatalogStore(Path.Combine(directory,"united-fixtures"));
        var server=Guid.NewGuid();var a=new UnitedCatalogScope(server,Guid.NewGuid());var b=new UnitedCatalogScope(server,Guid.NewGuid());
        var item=Guid.NewGuid().ToString("N");var library=Guid.NewGuid().ToString("N");var builds=0;
        UnitedCatalogProjection Project(UnitedCatalogScope scope,int rating)
        {
            builds++;
            var header=JsonSerializer.SerializeToElement(new {schemaVersion=1,server=scope.Server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=0,languageRevision="1",coverage=new[]{"media"},legacyLibraries=Array.Empty<string>(),libraries=new[]{new {id=library,name="Film",category="movies"}}});
            var row=JsonSerializer.SerializeToElement(new {id=item,type="Movie",nativeType="Movie",anime=false,title="Film",library_ids=new[]{library},rating,rating_known=true,facts=new {rating,rating_known=true},watch_status=rating>5?"watched":"unwatched",card=new {id=item,type="Movie",title="Film",description="Wspólny opis",userRating=rating,watchStatus=rating>5?"watched":"unwatched"}});
            return new(scope,header,new[]{row},new Probe());
        }
        Task<UnitedCatalogPacket> Sync(UnitedCatalogScope scope,int score,string? revision=null) => store.ExchangeAsync(scope,1,revision,_=>Task.FromResult(Project(scope,score)),default);
        void Check(bool success,string error){if(!success)throw new Exception("United: "+error);}
        await VerifyLatestPage(directory);
        var first=await Sync(a,1);var second=await Sync(a,2,first.Revision);var third=await Sync(a,3,second.Revision);
        Check(second.Mode=="delta"&&third.Mode=="delta","adjacent delta");
        var older=await Sync(a,3,first.Revision);Check(older.Mode=="delta"&&older.Changed.Length==1,"older device gets delta");
        var unchanged=await Sync(a,3,third.Revision);Check(unchanged.Mode=="unchanged"&&unchanged.Changed.Length==0,"unchanged generation");
        var other=await Sync(b,9,third.Revision);Check(other.Mode=="full"&&other.HeaderJson.Contains(b.Profile.ToString("N")),"private scope isolation");
        // Exercise the same serialization settings as the live MVC endpoint,
        // including fields Jellyfin's defaults used to omit or capitalize.
        foreach(var packet in new[]{first,second,unchanged})
        {
            using var wire=JsonDocument.Parse(JsonSerializer.Serialize(packet,UnitedCatalogPacket.WireJson));
            var root=wire.RootElement;
            Check(root.GetProperty("schemaVersion").GetInt32()==1&&root.GetProperty("mode").GetString()==packet.Mode&&!root.TryGetProperty("SchemaVersion",out _),"wire envelope uses camelCase");
            Check(root.GetProperty("revision").GetString()==packet.Revision&&root.GetProperty("headerJson").GetString()==packet.HeaderJson&&root.GetProperty("count").GetInt32()==packet.Count,"wire preserves canonical payload");
            Check(root.GetProperty("baseRevision").GetString()==packet.BaseRevision,"wire preserves explicit null full base and exact delta base");
            Check(root.GetProperty("changed").GetArrayLength()==packet.Changed.Length&&root.GetProperty("removed").GetArrayLength()==packet.Removed.Length,"wire arrays");
            if(packet.Changed.Length>0){var entry=root.GetProperty("changed")[0];Check(entry.GetProperty("id").GetString()==packet.Changed[0].Id&&entry.GetProperty("hash").GetString()==packet.Changed[0].Hash&&entry.GetProperty("json").GetString()==packet.Changed[0].Json,"nested record casing and canonical bytes");}
        }
        var example=second with { HeaderEdits=new[]{new UnitedHeaderEdit(new[]{"mal","entries","123"},null)}, CarouselViews=new[]{new UnitedCarouselView("sample","[\"sample\"]")}, RemovedCarouselViews=new[]{"old"}, SourceRevision="source",AccessRevision="access",DiskPersisted=true};
        using(var wire=JsonDocument.Parse(JsonSerializer.Serialize(example,UnitedCatalogPacket.WireJson)))
        {
            var root=wire.RootElement;var edit=root.GetProperty("headerEdits")[0];var view=root.GetProperty("carouselViews")[0];
            Check(edit.GetProperty("path")[2].GetString()=="123"&&edit.GetProperty("json").ValueKind==JsonValueKind.Null,"wire MAL removal preserves explicit null");
            Check(view.GetProperty("key").GetString()=="sample"&&view.GetProperty("membersJson").GetString()==example.CarouselViews![0].MembersJson&&root.GetProperty("removedCarouselViews")[0].GetString()=="old","wire carousel changes");
            Check(root.GetProperty("sourceRevision").GetString()=="source"&&root.GetProperty("accessRevision").GetString()=="access"&&root.GetProperty("diskPersisted").GetBoolean(),"wire revision and persistence fields");
        }
        Check(builds==6,"each independent sync without a proof verifier rebuilds");
        var verifications=0;
        var cheap=await store.ExchangeAsync(a,1,third.Revision,_=>Task.FromResult(Project(a,99)),default,verifyUnchanged:(proof,_)=>{verifications++;return Task.FromResult(proof is Probe);});
        Check(cheap.Mode=="unchanged"&&builds==6&&verifications==1,"verified unchanged skips projection");
        var changed=await store.ExchangeAsync(a,1,third.Revision,_=>Task.FromResult(Project(a,4)),default,verifyUnchanged:(_,_)=>Task.FromResult(false));
        Check(changed.Mode=="delta"&&builds==7,"invalid proof falls back to projection");
        var dbPath=Path.Combine(directory,"united-fixtures",UnitedCatalogStore.DatabaseName);
        Check(Count(dbPath,"SELECT COUNT(*) FROM shared_items")==1,"same technical row deduplicated across profiles and ratings");
        Check(Count(dbPath,"SELECT COUNT(*) FROM profile_items")==2,"private profile rows");
        Check(Count(dbPath,"SELECT COUNT(*) FROM shared_libraries")==1&&Count(dbPath,"SELECT COUNT(*) FROM shared_relations")==1,"shared libraries and memberships");
        var common=Text(dbPath,"SELECT json FROM shared_items");
        Check(common.Contains("Film")&&!common.Contains("userRating")&&!common.Contains("watchStatus")&&!common.Contains("library_ids")&&!common.Contains("watch_status"),"shared table has no personal fields or scope memberships");
        store.ClearBaselines();
        var disk=await store.ExchangeAsync(a,1,changed.Revision,_=>Task.FromResult(Project(a,5)),default,verifyUnchanged:(_,_)=>throw new Exception("proof must not be persisted"));
        Check(disk.Mode=="delta"&&disk.Changed.Length==1,"SQL baseline reconstructed and validated");
        store.ClearBaselines();RunSql(dbPath,"UPDATE shared_items SET json='{}'");
        var corrupt=await Sync(a,6,disk.Revision);Check(corrupt.Mode=="full","corrupt common data cannot authorize or supply delta");
        await store.ClearAsync(default);Check(Count(dbPath,"SELECT COUNT(*) FROM shared_items")==0&&Count(dbPath,"SELECT COUNT(*) FROM profiles")==0,"reset clears only current database rows");
        var reset=await Sync(a,3,first.Revision);Check(reset.Mode=="full","no stale delta after reset");
        var compact=await store.ExchangeAsync(a,1,reset.Revision,_=>Task.FromResult(Project(a,3)),default,compactHeader:true);
        Check(compact.Mode=="unchanged"&&compact.HeaderJson.Length==0,"negotiated unchanged omits identical header");
        var compactDelta=await store.ExchangeAsync(a,1,compact.Revision,_=>Task.FromResult(Project(a,4)),default,compactHeader:true);
        Check(compactDelta.Mode=="delta"&&compactDelta.HeaderJson.Length==0&&compactDelta.Changed.Length==1,"negotiated delta omits identical header");
        var full=await store.ExchangeAsync(a,1,null,_=>Task.FromResult(Project(a,4)),default,compactHeader:true);
        Check(full.Mode=="full"&&full.HeaderJson.Length>0,"full snapshot always carries header");
        // A verified manual-only plan update must not rebuild any record other
        // than the changed root, nor create an unknown/inaccessible record.
        var beforePatchBuilds=builds;var planDate=DateTimeOffset.Parse("2026-12-09T01:00:00+00:00",System.Globalization.CultureInfo.InvariantCulture);
        var planId=Guid.Parse(item);var inaccessible=Guid.NewGuid();var planChecks=0;
        var planned=await store.ExchangeAsync(a,1,full.Revision,_=>throw new Exception("manual plan must not build full projection"),default,
            verifyUnchanged:(_,_)=>Task.FromResult(false),compactHeader:true,patchWatchlist:(proof,_)=>{
                planChecks++;Check(proof is Probe,"patch needs RAM proof");
                return Task.FromResult<UnitedWatchlistPatch?>(new(a,new Dictionary<Guid,DateTimeOffset?>{{planId,planDate},{inaccessible,planDate}},new Probe()));});
        Check(planned.Mode=="delta"&&planned.Count==1&&planned.Changed.Length==1&&planned.Changed[0].Id==item&&planned.HeaderJson.Length==0,"only existing authorized planned root changed");
        using(var plannedRow=JsonDocument.Parse(planned.Changed[0].Json))Check(plannedRow.RootElement.GetProperty("plannedAt").GetDateTimeOffset()==planDate&&plannedRow.RootElement.GetProperty("rating").GetInt32()==4,"plan preserves other data");
        var removedPlan=await store.ExchangeAsync(a,1,planned.Revision,_=>throw new Exception("plan removal must not rebuild"),default,
            patchWatchlist:(_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(a,new Dictionary<Guid,DateTimeOffset?>{{planId,null}},new Probe())));
        Check(removedPlan.Mode=="delta"&&removedPlan.Revision==full.Revision&&builds==beforePatchBuilds&&planChecks==1,"removal restores original revision without projection");
        try{
            await store.ExchangeAsync(a,1,removedPlan.Revision,_=>throw new Exception("scope mismatch must fail"),default,
                patchWatchlist:(_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(b,new Dictionary<Guid,DateTimeOffset?>{{planId,planDate}},new Probe())));
            throw new Exception("foreign watchlist patch accepted");
        }catch(InvalidDataException){ }
        store.ClearBaselines();var rebuilt=await store.ExchangeAsync(a,1,removedPlan.Revision,_=>Task.FromResult(Project(a,4)),default,
            patchWatchlist:(_,_)=>throw new Exception("a disk baseline is not a patch proof"));
        Check(rebuilt.Mode=="unchanged"&&builds==beforePatchBuilds+1,"disk needs fresh projection, never permits manual-only patch");
        var beforeRatingBuilds=builds;
        var score=await store.ExchangeAsync(a,1,rebuilt.Revision,_=>throw new Exception("verified rating must not rebuild"),default,compactHeader:true,
            patchWatchlist:(_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(a,new Dictionary<Guid,DateTimeOffset?>(),new Probe(),new Dictionary<Guid,double?>{{planId,8},{inaccessible,9}})));
        Check(score.Mode=="delta"&&score.Changed.Length==1&&score.Count==1&&score.HeaderJson.Length==0&&builds==beforeRatingBuilds,"rating-only patch updates only existing authorized row");
        using(var ratingRow=JsonDocument.Parse(score.Changed[0].Json)){
            var value=ratingRow.RootElement;
            Check(value.GetProperty("rating").GetDouble()==8&&value.GetProperty("card").GetProperty("userRating").GetDouble()==8&&value.GetProperty("facts").GetProperty("rating").GetDouble()==8,"rating updates catalogue, card and facts");
            Check(value.GetProperty("watch_status").GetString()=="unwatched"&&value.GetProperty("card").GetProperty("watchStatus").GetString()=="unwatched","rating does not change history or playback");
        }
        var clearedScore=await store.ExchangeAsync(a,1,score.Revision,_=>throw new Exception("rating removal must not rebuild"),default,
            patchWatchlist:(_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(a,new Dictionary<Guid,DateTimeOffset?>(),new Probe(),new Dictionary<Guid,double?>{{planId,null}})));
        using(var value=JsonDocument.Parse(clearedScore.Changed[0].Json))Check(value.RootElement.GetProperty("rating").ValueKind==JsonValueKind.Null&&value.RootElement.GetProperty("rating_known").GetBoolean(),"known unrated is not unknown");
        var outside=await store.ExchangeAsync(b,1,null,_=>Task.FromResult(Project(b,9)),default);
        Check(outside.Mode=="full"&&outside.HeaderJson.Contains(b.Profile.ToString("N")),"rating patch stays profile-scoped");
        UnitedSourceClock.SetActive(true);var beforeA=UnitedSourceClock.Current(a.Profile);var beforeB=UnitedSourceClock.Current(b.Profile);
        UnitedSourceClock.TouchManualWatchlist(a.Profile);var manual=UnitedSourceClock.Current(a.Profile);
        Check(manual.Profile!=beforeA.Profile&&manual.ManualWatchlist!=beforeA.ManualWatchlist&&manual.NonManual==beforeA.NonManual&&manual.Native==beforeA.Native&&manual.Shared==beforeA.Shared&&manual.History==beforeA.History&&UnitedSourceClock.Current(b.Profile)==beforeB,"manual watchlist invalidation is isolated from other sources and profiles");
        UnitedSourceClock.TouchProfile(a.Profile);Check(UnitedSourceClock.Current(a.Profile).NonManual!=manual.NonManual&&UnitedSourceClock.Current(a.Profile).History!=manual.History&&UnitedSourceClock.Current(b.Profile)==beforeB,"private mutation clock isolated");
        var nativeA=UnitedSourceClock.Current(a.Profile);var nativeB=UnitedSourceClock.Current(b.Profile);
        UnitedSourceClock.TouchNativeProfile(a.Profile);Check(UnitedSourceClock.Current(a.Profile).Native!=nativeA.Native&&UnitedSourceClock.Current(a.Profile).History==nativeA.History&&UnitedSourceClock.Current(b.Profile)==nativeB,"native user data invalidates only its profile");
        UnitedSourceClock.TouchShared();Check(UnitedSourceClock.Current(b.Profile)!=beforeB,"shared event invalidates proof");UnitedSourceClock.SetActive(false);
        // A private MAL write must not wake another profile's catalogue.
        UnitedSourceClock.SetActive(true);var noticeA=UnitedSourceClock.Ticket(a.Profile);var noticeB=UnitedSourceClock.Ticket(b.Profile);
        UnitedSourceClock.NotifyProfile(a.Profile);Check(UnitedSourceClock.Ticket(a.Profile)!=noticeA&&UnitedSourceClock.Ticket(b.Profile)==noticeB,"MAL notice profile isolation");
        var backgroundA=UnitedSourceClock.BackgroundTicket(a.Profile);var backgroundB=UnitedSourceClock.BackgroundTicket(b.Profile);
        foreach(var reason in new[]{"united-prepared","united-background","carousel-time"})UnitedSourceClock.NotifyProfile(a.Profile,reason);
        Check(UnitedSourceClock.BackgroundTicket(a.Profile)==backgroundA&&UnitedSourceClock.BackgroundTicket(b.Profile)==backgroundB,"derived changes must not schedule background re-projection");
        UnitedSourceClock.NotifyProfile(a.Profile,"mal");Check(UnitedSourceClock.BackgroundTicket(a.Profile)!=backgroundA&&UnitedSourceClock.BackgroundTicket(b.Profile)==backgroundB,"background source change isolated");
        UnitedSourceClock.TouchShared();Check(UnitedSourceClock.BackgroundTicket(b.Profile)!=backgroundB&&UnitedSourceClock.Ticket(b.Profile).AccessRevision!=noticeB.AccessRevision,"shared policy signal");UnitedSourceClock.SetActive(false);
        await VerifyDurableDeltas(directory);
        await VerifyMigrationHeader(directory);
        await VerifySourcesAndRestore(directory);
        await VerifySelective(directory);
        VerifyFamilyPagePlan();
        await VerifyFamilyRecovery(directory);
        await VerifyMalMetadata(directory);
        await VerifyCarousels(directory);
        await VerifyPrivateCarouselReuse(directory);
        await VerifyBackgroundPublication(directory);
        await VerifyColdStart(directory);
        await VerifyDeferredInitialSave(directory);
    }
    private static async Task VerifyDeferredInitialSave(string directory)
    {
        void Check(bool success,string error){if(!success)throw new Exception("United deferred startup: "+error);}
        var folder=Path.Combine(directory,"united-deferred-fixtures");var store=new UnitedCatalogStore(folder);
        var scope=new UnitedCatalogScope(Guid.NewGuid(),Guid.NewGuid());var lib=Guid.NewGuid().ToString("N");var id=Guid.NewGuid().ToString("N");
        UnitedCatalogProjection Project()=>new(scope,JsonSerializer.SerializeToElement(new{schemaVersion=1,server=scope.Server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=0,languageRevision="1",coverage=new[]{"media"},libraries=new[]{new{id=lib,name="Films",category="movies"}}}),new[]{JsonSerializer.SerializeToElement(new{id,type="Movie",title="Film",library_ids=new[]{lib}})},new Probe());
        // Retain genuine user-source data across the deferred cache reset.
        store.ImportSource("fixture-deferred",()=>new[]{UnitedCatalogStore.Source(scope.Profile,"history",new{rounds=3})});
        var calls=0;var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool Guard()
        {
            if(Interlocked.Increment(ref calls)>1){entered.TrySetResult(true);release.Task.GetAwaiter().GetResult();}
            return true;
        }
        UnitedCatalogPacket packet;
        Task? reset=null;
        try
        {
            packet=await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(Project()),default,deferInitialSaveGuard:Guard).WaitAsync(TimeSpan.FromSeconds(10));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check(packet.SaveDeferred&&!packet.DiskPersisted&&packet.Mode=="full"&&packet.Changed.Length==1,"authorized full response does not wait for disk");
            Check(!JsonSerializer.Serialize(packet,UnitedCatalogPacket.WireJson).Contains("saveDeferred",StringComparison.OrdinalIgnoreCase),"internal flag not on wire");
            Check(!store.IsDurable(scope,packet.Revision),"durability must not be claimed before commit");
            reset=store.ClearAsync(default);
            Check(!reset.IsCompleted,"reset must wait for the pending scope transaction");
        }
        finally{release.TrySetResult(true);}
        await reset!.WaitAsync(TimeSpan.FromSeconds(10));
        Check(!store.IsDurable(scope,packet.Revision)&&store.ReadSourceRecord("fixture-deferred",scope.Profile.ToString("N"),"history")!.Json.Contains("3"),"reset cannot resurrect a queued catalogue and preserves user sources");

        // A superseded job must not persist; the next authorized ordinary read
        // rebuilds or saves using the existing path, without an extra engine.
        calls=0;entered=new(TaskCreationOptions.RunContinuationsAsynchronously);release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool Superseded()
        {
            if(Interlocked.Increment(ref calls)==1)return true;
            entered.TrySetResult(true);release.Task.GetAwaiter().GetResult();return false;
        }
        Task<UnitedCatalogPacket>? next=null;
        try
        {
            var pending=await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(Project()),default,deferInitialSaveGuard:Superseded).WaitAsync(TimeSpan.FromSeconds(10));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check(pending.SaveDeferred,"second cold response deferred");
            next=store.ExchangeAsync(scope,1,pending.Revision,_=>Task.FromResult(Project()),default,verifyUnchanged:(_,_)=>Task.FromResult(true));
            Check(!next.IsCompleted,"ordinary sync cannot overtake pending transaction");
        }
        finally{release.TrySetResult(true);}
        var durable=await next!.WaitAsync(TimeSpan.FromSeconds(10));
        Check(!durable.SaveDeferred&&durable.Mode=="unchanged"&&store.IsDurable(scope,durable.Revision),"ordinary exchange recovers missing durable snapshot");
        store.ClearBaselines();
        var replay=await store.ExchangeAsync(scope,1,durable.Revision,_=>Task.FromResult(Project()),default);
        Check(replay.Mode=="unchanged"&&replay.Revision==durable.Revision,"exact durable revision after RAM loss");
        Console.WriteLine("MF_CLEAN_DEFERRED_SAVE "+JsonSerializer.Serialize(new{responseBeforeCommit=true,resetWaits=true,supersededRejected=true,durableRetry=true,sourcePreserved=true}));
    }
    private static async Task VerifyColdStart(string directory)
    {
        void Check(bool success,string error){if(!success)throw new Exception("United cold startup: "+error);}
        var folder=Path.Combine(directory,"united-cold-start-fixtures");var store=new UnitedCatalogStore(folder);
        var db=Path.Combine(folder,UnitedCatalogStore.DatabaseName);var scope=new UnitedCatalogScope(Guid.NewGuid(),Guid.NewGuid());
        var item=Guid.NewGuid().ToString("N");var library=Guid.NewGuid().ToString("N");var builds=0;var recoveries=0;
        UnitedCatalogProjection Project(int rating,bool evidence=true)
        {
            builds++;
            var header=JsonSerializer.SerializeToElement(new{schemaVersion=1,server=scope.Server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=0,languageRevision="1",coverage=new[]{"media"},legacyLibraries=Array.Empty<string>(),libraries=new[]{new{id=library,name="Film",category="movies"}}});
            var row=JsonSerializer.SerializeToElement(new{id=item,type="Movie",title="Film",library_ids=new[]{library},rating});
            return new(scope,header,new[]{row},new Probe()){ColdEvidence=evidence?JsonSerializer.Serialize(new{marker="server-only-validation",rating}):null};
        }
        Task<UnitedCatalogPacket> Build(int rating,bool evidence=true)=>store.ExchangeAsync(scope,1,null,_=>Task.FromResult(Project(rating,evidence)),default);
        Task<IUnitedCatalogProof?> Recover(string json,CancellationToken cancel)
        {recoveries++;Check(json.Contains("server-only-validation"),"only matching private evidence reaches verifier");return Task.FromResult<IUnitedCatalogProof?>(new Probe());}
        var startupMetrics=new List<string>();
        void ObserveStartup(string operation,double ms)=>startupMetrics.Add(operation);
        var missing=await store.TryReadStartupAsync(scope,1,(_,_,_)=>throw new Exception("missing snapshot reached access verifier"),()=>true,default,ObserveStartup);
        Check(missing is null&&startupMetrics.Contains("unitedDiskMissingFile")&&startupMetrics.Contains("unitedStartupNoSnapshot"),"missing disk is identified without granting access");
        var old=await Build(1,false);store.ClearBaselines();
        startupMetrics.Clear();
        var other=new UnitedCatalogScope(scope.Server,Guid.NewGuid());
        var otherMissing=await store.TryReadStartupAsync(other,1,(_,_,_)=>throw new Exception("other profile reached access verifier"),()=>true,default,ObserveStartup);
        Check(otherMissing is null&&startupMetrics.Contains("unitedDiskMissingProfile")&&startupMetrics.Contains("unitedStartupNoSnapshot"),"missing profile is distinguished from missing database");
        var seeded=await Build(1);Check(old.Revision==seeded.Revision&&Count(db,"SELECT COUNT(*) FROM profile_validation")==1,"existing 272 revision gets evidence without rebuilding SQL rows");
        store.ClearBaselines();
        startupMetrics.Clear();
        var denied=await store.TryReadStartupAsync(scope,1,(_,_,_)=>Task.FromResult(false),()=>true,default,ObserveStartup);
        Check(denied is null&&startupMetrics.Contains("unitedDiskReadOk")&&startupMetrics.Contains("unitedStartupDenied"),"unverified disk snapshot is not published");
        startupMetrics.Clear();
        var superseded=await store.TryReadStartupAsync(scope,1,(_,_,_)=>Task.FromResult(true),()=>false,default,ObserveStartup);
        Check(superseded is null&&startupMetrics.Contains("unitedStartupHeadChanged"),"changed access generation rejects startup");
        var fast=await store.TryReadStartupAsync(scope,1,(baseline,evidence,_)=>Task.FromResult(baseline.Entries.Count==1&&evidence is not null),()=>true,default);
        Check(fast is {ReconciliationPending:true,Mode:"full"}&&fast.Revision==seeded.Revision&&builds==2&&recoveries==0,"startup serves only authorized baseline without projecting or claiming freshness");
        store.ClearBaselines();
        var recovered=await store.ExchangeAsync(scope,1,null,_=>throw new Exception("valid cold snapshot must not reproject"),default,
            verifyUnchanged:(_,_)=>throw new Exception("cold verification already performed"),recoverColdProof:Recover,verifyPublication:p=>p is Probe);
        Check(recovered.Mode=="full"&&recovered.Revision==seeded.Revision&&recovered.Changed.Length==1&&builds==2&&recoveries==1,"fresh device gets exact durable full packet after live verification");
        Check(!JsonSerializer.Serialize(recovered,UnitedCatalogPacket.WireJson).Contains("server-only-validation"),"comparison inputs never leave server");
        store.ClearBaselines();
        var rejected=await store.ExchangeAsync(scope,1,seeded.Revision,_=>Task.FromResult(Project(2)),default,verifyUnchanged:(_,_)=>Task.FromResult(false),
            recoverColdProof:(_,_)=>Task.FromResult<IUnitedCatalogProof?>(null));
        Check(rejected.Mode=="delta"&&rejected.Changed.Length==1&&builds==3,"source or permission mismatch falls back to fresh projection");
        store.ClearBaselines();RunSql(db,"UPDATE profile_validation SET evidence_hash='bad'");
        await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(Project(3)),default,verifyUnchanged:(_,_)=>Task.FromResult(false),recoverColdProof:(_,_)=>throw new Exception("corrupt evidence reached verifier"));
        Check(builds==4,"corrupt evidence is ignored");
        store.ClearBaselines();RunSql(db,"UPDATE profile_validation SET revision='bad'");
        await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(Project(4)),default,verifyUnchanged:(_,_)=>Task.FromResult(false),recoverColdProof:(_,_)=>throw new Exception("wrong revision evidence reached verifier"));
        Check(builds==5,"evidence is bound to the exact snapshot revision");
        store.ClearBaselines();
        var beforePatch=await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(Project(5)),default,recoverColdProof:(_,_)=>throw new Exception("forced full check cannot use evidence"));
        Check(builds==6,"full check always builds from sources");
        store.ClearBaselines();
        var delta=await store.ExchangeAsync(scope,1,beforePatch.Revision,_=>throw new Exception("scoped cold patch must not reproject"),default,
            verifyUnchanged:(_,_)=>Task.FromResult(false),recoverColdProof:(_,_)=>Task.FromResult<IUnitedCatalogProof?>(null),
            patchColdRows:(evidence,baseline,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(scope,new Dictionary<Guid,DateTimeOffset?>{{Guid.Parse(item),DateTimeOffset.UtcNow}},new Probe()){ColdEvidence=evidence}));
        Check(delta.Mode=="delta"&&delta.Changed.Length==1&&delta.Removed.Length==0&&builds==6,"cold source patch transmits just the changed row");

        store.ClearBaselines();await store.ClearAsync(default);Check(Count(db,"SELECT COUNT(*) FROM profile_validation")==0,"derived reset removes validation partition");
    }
    private static async Task VerifySourcesAndRestore(string directory)
    {
        void Check(bool success,string error){if(!success)throw new Exception("United storage safety: "+error);}
        var folder=Path.Combine(directory,"united-source-restore-fixtures");var store=new UnitedCatalogStore(folder);
        var owner=Guid.NewGuid();var key="history";var domain="fixture-history";
        try
        {
            store.ImportSource(domain,()=>new[]{UnitedCatalogStore.Source(owner,key,new{rounds=1}),new UnitedCatalogStore.SourceRow(owner.ToString("N"),"invalid","not JSON")});
            throw new Exception("Invalid migration accepted");
        }
        catch(JsonException){}
        Check(!store.SourceImported(domain)&&store.ReadSource(domain).Length==0,"failed migration is fully rolled back");
        store.ImportSource(domain,()=>new[]{UnitedCatalogStore.Source(owner,key,new{rounds=2})});
        store.ImportSource(domain,()=>throw new Exception("completed migration re-read legacy files"));
        var baseline=store.CaptureDatabase()??throw new Exception("Missing SQLite backup");
        store.WriteSource(domain,new[]{UnitedCatalogStore.Source(owner,key,new{rounds=3})});
        await store.ClearAsync(default);
        Check(store.ReadSourceRecord(domain,owner.ToString("N"),key)!.Json.Contains("3"),"derived cache reset preserves source records");
        store.RestoreDatabase(baseline);
        Check(store.ReadSourceRecord(domain,owner.ToString("N"),key)!.Json.Contains("2"),"SQLite backup restores source data and markers");
        Check(store.SourceImported(domain),"restore includes migration marker");
        var badPath=Path.Combine(folder,"invalid-source-backup.db");File.WriteAllBytes(badPath,baseline);
        RunSql(badPath,"DELETE FROM source_migrations");
        try{store.RestoreDatabase(File.ReadAllBytes(badPath));throw new Exception("Invalid source backup accepted");}
        catch(InvalidDataException){}
        Check(store.SourceImported(domain)&&store.ReadSourceRecord(domain,owner.ToString("N"),key)!.Json.Contains("2"),"invalid restore leaves active database unchanged");
        UnitedSourceClock.SetActive(true);var before=UnitedSourceClock.Current(owner);var ticket=UnitedSourceClock.Ticket(owner);
        UnitedSourceClock.TouchShared("nfo-file");
        Check(UnitedSourceClock.Current(owner).Shared!=before.Shared&&UnitedSourceClock.Ticket(owner).AccessRevision!=ticket.AccessRevision,"NFO event invalidates proof and access ticket");
        Check(UnitedSourceClock.JournalSnapshot().Entries.Last().Kind=="nfo-file","NFO reason is retained in journal");UnitedSourceClock.SetActive(false);
    }
    private static async Task VerifyDurableDeltas(string directory)
    {
        void Check(bool success,string error){if(!success)throw new Exception("United durable: "+error);}
        var folder=Path.Combine(directory,"united-delta-fixtures");var store=new UnitedCatalogStore(folder);
        var scope=new UnitedCatalogScope(Guid.NewGuid(),Guid.NewGuid());var lib=Guid.NewGuid().ToString("N");var ids=Enumerable.Range(0,100).Select(_=>Guid.NewGuid().ToString("N")).ToArray();
        UnitedCatalogProjection Project(int rating)=>new(scope,JsonSerializer.SerializeToElement(new{schemaVersion=1,server=scope.Server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=0,languageRevision="1",coverage=new[]{"media"},legacyLibraries=Array.Empty<string>(),libraries=new[]{new{id=lib,name="Films",category="movies"}}}),ids.Select((id,i)=>JsonSerializer.SerializeToElement(new{id,type="Movie",nativeType="Movie",anime=false,title="Film "+i,library_ids=new[]{lib},rating=i==0?rating:1,rating_known=true})).ToArray(),new Probe());
        var first=await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(Project(1)),default);
        var path=Path.Combine(folder,UnitedCatalogStore.DatabaseName);
        RunSql(path,"CREATE TABLE fixture_writes(kind TEXT);CREATE TRIGGER fixture_personal AFTER UPDATE ON profile_items BEGIN INSERT INTO fixture_writes VALUES('personal');END;CREATE TRIGGER fixture_shared AFTER UPDATE ON shared_items BEGIN INSERT INTO fixture_writes VALUES('common');END;CREATE TRIGGER fixture_links AFTER UPDATE ON profile_relations BEGIN INSERT INTO fixture_writes VALUES('link');END;");
        var second=await store.ExchangeAsync(scope,1,first.Revision,_=>Task.FromResult(Project(2)),default);
        Check(second.Mode=="delta"&&second.Changed.Length==1&&Count(path,"SELECT COUNT(*) FROM fixture_writes WHERE kind='personal'")==1&&Count(path,"SELECT COUNT(*) FROM fixture_writes WHERE kind<>'personal'")==0,"one-row durable delta");
        store.ClearBaselines();var third=await store.ExchangeAsync(scope,1,second.Revision,_=>Task.FromResult(Project(3)),default);
        Check(third.Mode=="delta"&&third.Changed.Length==1,"durable delta replay after RAM loss");
        // Exercise prepared relation deletes, inserts and ordinal replacements,
        // followed by exact wire-byte recovery from SQLite, with more than one row.
        var secondLib=Guid.NewGuid().ToString("N");
        UnitedCatalogProjection Relocated(bool reverse)
        {
            var original=Project(3);
            var header=System.Text.Json.Nodes.JsonNode.Parse(original.Header.GetRawText())!.AsObject();
            header["libraries"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject{["id"]=secondLib,["name"]="Other",["category"]="movies"});
            var rows=original.Rows.Select((entry,i)=>{
                if(i!=0&&i!=1)return entry;
                var row=System.Text.Json.Nodes.JsonNode.Parse(entry.GetRawText())!.AsObject();
                row["library_ids"]=JsonSerializer.SerializeToNode(i==0?(reverse?new[]{secondLib}:new[]{lib,secondLib}):new[]{secondLib});
                row["shelf_ids"]=JsonSerializer.SerializeToNode(i==0?(reverse?new[]{secondLib}:new[]{lib,secondLib}):new[]{secondLib});
                return JsonSerializer.SerializeToElement(row);
            }).ToArray();
            return new(scope,JsonSerializer.SerializeToElement(header),rows,new Probe());
        }
        var expanded=await store.ExchangeAsync(scope,1,third.Revision,_=>Task.FromResult(Relocated(false)),default);
        var moved=await store.ExchangeAsync(scope,1,expanded.Revision,_=>Task.FromResult(Relocated(true)),default);
        Check(expanded.Mode=="delta"&&expanded.Changed.Length==2&&moved.Mode=="delta"&&moved.Changed.Length==1,"relation insert and ordinal replacement");
        Check(Count(path,$"SELECT count(*) FROM profile_relations WHERE profile='{scope.Profile:N}' AND item='{ids[0]}'")==2,"obsolete relation ordinals removed");
        Check(Count(path,$"SELECT count(*) FROM profile_relations WHERE profile='{scope.Profile:N}' AND item='{ids[0]}' AND target='{secondLib}'")==2,"new relation targets persisted");
        store.ClearBaselines();
        var restored=await store.ExchangeAsync(scope,1,moved.Revision,_=>Task.FromResult(Relocated(false)),default);
        Check(restored.Mode=="delta"&&restored.Changed.Length==1&&restored.Revision==expanded.Revision&&restored.Changed.Single()==expanded.Changed.Single(x=>x.Id==ids[0]),"exact durable relation round trip");
        var archive=Path.Combine(directory,"mal-entry-fixtures");Directory.CreateDirectory(archive);
        var at=DateTimeOffset.UtcNow;var later=at.AddSeconds(1);var row=JsonSerializer.SerializeToElement(new{node=new{id=12},list_status=new{status="completed",score=9}});
        File.WriteAllText(Path.Combine(archive,MalArchiveEntryDisk.Name(12)),JsonSerializer.Serialize(new MalArchiveEntryDisk.Entry(42,12,at,later,row)));
        var entries=new Dictionary<int,JsonElement>();var observed=at;
        Check(MalArchiveEntryDisk.TryRead(archive,42,at,entries,ref observed)&&entries.ContainsKey(12)&&observed==later,"single entry replay");
        entries.Clear();observed=later;Check(MalArchiveEntryDisk.TryRead(archive,42,later,entries,ref observed)&&entries.Count==0,"obsolete overlay ignored after compaction");
        Check(!MalArchiveEntryDisk.TryRead(archive,43,at,entries,ref observed),"foreign account overlay rejected");
    }
    private static async Task VerifyMigrationHeader(string directory)
    {
        void Check(bool success,string error){if(!success)throw new Exception("United migration: "+error);}
        var root=Path.Combine(directory,"united-migration-fixtures");var folder=Path.Combine(root,"united-catalog-v1");
        var store=new UnitedCatalogStore(folder);var scope=new UnitedCatalogScope(Guid.NewGuid(),Guid.NewGuid());
        var lib=Guid.NewGuid().ToString("N");var id=Guid.NewGuid().ToString("N");
        UnitedCatalogProjection Project(int score)=>new(scope,JsonSerializer.SerializeToElement(new{schemaVersion=1,server=scope.Server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=42,languageRevision="1",coverage=new[]{"media"},libraries=new[]{new{id=lib,name="Anime",category="anime"}},legacyLibraries=Array.Empty<string>(),mal=new{account=42,complete=true,full=true,entries=Enumerable.Range(1,500).ToDictionary(n=>n,n=>new{status="completed",score=n==20?score:7}),versions=Enumerable.Range(1,500).ToDictionary(n=>n,n=>new string(n==20&&score==8?'b':'a',64))}}),new[]{JsonSerializer.SerializeToElement(new{id,type="Movie",nativeType="Movie",anime=true,title="Anime",mal_id=20,library_ids=new[]{lib}})},new Probe());
        await store.EnsureReleaseBackupAsync("0.4.270.0",default);
        var first=await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(Project(7)),default);
        var path=Path.Combine(folder,UnitedCatalogStore.DatabaseName);
        RunSql(path,"CREATE TABLE fixture_mal_writes(id TEXT);CREATE TRIGGER fixture_mal AFTER UPDATE ON profile_mal_entries BEGIN INSERT INTO fixture_mal_writes VALUES(NEW.mal_id);END;");
        var next=await store.ExchangeAsync(scope,1,first.Revision,_=>Task.FromResult(Project(8)),default);
        Check(Count(path,"SELECT COUNT(*) FROM fixture_mal_writes")==1&&Text(path,"SELECT id FROM fixture_mal_writes")=="20","single MAL entry must not rewrite header entries");
        store.ClearBaselines();var verified=await store.ExchangeAsync(scope,1,next.Revision,_=>Task.FromResult(Project(8)),default);
        Check(verified.Mode=="unchanged"&&verified.Revision==next.Revision,"normalized header replay verified");
        await store.EnsureReleaseBackupAsync("0.4.271.0",default);
        var saved=Path.Combine(folder,"backups","0.4.270.0-to-0.4.271.0.db");
        Check(File.Exists(saved)&&Text(saved,"SELECT revision FROM profiles")==next.Revision,"release backup preserves verified previous database");
        await store.EnsureReleaseBackupAsync("0.4.271.0",default);
        Check(Text(saved,"SELECT revision FROM profiles")==next.Revision&&File.Exists(path),"release backup once, no reset");
        var prepared=await store.PrepareDurableAsync(scope,_=>Task.FromResult(Project(8)),default);
        Check(prepared.Revision==next.Revision&&prepared.Count==1&&store.IsDurable(scope,prepared.Revision),"durable preparation verifies storage");
    }
    private static void VerifyFamilyPagePlan()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();var c=Guid.NewGuid();var d=Guid.NewGuid();
        var known=new HashSet<Guid>{a,b,c,d};
        var pages=new Dictionary<string,Guid[]?>{{"one",new[]{a,b}},{"two",new[]{c}},{"three",new[]{d}},{"empty",Array.Empty<Guid>()}};
        void Check(bool success,string error){if(!success)throw new Exception("United page plan: "+error);}
        Check(UnitedFamilyPagePlan.Select(pages,known,new HashSet<Guid>{a})?.SetEquals(new[]{"one"})==true,"single changed root page");
        Check(UnitedFamilyPagePlan.Select(pages,known,new HashSet<Guid>{a,c})?.SetEquals(new[]{"one","two"})==true,"family crosses pages");
        Check(UnitedFamilyPagePlan.Select(pages,known,new HashSet<Guid>{Guid.NewGuid()}) is null,"unknown changed id");
        Check(UnitedFamilyPagePlan.Select(pages,known,new HashSet<Guid>()) is null,"empty change");
        pages["three"]=new[]{a,d};Check(UnitedFamilyPagePlan.Select(pages,known,new HashSet<Guid>{a}) is null,"duplicate id across pages");
        pages["three"]=null;Check(UnitedFamilyPagePlan.Select(pages,known,new HashSet<Guid>{a}) is null,"legacy or missing page index");
        pages["three"]=Array.Empty<Guid>();Check(UnitedFamilyPagePlan.Select(pages,known,new HashSet<Guid>{a}) is null,"incomplete coverage");
        pages["three"]=new[]{d,Guid.NewGuid()};Check(UnitedFamilyPagePlan.Select(pages,known,new HashSet<Guid>{a}) is null,"foreign id");
    }
    private static async Task VerifyFamilyRecovery(string directory)
    {
        void Check(bool success,string error){if(!success)throw new Exception("United family recovery: "+error);}
        var a=Guid.NewGuid();var b=Guid.NewGuid();var seasonA=Guid.NewGuid();var seasonB1=Guid.NewGuid();var seasonB2=Guid.NewGuid();var unrelated=Guid.NewGuid();
        var known=new Dictionary<Guid,(Guid Root,string Type)>{{a,(a,"Series")},{seasonA,(a,"Season")},{b,(b,"Series")},{seasonB1,(b,"Season")},{seasonB2,(b,"Season")},{unrelated,(unrelated,"Movie")}};
        var original=new HashSet<Guid>{a};var discovered=new HashSet<Guid>{b};
        var expanded=UnitedFamilyRecovery.Expand(original,discovered,known);
        Check(expanded?.SetEquals(new[]{a,seasonA,b,seasonB1,seasonB2})==true,"all seasons of both roots, no unrelated movie");
        Check(original.SetEquals(new[]{a})&&discovered.SetEquals(new[]{b}),"does not mutate inputs before audit succeeds");
        // Exercise the real differential store with the expanded family set.
        // A missing second family would leave stale rows; an oversized patch
        // would modify the unrelated movie or invoke the full projection.
        var store=new UnitedCatalogStore(Path.Combine(directory,"united-family-recovery-fixtures"));
        var scope=new UnitedCatalogScope(Guid.NewGuid(),Guid.NewGuid());var lib=Guid.NewGuid().ToString("N");
        var header=JsonSerializer.SerializeToElement(new {schemaVersion=1,server=scope.Server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=0,languageRevision="1",coverage=new[]{"media"},legacyLibraries=Array.Empty<string>(),libraries=new[]{new {id=lib,name="Test",category="series"}}});
        JsonElement Row(Guid id,string status)=>JsonSerializer.SerializeToElement(new {id=id.ToString("N"),type=known[id].Type,nativeType=known[id].Type,title="Test",parent_series_id=known[id].Type=="Season"?known[id].Root.ToString("N"):"",library_ids=new[]{lib},watch_status=status});
        var rows=known.Keys.Select(id=>Row(id,"unwatched")).ToArray();
        var first=await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(new UnitedCatalogProjection(scope,header,rows,new Probe())),default);
        var changes=expanded!.ToDictionary(id=>id,id=>Row(id,"watched"));
        var next=await store.ExchangeAsync(scope,1,first.Revision,_=>throw new Exception("expanded private patch must not fully project"),default,
            patchPrivateRows:(_,_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(scope,new Dictionary<Guid,DateTimeOffset?>(),new Probe(),PersonalRows:changes)));
        Check(next.Mode=="delta"&&next.Count==known.Count&&next.Changed.Select(x=>x.Id).ToHashSet().SetEquals(expanded.Select(id=>id.ToString("N"))),"only expanded families in delta");
        Check(!next.Changed.Any(x=>x.Id==unrelated.ToString("N")),"unrelated production untouched");
        Check(UnitedFamilyRecovery.Expand(original,new HashSet<Guid>(),known)?.SetEquals(new[]{a,seasonA})==true,"transient extra change reverted during full audit");
        Check(UnitedFamilyRecovery.Expand(original,new HashSet<Guid>{Guid.NewGuid()},known) is null,"unknown root rejected");
        Check(UnitedFamilyRecovery.Expand(original,new HashSet<Guid>{Guid.Empty},known) is null,"empty root rejected");
        Check(UnitedFamilyRecovery.Expand(original,new HashSet<Guid>{seasonB1},known) is null,"season cannot act as root");
        known[b]=(b,"Movie");Check(UnitedFamilyRecovery.Expand(original,discovered,known) is null,"season attached to movie rejected");
        known[b]=(b,"Series");known[seasonB1]=(b,"Movie");Check(UnitedFamilyRecovery.Expand(original,discovered,known) is null,"non-season child rejected");
        known[seasonB1]=(b,"Season");known.Remove(b);Check(UnitedFamilyRecovery.Expand(original,discovered,known) is null,"missing parent rejected");
        known[b]=(b,"Series");
        var many=new HashSet<Guid>();for(int i=0;i<UnitedSourceClock.MaxPatchRoots;i++){var id=Guid.NewGuid();many.Add(id);known[id]=(id,"Movie");}
        Check(UnitedFamilyRecovery.Expand(original,many,known) is null,"too many roots rejected");
        for(int i=0;i<UnitedSourceClock.MaxPatchRows;i++)known[Guid.NewGuid()]=(b,"Season");
        Check(UnitedFamilyRecovery.Expand(original,discovered,known) is null,"too many rows rejected");
    }
    private static async Task VerifySelective(string directory)
    {
        void Check(bool success,string error){if(!success)throw new Exception("United: "+error);}
        var store=new UnitedCatalogStore(Path.Combine(directory,"united-family-fixtures"));
        var scope=new UnitedCatalogScope(Guid.NewGuid(),Guid.NewGuid());
        var lib=Guid.NewGuid().ToString("N");var series=Guid.NewGuid();var season=Guid.NewGuid();var other=Guid.NewGuid();
        var header=JsonSerializer.SerializeToElement(new {schemaVersion=1,server=scope.Server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=0,languageRevision="1",coverage=new[]{"media"},legacyLibraries=Array.Empty<string>(),libraries=new[]{new {id=lib,name="Test",category="series",catalogRevision="paths:audio:1"}}});
        JsonElement Row(Guid id,string type,string parent,string status,string title="Test")=>JsonSerializer.SerializeToElement(new {id=id.ToString("N"),type,nativeType=type,title,parent_series_id=parent,library_ids=new[]{lib},watch_status=status});
        var rows=new[]{Row(series,"Series","","unwatched"),Row(season,"Season",series.ToString("N"),"unwatched"),Row(other,"Movie","","unwatched")};
        var first=await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(new UnitedCatalogProjection(scope,header,rows,new Probe())),default);
        var changes=new Dictionary<Guid,JsonElement>{{series,Row(series,"Series","","started")},{season,Row(season,"Season",series.ToString("N"),"watched")}};
        var next=await store.ExchangeAsync(scope,1,first.Revision,_=>throw new Exception("selective playback must not rebuild"),default,
            patchPrivateRows:(_,baseline,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(scope,new Dictionary<Guid,DateTimeOffset?>(),new Probe(),PersonalRows:changes)));
        if(next.Mode!="delta"||next.Count!=3||!next.Changed.Select(x=>x.Id).ToHashSet().SetEquals(new[]{series.ToString("N"),season.ToString("N")}))throw new Exception("United family changed unrelated row");
        var fallback=0;changes[series]=Row(series,"Series","","started","different metadata");
        await store.ExchangeAsync(scope,1,next.Revision,_=>{fallback++;return Task.FromResult(new UnitedCatalogProjection(scope,header,rows,new Probe()));},default,
            patchPrivateRows:(_,_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(scope,new Dictionary<Guid,DateTimeOffset?>(),new Probe(),PersonalRows:changes)));
        if(fallback!=1)throw new Exception("structural mutation must fall back");
        // The narrow native rating projection must not replace the MAL score
        // used by anime filters, nor manufacture a root card for a season.
        var animeSeason=JsonSerializer.Serialize(new {id=season.ToString("N"),type="Season",nativeType="Season",anime=true,rating=3,rating_known=true,facts=new {rating=9,rating_known=true},watch_status="watched"});
        var ratingRow=UnitedCatalogStore.NativeRatingRow(new(season.ToString("N"),"",animeSeason),7,true)??throw new Exception("anime season rating patch rejected");
        if(ratingRow.GetProperty("rating").GetInt32()!=7||ratingRow.GetProperty("facts").GetProperty("rating").GetInt32()!=9||ratingRow.TryGetProperty("card",out _)||ratingRow.GetProperty("watch_status").GetString()!="watched")throw new Exception("native anime rating overwrote MAL/history");
        var plainSeason=JsonSerializer.Serialize(new {id=season.ToString("N"),type="Season",nativeType="Season",anime=false,rating=3,rating_known=true,facts=new {rating=3,rating_known=true}});
        var cleared=UnitedCatalogStore.NativeRatingRow(new(season.ToString("N"),"",plainSeason),null,true)??throw new Exception("native season clear rejected");
        if(cleared.GetProperty("rating").ValueKind!=JsonValueKind.Null||cleared.GetProperty("facts").GetProperty("rating").ValueKind!=JsonValueKind.Null)throw new Exception("native season clear must update facts");
        // Global ordering is not a dependency; resume content/visibility is.
        var beforeResume=new[]{(series,"ep1:visible"),(other,"movie:visible")};
        if(UnitedResumeDependencies.Changed(beforeResume,beforeResume.Reverse()).Count!=0)throw new Exception("resume order must not rebuild another root");
        if(!UnitedResumeDependencies.Changed(beforeResume,new[]{(other,"movie:visible"),(series,"ep2:visible")}).SetEquals(new[]{series}))throw new Exception("episode progress must update only its root");
        if(!UnitedResumeDependencies.Changed(beforeResume,new[]{(series,"ep1:hidden")}).SetEquals(new[]{series,other}))throw new Exception("resume visibility and removal dependencies must not be lost");
        UnitedSourceClock.SetActive(true);var before=UnitedSourceClock.Current(scope.Profile);var foreign=Guid.NewGuid();
        UnitedSourceClock.TouchProfile(scope.Profile,series);UnitedSourceClock.TouchNativeProfile(foreign,other);
        var stamp=UnitedSourceClock.Current(scope.Profile);
        if(UnitedSourceClock.ChangedRoots(scope.Profile,before.Profile,stamp)?.SetEquals(new[]{series})!=true)throw new Exception("root journal leaked other profile");
        UnitedSourceClock.TouchProfile(scope.Profile);
        if(UnitedSourceClock.ChangedRoots(scope.Profile,before.Profile,UnitedSourceClock.Current(scope.Profile)) is not null)throw new Exception("unknown mutation must invalidate selective proof");
        UnitedSourceClock.SetActive(false);
        var lang=await store.ExchangeAsync(scope,1,first.Revision,_=>throw new Exception("language patch must not rebuild"),default,
            patchPrivateRows:(_,_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(scope,new Dictionary<Guid,DateTimeOffset?>(),new Probe(),LanguageRows:new Dictionary<Guid,UnitedLanguageFields>{{season,new(true,false,true,null,false,JsonSerializer.SerializeToElement(new {id=season.ToString("N"),pl="audio",en="subtitles",partial=false}))}},LanguageRevision:"2")));
        Check(lang.Mode=="delta"&&lang.Changed.Length==1&&lang.Changed[0].Id==season.ToString("N"),"language change touched unrelated rows");
        using var languageRow=JsonDocument.Parse(lang.Changed[0].Json);using var languageHeader=JsonDocument.Parse(lang.HeaderJson);
        Check(languageRow.RootElement.GetProperty("pl_audio").GetBoolean()&&languageRow.RootElement.GetProperty("watch_status").GetString()=="unwatched","language change overwrote personal data");
        Check(languageHeader.RootElement.GetProperty("libraries")[0].GetProperty("catalogRevision").GetString()=="paths:audio:2","language registry revision not advanced");
    }
    private static async Task VerifyMalMetadata(string directory)
    {
        void Check(bool success,string error){if(!success)throw new Exception("United MAL metadata: "+error);}
        var scope=new UnitedCatalogScope(Guid.NewGuid(),Guid.NewGuid());
        var one=Guid.NewGuid();var two=Guid.NewGuid();
        UnitedSourceClock.SetActive(true);var beforeMetadata=UnitedSourceClock.Current(scope.Profile);
        UnitedSourceClock.TouchMetadata(one);UnitedSourceClock.TouchMetadata(two);UnitedSourceClock.TouchMetadata(one);
        var afterMetadata=UnitedSourceClock.Current(scope.Profile);
        Check(UnitedSourceClock.ChangedMetadata(beforeMetadata.Shared,afterMetadata,scope.Profile)?.SetEquals(new[]{one,two})==true,"metadata journal resolves exact changed IDs");
        UnitedSourceClock.TouchShared();
        Check(UnitedSourceClock.ChangedMetadata(beforeMetadata.Shared,UnitedSourceClock.Current(scope.Profile),scope.Profile) is null,"structural or permission event cannot use NFO-only path");
        UnitedSourceClock.SetActive(false);
        var at=DateTimeOffset.UtcNow;var confirmed=new Dictionary<int,DateTimeOffset>{{20,at}};
        Check(!UnitedMalDependencies.AcceptObservation(20,at.AddMinutes(-1),confirmed)&&UnitedMalDependencies.AcceptObservation(21,at.AddMinutes(-1),confirmed)&&UnitedMalDependencies.AcceptObservation(20,at.AddMinutes(1),confirmed),"confirmed single entry must not expire another title's observation");
        var store=new UnitedCatalogStore(Path.Combine(directory,"united-mal-metadata"));
        var series=Guid.NewGuid();var season=Guid.NewGuid();var other=Guid.NewGuid();var lib=Guid.NewGuid().ToString("N");
        JsonElement Mal(int account,int score)=>JsonSerializer.SerializeToElement(new{account,complete=true,full=true,entries=new Dictionary<int,int>{{20,score}}});
        var header=JsonSerializer.SerializeToElement(new{schemaVersion=1,server=scope.Server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=42,mal=Mal(42,5),languageRevision="1",coverage=new[]{"media"},legacyLibraries=Array.Empty<string>(),libraries=new[]{new{id=lib,name="Anime",category="anime"}}});
        JsonElement Row(Guid id,string type,int mal,string title,int score,string library)=>JsonSerializer.SerializeToElement(new{id=id.ToString("N"),type,nativeType=type,anime=true,mal_id=mal,title,library_ids=new[]{library},parent_series_id=type=="Season"?series.ToString("N"):"",facts=new{rating=score},watch_status="watched"});
        var rows=new[]{Row(series,"Series",10,"Anime",7,lib),Row(season,"Season",20,"S01",5,lib),Row(other,"Movie",30,"Other",9,lib)};
        // A missing library name is invalid even for a MAL-only projection.
        var invalidHeader=System.Text.Json.Nodes.JsonNode.Parse(header.GetRawText())!.AsObject();
        invalidHeader["libraries"]!.AsArray()[0]!.AsObject().Remove("name");
        try
        {
            await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(new UnitedCatalogProjection(scope,JsonSerializer.SerializeToElement(invalidHeader),rows,new Probe())),default);
            throw new Exception("United accepted library without mandatory name");
        }
        catch(InvalidDataException ex) when(ex.Message=="Invalid United library") { }
        var first=await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(new UnitedCatalogProjection(scope,header,rows,new Probe())),default);
        var changed=new Dictionary<Guid,JsonElement>{{season,Row(season,"Season",20,"S01",8,lib)}};
        var next=await store.ExchangeAsync(scope,1,first.Revision,_=>throw new Exception("MAL score must not rebuild"),default,patchPrivateRows:(_,_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(scope,new Dictionary<Guid,DateTimeOffset?>(),new Probe(),PersonalRows:changed,MalHeader:Mal(42,8),RefreshMetadata:true)));
        Check(next.Mode=="delta"&&next.Changed.Length==1&&next.Changed[0].Id==season.ToString("N"),"MAL entry changed unrelated root");
        changed[season]=Row(season,"Season",21,"S01 renamed",8,lib);
        var nfo=await store.ExchangeAsync(scope,1,next.Revision,_=>throw new Exception("verified NFO must not rebuild"),default,patchPrivateRows:(_,_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(scope,new Dictionary<Guid,DateTimeOffset?>(),new Probe(),PersonalRows:changed,RefreshMetadata:true)));
        Check(nfo.Mode=="delta"&&nfo.Changed.Length==1&&nfo.Changed[0].Id==season.ToString("N"),"NFO change touched unrelated roots");
        var builds=0;
        Task<UnitedCatalogProjection> Full(CancellationToken _){builds++;return Task.FromResult(new UnitedCatalogProjection(scope,header,rows,new Probe()));}
        await store.ExchangeAsync(scope,1,nfo.Revision,Full,default,patchPrivateRows:(_,_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(scope,new Dictionary<Guid,DateTimeOffset?>(),new Probe(),MalHeader:Mal(99,9))));
        Check(builds==1,"foreign account must not replace header");
        changed[season]=Row(season,"Season",21,"S01 renamed",8,Guid.NewGuid().ToString("N"));
        await store.ExchangeAsync(scope,1,first.Revision,Full,default,patchPrivateRows:(_,_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(scope,new Dictionary<Guid,DateTimeOffset?>(),new Probe(),PersonalRows:changed,RefreshMetadata:true)));
        Check(builds==2,"metadata patch cannot change access membership");
        Check(UnitedMalDependencies.Changed(new Dictionary<int,string>{{10,"same"},{20,"old"},{30,"gone"}},new Dictionary<int,string>{{10,"same"},{20,"new"},{40,"added"}}).SetEquals(new[]{20,30,40}),"MAL comparison did not identify changes/add/remove");
    }

    private static async Task VerifyBackgroundPublication(string directory)
    {
        var folder=Path.Combine(directory,"united-background-guard");var store=new UnitedCatalogStore(folder);
        var scope=new UnitedCatalogScope(Guid.NewGuid(),Guid.NewGuid());
        var library=Guid.NewGuid().ToString("N");var item=Guid.NewGuid().ToString("N");
        UnitedCatalogProjection Project(int rating)=>new(scope,
            JsonSerializer.SerializeToElement(new {schemaVersion=1,server=scope.Server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=0,languageRevision="1",coverage=new[]{"media"},legacyLibraries=Array.Empty<string>(),libraries=new[]{new {id=library,name="Film",category="movies"}}}),
            new[]{JsonSerializer.SerializeToElement(new {id=item,type="Movie",title="Film",library_ids=new[]{library},rating})});
        var original=await store.PrepareDurableAsync(scope,_=>Task.FromResult(Project(1)),default);
        if(original.Count!=1||original.IncompatibleLibraries!=0||!store.IsDurable(scope,original.Revision))
            throw new Exception("Background preparation must confirm one row and zero incompatible libraries");
        var db=Path.Combine(folder,UnitedCatalogStore.DatabaseName);
        var old=Text(db,"SELECT personal_json FROM profile_items");
        // Pre-build, post-build, before writes, then immediately before commit.
        // The last guard must roll back both rows and manifest in one transaction.
        var checks=0;
        try
        {
            await store.PrepareDurableAsync(scope,_=>Task.FromResult(Project(9)),default,()=>++checks<4);
            throw new Exception("Superseded background generation committed");
        }
        catch(IOException){ }
        if(checks!=4||!store.IsDurable(scope,original.Revision)||Text(db,"SELECT personal_json FROM profile_items")!=old)
            throw new Exception("Superseded background transaction did not roll back");
        var next=await store.PrepareDurableAsync(scope,_=>Task.FromResult(Project(8)),default,()=>true);
        if(next.Revision==original.Revision||next.Count!=1||next.IncompatibleLibraries!=0||!store.IsDurable(scope,next.Revision))throw new Exception("Background retry did not publish");
    }

    private static async Task VerifyPrivateCarouselReuse(string directory)
    {
        const int n=2400;
        var server=Guid.NewGuid();var library=Guid.NewGuid().ToString("N");var key="custom:"+Guid.NewGuid().ToString("N");var item=new Guid(1,0,0,new byte[8]);
        var at=DateTimeOffset.Parse("2026-12-09T01:00:00+00:00",System.Globalization.CultureInfo.InvariantCulture);
        var results=new List<object>();
        foreach(var condition in new[]{"none","planned","rating","unrated"})
        {
            var scope=new UnitedCatalogScope(server,Guid.NewGuid());
            var store=new UnitedCatalogStore(Path.Combine(directory,"private-carousel-"+condition));
            var definition=new Dictionary<string,object>{{"key",key},{"name","Own"},{"sort","latest"}};
            if(condition=="planned")definition["planned"]="yes";
            if(condition=="rating")definition["ranges"]=new{rating=new[]{8,10}};
            if(condition=="unrated")definition["unrated"]=true;
            var header=JsonSerializer.SerializeToElement(new{schemaVersion=1,server=server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=0,languageRevision="1",coverage=new[]{"media"},legacyLibraries=Array.Empty<string>(),libraries=new[]{new{id=library,name="Film",category="movies"}},carouselRules=new{genres=new[]{"Drama"},customCarousels=new[]{definition}}});
            UnitedCatalogProjection Project(bool edited)=>new(scope,header,Enumerable.Range(1,n).Select(i=>{
                var id=new Guid(i,0,0,new byte[8]).ToString("N");double? rating=condition=="unrated"?null:5;
                if(edited&&i==1)rating=8;
                var row=new Dictionary<string,object?>{{"id",id},{"type","Movie"},{"nativeType","Movie"},{"title","Film "+i},{"anime",false},{"library_ids",new[]{library}},{"shelf_ids",new[]{library}},{"genres",new[]{"Drama"}},{"rating",rating},{"rating_known",true},{"card",new{id,type="Movie",anime=false,userRating=rating}},{"facts",new{rating,rating_known=true}}};
                if(edited&&i==1)row["plannedAt"]=at;
                return JsonSerializer.SerializeToElement(row);
            }).ToArray(),new Probe());
            var first=await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(Project(false)),default);
            var started=System.Diagnostics.Stopwatch.StartNew();
            var patched=await store.ExchangeAsync(scope,1,first.Revision,_=>throw new Exception("Unexpected full projection in private carousel test"),default,
                verifyUnchanged:(_,_)=>Task.FromResult(false),compactHeader:true,
                patchWatchlist:(_,_)=>Task.FromResult<UnitedWatchlistPatch?>(new(scope,new Dictionary<Guid,DateTimeOffset?>{{item,at}},new Probe(),new Dictionary<Guid,double?>{{item,8}})));
            started.Stop();var patchSeconds=started.Elapsed.TotalSeconds;
            // Independent full reference: no previously materialized view.
            var reference=new UnitedCatalogStore(Path.Combine(directory,"private-reference-"+condition));
            started.Restart();var full=await reference.ExchangeAsync(scope,1,null,_=>Task.FromResult(Project(true)),default);started.Stop();
            if(patched.Mode!="delta"||patched.Changed.Length!=1||patched.Revision!=full.Revision)throw new Exception("Private index reuse changed canonical result: "+condition);
            if((condition=="none"&&patched.CarouselViews?.Length!=0)||(condition!="none"&&patched.CarouselViews?.Length!=1))throw new Exception("Private membership dependency was not respected: "+condition);
            results.Add(new{condition,rows=n,changed=patched.Changed.Length,views=patched.CarouselViews?.Length,patchSeconds,referenceSeconds=started.Elapsed.TotalSeconds});
        }
        Console.WriteLine("MF_CLEAN_PRIVATE_INDEX "+JsonSerializer.Serialize(results));
    }
    private static async Task VerifyCarousels(string directory)
    {
        if(UnitedCarouselText.Normalize("  ŻÓŁĆ ΟΣ  ")!="zołc ος"||UnitedCarouselText.SingleGenreKey("żółć")!="genre:[[\"żółć\"],false,true,[],[]]")throw new Exception("Genre normalization mismatch");
        var folder=Path.Combine(directory,"united-carousels");var store=new UnitedCatalogStore(folder);
        var scope=new UnitedCatalogScope(Guid.NewGuid(),Guid.NewGuid());
        var library=Guid.NewGuid().ToString("N");var item=Guid.NewGuid().ToString("N");var key="custom:"+Guid.NewGuid().ToString("N");
        var played=DateTimeOffset.UtcNow.AddHours(-36);
        var definition=new {key,name="Czas",ranges=new {days=new[]{2,3}}};
        var header=JsonSerializer.SerializeToElement(new {schemaVersion=1,server=scope.Server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=0,languageRevision="1",coverage=new[]{"media"},legacyLibraries=Array.Empty<string>(),libraries=new[]{new {id=library,name="Film",category="movies"}},carouselRules=new {customCarousels=new[]{definition}}});
        var row=JsonSerializer.SerializeToElement(new {id=item,type="Movie",nativeType="Movie",title="Film",library_ids=new[]{library},shelf_ids=new[]{library},facts=new {last_played=played.ToString("O")}});
        var first=await store.ExchangeAsync(scope,1,null,_=>Task.FromResult(new UnitedCatalogProjection(scope,header,new[]{row},new Probe())),default);
        var db=Path.Combine(folder,UnitedCatalogStore.DatabaseName);
        using(var doc=JsonDocument.Parse(first.HeaderJson))
        {
            var h=doc.RootElement;
            if(first.CarouselViews?.Single(v=>v.Key==key).MembersJson!="[]"||!h.TryGetProperty("carouselIndexHash",out _)||h.GetProperty("carouselNextCheck").GetInt64()!=played.AddDays(2).ToUnixTimeMilliseconds())throw new Exception("Initial timed membership or deadline mismatch");
        }
        var oldRow=Text(db,"SELECT personal_json FROM profile_items");
        await store.RefreshDueCarouselSnapshotsAsync(default,played.AddDays(2).AddSeconds(1));
        using(var doc=JsonDocument.Parse(Text(db,"SELECT header_json FROM profiles")))
        {
            var h=doc.RootElement;
            if(Text(db,"SELECT members_json FROM profile_carousel_views WHERE view_key LIKE 'custom:%'")!="\"b1:AQ\""||h.GetProperty("carouselNextCheck").GetInt64()!=played.AddDays(4).ToUnixTimeMilliseconds())throw new Exception("Timed membership did not enter at its boundary");
        }
        if(Text(db,"SELECT personal_json FROM profile_items")!=oldRow||Text(db,"SELECT revision FROM profiles")==first.Revision)throw new Exception("Timed index changed rows or failed to advance revision");
        await store.RefreshDueCarouselSnapshotsAsync(default,played.AddDays(4).AddSeconds(1));
        using(var doc=JsonDocument.Parse(Text(db,"SELECT header_json FROM profiles")))
        {
            var h=doc.RootElement;
            if(Text(db,"SELECT members_json FROM profile_carousel_views WHERE view_key LIKE 'custom:%'")!="[]"||h.TryGetProperty("carouselNextCheck",out _))throw new Exception("Timed membership did not expire");
        }
    }

}
