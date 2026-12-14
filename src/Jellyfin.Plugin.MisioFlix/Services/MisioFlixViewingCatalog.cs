using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // The same authenticated Items API used by the rest of MisioFlix. Only IDs
    // already present in this user's history/ledger (or one requested item) are read.
    private async Task<Dictionary<Guid,JsonElement>> AuthorizedViewingRows(Uri origin,string auth,string userId,IEnumerable<Guid> ids,CancellationToken cancel)
    {
        var output=new Dictionary<Guid,JsonElement>();
        foreach(var batch in ids.Where(x=>x!=Guid.Empty).Distinct().Chunk(80)){
            cancel.ThrowIfCancellationRequested();
            var wanted=batch.ToHashSet();
            using var doc=await GetJsonAsync(origin,$"Items?UserId={Uri.EscapeDataString(userId)}&Ids={Uri.EscapeDataString(string.Join(',',batch.Select(x=>x.ToString("N"))))}&Recursive=true&IncludeItemTypes=Movie,Series,Season,Episode&CollapseBoxSetItems=false&EnableImages=false&EnableUserData=false&EnableTotalRecordCount=false&Fields=Genres&Limit={batch.Length}",auth,cancel).ConfigureAwait(false);
            var rows=Get(doc.RootElement,"Items");
            if(rows.ValueKind!=JsonValueKind.Array)throw new HttpRequestException("Invalid viewing items response");
            foreach(var row in rows.EnumerateArray())if(Guid.TryParse(Text(Get(row,"Id")),out var id)&&wanted.Contains(id))output[id]=row.Clone();
        }
        return output;
    }
    private bool? ViewingPending(Guid user,BaseItem target,MisioFlixWatchHistoryService.MalProgress remote,UnitedCapture? united=null)=>
        (united is null?_history.ReadViewingReconciliation(user,target,remote):united.Compare(_history,user,target,remote))?.reasons.Length is int n?n>0:null;
    private static bool ComparedPending(bool previous,List<bool?> comparisons,int expected)
    {
        if(comparisons.Any(x=>x==true))return true;
        return expected>0 && comparisons.Count==expected && comparisons.All(x=>x.HasValue)?false:previous;
    }
    private BaseItem[] UnitedSeasons(UnitedCapture united,string uid,Guid series)
    {
        if(Guid.Parse(uid)!=united.Profile)throw new UnauthorizedAccessException("United season scope changed");
        if(united.Seasons.TryGetValue(series,out var found))return found;
        var user=_users.GetUserById(united.Profile);
        if(user is null)throw new UnauthorizedAccessException("United user missing");
        return united.Seasons[series]=_library.GetItemList(new InternalItemsQuery(user){ParentId=series,Recursive=false,IncludeItemTypes=new[]{BaseItemKind.Season},EnableTotalRecordCount=false}).OfType<Season>().Cast<BaseItem>().ToArray();
    }
    private Season[] ViewingSeasons(string uid,Guid series)
    {
        var user=_users.GetUserById(Guid.Parse(uid));
        return user is null?Array.Empty<Season>():_library.GetItemList(new InternalItemsQuery(user){ParentId=series,Recursive=false,IncludeItemTypes=new[]{BaseItemKind.Season},EnableTotalRecordCount=false}).OfType<Season>().Where(x=>x.SeriesId==series).ToArray();
    }
    private async Task<BaseItem?> ExactMalViewingScope(Uri origin,string auth,string uid,BaseItem local,int malId,CancellationToken cancel)
    {
        if(AnimeSourceForItem(_library,local).Length==0)return null;
        if(local is Movie)return ReadNfo(local.Path,"Movie",true)?.MalId==malId?local:null;
        if(local is Season season){
            var mapped=ReadNfo(season.Path,"Season",true)?.MalId;
            return mapped is >0 && mapped==malId?season:null;
        }
        if(local is not Series || ReadNfo(local.Path,"Series",true)?.MalId!=malId)return null;
        var seasons=ViewingSeasons(uid,local.Id);
        var exact=seasons.Where(s=>ReadNfo(s.Path,"Season",true)?.MalId==malId).ToArray();
        if(exact.Length!=1)return null; // never display a multi-season root total as a single MAL anime
        var allowed=await AuthorizedViewingRows(origin,auth,uid,new[]{exact[0].Id},cancel).ConfigureAwait(false);
        return allowed.ContainsKey(exact[0].Id)?exact[0]:null;
    }
    public async Task<MisioFlixWatchHistoryService.ViewingHistory?> ReadViewingHistoryAsync(HttpRequest caller,Guid id,int? malId,bool summaryOnly,CancellationToken cancel)
    {
        var (origin,auth,uid)=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
        var allowed=await AuthorizedViewingRows(origin,auth,uid,new[]{id},cancel).ConfigureAwait(false);
        if(!allowed.ContainsKey(id)||_library.GetItemById(id) is not BaseItem item)throw new UnauthorizedAccessException();
        if(malId.HasValue){
            if(malId.Value<=0)return null;
            var scope=await ExactMalViewingScope(origin,auth,uid,item,malId.Value,cancel).ConfigureAwait(false);
            if(scope is null)return null;
            item=scope;
        }
        if(item is not (Movie or Series or Season or Episode))return null;
        return _history.ReadViewingHistory(Guid.Parse(uid),item,!summaryOnly);
    }
    public void ObserveViewingMalRating(string uid,Guid item,int malId,int score)=>_history.RecordStatisticRating(Guid.Parse(uid),item,score,true,malId);

    public sealed record PendingMalRow(Guid id,Guid scopeId,string type,string title,int malId,MisioFlixWatchHistoryService.ViewingSummary local,MisioFlixWatchHistoryService.MalProgress remote,string[] reasons);
    public sealed record PendingMalReport(PendingMalRow[] items,int count,int unknown,bool connected);
    public async Task<PendingMalReport> ReadPendingMalAsync(HttpRequest caller,bool countOnly,CancellationToken cancel, UnitedCapture? united = null, IReadOnlySet<Guid>? familyRoots=null)
    {
        var (origin,auth,uid)=united is null ? await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false) : united.Session(caller);
        var user=Guid.Parse(uid);var linked=_mal.LinkedMalAccountId(uid);
        if(linked<=0)return new(Array.Empty<PendingMalRow>(),0,0,false);
        var ids=familyRoots is null?_history.ReadViewingCandidates(user):_history.ReadViewingCandidates(user,familyRoots);
