using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Retire only community ratings. Keep the saved carousel identity and all other rules.
    private static JsonElement NormalizeCustomCarousel(JsonElement definition)
    {
        if(definition.ValueKind!=JsonValueKind.Object)return definition;
        var oldSort=definition.TryGetProperty("sort",out var sort)&&sort.ValueKind==JsonValueKind.String&&sort.GetString()=="community";
        var oldRange=definition.TryGetProperty("ranges",out var ranges)&&ranges.ValueKind==JsonValueKind.Object&&ranges.TryGetProperty("community_rating",out _);
        if(!oldSort&&!oldRange)return definition;
        var node=System.Text.Json.Nodes.JsonNode.Parse(definition.GetRawText())!.AsObject();
        if(oldSort)node["sort"]="latest";
        if(oldRange)node["ranges"]!.AsObject().Remove("community_rating");
        return JsonSerializer.SerializeToElement(node);
    }

    // Definitions are inert data, stored in the same authenticated per-user file.
    private static HashSet<string> ValidateCustomCarousels(JsonElement[] definitions)
    {
        if(definitions.Length>100)throw new ArgumentException("Limit 100 własnych karuzel");
        var keys=new HashSet<string>(StringComparer.Ordinal);
        foreach(var d in definitions){
            if(d.ValueKind!=JsonValueKind.Object || d.GetRawText().Length>12000 ||
                !d.TryGetProperty("key",out var k) || k.ValueKind!=JsonValueKind.String ||
                k.GetString() is not string key || !key.StartsWith("custom:",StringComparison.Ordinal) ||
                !Guid.TryParseExact(key[7..],"N",out var id) || key!="custom:"+id.ToString("N") || !keys.Add(key) ||
                !d.TryGetProperty("name",out var n) || n.ValueKind!=JsonValueKind.String ||
                string.IsNullOrWhiteSpace(n.GetString()) || n.GetString()!.Length>100)
                throw new ArgumentException("Nieprawidłowa definicja karuzeli");
            static void Invalid()=>throw new ArgumentException("Nieprawidłowe warunki karuzeli");
            void EnumValue(string field,params string[] allowed){
                if(d.TryGetProperty(field,out var enumValue)&&(enumValue.ValueKind!=JsonValueKind.String||!allowed.Contains(enumValue.GetString(),StringComparer.Ordinal)))Invalid();
            }
            void StringArray(JsonElement arrayValue,int max,bool guid=false){
                if(arrayValue.ValueKind!=JsonValueKind.Array||arrayValue.GetArrayLength()>max)Invalid();
                foreach(var x in arrayValue.EnumerateArray())if(x.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(x.GetString())||x.GetString()!.Length>1024||guid&&!Guid.TryParseExact(x.GetString(),"N",out _))Invalid();
            }
            EnumValue("kind","all","movie","series","anime");
            if(d.TryGetProperty("kinds",out var kinds)){
                StringArray(kinds,3);
                var selected=new HashSet<string>(StringComparer.Ordinal);
                foreach(var kind in kinds.EnumerateArray()){
                    var value=kind.GetString();
                    if(value is not ("movie" or "series" or "anime")||!selected.Add(value))Invalid();
                }
                if(selected.Count==0)Invalid();
            }
            EnumValue("status","all","unwatched","started","completed","rewatch");
            EnumValue("audio","all","pl","other","both");EnumValue("subtitles","all","pl","other","both");
            EnumValue("planned","all","yes","no");EnumValue("favorite","all","yes","no");EnumValue("pending","all","yes");
            EnumValue("episodeScope","series","season");
            EnumValue("sort","random","latest","recent","oldest-played","finish","rating-high","rating-low","shortest","rewatches","year-new","year-old","alpha");
            foreach(var field in new[]{"dateFrom","dateTo"})if(d.TryGetProperty(field,out var date)&&(date.ValueKind!=JsonValueKind.String||(!string.IsNullOrEmpty(date.GetString())&&!DateOnly.TryParseExact(date.GetString(),"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out _))))Invalid();
            foreach(var field in new[]{"hidden","unrated"})if(d.TryGetProperty(field,out var v)&&v.ValueKind is not (JsonValueKind.True or JsonValueKind.False))Invalid();
            if(d.TryGetProperty("libraries",out var libs))StringArray(libs,256,true);
            if(d.TryGetProperty("genres",out var genres)){
                if(genres.ValueKind!=JsonValueKind.Object)Invalid();
                foreach(var g in genres.EnumerateObject()){if(g.Name is not ("and" or "or" or "not"))Invalid();StringArray(g.Value,64);}
            }
            if(d.TryGetProperty("ranges",out var ranges)){
                if(ranges.ValueKind!=JsonValueKind.Object)Invalid();
                foreach(var range in ranges.EnumerateObject()){
                    if(range.Name is not ("year" or "episode_count" or "season_count" or "duration_minutes" or "rating" or "completed_count" or "rewatches" or "days")||range.Value.ValueKind!=JsonValueKind.Array||range.Value.GetArrayLength()!=2)Invalid();
                    double? Bound(JsonElement value){if(value.ValueKind==JsonValueKind.Null)return null;if(value.ValueKind!=JsonValueKind.Number||!value.TryGetDouble(out var x)||!double.IsFinite(x)||x<0||x>10000000||(range.Name is "rating")&&x>10)throw new ArgumentException("Nieprawidłowy zakres");return x;}
                    var a=Bound(range.Value[0]);var b=Bound(range.Value[1]);if(a.HasValue&&b.HasValue&&a.Value>b.Value)Invalid();
                }
            }
        }
        return keys;
    }

    // Finish sorting needs neither the search catalog nor NFO/MAL ratings,
    // seasons, plots or the watchlist. Use the same authenticated Items scope
    // and the same native/local round precedence as the full facts endpoint.
    public async Task<object> ReadFinishFactsAsync(HttpRequest caller, CancellationToken cancel)
    {
        var (origin, auth, uid) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var user = Guid.Parse(uid);
        var result = new List<object>();
        var seen = new HashSet<Guid>();
        var start = 0;
        const int pageSize = 400;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var path = $"Items?UserId={Uri.EscapeDataString(uid)}" +
                "&Recursive=true&IncludeItemTypes=Series&Fields=ChildCount,RecursiveItemCount" +
                "&EnableUserData=true&EnableImages=false&EnableTotalRecordCount=false" +
                $"&SortBy=SortName&SortOrder=Ascending&StartIndex={start}&Limit={pageSize}";
            using var doc = await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false);
            var rows = Get(doc.RootElement, "Items");
            if (rows.ValueKind != JsonValueKind.Array)
                throw new System.Net.Http.HttpRequestException("Invalid finish facts page");
            var received = rows.GetArrayLength();
            if (received == 0) break;
            var before = seen.Count;
            foreach (var row in rows.EnumerateArray())
            {
                cancel.ThrowIfCancellationRequested();
                if (!Guid.TryParse(Text(Get(row, "Id")), out var id) || !seen.Add(id) ||
                    Text(Get(row, "Type")) != "Series" || _library.GetItemById(id) is not Series item) continue;
                var state = WatchStatus(row);
                var remaining = NonnegativeInt(Get(Get(row, "UserData"), "UnplayedItemCount"));
                var history = _history.ReadViewingHistory(user, item, false)?.summary;
                if (history is not null)
                {
                    state = history.state;
                    remaining = history.total > 0 ? Math.Max(0, history.total - history.watched) : null;
                }
                // Match customFinish: only started series with a known positive remainder.
                if (state != "started" || remaining is not > 0) continue;
                var lastPlayed = Text(Get(Get(row, "UserData"), "LastPlayedDate"));
                if (_history.ReadRootHistory(user, item)?.LastPlayed is DateTimeOffset played)
                    lastPlayed = played.ToString("O");
                result.Add(new { id = id.ToString("N"), type = "Series", watch_status = state, remaining, last_played = lastPlayed });
            }
            if (seen.Count == before)
                throw new System.Net.Http.HttpRequestException("Finish facts pagination did not advance");
            start = checked(start + received);
        }
        return new { items = result };
    }

    public async Task<object> ReadCarouselFactsAsync(HttpRequest caller,CancellationToken cancel,CatalogResponse? unitedCatalog=null, UnitedCapture? united=null, IReadOnlyDictionary<Guid,DateTimeOffset>? sharedWatchlist=null, IReadOnlyDictionary<Guid,MisioFlixWatchHistoryService.RootHistory>? sharedHistoryRoots=null)
    {
        var (_,_,uid)=united is null ? await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false) : united.Session(caller);
        var user=Guid.Parse(uid);
        // One authenticated catalog read, shared by every custom rail and finish sort.
        var catalog=unitedCatalog??throw new InvalidOperationException("United required for carousel facts");
        var malArchive=united is null ? _malArchive.ReadWatchStatuses(uid) : united.Archive(_malArchive,uid);var linked=_mal.LinkedMalAccountId(uid);
        foreach(var row in catalog.items){
            cancel.ThrowIfCancellationRequested();
            if(!Guid.TryParse(row.id,out var id) || (united is null?_library.GetItemById(id):united.DecorationItem(_library,id)) is not BaseItem item)continue;
            if(item is not (Movie or Series or Season))continue;
            if(row.anime){
                // Match the MAL identity used by the existing root poster. Unknown is not an unrated title.
                var mid=row.mal_id;
                int? score=null;
                if(mid is >0){
                    if(malArchive is not null&&(linked<=0||malArchive.MalUserId==linked)){
                        if(malArchive.Scores.TryGetValue(mid.Value,out var archived))score=archived;
                        else if(malArchive.Complete&&!malArchive.Entries.ContainsKey(mid.Value))score=0;
                    }
                }
                row.rating=score is >0?score:null;row.rating_known=score.HasValue;
            }
            var history=united is null?_history.ReadViewingHistory(user,item,false)?.summary:united.Summary(_history,user,item);
            if(history is not null){
                row.watch_status=history.state;
                row.completed_count=history.count;
                row.cycle=history.cycle;
                if(item is Series or Season){
                    row.episode_count??=history.total>0?history.total:null;
                    row.remaining=history.total>0?Math.Max(0,history.total-history.watched):null;
                }
            }
            else if(row.watch_status=="unwatched")row.completed_count=0;
            var root=sharedHistoryRoots is null?_history.ReadRootHistory(user,item):sharedHistoryRoots.GetValueOrDefault(id);
            if(root?.LastPlayed is DateTimeOffset played)row.last_played=played.ToString("O");
            if(item is Movie)row.remaining=null;
        }
        // Do not send search plots, paths or unrelated catalog fields in the facts response.
        if(_mal.LinkedMalAccountId(uid)!=linked)throw new InvalidOperationException("MAL account changed");
        var allowedIds=catalog.items.Select(x=>Guid.TryParse(x.id,out var id)?id:Guid.Empty).ToHashSet();
        return new { items=catalog.items.Select(x=>new { x.id,x.type,x.title,x.year,x.parent_series_id,x.episode_count,x.season_count,x.rating,x.rating_known,x.duration_minutes,x.favorite,x.last_played,x.remaining,x.completed_count,x.cycle,x.watch_status }), planned=(sharedWatchlist??_history.ReadWatchlist(user)).Keys.Where(allowedIds.Contains).Select(x=>x.ToString("N")).ToArray() };
    }
}
