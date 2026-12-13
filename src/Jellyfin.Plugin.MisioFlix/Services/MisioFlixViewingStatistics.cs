using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;
using User = Jellyfin.Database.Implementations.Entities.User;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixWatchHistoryService
{
    public sealed record ViewingEpisode(Guid id, Guid seasonId, int number, string state, DateTimeOffset? started, DateTimeOffset? completed, bool inferred, int? seasonNumber = null);
    public sealed record ViewingRound(int number, int watched, int total, string state, DateTimeOffset? started, DateTimeOffset? completed, ViewingEpisode[] episodes);
    public sealed record ViewingSummary(string state, int count, int round, int watched, int total, bool localActivity, int cycle);
    public sealed record ViewingHistory(ViewingSummary summary, ViewingRound[] rounds, bool incompleteHistory);

    private static bool RealCompletion(string action) => action is "complete" or "next" or "season-finale-80" or "series-finale-80";
    private static bool ScopeMatches(BaseItem scope, Guid id, Entry e) => scope is Season ? e.Season == scope.Id : scope is Movie or Episode ? id == scope.Id : true;
    // These are stored snapshots, not reconstructed rounds from the MAL count.
    // Imported or native seed dates are not dates of actual viewing.
    public ViewingHistory? ReadViewingHistory(Guid userId, BaseItem scope, bool details = true)
    {
        lock (_gate)
        {
            if (!Db.TryGetValue(userId, out var titles) || !titles.TryGetValue(Root(scope), out var title) || title.Rounds.Count == 0) return null;
            var current = title.Rounds[^1];
            var entries = current.Items.Where(k => ScopeMatches(scope,k.Key,k.Value)).ToArray();
            if (entries.Length == 0) return null;
            var count = scope is Season ? title.SeasonCounts.GetValueOrDefault(scope.Id) : scope is Movie or Episode ? entries[0].Value.Count : title.Count;
            var watched = entries.Count(k => k.Value.State == "watched");
            var state = watched == entries.Length ? "watched" : entries.Any(k => k.Value.State != "unwatched") ? "started" : "unwatched";
            var ids = entries.Select(k => k.Key).ToHashSet();
            var activity = title.Changes.Any(c => ids.Contains(c.Item) && c.Action != "mal-import") || entries.Any(k => k.Value.LastStarted.HasValue);
            // Count is the existing completed-viewings counter, including known imported baselines.
            // A rewatch label for this season uses its own completed count, not the series round number.
            var credited=scope is Season ? current.CreditedSeasons.Contains(scope.Id) : scope is Movie or Episode ? entries[0].Value.Credited : current.Completed.HasValue;
            var cycle=Math.Max(1,count+(credited?0:1));
            var summary = new ViewingSummary(state,count,current.Number,watched,entries.Length,activity,cycle);
            if (!details) return new(summary,Array.Empty<ViewingRound>(),false);
            var user = _users.GetUserById(userId);
            if (user is null) return null;
            // Only reveal episode identifiers the current Jellyfin user may still access.
            var leaves=scope is Movie ? new[]{scope} : Leaves(user,scope);
            var allowed = leaves.Select(x=>x.Id).ToHashSet();
            var seasonNumbers=leaves.OfType<Episode>().GroupBy(e=>e.SeasonId).ToDictionary(g=>g.Key,g=>g.First().ParentIndexNumber);
            if (scope is Episode) allowed.IntersectWith(new[]{scope.Id});
            var rounds = new List<ViewingRound>();
            var changesByRound = title.Changes.ToLookup(c=>c.Round);
            foreach(var r in title.Rounds.AsEnumerable().Reverse())
            {
                var relevant = r.Items.Where(k=>allowed.Contains(k.Key)&&ScopeMatches(scope,k.Key,k.Value)).ToArray();
                if(relevant.Length==0)continue;
                var changes = changesByRound[r.Number].ToLookup(c=>c.Item);
                var episodes = relevant.OrderBy(k=>seasonNumbers.GetValueOrDefault(k.Value.Season)??int.MaxValue).ThenBy(k=>k.Value.Season).ThenBy(k=>k.Value.Number).ThenBy(k=>k.Key).Select(k=>{
                    var events=changes[k.Key].ToArray();
                    var first=events.Where(c=>c.Action=="start").Select(c=>(DateTimeOffset?)c.At).Min();
                    var completion=events.Where(c=>RealCompletion(c.Action)).Select(c=>(DateTimeOffset?)c.At).Max();
                    var inferred=events.Any(c=>c.Action is "finale-inferred" or "finale-inferred-175") && !completion.HasValue;
                    return new ViewingEpisode(k.Key,k.Value.Season,k.Value.Number,k.Value.State,first,completion,inferred,seasonNumbers.GetValueOrDefault(k.Value.Season));
                }).ToArray();
                var n=episodes.Count(e=>e.state=="watched");
                var rs=n==episodes.Length?"watched":episodes.Any(e=>e.state!="unwatched")?"started":"unwatched";
                // A completion date is shown only when the round has real completion evidence;
                // for a season, the date is its recorded final completion, not the series date.
                var completed=rs=="watched"&&episodes.All(e=>e.completed.HasValue||e.inferred)
                    ? episodes.Select(e=>e.completed).Max():null;
                rounds.Add(new(r.Number,n,episodes.Length,rs,episodes.Select(e=>e.started).Min(),completed,episodes));
            }
            // Some counts are imported from MAL/native status and have no corresponding detailed round.
            var incomplete=count>rounds.Count(r=>r.state=="watched") || rounds.Any(r=>r.state=="watched"&&!r.completed.HasValue);
            return new(summary,rounds.ToArray(),incomplete);
        }
    }

#if UNITED_ENGINE_DEVELOPMENT
    internal static global::MisioFlix.United.Development.ViewingSummaryInput? ObserveViewingSummary(ViewingSummary? value)
        =>value is null?null:new(value.state,value.count,value.round,value.watched,value.total,value.localActivity,value.cycle);
    internal static global::MisioFlix.United.Development.SearchWatchInput? ObserveSearchSummary(SearchSummary? value)
        =>value is null?null:new(value.State,value.Count,value.Round,value.HasLocalActivity,value.MalPending,value.MalStatus);
    // Read one durable title per root under the preparation transaction. No
    // live cache locks, native queries, history repair or remote calls.
    // Pure durable-source traversal: no cache, library query or history repair.
    internal static IReadOnlyCollection<Guid> ObserveStoredPendingCandidates(Guid root,string json)
    {
        var title=JsonSerializer.Deserialize<Title>(json)??throw new IOException("Invalid stored pending MAL history");
        if(root==Guid.Empty)throw new IOException("Invalid stored pending MAL root");
        var latest=title.Rounds.LastOrDefault();
        if(latest is null||(!title.Changes.Any(c=>c.Action!="mal-import")&&!title.Rounds.Any(r=>r.LastPlayback.HasValue)))return Array.Empty<Guid>();
        var candidates=new HashSet<Guid>{root};
        foreach(var e in latest.Items.Values)
            if(e.Season!=Guid.Empty)candidates.Add(e.Season);
        return candidates.ToArray();
    }
    internal static IReadOnlyDictionary<Guid,global::MisioFlix.United.Development.StoredViewingInput> ObserveStoredViewing(
        Guid root,string json,IReadOnlyCollection<global::MisioFlix.United.Development.ViewingScopeInput> scopes)
    {
        var title=JsonSerializer.Deserialize<Title>(json)??throw new IOException("Invalid stored viewing history");
        var result=new Dictionary<Guid,global::MisioFlix.United.Development.StoredViewingInput>();
        var summaries=title.SearchSummaries??BuildSearchSummaries(title,root);
        var current=title.Rounds.LastOrDefault();
        var seasons=current?.Items.ToLookup(x=>x.Value.Season);
        var activity=title.Changes.Where(x=>x.Action!="mal-import").Select(x=>x.Item).ToHashSet();
        foreach(var scope in scopes)
        {
            var entries=current is null?Array.Empty<KeyValuePair<Guid,Entry>>():scope.Type=="Season"?seasons![scope.Id].ToArray():
                scope.Type=="Movie"?current.Items.Where(x=>x.Key==scope.Id).ToArray():current.Items.ToArray();
            global::MisioFlix.United.Development.ViewingSummaryInput? viewing=null;
            if(current is not null&&entries.Length>0)
            {
                int watched=entries.Count(x=>x.Value.State=="watched");
                var state=watched==entries.Length?"watched":entries.Any(x=>x.Value.State!="unwatched")?"started":"unwatched";
                var count=scope.Type=="Season"?title.SeasonCounts.GetValueOrDefault(scope.Id):scope.Type=="Movie"?entries[0].Value.Count:title.Count;
                var credited=scope.Type=="Season"?current.CreditedSeasons.Contains(scope.Id):scope.Type=="Movie"?entries[0].Value.Credited:current.Completed.HasValue;
                viewing=new(state,count,current.Number,watched,entries.Length,
                    entries.Any(x=>activity.Contains(x.Key)||x.Value.LastStarted.HasValue),Math.Max(1,count+(credited?0:1)));
            }
            var search=ObserveSearchSummary(summaries.GetValueOrDefault(scope.Id));
            result.Add(scope.Id,new(viewing,search,entries.Select(x=>new global::MisioFlix.United.Development.ViewingEntryInput(
                x.Value.Season,x.Value.Number,x.Value.Count,x.Value.State)).ToArray()));
        }
        return result;
    }
#endif

    // Only persisted local activity is a candidate for reconciliation; never scan all titles on Home.
    public Guid[] ReadViewingCandidates(Guid userId,IReadOnlySet<Guid>? roots=null)
    {
        lock(_gate)
        {
            if(!Db.TryGetValue(userId,out var titles))return Array.Empty<Guid>();
            IEnumerable<KeyValuePair<Guid,Title>> candidates=roots is null?titles:roots.Where(titles.ContainsKey).Select(id=>new KeyValuePair<Guid,Title>(id,titles[id]));
            return candidates.SelectMany(pair=>{
                var t=pair.Value;
                if(t.Rounds.Count==0 || !t.Changes.Any(c=>c.Action!="mal-import")&&!t.Rounds.Any(r=>r.LastPlayback.HasValue))return Array.Empty<Guid>();
                return new[]{pair.Key}.Concat(t.Rounds[^1].Items.Values.Select(e=>e.Season).Where(id=>id!=Guid.Empty)).Distinct().ToArray();
            }).Distinct().ToArray();
        }
    }

    public sealed record ViewingReconciliation(ViewingSummary local, MalProgress remote, string[] reasons);
    // Compare the current, scoped local snapshot with a verified cached MAL entry.
    // Do not infer watched time or modify either data source. Remote-ahead is not a request to erase MAL.
    public ViewingReconciliation? ReadViewingReconciliation(Guid userId, BaseItem scope, MalProgress remote)
    {
        lock(_gate){
            var local=ReadViewingHistory(userId,scope,false)?.summary;
            if(local is null || !local.localActivity)return null;
            var title=Db[userId][Root(scope)];var round=title.Rounds[^1];
            var entries=round.Items.Where(k=>ScopeMatches(scope,k.Key,k.Value)).Select(k=>k.Value).ToArray();
            var reasons=CompareViewingProgress(local,remote,entries);
            return new(local,remote,reasons);
        }
    }
    internal static string[] CompareViewingProgress(ViewingSummary local, MalProgress remote, IEnumerable<Entry> entries)
    {
        if(!local.localActivity)return Array.Empty<string>();
        var reasons=new List<string>();
        if(remote.Status=="not_in_list" && (local.state!="unwatched"||local.count>0))reasons.Add("Brak wpisu w MAL");
        if(local.count>remote.Count)reasons.Add(local.count>1?"Ukończono ponowne oglądanie":"Ukończono oglądanie");
        if(local.state=="watched" && local.count>=remote.Count && remote.Status!="completed" && !remote.Rewatching)reasons.Add("Status ukończenia");
        if(local.state=="started" && local.count==0 && remote.Status=="plan_to_watch")reasons.Add("Rozpoczęto oglądanie");
        // MAL's episode counter is ordinal; the local summary is a count. Keep the
        // existing per-episode mismatch rule for out-of-order viewing as well.
        var partial=remote.Rewatching||remote.Status is "watching" or "on_hold" or "dropped";
        var nextRound=local.count>=remote.Count;
        if(local.state!="unwatched" && nextRound){
            if(remote.Episodes is int n && (partial||local.count==0||local.state=="watched") && local.watched>n)
                reasons.Add("Rozbieżność liczby odcinków");
            if(entries.Any(e=>e.State=="watched" && e.Count>remote.Count && !(e.Season!=Guid.Empty && e.Count==remote.Count+1 && e.Number>0 && remote.Episodes>=e.Number && partial)) && !reasons.Contains("Rozbieżność liczby odcinków") && local.count<=remote.Count)
                reasons.Add(local.count>0?"Postęp ponownego oglądania":"Rozbieżność liczby odcinków");
        }
        return reasons.Distinct().ToArray();
    }

    // Separate ledger starts on first activation of this build. No Playback Reporting,
    // historical duration, MAL import, native Played flag or resume position is converted into seconds.
    public sealed class StatisticsLedger
    {
        public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
        public Dictionary<Guid,UserStatistics> Users { get; set; } = new();
    }
    public sealed class UserStatistics
    {
        public Dictionary<string,Dictionary<Guid,double>> Days { get; set; } = new();
        public Dictionary<string,StatisticCompletion> Completions { get; set; } = new();
        public List<StatisticRating> Ratings { get; set; } = new();
    }
    public sealed record StatisticCompletion(Guid Item, string Kind, int Round, bool Rewatch, DateTimeOffset At);
    public sealed record StatisticRating(Guid Item, int Score, DateTimeOffset At, bool Mal, int? MalId = null);
    public sealed record StatisticDuration(string Day, Guid Item, double Seconds);
    public sealed record StatisticSnapshot(DateTimeOffset StartedAt,StatisticDuration[] Durations,StatisticCompletion[] Completions,StatisticRating[] Ratings);
    private StatisticsLedger? _statistics;
    private bool _statisticsDirty;
    private long _lastStatisticsFlush;
    private string StatisticsPath => Path.Combine(Path.GetDirectoryName(_path)!,"viewing-statistics.json");
    private readonly Dictionary<(Guid User,string Session,Guid Item),StatisticPoint> _statActive=new();
    private sealed record StatisticPoint(long Clock,long? Position,DateTimeOffset At,bool Paused);
    private static readonly System.Reflection.PropertyInfo? PausedProperty=typeof(PlaybackProgressEventArgs).GetProperty("IsPaused");
    private StatisticsLedger Statistics
    {
        get
        {
            if(_statistics is not null)return _statistics;
            var db=SourceDb;db.ImportSource("statistics",()=>{
                var old=File.Exists(StatisticsPath)?JsonSerializer.Deserialize<StatisticsLedger>(File.ReadAllText(StatisticsPath))??throw new IOException("Invalid viewing statistics"):new StatisticsLedger();
                return old.Users.Select(x=>UnitedCatalogStore.Source(x.Key,"state",x.Value)).Append(new UnitedCatalogStore.SourceRow("","started",JsonSerializer.Serialize(old.StartedAt)));
            });
            var records=db.ReadSource("statistics");_statistics=new(){StartedAt=UnitedCatalogStore.ReadSourceValue<DateTimeOffset>(records.Single(x=>x.Owner=="")),Users=records.Where(x=>x.Owner!="").ToDictionary(x=>Guid.Parse(x.Owner),UnitedCatalogStore.ReadSourceValue<UserStatistics>)};
            return _statistics;
        }
    }
    private UserStatistics StatisticsFor(Guid uid)
    {
        if(!Statistics.Users.TryGetValue(uid,out var data))Statistics.Users[uid]=data=new();
        return data;
    }
    private void FlushStatistics()
    {
        if(!_statisticsDirty||_statistics is null)return;
        SourceDb.WriteSource("statistics",_statistics.Users.Select(x=>UnitedCatalogStore.Source(x.Key,"state",x.Value)));
        _statisticsDirty=false;_lastStatisticsFlush=Stopwatch.GetTimestamp();
    }
    // Conservative observed time. A forward seek, backward seek, long reporting gap,
    // unchanged position, pause or initial resume contributes no unverified time.
    // At most the smaller of media advance and elapsed monotonic time is counted.
    internal static double ObservedSeconds(long? before,long? after,double elapsed,bool wasPaused)
    {
        if(wasPaused || before is null || after is null || before<0 || after<=before || !double.IsFinite(elapsed) || elapsed<=0 || elapsed>90)return 0;
        var delta=((double)after.Value-before.Value)/TimeSpan.TicksPerSecond;
        if(delta>elapsed+2)return 0;
        return Math.Min(delta,elapsed);
    }
    private void ObserveStatistics(PlaybackProgressEventArgs e,bool start,bool stop)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true || e.Item is not (Movie or Episode) || e.Users is null)return;
        var session=Session(e);if(string.IsNullOrWhiteSpace(session))return;
        var at=DateTimeOffset.UtcNow;var clock=Stopwatch.GetTimestamp();
        var point=new StatisticPoint(clock,e.PlaybackPositionTicks,at,PausedProperty?.GetValue(e) is true);
        lock(_gate){
            _=Statistics;
            foreach(var stale in _statActive.Where(x=>x.Value.At<at.AddMinutes(-3)).Select(x=>x.Key).ToArray())_statActive.Remove(stale);
            foreach(var user in e.Users.Where(u=>u.Id!=Guid.Empty)){
                var key=(user.Id,session,e.Item.Id);
                if(!start && _closed.ContainsKey(key)){_statActive.Remove(key);continue;}
                if(!start && _statActive.TryGetValue(key,out var previous)){
                    var seconds=ObservedSeconds(previous.Position,point.Position,(clock-previous.Clock)/(double)Stopwatch.Frequency,previous.Paused);
                    if(seconds>0){
                        var data=StatisticsFor(user.Id);
                        // Split an observed interval across local calendar midnight instead of
                        // attributing an entire late-night callback to the next day.
                        var end=at.ToLocalTime();var begin=at.AddSeconds(-seconds).ToLocalTime();
                        while(begin.Date<end.Date){
                            var midnight=begin.Date.AddDays(1);
                            var boundary=new DateTimeOffset(midnight,TimeZoneInfo.Local.GetUtcOffset(midnight));
                            var part=Math.Min(seconds,Math.Max(0,(boundary-begin).TotalSeconds));
                            AddDuration(data,begin.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),e.Item.Id,part);
                            seconds-=part;begin=boundary;
                        }
                        AddDuration(data,end.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),e.Item.Id,seconds);
                    }
                }
                if(stop)_statActive.Remove(key);else _statActive[key]=point;
            }
            if(stop||_lastStatisticsFlush==0||(clock-_lastStatisticsFlush)/(double)Stopwatch.Frequency>=30)FlushStatistics();
        }
    }
    private void AddDuration(UserStatistics data,string day,Guid id,double seconds)
    {
        if(seconds<=0)return;
        if(!data.Days.TryGetValue(day,out var entries))data.Days[day]=entries=new();
        entries[id]=entries.GetValueOrDefault(id)+seconds;_statisticsDirty=true;
    }
    private void RecordStatisticsCompletion(Guid uid,BaseItem item,Title title,Round round,DateTimeOffset at,bool wasWatched,bool rootWasCompleted,bool seasonWasCredited)
    {
        // Called only after real playback-driven history credit has been saved.
        // Never count inferred sibling episodes, manual toggles, migration or MAL imports.
        Safe(()=>{
            var ledger=Statistics;
            if(!round.Items.TryGetValue(item.Id,out var entry)||entry.LastStarted is not DateTimeOffset started||started<ledger.StartedAt)return;
            var data=StatisticsFor(uid);
            void Add(Guid id,string kind,bool rewatch){
                var key=$"{kind}:{id:N}:{round.Number}";
                if(data.Completions.TryAdd(key,new(id,kind,round.Number,rewatch,at)))_statisticsDirty=true;
            }
            if(!wasWatched&&entry.State=="watched")Add(item.Id,item is Movie?"movie":"episode",entry.Count>1);
            if(item is Episode && !seasonWasCredited && round.CreditedSeasons.Contains(SeasonOf(item)))Add(SeasonOf(item),"season",title.SeasonCounts.GetValueOrDefault(SeasonOf(item))>1);
            if(item is Episode && !rootWasCompleted&&round.Completed.HasValue)Add(Root(item),"series",title.Count>1);
            FlushStatistics();
        });
    }
    public void RecordStatisticRating(Guid uid,Guid id,int score,bool mal,int? malId=null)
    {
        if(uid==Guid.Empty||id==Guid.Empty||score<0||score>10)return;
        Safe(()=>{lock(_gate){
            var data=StatisticsFor(uid);data.Ratings.Add(new(id,score,DateTimeOffset.UtcNow,mal,malId));_statisticsDirty=true;FlushStatistics();
        }});
    }
    public StatisticSnapshot ReadStatistics(Guid uid)
    {
        lock(_gate){
            var ledger=Statistics;
            if(!ledger.Users.TryGetValue(uid,out var data))return new(ledger.StartedAt,Array.Empty<StatisticDuration>(),Array.Empty<StatisticCompletion>(),Array.Empty<StatisticRating>());
            return new(ledger.StartedAt,data.Days.SelectMany(d=>d.Value.Select(x=>new StatisticDuration(d.Key,x.Key,x.Value))).ToArray(),data.Completions.Values.ToArray(),data.Ratings.ToArray());
        }
    }
}