#if UNITED_ENGINE_DEVELOPMENT
        if(united?.PendingCandidates is not null)united.PendingHistoryCandidates=ids.ToArray();
#endif
        if(ids.Length==0)return new(Array.Empty<PendingMalRow>(),0,0,true);
        if(united is not null && united.Profile!=user)throw new UnauthorizedAccessException("United pending MAL profile changed");
        var allowed=united is null?await AuthorizedViewingRows(origin,auth,uid,ids,cancel).ConfigureAwait(false):ids.Distinct().Where(united.Native.ContainsKey).ToDictionary(id=>id,id=>united.Native[id]);
        var result=new List<PendingMalRow>();var unknown=0;
        void Unknown(BaseItem item){unknown++;if(united is not null){var root=item is Season s?s.SeriesId:item.Id;united.PendingUnknowns[root]=united.PendingUnknowns.GetValueOrDefault(root)+1;}}
        var seasonsByRoot=new Dictionary<Guid,Season[]>();
        var archive=united is null ? _malArchive.ReadWatchStatuses(uid) : united.Archive(_malArchive,uid);
        // Only local positive history and exact NFO mappings. No full catalogue or MAL network calls.
        foreach(var (id,row) in allowed){
            cancel.ThrowIfCancellationRequested();
            if(_library.GetItemById(id) is not BaseItem item || AnimeSourceForItem(_library,item).Length==0)continue;
            if(item is not (Movie or Season))continue;
            var type=item is Movie?"Movie":"Season";
            var mid=ReadNfo(item.Path,type,true)?.MalId;
            var editorId=id;var editorType=type;
            var title=Text(Get(row,"Name"));
            if(item is Season season){
                if(!allowed.TryGetValue(season.SeriesId,out var parentRow))continue;
                title=Text(Get(parentRow,"Name"))+" — "+title;
                if(!seasonsByRoot.TryGetValue(season.SeriesId,out var siblings))seasonsByRoot[season.SeriesId]=siblings=united is null?ViewingSeasons(uid,season.SeriesId):UnitedSeasons(united,uid,season.SeriesId).OfType<Season>().Where(x=>x.SeriesId==season.SeriesId).ToArray();
                var ambiguous=mid is >0 && siblings.Count(x=>ReadNfo(x.Path,"Season",true)?.MalId==mid)>1;
#if UNITED_ENGINE_DEVELOPMENT
                united?.PendingCandidates?.Add(new(id,season.SeriesId,type,title,mid,ambiguous));
#endif
                if(ambiguous){Unknown(item);continue;}
                // Unknown season identity stays unknown; never direct the editor to the parent.
                if(mid is not >0){Unknown(item);continue;}
            }
#if UNITED_ENGINE_DEVELOPMENT
            if(item is Movie)united?.PendingCandidates?.Add(new(id,id,type,title,mid,false));
#endif
            if(mid is not >0)continue;
            var local=united is null?_history.ReadViewingHistory(user,item,false)?.summary:united.Summary(_history,user,item);
            if(local is null||!local.localActivity)continue;
            MisioFlixWatchHistoryService.MalProgress? remote=null;
            if(archive?.MalUserId==linked){
                if(archive.Progress.TryGetValue(mid.Value,out var cached))remote=cached;
                else if(archive.Complete&&!archive.Entries.ContainsKey(mid.Value))remote=new(0,null,false,"not_in_list");
            }
            if(remote is null){Unknown(item);continue;}
            var comparison=united is null?_history.ReadViewingReconciliation(user,item,remote):united.Compare(_history,user,item,remote);
            if(comparison is null||comparison.reasons.Length==0)continue;
            result.Add(new(editorId,id,editorType,title,mid.Value,comparison.local,remote,comparison.reasons));
        }
        if(_mal.LinkedMalAccountId(uid)!=linked)throw new InvalidOperationException("MAL account changed");
        var ordered=result.OrderBy(x=>x.title,StringComparer.CurrentCultureIgnoreCase).ThenBy(x=>x.scopeId).ToArray();
        return new(countOnly?Array.Empty<PendingMalRow>():ordered,ordered.Length,unknown,true);
    }

