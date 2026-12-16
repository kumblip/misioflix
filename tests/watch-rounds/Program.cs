using Jellyfin.Plugin.MisioFlix.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Logging.Abstractions;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Dto;
using User=Jellyfin.Database.Implementations.Entities.User;
var dir=Path.Combine(Path.GetTempPath(),"misioflix-test-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
try {
 var user=new User();var other=new User();var lib=new Library();var data=new Data();var users=new Users(user,other);var sessions=new Sessions();
 var series=new Series();var s1=new Season{SeriesId=series.Id};var s2=new Season{SeriesId=series.Id};
 var e1=new Episode{SeriesId=series.Id,SeasonId=s1.Id,IndexNumber=1,ParentIndexNumber=1};
 var e2=new Episode{SeriesId=series.Id,SeasonId=s1.Id,IndexNumber=2,ParentIndexNumber=1};
 var e3=new Episode{SeriesId=series.Id,SeasonId=s2.Id,IndexNumber=1,ParentIndexNumber=2};
 lib.Items.AddRange(new BaseItem[]{series,s1,s2,e1,e2,e3});
 foreach(var e in new[]{e1,e2,e3})data.Values[(user.Id,e.Id)]=new(){Played=true};
 MisioFlixWatchHistoryService New()=>new(new Paths(dir),lib,data,users,sessions,NullLogger<MisioFlixWatchHistoryService>.Instance);
 var service=New();await service.StartAsync(default);
 CombinedCatalogFixtures.Verify();
 TechnicalIndexFixtures.Verify(dir);
 StartupCatalogFixtures.Verify(dir);
 MisioFlixCatalogService.VerifyHomeSwitchAppearance();
 using (var oldCarousels=System.Text.Json.JsonDocument.Parse("""
 [{"key":"custom:0123456789abcdef0123456789abcdef","name":"Old","sort":"community","hidden":true,"ranges":{"community_rating":[7,10],"rating":[8,10],"year":[2020,null]},"genres":{"and":["fantasy"]}},{"name":"New","sort":"rating-high","ranges":{"rating":[5,9]}}]
 """))
 {
     var original=oldCarousels.RootElement.EnumerateArray().ToArray();
     var migrated=CustomCarouselCompatibility.Normalize(original) ?? throw new Exception("Missing custom carousels");
     var row=migrated[0];var ranges=row.GetProperty("ranges");
     Eq(migrated.Length,2,"preserve carousels");
     Eq(row.GetProperty("key").GetString(),original[0].GetProperty("key").GetString(),"preserve custom key");
     Eq(row.GetProperty("name").GetString(),"Old","preserve name");
     Eq(row.GetProperty("hidden").GetBoolean(),true,"preserve hidden");
     Eq(row.GetProperty("sort").GetString(),"latest","retired sort fallback");
     Eq(ranges.TryGetProperty("community_rating",out _),false,"retired range removed");
     Eq(ranges.GetProperty("rating").GetRawText(),"[8,10]","personal rating preserved");
     Eq(ranges.GetProperty("year").GetRawText(),"[2020,null]","other range preserved");
     Eq(row.GetProperty("genres").GetRawText(),original[0].GetProperty("genres").GetRawText(),"genre rules preserved");
     Eq(migrated[1].GetRawText(),original[1].GetRawText(),"unrelated carousel unchanged");
     Eq(original[0].GetProperty("sort").GetString(),"community","source not mutated");
     Eq(original[0].GetProperty("ranges").TryGetProperty("community_rating",out _),true,"old data untouched on read");
     Eq(ReferenceEquals(migrated,CustomCarouselCompatibility.Normalize(migrated)),true,"idempotent migration");
     Eq(CustomCarouselCompatibility.Normalize(null),null,"null definitions unchanged");
     Console.WriteLine("PASS custom carousel compatibility: remove retired community rules, preserve personal data and other rules");
 }
 void Eq<T>(T actual,T expected,string label){if(!EqualityComparer<T>.Default.Equals(actual,expected))throw new Exception($"{label}: {actual} != {expected}");}
 void State(BaseItem item,string state,int count,int round){var x=service.Read(user.Id,item)??throw new Exception("Missing state");Eq(x.State,state,"state");Eq(x.Count,count,"count");Eq(x.Round,round,"round");
   if(item is Movie or Series){
     if(!service.TryReadRecommendationSummary(user.Id,item,out var recommendation)||recommendation is null)throw new Exception("Missing recommendation aggregate");
     Eq(recommendation.State,x.State,"recommendation state");Eq(recommendation.MalStatus,x.MalStatus,"recommendation MAL pause");Eq(recommendation.HasLocalActivity,x.HasLocalActivity,"recommendation local activity");
     Eq(service.TryReadRecommendationSummary(other.Id,item,out var otherSummary),true,"other profile missing aggregate is a valid result");
     Eq(otherSummary is null,service.Read(other.Id,item,false) is null,"recommendation profile isolation");
   }
   if(item is Movie or Series or Season){
     var calls=lib.ReadCalls;var aggregate=service.ReadSearchSummary(user.Id,item)??throw new Exception("Missing search summary");
     Eq(aggregate.State,x.State,"search summary state");Eq(aggregate.Count,x.Count,"search summary count");Eq(aggregate.Round,x.Round,"search summary round");Eq(aggregate.MalStatus,x.MalStatus,"search summary MAL pause");Eq(aggregate.MalPending,x.MalPending,"search summary pending");Eq(lib.ReadCalls,calls,"search does not inspect library rows");
   }
 }
 // 218: no old time imports, monotonic observed duration and no seeks/pauses.
 Eq(service.ReadStatistics(user.Id).Durations.Length,0,"new ledger empty");
 Eq(MisioFlixWatchHistoryService.ObservedSeconds(0,TimeSpan.TicksPerSecond*10,10,false),10d,"observed ten seconds");
 Eq(MisioFlixWatchHistoryService.ObservedSeconds(0,TimeSpan.TicksPerMinute*4,10,false),0d,"seek excluded");
 Eq(MisioFlixWatchHistoryService.ObservedSeconds(0,TimeSpan.TicksPerSecond*10,10,true),0d,"pause excluded");
 Eq(MisioFlixWatchHistoryService.ObservedSeconds(0,TimeSpan.TicksPerSecond*100,100,false),0d,"gap excluded");
 sessions.Start(user,e1,"a");State(series,"started",1,2);State(e1,"started",1,2);State(e2,"unwatched",1,2);State(s2,"unwatched",1,2);
 sessions.Start(user,e1,"b");State(series,"started",1,2);
 sessions.Stop(user,e1,"a",true);sessions.Stop(user,e1,"b",true);sessions.Stop(user,e1,"b",true);State(e1,"watched",2,2);
 sessions.Start(user,e2,"c");sessions.Progress(user,e2,"c",TimeSpan.TicksPerMinute*4);sessions.Stop(user,e2,"c",false,TimeSpan.TicksPerMinute*4);
 State(e2,"started",1,2);Eq(service.Read(user.Id,e2)!.Position,TimeSpan.TicksPerMinute*4,"resume");
 await service.StopAsync(default);service=New();await service.StartAsync(default);State(e2,"started",1,2);Eq(service.Read(user.Id,e2)!.Position,TimeSpan.TicksPerMinute*4,"restart resume");
 sessions.Start(user,e2,"d");sessions.Stop(user,e2,"d",true);State(s1,"watched",2,2);
 service.ImportMal(user.Id,s1,new(5,2,false,"completed"));State(s1,"watched",5,2);State(e2,"watched",5,2);State(e3,"unwatched",1,2);
 sessions.Start(user,e3,"e");sessions.Stop(user,e3,"e",true);State(s2,"watched",2,2);State(series,"watched",2,2);
 sessions.Start(user,e1,"f");State(series,"started",2,3);State(e1,"started",5,3);State(e2,"unwatched",5,3);
 sessions.Stop(user,e1,"f",true);Eq(service.Read(user.Id,e1)!.MalPending,true,"pending MAL");
 service.ImportMal(user.Id,s1,new(5,1,true,"completed"));Eq(service.Read(user.Id,e1)!.MalPending,false,"MAL progress resolves episode");
 service.ImportMal(user.Id,s1,new(5,1,true,"completed"));State(e1,"watched",6,3);
 data.Toggle(user,e1,false);State(e1,"unwatched",6,3);
 sessions.Start(other,e1,"g");Eq(service.Read(other.Id,e1)!.Count,0,"other user");State(e1,"unwatched",6,3);
 var movie=new Movie();lib.Items.Add(movie);sessions.Start(user,movie,"m");sessions.Stop(user,movie,"m",true);State(movie,"watched",1,1);
 sessions.Start(user,movie,"m2");State(movie,"started",1,2);sessions.Stop(user,movie,"m2",true);State(movie,"watched",2,2);
 // 266: private startup aggregates are scoped even with identical requested IDs.
 var startupRoots266=new Dictionary<Guid,Guid>{{movie.Id,movie.Id},{series.Id,series.Id},{s1.Id,series.Id}};
 var startupCalls266=lib.ReadCalls;
 var startupA266=service.ReadStartupSummaries(user.Id,startupRoots266);
 var startupB266=service.ReadStartupSummaries(other.Id,startupRoots266);
 Eq(startupA266[movie.Id].Count,2,"startup movie count A");Eq(startupA266[movie.Id].Round,2,"startup movie round A");
 Eq(startupB266.ContainsKey(movie.Id),false,"startup movie not inherited by B");
 Eq(startupA266[series.Id],service.ReadSearchSummary(user.Id,series)!,"startup series A");
 Eq(startupB266[series.Id],service.ReadSearchSummary(other.Id,series)!,"startup series B");
 Eq(lib.ReadCalls,startupCalls266,"startup aggregate avoids library reads");
 // Local history retains stored rounds and is user-scoped.
 var movieHistory=service.ReadViewingHistory(user.Id,movie)!;
 Eq(movieHistory.summary.count,2,"history total completions");Eq(movieHistory.rounds.Length,2,"stored rounds");
 Eq(service.ReadViewingHistory(user.Id,movie,false)!.rounds.Length,0,"summary only");
 Eq(service.ReadViewingHistory(other.Id,movie) is null,true,"history user isolation");
 Eq(service.ReadStatistics(user.Id).Completions.Count(x=>x.Item==movie.Id),2,"real movie completions");
 Eq(service.ReadStatistics(other.Id).Completions.Count(x=>x.Item==movie.Id),0,"statistics user isolation");
 // 176: an out-of-order finale at 80% closes only its season, or the whole title.
 var title176=new Series();var seasonA=new Season{SeriesId=title176.Id};var seasonB=new Season{SeriesId=title176.Id};
 var first=new Episode{SeriesId=title176.Id,SeasonId=seasonA.Id,ParentIndexNumber=1,IndexNumber=1,RunTimeTicks=TimeSpan.TicksPerMinute*50};
 var endA=new Episode{SeriesId=title176.Id,SeasonId=seasonA.Id,ParentIndexNumber=1,IndexNumber=2,RunTimeTicks=TimeSpan.TicksPerMinute*50};
 var skipped=new Episode{SeriesId=title176.Id,SeasonId=seasonB.Id,ParentIndexNumber=2,IndexNumber=1,RunTimeTicks=TimeSpan.TicksPerMinute*50};
 var finale=new Episode{SeriesId=title176.Id,SeasonId=seasonB.Id,ParentIndexNumber=2,IndexNumber=2,RunTimeTicks=TimeSpan.TicksPerMinute*50};
 // Deliberately unordered library enumeration, and a special after the last regular episode.
 var specialSeason=new Season{SeriesId=title176.Id};var special=new Episode{SeriesId=title176.Id,SeasonId=specialSeason.Id,ParentIndexNumber=0,IndexNumber=99,RunTimeTicks=TimeSpan.TicksPerMinute*50};
 lib.Items.AddRange(new BaseItem[]{title176,seasonA,seasonB,specialSeason,finale,endA,special,first,skipped});
 var threshold=TimeSpan.TicksPerMinute*40;
 sessions.Start(user,endA,"a176");sessions.Stop(user,endA,"a176",true,threshold-1);
 State(endA,"started",0,1);State(first,"unwatched",0,1);State(seasonA,"started",0,1);
 sessions.Start(user,endA,"b176");sessions.Progress(user,endA,"b176",threshold);
 State(endA,"watched",1,1);State(first,"watched",1,1);State(seasonA,"watched",1,1);State(seasonB,"unwatched",0,1);
 sessions.Stop(user,endA,"b176",true,threshold);State(endA,"watched",1,1);
 sessions.Start(user,finale,"c176");sessions.Start(user,skipped,"d176");sessions.Progress(user,skipped,"d176",TimeSpan.TicksPerMinute*10);
 sessions.Progress(user,finale,"c176",threshold-1);State(title176,"started",0,1);State(skipped,"started",0,1);
 sessions.Progress(user,finale,"c176",threshold);State(title176,"watched",1,1);State(seasonA,"watched",1,1);State(seasonB,"watched",1,1);State(skipped,"watched",1,1);State(special,"watched",1,1);
 Eq(service.Read(user.Id,skipped)!.Position,0L,"inferred completion clears local resume");
 sessions.Stop(user,skipped,"d176",true);sessions.Stop(user,finale,"c176",true,threshold);State(title176,"watched",1,1);State(skipped,"watched",1,1);
 Eq(service.ResumeCandidates(user.Id).Any(x=>x.Catalog==title176.Id),false,"no local resume after finale");
 sessions.Start(user,first,"e176");sessions.Stop(user,first,"e176",false,TimeSpan.TicksPerMinute*5);
 sessions.Start(user,finale,"f176");sessions.Stop(user,finale,"f176",false,threshold);
 State(title176,"watched",2,2);State(first,"watched",2,2);State(finale,"watched",2,2);State(skipped,"watched",2,2);
 Eq(service.Read(other.Id,title176) is null,true,"finale does not affect a second user");
 // Emulate an open 175 round: native completion of finale was recorded but
 // the old format did not cascade. No original position survives Credit().
 var oldTitle=new Series();var oldSeason=new Season{SeriesId=oldTitle.Id};
 var oldFirst=new Episode{SeriesId=oldTitle.Id,SeasonId=oldSeason.Id,ParentIndexNumber=1,IndexNumber=1};
 var oldFinal=new Episode{SeriesId=oldTitle.Id,SeasonId=oldSeason.Id,ParentIndexNumber=1,IndexNumber=2};
 lib.Items.AddRange(new BaseItem[]{oldTitle,oldSeason,oldFirst,oldFinal});
 foreach(var ep in new[]{oldFirst,oldFinal})data.Values[(user.Id,ep.Id)]=new(){Played=true};
 sessions.Start(user,oldFirst,"old1");sessions.Stop(user,oldFirst,"old1",false,TimeSpan.TicksPerMinute*5);
 sessions.Start(user,oldFinal,"old2");sessions.Stop(user,oldFinal,"old2",true);State(oldTitle,"started",1,2);State(oldFinal,"watched",2,2);
 await service.StopAsync(default);
 var historyPath=Path.Combine(dir,"misioflix","watch-history.json");
 var persisted=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(historyPath))!;
 persisted[user.Id.ToString()]![oldTitle.Id.ToString()]!.AsObject().Remove("FinaleRulesVersion");
 File.WriteAllText(historyPath,persisted.ToJsonString());
 service=New();await service.StartAsync(default);
 Eq(service.ResumeCandidates(user.Id).Any(x=>x.Catalog==oldTitle.Id),false,"repair open 175 finale before shelf");
 State(oldTitle,"watched",2,2);State(oldFirst,"watched",2,2);State(oldFinal,"watched",2,2);State(oldSeason,"watched",2,2);
 State(oldTitle,"watched",2,2); // repeated read must not credit again
 var historyText=File.ReadAllText(historyPath);Eq(historyText.Contains("finale-repair-175"),true,"legacy evidence recorded");Eq(historyText.Contains("finale-inferred"),true,"inferred viewing recorded");
 // 177: restore an earlier zero-count MAL-only baseline; never credit the separate OVA.
 var malTitle=new Series();var malSeason=new Season{SeriesId=malTitle.Id};var ovaSeason=new Season{SeriesId=malTitle.Id};
 var malEps=Enumerable.Range(1,12).Select(n=>new Episode{SeriesId=malTitle.Id,SeasonId=malSeason.Id,ParentIndexNumber=1,IndexNumber=n}).ToArray();
 var ova=new Episode{SeriesId=malTitle.Id,SeasonId=ovaSeason.Id,ParentIndexNumber=2,IndexNumber=1};
 lib.Items.AddRange(new BaseItem[]{malTitle,malSeason,ovaSeason,ova});lib.Items.AddRange(malEps);
 service.ImportMal(user.Id,malSeason,new(0,0,false,"plan_to_watch"));State(malTitle,"unwatched",0,1);
 service.ImportMal(user.Id,malSeason,new(0,3,false,"on_hold"));
 State(malTitle,"started",0,1);State(malSeason,"started",0,1);State(ovaSeason,"unwatched",0,1);
 for(var n=0;n<12;n++)State(malEps[n],n<3?"watched":"unwatched",n<3?1:0,1);
 Eq(service.Read(user.Id,malTitle)!.MalStatus,"on_hold","parent pause");Eq(service.Read(user.Id,malSeason)!.MalStatus,"on_hold","season pause");
 Eq(service.Read(user.Id,ova)!.MalStatus,null,"OVA independent");Eq(service.Read(user.Id,malEps[0])!.MalPending,false,"imported partial not pending");
 Eq(service.Read(user.Id,malTitle)!.NextItem,(Guid?)malEps[3].Id,"next episode after MAL import");
 service.ImportMal(user.Id,malSeason,new(0,3,false,"on_hold"));State(malEps[0],"watched",1,1);
 service.ImportMal(user.Id,malSeason,new(0,3,false,"dropped"));Eq(service.Read(user.Id,malTitle)!.MalStatus,"dropped","abandoned colour");
 sessions.Start(user,malEps[3],"mal177");sessions.Stop(user,malEps[3],"mal177",false,TimeSpan.TicksPerMinute*2);
 Eq(service.Read(user.Id,malTitle)!.MalStatus,null,"resume clears pause overlay");State(malEps[3],"started",0,1);
 service.ImportMal(user.Id,malSeason,new(0,5,false,"dropped"));State(malEps[3],"started",0,1);State(malEps[4],"unwatched",0,1);
 Eq(service.Read(user.Id,malTitle)!.NextPosition,TimeSpan.TicksPerMinute*2,"preserved local resume");
 service.ImportMal(user.Id,malSeason,new(3,5,false,"dropped"));State(malEps[3],"started",3,1);State(malEps[4],"unwatched",3,1);
 Eq(service.Read(user.Id,malTitle)!.MalStatus,null,"same remote pause does not hide resumed playback");
 Eq(service.Read(other.Id,malTitle) is null,true,"MAL user isolation");
 Eq(service.ReadSearchSummary(other.Id,malTitle) is null,true,"search summary user isolation");
 await service.StopAsync(default);service=New();await service.StartAsync(default);
 Eq(service.Read(user.Id,malTitle)!.MalStatus,null,"resume suppression survives restart");
 Eq(service.Read(user.Id,malTitle)!.NextItem,(Guid?)malEps[3].Id,"next episode survives restart");
 // A remote rewatch is initialized once, with historical counts intact.
 var rewTitle=new Series();var rewSeason=new Season{SeriesId=rewTitle.Id};
 var rewEps=Enumerable.Range(1,4).Select(n=>new Episode{SeriesId=rewTitle.Id,SeasonId=rewSeason.Id,ParentIndexNumber=1,IndexNumber=n}).ToArray();
 lib.Items.AddRange(new BaseItem[]{rewTitle,rewSeason});lib.Items.AddRange(rewEps);
 service.ImportMal(user.Id,rewSeason,new(2,4,false,"completed"));State(rewTitle,"watched",2,1);
 service.ImportMal(user.Id,rewSeason,new(2,1,true,"on_hold"));State(rewTitle,"started",2,2);State(rewEps[0],"watched",3,2);State(rewEps[1],"unwatched",2,2);
 service.ImportMal(user.Id,rewSeason,new(2,1,true,"on_hold"));State(rewEps[0],"watched",3,2);
 // Legacy v179 data without the new aggregate is indexed once in memory, without writing or querying Jellyfin.
 var legacyIndexPath=Path.Combine(dir,"misioflix","watch-history.json");
 await service.StopAsync(default);
 var legacyIndex=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(legacyIndexPath))!;
 legacyIndex[user.Id.ToString()]![rewTitle.Id.ToString()]!.AsObject().Remove("SearchSummaries");
 File.WriteAllText(legacyIndexPath,legacyIndex.ToJsonString());
 var oldBytes=File.ReadAllText(legacyIndexPath);service=New();await service.StartAsync(default);
 var reads=lib.ReadCalls;
 for(var i=0;i<100;i++){var aggregate=service.ReadSearchSummary(user.Id,rewTitle)!;Eq(aggregate.State,"started","legacy search state");Eq(aggregate.Count,2,"legacy search count");}
 Eq(lib.ReadCalls,reads,"legacy aggregate read without Jellyfin calls");Eq(File.ReadAllText(legacyIndexPath),oldBytes,"search never writes watch history");
 // 181: only actual playback dates, root summary and per-user history; no episode reads or writes.
 var historyMovie=service.ReadRootHistory(user.Id,movie)!;
 Eq(historyMovie.Summary.Count,2,"history movie full count");Eq(historyMovie.LastPlayed.HasValue,true,"history playback date after restart");
 var historySeries=service.ReadRootHistory(user.Id,title176)!;
 Eq(historySeries.Summary.State,"watched","history series state");Eq(historySeries.LastPlayed.HasValue,true,"history finale date");
 Eq(service.ReadRootHistory(user.Id,rewTitle)!.LastPlayed.HasValue,false,"MAL import does not invent a playback date");
 Eq(service.ReadRootHistory(other.Id,movie) is null,true,"history user isolation");
 Eq(service.ReadRootHistory(user.Id,first) is null,true,"history is root only");
 Eq(lib.ReadCalls,reads,"history summary does not query episodes or library");Eq(File.ReadAllText(legacyIndexPath),oldBytes,"history reads do not write database");
 // 182: positive playback roots only; MAL/manual/native flags never create a date.
 var actual=service.ReadPlaybackRoots(user.Id);
 Eq(actual.ContainsKey(movie.Id),true,"movie in playback index");
 Eq(actual.ContainsKey(title176.Id),true,"series in playback index");
 Eq(actual.ContainsKey(first.Id),false,"episode is not indexed as root");
 Eq(actual.ContainsKey(rewTitle.Id),false,"MAL-only title excluded");
 Eq(service.ReadPlaybackRoots(other.Id).ContainsKey(movie.Id),false,"positive index user isolation");
 var manualMovie=new Movie();lib.Items.Add(manualMovie);data.Toggle(user,manualMovie,true);
 Eq(service.ReadPlaybackRoots(user.Id).ContainsKey(manualMovie.Id),false,"manual watched is not playback");
 var nativeOnly=new Movie();lib.Items.Add(nativeOnly);data.Values[(user.Id,nativeOnly.Id)]=new(){Played=true};
 Eq(service.ReadPlaybackRoots(user.Id).ContainsKey(nativeOnly.Id),false,"native watched not imported");
 var oldDate=actual[movie.Id].LastPlayed;
 data.Toggle(user,movie,false);
 Eq(service.ReadPlaybackRoots(user.Id)[movie.Id].LastPlayed,oldDate,"manual reset retains actual playback date");
 Eq(service.ReadPlaybackRoots(user.Id)[movie.Id].Summary.State,"unwatched","manual reset retains history row");
 var malDate=actual[malTitle.Id].LastPlayed;
 service.ImportMal(user.Id,malSeason,new(4,5,false,"dropped"));
 Eq(service.ReadPlaybackRoots(user.Id)[malTitle.Id].LastPlayed,malDate,"MAL sync cannot change chronology");
 sessions.Start(user,manualMovie,"real182");
 Eq(service.ReadPlaybackRoots(user.Id).ContainsKey(manualMovie.Id),true,"actual start inserts root in warm index");
 sessions.Stop(user,manualMovie,"real182",false,0);
 var stopDate=service.ReadPlaybackRoots(user.Id)[manualMovie.Id].LastPlayed;
 sessions.Stop(user,manualMovie,"real182",false,0);
 Eq(service.ReadPlaybackRoots(user.Id)[manualMovie.Id].LastPlayed,stopDate,"duplicate stop does not move date");
 await service.StopAsync(default);service=New();await service.StartAsync(default);
 Eq(service.ReadPlaybackRoots(user.Id)[manualMovie.Id].LastPlayed,stopDate,"playback date persists across restart");
 Eq(service.ReadPlaybackRoots(user.Id).ContainsKey(rewTitle.Id),false,"MAL-only title still excluded after restart");
 var beforePlaybackReads=File.ReadAllText(legacyIndexPath);reads=lib.ReadCalls;
 for(var i=0;i<100;i++)service.ReadPlaybackRoots(user.Id);
 Eq(lib.ReadCalls,reads,"positive index reads no Jellyfin items");
 Eq(File.ReadAllText(legacyIndexPath),beforePlaybackReads,"positive index reads no database writes");
 Eq(File.Exists(Path.Combine(dir,"misioflix","watch-history.json")),true,"database");Eq(File.Exists(Path.Combine(dir,"misioflix","watch-history.json.bak")),true,"backup");
 var plannedMovie=new Movie();lib.Items.Add(plannedMovie);
 Eq(service.SetWatchlist(user.Id,plannedMovie.Id,true),true,"watchlist add");
 Eq(service.ReadWatchlist(other.Id).ContainsKey(plannedMovie.Id),false,"watchlist isolated");
 service.SetWatchlist(other.Id,plannedMovie.Id,true);
 await service.StopAsync(default);service=New();await service.StartAsync(default);
 Eq(service.ReadWatchlist(user.Id).ContainsKey(plannedMovie.Id),true,"watchlist survives restart");
 data.Toggle(user,plannedMovie,true);
 Eq(service.ReadWatchlist(user.Id).ContainsKey(plannedMovie.Id),true,"manual toggle retains plan");
 sessions.Start(user,plannedMovie,"plan192");
 Eq(service.ReadWatchlist(user.Id).ContainsKey(plannedMovie.Id),false,"actual playback removes own plan");
 Eq(service.ReadWatchlist(other.Id).ContainsKey(plannedMovie.Id),true,"other user retains plan");
 // Read-only MAL import: never recreate consumed plans or overwrite local dates.
 var importMovie=new Movie();var importOther=new Movie();var futurePlan=new Movie();lib.Items.AddRange(new BaseItem[]{importMovie,importOther,futurePlan});
 var planAt=DateTimeOffset.UtcNow.AddDays(-2);
 var remotePlans=new Dictionary<Guid,DateTimeOffset?>{{importMovie.Id,planAt},{plannedMovie.Id,planAt},{manualMovie.Id,planAt}};
 var beforeImportHistory=File.ReadAllText(historyPath);
 service.ImportWatchlist(user.Id,remotePlans);
 Eq(service.ReadWatchlist(user.Id)[importMovie.Id],planAt,"remote plan imported with date");
 Eq(service.ReadWatchlist(user.Id).ContainsKey(plannedMovie.Id),false,"consumed plan not restored");
 Eq(service.ReadWatchlist(user.Id).ContainsKey(manualMovie.Id),false,"older plan than playback not imported");
 Eq(service.ReadWatchlist(other.Id).ContainsKey(importMovie.Id),false,"remote plans isolated");
 Eq(File.ReadAllText(historyPath),beforeImportHistory,"import does not change watching history");
 var watchlistPath=Path.Combine(dir,"misioflix","watchlist.json");var beforeImportAgain=File.ReadAllText(watchlistPath);
 service.ImportWatchlist(user.Id,remotePlans);
 Eq(File.ReadAllText(watchlistPath),beforeImportAgain,"repeated import no write");
 service.SetWatchlist(user.Id,importMovie.Id,false);
 service.SetWatchlist(user.Id,importOther.Id,true);var manualPlanDate=service.ReadWatchlist(user.Id)[importOther.Id];
 await service.StopAsync(default);service=New();await service.StartAsync(default);
 service.ImportWatchlist(user.Id,new Dictionary<Guid,DateTimeOffset?>{{importMovie.Id,DateTimeOffset.UtcNow},{importOther.Id,planAt},{plannedMovie.Id,planAt}});
 Eq(service.ReadWatchlist(user.Id).ContainsKey(importMovie.Id),false,"dismissal survives restart");
 Eq(service.ReadWatchlist(user.Id)[importOther.Id],manualPlanDate,"local date preserved");
 service.SetWatchlist(user.Id,importMovie.Id,true);
 Eq(service.ReadWatchlist(user.Id).ContainsKey(importMovie.Id),true,"explicit local re-add allowed");
 sessions.Start(user,futurePlan,"played-before-import192");
 service.ImportWatchlist(user.Id,new Dictionary<Guid,DateTimeOffset?>{{futurePlan.Id,null}});
 Eq(service.ReadWatchlist(user.Id).ContainsKey(futurePlan.Id),false,"undated plan cannot restore a played title");
 service.ImportWatchlist(user.Id,new Dictionary<Guid,DateTimeOffset?>{{futurePlan.Id,DateTimeOffset.UtcNow.AddMinutes(1)}});
 Eq(service.ReadWatchlist(user.Id).ContainsKey(futurePlan.Id),true,"newer remote plan can plan a rewatch if not dismissed");
 // 193: remote removals reconcile only imported entries, and can be re-planned.
 var remote193=Guid.NewGuid();var local193=Guid.NewGuid();var remote193Other=Guid.NewGuid();
 service.ImportWatchlist(user.Id,new Dictionary<Guid,DateTimeOffset?>{{remote193,planAt}},77);
 service.ImportWatchlist(other.Id,new Dictionary<Guid,DateTimeOffset?>{{remote193Other,planAt}},77);
 service.SetWatchlist(user.Id,local193,true);
 service.ObserveWatchlistStatus(user.Id,77,123,"on_hold");
 await service.StopAsync(default);service=New();await service.StartAsync(default);
 Eq(service.ReadWatchlistObservations(user.Id,77,DateTimeOffset.MinValue)[123].Status,"on_hold","observation survives restart");
 Eq(service.ReadWatchlistObservations(user.Id,78,DateTimeOffset.MinValue).Count,0,"observation account isolation");
 var empty193=new Dictionary<Guid,DateTimeOffset?>();var roots193=new HashSet<Guid>{remote193,local193};
 service.ImportWatchlist(user.Id,empty193,78,roots193,roots193);
 Eq(service.ReadWatchlist(user.Id).ContainsKey(remote193),true,"other account cannot remove plan");
 service.ImportWatchlist(user.Id,empty193,77,new HashSet<Guid>());
 Eq(service.ReadWatchlist(user.Id).ContainsKey(remote193),true,"unknown remote status retained");
 service.ImportWatchlist(user.Id,empty193,77,roots193,roots193);
 Eq(service.ReadWatchlist(user.Id).ContainsKey(remote193),false,"remote on hold removes imported plan");
 Eq(service.ReadWatchlist(user.Id).ContainsKey(local193),true,"local plan preserved");
 Eq(service.ReadWatchlist(other.Id).ContainsKey(remote193Other),true,"other user retained");
 service.ImportWatchlist(user.Id,new Dictionary<Guid,DateTimeOffset?>{{remote193,planAt}},77,roots193);
 Eq(service.ReadWatchlist(user.Id).ContainsKey(remote193),true,"remote re-plan allowed");


 // 206: completion offers are user-scoped, deduplicated and atomic with history.
 var promptMovie=new Movie();var manuallyMarked=new Movie();var importedMovie=new Movie();
 lib.Items.AddRange(new BaseItem[]{promptMovie,manuallyMarked,importedMovie});
 data.Toggle(user,manuallyMarked,true);
 service.ImportMal(user.Id,importedMovie,new(1,null,false,"completed"));
 Eq(service.ReadRatingOffers(user.Id).Any(x=>x.RootId==manuallyMarked.Id||x.RootId==importedMovie.Id),false,"no manual or MAL offers");
 sessions.Start(user,promptMovie,"offer-partial");sessions.Stop(user,promptMovie,"offer-partial",false,TimeSpan.TicksPerMinute*2);
 Eq(service.ReadRatingOffers(user.Id).Any(x=>x.RootId==promptMovie.Id),false,"no partial-play offer");
 sessions.Start(user,promptMovie,"offer-finish");sessions.Stop(user,promptMovie,"offer-finish",true);
 var offer=service.ReadRatingOffers(user.Id).Single(x=>x.RootId==promptMovie.Id);
 Eq(offer.TargetId,promptMovie.Id,"movie offer exact item");Eq(offer.Round,1,"movie first round");
 sessions.Stop(user,promptMovie,"offer-finish",true);
 Eq(service.ReadRatingOffers(user.Id).Single(x=>x.RootId==promptMovie.Id).Id,offer.Id,"duplicate stop does not requeue");
 Eq(service.ReadRatingOffers(other.Id).Any(x=>x.RootId==promptMovie.Id),false,"no cross-user offer");
 service.DismissRatingOffer(other.Id,promptMovie.Id,offer.Id);
 Eq(service.ReadRatingOffers(user.Id).Any(x=>x.Id==offer.Id),true,"other user cannot dismiss");
 await service.StopAsync(default);service=New();await service.StartAsync(default);
 Eq(service.ReadRatingOffers(user.Id).Single(x=>x.RootId==promptMovie.Id).Id,offer.Id,"offer survives restart");
 service.DismissRatingOffer(user.Id,promptMovie.Id,offer.Id);
 await service.StopAsync(default);service=New();await service.StartAsync(default);
 Eq(service.ReadRatingOffers(user.Id).Any(x=>x.RootId==promptMovie.Id),false,"dismissal survives restart");
 Eq(service.Read(user.Id,promptMovie)!.Count,1,"dismissal never changes viewing count");
 sessions.Start(user,promptMovie,"offer-rewatch");sessions.Stop(user,promptMovie,"offer-rewatch",true);
 var rewatchOffer=service.ReadRatingOffers(user.Id).Single(x=>x.RootId==promptMovie.Id);
 Eq(rewatchOffer.Round,2,"new round may offer rating again");Eq(rewatchOffer.Id==offer.Id,false,"new offer identity");
 service.DismissRatingOffer(user.Id,promptMovie.Id,offer.Id);
 Eq(service.ReadRatingOffers(user.Id).Any(x=>x.Id==rewatchOffer.Id),true,"old dismissal cannot erase next round");
 var show206=new Series();var season206=new Season{SeriesId=show206.Id};var season206b=new Season{SeriesId=show206.Id};
 var ep206=new Episode{SeriesId=show206.Id,SeasonId=season206.Id,ParentIndexNumber=1,IndexNumber=1,RunTimeTicks=100};
 var finale206=new Episode{SeriesId=show206.Id,SeasonId=season206b.Id,ParentIndexNumber=2,IndexNumber=1,RunTimeTicks=100};
 lib.Items.AddRange(new BaseItem[]{show206,season206,season206b,ep206,finale206});
 sessions.Start(user,finale206,"offer-finale");sessions.Progress(user,finale206,"offer-finale",79);
 Eq(service.ReadRatingOffers(user.Id).Any(x=>x.RootId==show206.Id),false,"no offer before 80 percent");
 sessions.Progress(user,finale206,"offer-finale",80);
 var offeredScopes=service.ReadRatingOffers(user.Id).Where(x=>x.RootId==show206.Id).Select(x=>x.TargetId).ToHashSet();
 Eq(offeredScopes.SetEquals(new[]{show206.Id,season206b.Id}),true,"only actual finale season and root, not inferred seasons");
 sessions.Stop(user,finale206,"offer-finale",true,80);
 Eq(service.ReadRatingOffers(user.Id).Count(x=>x.RootId==show206.Id),2,"progress and stop do not duplicate offers");
 await service.StopAsync(default);
 await BackupFixtures.Run();
 Console.WriteLine("PASS 175/176/177 backend transitions, 80% finales, inferred credit, 175 migration, user/device isolation, duplicate stops, restart, MAL, manual reset, movies and backups");
}finally{Directory.Delete(dir,true);}
sealed record Paths(string DataPath):IApplicationPaths;
sealed class Library:ILibraryManager{public List<BaseItem> Items{get;}=new();public int ReadCalls{get;private set;}public BaseItem? GetItemById(Guid id){ReadCalls++;return Items.FirstOrDefault(x=>x.Id==id);}public IReadOnlyList<BaseItem> GetItemList(InternalItemsQuery q){ReadCalls++;return q.ParentId==Guid.Empty?Items.ToArray():Items.OfType<Episode>().Where(e=>e.SeriesId==q.ParentId).Cast<BaseItem>().ToArray();}}
sealed class Users(params User[] values):IUserManager{public User? GetUserById(Guid id)=>values.FirstOrDefault(u=>u.Id==id);public IEnumerable<User> GetUsers()=>values;}
sealed class Data:IUserDataManager{public Dictionary<(Guid,Guid),UserItemData> Values{get;}=new();public event EventHandler<UserDataSaveEventArgs>? UserDataSaved;public UserItemData? GetUserData(User u,BaseItem i)=>Values.GetValueOrDefault((u.Id,i.Id));public Dictionary<Guid,UserItemData> GetUserDataBatch(IReadOnlyList<BaseItem> items,User u)=>items.Where(i=>Values.ContainsKey((u.Id,i.Id))).ToDictionary(i=>i.Id,i=>Values[(u.Id,i.Id)]);public void SaveUserData(User u,BaseItem i,UpdateUserItemDataDto dto,UserDataSaveReason reason){var d=GetUserData(u,i)??new UserItemData();d.Rating=dto.Rating;Values[(u.Id,i.Id)]=d;}public void Toggle(User u,BaseItem i,bool played){var d=new UserItemData{Played=played};Values[(u.Id,i.Id)]=d;UserDataSaved?.Invoke(this,new(){UserId=u.Id,Item=i,UserData=d,SaveReason=UserDataSaveReason.TogglePlayed});}}
sealed class Sessions:ISessionManager{
 public event EventHandler<PlaybackProgressEventArgs>? PlaybackStart;public event EventHandler<PlaybackProgressEventArgs>? PlaybackProgress;public event EventHandler<PlaybackStopEventArgs>? PlaybackStopped;
 public void Start(User u,BaseItem i,string s)=>PlaybackStart?.Invoke(this,new(){Users=new(){u},Item=i,PlaySessionId=s});
 public void Progress(User u,BaseItem i,string s,long p)=>PlaybackProgress?.Invoke(this,new(){Users=new(){u},Item=i,PlaySessionId=s,PlaybackPositionTicks=p});
 public void Stop(User u,BaseItem i,string s,bool done,long p=0)=>PlaybackStopped?.Invoke(this,new(){Users=new(){u},Item=i,PlaySessionId=s,PlayedToCompletion=done,PlaybackPositionTicks=p});
}