#if UNITED_ENGINE_DEVELOPMENT
    // Fresh authorized history candidates, a new archive and new summary/
    // comparison caches. Never reuse the first-pass report or DTO pool.
    private async Task<global::MisioFlix.United.Development.PendingMalReplay> ReadUnitedPendingReplayAsync(
        HttpRequest caller,Uri origin,string auth,global::MisioFlix.United.Development.Scope scope,
        UnitedNativeFamilyShape family,CancellationToken cancel)
    {
        var uid=scope.Profile.ToString("N");var linked=_mal.LinkedMalAccountId(uid);
        var capture=new UnitedCapture{Caller=caller,Authenticated=(origin,auth,uid),Profile=scope.Profile,
            PendingCandidates=new(),PendingHistoryCandidates=Array.Empty<Guid>()};
        var ids=linked>0?_history.ReadViewingCandidates(scope.Profile):Array.Empty<Guid>();
        if(ids.Length>250000)throw new IOException("United final pending MAL candidate budget exceeded");
        if(linked>0)
        {
            // The authorized projection's root/season set has independently
            // replayed listing/family evidence. Exclude other native items.
            var wanted=ids.Where(id=>family.Roots.ContainsKey(id)||family.Seasons.ContainsKey(id)).ToArray();
            capture.Native=await AuthorizedViewingRows(origin,auth,uid,wanted,cancel).ConfigureAwait(false);
            capture.UseArchive(_malArchive.ReadWatchStatuses(uid,observeUnitedSource:true));
        }
        var report=await ReadPendingMalAsync(caller,false,cancel,capture).ConfigureAwait(false);
        if(_mal.LinkedMalAccountId(uid)!=linked||!ids.ToHashSet().SetEquals(capture.PendingHistoryCandidates!))
            throw new IOException("United final pending MAL candidates changed");
        return global::MisioFlix.United.Development.EngineStore.CapturePendingReplay(scope,linked,
            new(capture.PendingCandidates!,capture.PendingUnknowns,capture.PendingHistoryCandidates),
            JsonSerializer.SerializeToElement(report,new JsonSerializerOptions(JsonSerializerDefaults.Web)),cancel,
            linked>0?capture.Archive(_malArchive,uid)?.ConsumedArchive:null,
            MisioFlixWatchHistoryService.ObserveStoredPendingCandidates);
    }
#endif

    public sealed record ViewingStatisticActivity(string label,double seconds);
    public sealed record ViewingStatisticGenre(string name,double seconds);
    public sealed record ViewingStatisticReport(DateTimeOffset startedAt,double seconds,int movies,int episodes,int seasons,int series,int anime,int rewatches,int rated,double? average,ViewingStatisticActivity[] activity,ViewingStatisticGenre[] genres);
    public async Task<ViewingStatisticReport> ReadViewingStatisticsAsync(HttpRequest caller,string period,string kind,CancellationToken cancel)
    {
        if(period is not ("month" or "year" or "all") || kind is not ("all" or "movie" or "series" or "anime"))throw new ArgumentException("Invalid statistics filter");
        var (origin,auth,uid)=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
        var snapshot=_history.ReadStatistics(Guid.Parse(uid));var today=DateTimeOffset.Now.Date;
        var since=period=="month"?new DateTime(today.Year,today.Month,1):period=="year"?new DateTime(today.Year,1,1):DateTime.MinValue;
        bool InPeriod(DateTimeOffset at)=>at.ToLocalTime().Date>=since && at>=snapshot.StartedAt;
        var durations=snapshot.Durations.Where(x=>DateTime.TryParseExact(x.Day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day)&&day>=since).ToArray();
        var completions=snapshot.Completions.Where(x=>InPeriod(x.At)).ToArray();
        var ratings=snapshot.Ratings.Where(x=>InPeriod(x.At)).ToArray();
        var ids=durations.Select(x=>x.Item).Concat(completions.Select(x=>x.Item)).Concat(ratings.Select(x=>x.Item));
        var allowed=await AuthorizedViewingRows(origin,auth,uid,ids,cancel).ConfigureAwait(false);
        var metadata=new Dictionary<Guid,(bool Anime,bool Movie,string[] Genres)>();
        var rootClassification=new Dictionary<Guid,bool>();
        foreach(var (id,row) in allowed){
            cancel.ThrowIfCancellationRequested();
            if(_library.GetItemById(id) is not BaseItem item)continue;
            var rootId=item switch{Episode ep=>ep.SeriesId,Season s=>s.SeriesId,_=>id};
            var root=rootId==id?item:_library.GetItemById(rootId)??item;
            if(!rootClassification.TryGetValue(rootId,out var isAnime))rootClassification[rootId]=isAnime=AnimeSourceForItem(_library,root).Length!=0;
            var genres=Get(row,"Genres");
            metadata[id]=(isAnime,item is Movie,genres.ValueKind==JsonValueKind.Array?genres.EnumerateArray().Select(Text).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray():Array.Empty<string>());
        }
        bool Matches(Guid id)=>metadata.TryGetValue(id,out var m)&&(kind=="all" || (kind=="anime"?m.Anime:!m.Anime && (kind=="movie"?m.Movie:!m.Movie)));
        var times=durations.Where(x=>Matches(x.Item)).ToArray();var done=completions.Where(x=>Matches(x.Item)).ToArray();
        // Each rating is an explicit confirmed save since activation; use latest
        // value per local item or MAL ID within the chosen period, never old imports.
        var scores=ratings.Where(x=>Matches(x.Item)).GroupBy(x=>x.Mal&&x.MalId.HasValue?"mal:"+x.MalId.Value:"item:"+x.Item.ToString("N")).Select(g=>g.OrderByDescending(x=>x.At).First().Score).Where(x=>x>0).ToArray();
        string Bucket(string day)=>period=="month"?day:day[..7];
        var activity=times.GroupBy(x=>Bucket(x.Day)).ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Seconds));
        // Include zero-activity dates in the current month/year so the graph does not compress gaps.
        if(period=="month")for(var day=since;day<=today;day=day.AddDays(1))activity.TryAdd(day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),0);
        if(period=="year")for(var day=since;day<=today;day=day.AddMonths(1))activity.TryAdd(day.ToString("yyyy-MM",CultureInfo.InvariantCulture),0);
        var genresByTime=times.SelectMany(x=>metadata[x.Item].Genres.Select(g=>(Name:g,x.Seconds))).GroupBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).Select(g=>new ViewingStatisticGenre(g.Key,g.Sum(x=>x.Seconds))).OrderByDescending(x=>x.seconds).ThenBy(x=>x.name).Take(12).ToArray();
        int Count(string type)=>done.Count(x=>x.Kind==type);
        // Anime = credited anime seasons or anime films; do not count a series and its final season twice.
        var anime=done.Count(x=>metadata[x.Item].Anime && (x.Kind is "movie" or "season"));
        var rewatch=done.Count(x=>x.Rewatch&&(x.Kind=="movie" || (metadata[x.Item].Anime?x.Kind=="season":x.Kind=="series")));
        return new(snapshot.StartedAt,times.Sum(x=>x.Seconds),Count("movie"),Count("episode"),Count("season"),done.Count(x=>x.Kind=="series"&&!metadata[x.Item].Anime),anime,rewatch,scores.Length,scores.Length>0?scores.Average():null,activity.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>new ViewingStatisticActivity(x.Key,x.Value)).ToArray(),genresByTime);
    }
}
