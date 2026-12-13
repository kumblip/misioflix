using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using User = Jellyfin.Database.Implementations.Entities.User;

namespace Jellyfin.Plugin.MisioFlix.Services;

// Persistent, user-scoped viewing rounds. Jellyfin's native Played flag is not reset.
public sealed partial class MisioFlixWatchHistoryService : IHostedService
{
    public sealed class Entry
    {
        public Guid Season { get; set; }
        public int Number { get; set; }
        public int Count { get; set; }
        public string State { get; set; } = "unwatched";
        public long Position { get; set; }
        public bool Credited { get; set; }
        public DateTimeOffset? LastStarted { get; set; }
    }
    public sealed class Round
    {
        public int Number { get; set; } = 1;
        public DateTimeOffset Started { get; set; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? Completed { get; set; }
        public DateTimeOffset? LastPlayback { get; set; }
        public Dictionary<Guid, Entry> Items { get; set; } = new();
        public HashSet<Guid> CreditedSeasons { get; set; } = new();
    }
    public sealed class Title
    {
        public int Count { get; set; }
        public int FinaleRulesVersion { get; set; }
        public Dictionary<Guid,int> SeasonCounts { get; set; } = new();
        public List<Round> Rounds { get; set; } = new();
        public List<Change> Changes { get; set; } = new();
        public Dictionary<Guid,int> MalCounts { get; set; } = new();
        public Dictionary<Guid,MalProgress> MalStates { get; set; } = new();
        public Dictionary<Guid,string> MalResumedStatuses { get; set; } = new();
        public Dictionary<Guid,SearchSummary>? SearchSummaries { get; set; }
        // Pending prompts are part of the existing atomic, backed-up user history.
        // Older files simply have no offers; importing a history never queues one.
        public Dictionary<Guid,RatingOffer> RatingOffers { get; set; } = new();
    }
    public sealed record SearchSummary(string State,int Count,int Round,bool HasLocalActivity,bool MalPending=false,string? MalStatus=null);
    public sealed record Change(DateTimeOffset At, Guid Item, string Action, int Round);
    public sealed record RatingOffer(Guid Id, Guid RootId, Guid TargetId, DateTimeOffset At, int Round, bool SingleSeason);
    public sealed record Snapshot(string State, int Count, int Round, long Position, bool MalPending = false, string? MalStatus = null, Guid? NextItem = null, long NextPosition = 0, bool HasLocalActivity = false);
    public sealed record MalProgress(int Count,int? Episodes,bool Rewatching,string Status);
    private static readonly AsyncLocal<int> NativeToggleDepth = new();
    public void NativeNextMark(Action action){NativeToggleDepth.Value++;try{action();}finally{NativeToggleDepth.Value--;}}
    private readonly Dictionary<(Guid,string,Guid),DateTimeOffset> _closed = new();
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _personalPath;
    public sealed class WatchlistState
    {
        public Dictionary<Guid,DateTimeOffset> Entries { get; set; } = new();
        public HashSet<Guid> Dismissed { get; set; } = new();
        // 0 = deliberately local; positive = importing MAL account. Missing = legacy 192.
        public Dictionary<Guid,int> Sources { get; set; } = new();
        public Dictionary<int,Dictionary<int,WatchlistObservation>> Observations { get; set; } = new();
    }
    public sealed record WatchlistObservation(string Status,DateTimeOffset At);
    private Dictionary<Guid,WatchlistState>? _planned;
    private readonly ILibraryManager _library;
    private readonly IUserDataManager _data;
    private readonly IUserManager _users;
    private readonly ISessionManager _sessions;
    private readonly ILogger<MisioFlixWatchHistoryService> _log;
    private Dictionary<Guid, Dictionary<Guid, Title>>? _db;
    // Per-user positive root index. Built once from our own persisted playback
    // timestamps, never from native Played flags, positions or MAL dates.
    private readonly Dictionary<Guid,Dictionary<Guid,DateTimeOffset>> _playbackRoots = new();
    // Session identifiers are only used to reject late/duplicate events; never own a round.
    private readonly Dictionary<(Guid,string,Guid),(int Round,DateTimeOffset Seen,bool FinaleChecked)> _active = new();
    public MisioFlixWatchHistoryService(IApplicationPaths paths, ILibraryManager library, IUserDataManager data,
        IUserManager users, ISessionManager sessions, ILogger<MisioFlixWatchHistoryService> log)
    { _path = Path.Combine(paths.DataPath,"misioflix","watch-history.json"); _personalPath=Path.Combine(paths.DataPath,"misioflix","watchlist.json"); _library=library; _data=data; _users=users; _sessions=sessions; _log=log; }
    private UnitedCatalogStore SourceDb=>UnitedCatalogStore.ForDataRoot(Path.GetDirectoryName(_path)!);
    private const string HistoryDomain="watch-history",WatchlistDomain="watchlist";
    private Dictionary<Guid,Dictionary<Guid,Title>> LoadHistory()
    {
        var db=SourceDb;
        db.ImportSource(HistoryDomain,()=> (File.Exists(_path)?JsonSerializer.Deserialize<Dictionary<Guid,Dictionary<Guid,Title>>>(File.ReadAllText(_path))??throw new IOException("Invalid watch history"):new Dictionary<Guid,Dictionary<Guid,Title>>()).SelectMany(user=>user.Value.Select(title=>UnitedCatalogStore.Source(user.Key,title.Key.ToString("N"),title.Value))));
        return db.ReadSource(HistoryDomain).GroupBy(x=>Guid.Parse(x.Owner)).ToDictionary(g=>g.Key,g=>g.ToDictionary(x=>Guid.Parse(x.Key),UnitedCatalogStore.ReadSourceValue<Title>));
    }
    private Dictionary<Guid, Dictionary<Guid, Title>> Db => _db ??= LoadHistory();
    private void Save(Title title, Guid root, bool refreshSummary=true, Guid profile=default)
    {
        if(refreshSummary || title.SearchSummaries is null)title.SearchSummaries=BuildSearchSummaries(title,root);
        try {
            if(profile==Guid.Empty||!Db.TryGetValue(profile,out var titles)||!titles.TryGetValue(root,out var owned)||!ReferenceEquals(owned,title))throw new InvalidOperationException("Invalid watch history owner");
            SourceDb.WriteOwnedSource(HistoryDomain,UnitedCatalogStore.Source(profile,root.ToString("N"),title));
            UnitedSourceClock.TouchProfile(profile,root);
        } catch { UnitedSourceClock.TouchShared();_db=null; _active.Clear(); _playbackRoots.Clear(); throw; }
    }
    // Import without changing any native Jellyfin flags or replaying events.
    internal void PrepareUnitedSources(){lock(_gate){_=Db;_=Planned;_=Statistics;}}
    private Dictionary<Guid,WatchlistState> Planned => _planned ??= LoadWatchlist();
    private Dictionary<Guid,WatchlistState> LoadWatchlist()=>SourceDb.ReadProfileSource(WatchlistDomain,_personalPath,ReadLegacyWatchlist);
    private Dictionary<Guid,WatchlistState> ReadLegacyWatchlist()
    {
        if(!File.Exists(_personalPath))return new();
        // Accept the original 192 format as well, even though the replacement
        // package is intended for installations upgrading directly from 191.
        using var doc=JsonDocument.Parse(File.ReadAllText(_personalPath));
        var result=new Dictionary<Guid,WatchlistState>();
        foreach(var property in doc.RootElement.EnumerateObject()) {
            var user=Guid.Parse(property.Name);
            var value=property.Value;
            result[user]=value.TryGetProperty("Entries",out _)
                ? value.Deserialize<WatchlistState>() ?? throw new IOException("Invalid watchlist")
                : new WatchlistState { Entries=value.Deserialize<Dictionary<Guid,DateTimeOffset>>() ?? throw new IOException("Invalid watchlist") };
        }
        return result;
    }
    private void SaveWatchlist(Guid user,bool manual=false,Guid root=default,IReadOnlySet<Guid>? importedRoots=null)
    {
        try {
            // Manual/playback edits touch one root; MAL import already computes
            // the complete changed-root set under this lock. Account-level
            // observations have no proven root set, so require a private gap.
            IReadOnlyCollection<Guid>? roots=importedRoots??(root==Guid.Empty?null:new HashSet<Guid>{root});
            SourceDb.WriteOwnedSource(WatchlistDomain,UnitedCatalogStore.Source(user,"state",Planned[user]),roots);
            if(importedRoots is not null)UnitedSourceClock.TouchImportedWatchlist(user,importedRoots);
            else if(manual)UnitedSourceClock.TouchManualWatchlist(user,root);else UnitedSourceClock.TouchProfile(user,root);
        }catch{UnitedSourceClock.TouchShared();_planned=null;throw;}
    }
    public Dictionary<Guid,DateTimeOffset> ReadWatchlist(Guid user)
    {
        lock(_gate) return Planned.TryGetValue(user,out var list) ? new(list.Entries) : new();
    }
    public bool NeedsWatchlistReconciliation(Guid user, int account)
    {
        lock (_gate) return Planned.TryGetValue(user, out var list) &&
            list.Entries.Keys.Any(root => !list.Sources.TryGetValue(root, out var source) || source == account);
    }
    public HashSet<Guid> WatchlistReconciliationRoots(Guid user, int account)
    {
        lock (_gate) return Planned.TryGetValue(user, out var list)
            ? list.Entries.Keys.Where(root => !list.Sources.TryGetValue(root, out var source) || source == account).ToHashSet()
            : new HashSet<Guid>();
    }
    public bool SetWatchlist(Guid user,Guid root,bool add,bool manual=false)
    {
        if(user==Guid.Empty||root==Guid.Empty)throw new ArgumentException("Invalid watchlist identity");
        lock(_gate) {
            if(!Planned.TryGetValue(user,out var list)) {
                if(!add)return false;
                Planned[user]=list=new();
            }
            if(add) {
                var changed=list.Entries.TryAdd(root,DateTimeOffset.UtcNow);
                changed=list.Dismissed.Remove(root)||changed;
                if(!list.Sources.TryGetValue(root,out var source)||source!=0) { list.Sources[root]=0;changed=true; }
                if(changed)SaveWatchlist(user,manual,root);
            }else if(list.Entries.Remove(root)) {
                // A manual removal or real playback must not be undone by an
                // old or repeatedly downloaded MAL Plan to Watch status.
                list.Sources.Remove(root);list.Dismissed.Add(root);SaveWatchlist(user,manual,root);
            }
            return add;
        }
    }
    // Observations are confirmed responses to the existing MAL editor/refresh,
    // not requests to MAL. Persist them so an older archive cannot undo an edit.
    public void ObserveWatchlistStatus(Guid user,int account,int malId,string status)
    {
        if(user==Guid.Empty||account<=0||malId<=0||status is not ("plan_to_watch" or "watching" or "completed" or "on_hold" or "dropped" or "not_in_list"))return;
        lock(_gate) {
            if(!Planned.TryGetValue(user,out var list))Planned[user]=list=new();
            if(!list.Observations.TryGetValue(account,out var entries))list.Observations[account]=entries=new();
            entries[malId]=new(status,DateTimeOffset.UtcNow);SaveWatchlist(user);
        }
    }
    public Dictionary<int,WatchlistObservation> ReadWatchlistObservations(Guid user,int account,DateTimeOffset archiveStarted)
    {
        lock(_gate) {
            if(!Planned.TryGetValue(user,out var list)||!list.Observations.TryGetValue(account,out var entries))return new();
            return entries.Where(x=>x.Value.At>=archiveStarted).ToDictionary(x=>x.Key,x=>x.Value);
        }
    }
    public void ImportWatchlist(Guid user,IReadOnlyDictionary<Guid,DateTimeOffset?> candidates,
        int account=1,IReadOnlySet<Guid>? reconciled=null,IReadOnlySet<Guid>? legacyNonPlan=null, IReadOnlyDictionary<Guid,DateTimeOffset>? legacyPlanDates=null)
        =>ImportWatchlistCore(user,candidates,account,reconciled,legacyNonPlan,legacyPlanDates,null);

    // A verified, bounded MAL patch uses exactly the same provenance/dismissal
    // rules as a complete import. Guard the current private generation under
    // the same history lock and never remove plans outside the affected roots.
    internal bool TryImportUnitedWatchlist(Guid user,IReadOnlyDictionary<Guid,DateTimeOffset?> candidates,int account,
        IReadOnlySet<Guid> reconciled,IReadOnlySet<Guid> legacyNonPlan,IReadOnlyDictionary<Guid,DateTimeOffset> legacyPlanDates,
        IReadOnlySet<Guid> roots,UnitedSourceClock.Stamp expected,out UnitedSourceClock.Stamp result)
    {
        lock(_gate)
        {
            result=UnitedSourceClock.Current(user);
            if(result!=expected||!expected.Active||roots.Count is 0 or >32||
                candidates.Keys.Any(id=>!roots.Contains(id))||reconciled.Any(id=>!roots.Contains(id))||
                legacyNonPlan.Any(id=>!roots.Contains(id))||legacyPlanDates.Keys.Any(id=>!roots.Contains(id)))return false;
            ImportWatchlistCore(user,candidates,account,reconciled,legacyNonPlan,legacyPlanDates,roots);
            result=UnitedSourceClock.Current(user);return true;
        }
    }
    private void ImportWatchlistCore(Guid user,IReadOnlyDictionary<Guid,DateTimeOffset?> candidates,int account,
        IReadOnlySet<Guid>? reconciled,IReadOnlySet<Guid>? legacyNonPlan,IReadOnlyDictionary<Guid,DateTimeOffset>? legacyPlanDates,IReadOnlySet<Guid>? importedRoots)
    {
        if(user==Guid.Empty||account<=0)throw new ArgumentException("Invalid watchlist identity");
        lock(_gate) {
            if(!Planned.TryGetValue(user,out var list)) {
                if(candidates.Count==0)return;
                Planned[user]=list=new();
            }
            var played=candidates.Count==0 ? null : PlaybackRoots(user);var changed=false;var changedRoots=new HashSet<Guid>();
            // No dismissal on remote removal: a future MAL plan may import again.
            foreach(var root in list.Entries.Keys.ToArray()) {
                if(list.Sources.TryGetValue(root,out var source)) {
                    if(source!=account||reconciled?.Contains(root)!=true||candidates.ContainsKey(root))continue;
                }else {
                    // 192 did not record provenance. Match the old MAL timestamp
                    // where available; a confirmed non-plan is the migration rule
                    // for ambiguous legacy anime. Unknown/inaccessible items survive.
                    if(candidates.TryGetValue(root,out var plannedAt)) {
                        list.Sources[root]=!plannedAt.HasValue||plannedAt.Value==list.Entries[root]?account:0;changed=true;changedRoots.Add(root);
                        continue;
                    }
                    if(legacyNonPlan?.Contains(root)!=true)continue;
                    if(legacyPlanDates?.TryGetValue(root,out var oldDate)==true&&oldDate!=list.Entries[root]) {
                        list.Sources[root]=0;changed=true;changedRoots.Add(root);continue;
                    }
                }
                list.Entries.Remove(root);list.Sources.Remove(root);changed=true;changedRoots.Add(root);
            }
            foreach(var (root,remoteDate) in candidates) {
                if(root==Guid.Empty||list.Dismissed.Contains(root)||list.Entries.ContainsKey(root))continue;
                // Playback may have happened before the first MAL import. An
                // undated or older remote plan cannot resurrect that title.
                if(played is not null && played.TryGetValue(root,out var last)&&(!remoteDate.HasValue||last>=remoteDate.Value))continue;
                if(list.Entries.TryAdd(root,remoteDate??DateTimeOffset.UtcNow)) {list.Sources[root]=account;changed=true;changedRoots.Add(root);}
            }
            // Even a full MAL import has an exact set of affected roots. It is not
            // a playback/history mutation or an unknown private event.
            if(changed)SaveWatchlist(user,importedRoots:changedRoots);
        }
    }
    private static Guid Root(BaseItem item) => item switch { Episode e => e.SeriesId, Season s => s.SeriesId, _ => item.Id };
    private static Guid SeasonOf(BaseItem item) => item is Episode e ? e.SeasonId : Guid.Empty;
    private BaseItem[] Leaves(User user, BaseItem item)
    {
        if(item is Movie) return new[]{item};
        var root=Root(item);
        if(root==Guid.Empty) return Array.Empty<BaseItem>();
        return _library.GetItemList(new InternalItemsQuery(user) { ParentId=root, Recursive=true,
            IncludeItemTypes=new[]{BaseItemKind.Episode}, EnableTotalRecordCount=false })
            .OfType<Episode>().Where(e=>e.SeriesId==root).Cast<BaseItem>().ToArray();
    }
    private Entry Seed(User user, BaseItem item, bool? overridePlayed=null)
    {
        var d=_data.GetUserData(user,item);
        bool played=overridePlayed ?? (d?.Played==true);
        var position=Math.Max(0,d?.PlaybackPositionTicks??0);
        var state=position>0?"started":played?"watched":"unwatched";
        return new Entry { Season=SeasonOf(item), Number=item is Episode episode?episode.IndexNumber??0:1, Count=played?1:0, Credited=state=="watched", State=state, Position=position };
    }
    private Title Ensure(User user, BaseItem item, bool? overridePlayed=null)
    {
        if(!Db.TryGetValue(user.Id,out var titles)) Db[user.Id]=titles=new();
        var root=Root(item);
        if(titles.TryGetValue(root,out var title)) { UpgradeFinales(user,item,title); return title; }
        title=new Title { FinaleRulesVersion=176 }; var r=new Round();
        foreach(var leaf in Leaves(user,item)) r.Items[leaf.Id]=Seed(user,leaf,leaf.Id==item.Id?overridePlayed:null);
        if((item is Movie or Episode) && !r.Items.ContainsKey(item.Id)) r.Items[item.Id]=Seed(user,item,overridePlayed);
        title.Rounds.Add(r);
        if(r.Items.Count>0 && r.Items.Values.All(e=>e.Count>0) && r.Items.Values.Any(e=>e.State=="started")) {
            // Native all-played flags plus an existing resume point indicate a rewatch at migration.
            var positions=r.Items.Where(k=>k.Value.State=="started").ToDictionary(k=>k.Key,k=>k.Value.Position);
            foreach(var entry in r.Items.Values){entry.State="watched";entry.Credited=true;entry.Position=0;}
            Recalculate(title,r);r=Next(title,r);
            foreach(var (id,pos) in positions){r.Items[id].State="started";r.Items[id].Position=pos;}
        }else Recalculate(title,r);
        titles[root]=title; return title;
    }
    private static void Recalculate(Title t, Round r)
    {
        foreach(var group in r.Items.Values.Where(x=>x.Season!=Guid.Empty).GroupBy(x=>x.Season))
            if(group.All(x=>x.State=="watched") && r.CreditedSeasons.Add(group.Key))
                t.SeasonCounts[group.Key]=t.SeasonCounts.GetValueOrDefault(group.Key)+1;
        if(r.Items.Count>0 && r.Items.Values.All(x=>x.State=="watched") && r.Completed is null) {
            r.Completed=DateTimeOffset.UtcNow; t.Count++;
        }
    }
    private static Round Next(Title t, Round old)
    {
        var r=new Round { Number=old.Number+1 };
        foreach(var (id,e) in old.Items) r.Items[id]=new Entry { Season=e.Season,Number=e.Number,Count=e.Count };
        t.Rounds.Add(r); return r;
    }
    private static void Credit(Entry e)
    { if(!e.Credited){e.Count++;e.Credited=true;} e.State="watched";e.Position=0; }
    // A finale is identified by season/episode numbering, never by enumeration order.
    // Missing or ambiguous numbering is not evidence that an episode is the last one.
    private static bool IsLast(Episode current, Episode[] candidates)
    {
        if(candidates.Length==0 || candidates.Any(x=>x.ParentIndexNumber is null || x.ParentIndexNumber<0 || x.IndexNumber is null || x.IndexNumber<=0))return false;
        var ordered=candidates.OrderByDescending(x=>x.ParentIndexNumber).ThenByDescending(x=>x.IndexNumber).ToArray();
        return ordered[0].Id==current.Id && (ordered.Length==1 || ordered[0].ParentIndexNumber!=ordered[1].ParentIndexNumber || ordered[0].IndexNumber!=ordered[1].IndexNumber);
    }
    private static bool AtFinaleThreshold(long? position,long? runtime) =>
        position is long p && runtime is long duration && duration>0 && p>=0 && (decimal)p*5 >= (decimal)duration*4;
    private (Episode[] Leaves,bool LastSeason,bool LastSeries) FinaleScope(User user,Episode episode)
    {
        if(episode.SeasonId==Guid.Empty || episode.ParentIndexNumber is null || episode.IndexNumber is null)return (Array.Empty<Episode>(),false,false);
        var leaves=Leaves(user,episode).OfType<Episode>().ToArray();
        var lastSeason=IsLast(episode,leaves.Where(x=>x.SeasonId==episode.SeasonId).ToArray());
        // A special in season zero cannot end a series that has regular seasons.
        // Unknown season numbering remains ambiguous; do not guess the finale.
        var regular=leaves.Where(x=>x.ParentIndexNumber!=0).ToArray();
        var lastSeries=IsLast(episode,regular.Length>0?regular:leaves);
        return (leaves,lastSeason,lastSeries);
    }
    private bool CompleteFinale(User user, Episode episode, Title t, Round r, bool legacy=false, DateTimeOffset? evidenceAt=null)
    {
        var (leaves,lastSeason,lastSeries)=FinaleScope(user,episode);
        if(!lastSeason && !lastSeries)return false;
        var scope=leaves.Where(x=>lastSeries || x.SeasonId==episode.SeasonId).ToArray();
        if(legacy) {
            // Old completion events are the only evidence available in 175. A later
            // explicit unwatch or a newly added episode must not be overwritten.
            if(scope.Any(x=>!r.Items.ContainsKey(x.Id)) || t.Changes.Any(c=>c.Round==r.Number && evidenceAt.HasValue && c.At>evidenceAt.Value && c.Action=="manual-unwatched" && r.Items.TryGetValue(c.Item,out var entry) && (lastSeries || entry.Season==episode.SeasonId)))return false;
        }
        foreach(var leaf in scope)if(!r.Items.ContainsKey(leaf.Id))r.Items[leaf.Id]=Seed(user,leaf);
        var affected=r.Items.Where(k=>lastSeries || k.Value.Season==episode.SeasonId).ToArray();
        if(affected.All(k=>k.Value.State=="watched"))return false;
        // Credit is idempotent even when another device, NEXT, or a previous
        // episode has already credited the entry. Store inferred vs actual separately.
        Credit(r.Items[episode.Id]);
        foreach(var (id,entry) in affected) {
            if(id==episode.Id || entry.State=="watched")continue;
            Credit(entry);t.Changes.Add(new(DateTimeOffset.UtcNow,id,legacy?"finale-inferred-175":"finale-inferred",r.Number));
        }
        Recalculate(t,r);
        t.Changes.Add(new(DateTimeOffset.UtcNow,episode.Id,legacy?"finale-repair-175":lastSeries?"series-finale-80":"season-finale-80",r.Number));
        return true;
    }
    private void UpgradeFinales(User user,BaseItem item,Title t)
    {
        if(t.FinaleRulesVersion>=176)return;
        var r=t.Rounds[^1];
        if(r.Completed is null && item is not Movie) {
            foreach(var change in t.Changes.Where(c=>c.Round==r.Number && c.Action=="complete").OrderBy(c=>c.At).ToArray()) {
                if(r.Completed is not null)break;
                if(r.Items.TryGetValue(change.Item,out var entry) && entry.State=="watched" && _library.GetItemById(change.Item) is Episode episode)
                    CompleteFinale(user,episode,t,r,true,change.At);
            }
        }
        t.FinaleRulesVersion=176;Save(t,Root(item),profile:user.Id);
    }
    // Queue only a NEW credit observed during actual playback. Never call this
    // from Recalculate itself: that is also used by manual marks and MAL imports.
    private static void QueueRatingOffers(Title title, Round round, BaseItem item,
        bool rootWasCompleted, bool seasonWasCredited, DateTimeOffset now)
    {
        var root=Root(item);var season=SeasonOf(item);
        var rootFinished=!rootWasCompleted && round.Completed.HasValue;
        var seasonFinished=season!=Guid.Empty && !seasonWasCredited && round.CreditedSeasons.Contains(season);
        if(!rootFinished && !seasonFinished)return;
        foreach(var stale in title.RatingOffers.Where(x=>x.Value.At<now.AddDays(-2)).Select(x=>x.Key).ToArray())title.RatingOffers.Remove(stale);
        var singleSeason=round.Items.Values.Where(x=>x.Season!=Guid.Empty).Select(x=>x.Season).Distinct().Take(2).Count()==1;
        // One latest offer per scope. The controller chooses the relevant kind:
        // movies/ordinary series -> root; anime series -> actual credited season.
        if(rootFinished)title.RatingOffers[root]=new(Guid.NewGuid(),root,root,now,round.Number,singleSeason);
        if(seasonFinished)title.RatingOffers[season]=new(Guid.NewGuid(),root,season,now,round.Number,singleSeason);
    }
    public RatingOffer[] ReadRatingOffers(Guid userId)
    {
        lock(_gate) {
            if(!Db.TryGetValue(userId,out var titles))return Array.Empty<RatingOffer>();
            var cutoff=DateTimeOffset.UtcNow.AddDays(-2);
            return titles.Values.SelectMany(t=>t.RatingOffers.Values).Where(x=>x.At>=cutoff)
                .OrderByDescending(x=>x.At).ToArray();
        }
    }
    public void DismissRatingOffer(Guid userId,Guid root,Guid offerId)
    {
        lock(_gate) {
            if(!Db.TryGetValue(userId,out var titles)||!titles.TryGetValue(root,out var title))return;
            var match=title.RatingOffers.FirstOrDefault(x=>x.Value.Id==offerId);
            if(match.Key==Guid.Empty)return; // idempotent retry, never dismiss a newer round
            title.RatingOffers.Remove(match.Key);Save(title,root,false,userId);
        }
    }
    private static string Session(PlaybackProgressEventArgs e) => !string.IsNullOrEmpty(e.PlaySessionId)?e.PlaySessionId:e.Session?.Id??e.DeviceId??"";
    private void Playback(PlaybackProgressEventArgs e,bool start,bool stop,bool completed)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true || e.Item is not (Movie or Episode) || e.Users is null) return;
        if(Root(e.Item)==Guid.Empty)return;
        foreach(var user in e.Users.Where(u=>u.Id!=Guid.Empty)) lock(_gate) {
            var key=(user.Id,Session(e),e.Item.Id);
            var now=DateTimeOffset.UtcNow;
            if(start){
                foreach(var stale in _active.Where(a=>a.Value.Seen<now.AddHours(-2)).Select(a=>a.Key).ToArray())_active.Remove(stale);
                foreach(var stale in _closed.Where(a=>a.Value<now.AddHours(-2)).Select(a=>a.Key).ToArray())_closed.Remove(stale);
                _closed.Remove(key);
            }else if(_closed.ContainsKey(key))continue;
            if(!start && !_active.ContainsKey(key)) {
                // After a server restart, only an already-started entry may accept progress.
                if(!Db.TryGetValue(user.Id,out var saved)||!saved.TryGetValue(Root(e.Item),out var savedTitle))continue;
                var savedRound=savedTitle.Rounds[^1];
                if(!savedRound.Items.TryGetValue(e.Item.Id,out var savedEntry)||savedEntry.State!="started")continue;
                _active[key]=(savedRound.Number,now,false);
            }
            var title=Ensure(user,e.Item); var r=title.Rounds[^1];
            if(start) {
                if(_active.TryGetValue(key,out var existing) && existing.Round==r.Number) continue;
                if(!r.Items.ContainsKey(e.Item.Id)) {
                    foreach(var leaf in Leaves(user,e.Item))if(!r.Items.ContainsKey(leaf.Id))r.Items[leaf.Id]=Seed(user,leaf);
                    if(!r.Items.ContainsKey(e.Item.Id))r.Items[e.Item.Id]=Seed(user,e.Item);
                    r.Items[e.Item.Id].State="unwatched";
                }
                else if(r.Completed is not null && r.Items.Values.All(x=>x.State=="watched") && !_active.Any(a=>a.Key.Item1==user.Id && a.Value.Round==r.Number && r.Items.ContainsKey(a.Key.Item3))) {
                    // A newly released episode extends the existing round, rather than resetting it.
                    foreach(var leaf in Leaves(user,e.Item)) if(!r.Items.ContainsKey(leaf.Id)) r.Items[leaf.Id]=Seed(user,leaf);
                    if(r.Items.Values.All(x=>x.State=="watched")) r=Next(title,r);
                }
                _active[key]=(r.Number,now,false);
                var entry=r.Items[e.Item.Id]; if(entry.State!="watched") { if(entry.State=="unwatched"&&entry.Credited)entry.Credited=false; entry.State="started"; }
                entry.LastStarted=now; RecordPlayback(user.Id,Root(e.Item),r,now);
                foreach(var scope in new[]{Root(e.Item),SeasonOf(e.Item)}.Distinct())
                    if(title.MalStates.TryGetValue(scope,out var remote) && remote.Status is "on_hold" or "dropped")title.MalResumedStatuses[scope]=remote.Status;
                if(entry.State!="watched" && e.PlaybackPositionTicks is long startPos && startPos>0)entry.Position=startPos;
                title.Changes.Add(new(now,e.Item.Id,"start",r.Number)); Save(title,Root(e.Item),profile:user.Id);
                // Local plan is consumed by a genuine playback start, not a manual mark or MAL import.
                try { SetWatchlist(user.Id,Root(e.Item),false); }
                catch(Exception ex){_log.LogWarning(ex,"MisioFlix watchlist removal failed");}
            }
            if(!_active.TryGetValue(key,out var round) || round.Round!=r.Number) { if(stop){_active.Remove(key);_closed[key]=now;} continue; }
            _active[key]=(r.Number,now,round.FinaleChecked);
            var item=r.Items[e.Item.Id];
            var at80=e.Item is Episode && AtFinaleThreshold(e.PlaybackPositionTicks,e.Item.RunTimeTicks);
            // On progress or stop, explicitly evaluate the 80% threshold. Do not
            // use PlayedToCompletion alone for a new automatic series closure.
            // A stop with no position may use the last saved playback position.
            if(!at80 && stop && e.Item is Episode && !(e.PlaybackPositionTicks is long reported && reported>0))
                at80=AtFinaleThreshold(item.Position,e.Item.RunTimeTicks);
            // Keep Jellyfin's ordinary episode completion behaviour, but a
            // known-length finale must not close early even if Jellyfin uses a
            // lower native watched threshold. No guessed threshold for unknown length.
            var earlyFinale=false;
            if(completed && !at80 && item.State!="watched" && e.Item is Episode known && known.RunTimeTicks is >0) {
                var scope=FinaleScope(user,known);earlyFinale=scope.LastSeason||scope.LastSeries;
            }
            var itemWasWatched=item.State=="watched";
            var rootWasCompleted=r.Completed.HasValue;
            var seasonWasCredited=r.CreditedSeasons.Contains(SeasonOf(e.Item));
            var finaleCompleted=false;
            if(at80 && !round.FinaleChecked && e.Item is Episode finale) {
                // The episode's place in the catalogue is evaluated once per
                // playback session, not on every progress callback above 80%.
                if(r.Items.Values.Any(x=>x.State!="watched"))finaleCompleted=CompleteFinale(user,finale,title,r);
                _active[key]=(r.Number,now,true);
            }
            if(stop || finaleCompleted || (completed && !earlyFinale && item.State!="watched") ||
                (item.State!="watched" && e.PlaybackPositionTicks is long savedPos && Math.Abs(savedPos-item.Position)>=TimeSpan.TicksPerSecond*15))
                RecordPlayback(user.Id,Root(e.Item),r,now);
            if(finaleCompleted) {
                QueueRatingOffers(title,r,e.Item,rootWasCompleted,seasonWasCredited,now);
                Save(title,Root(e.Item),profile:user.Id);
                RecordStatisticsCompletion(user.Id,e.Item,title,r,now,itemWasWatched,rootWasCompleted,seasonWasCredited);
            }
            else if(completed && !earlyFinale && item.State!="watched") {
                Credit(item); Recalculate(title,r); title.Changes.Add(new(now,e.Item.Id,"complete",r.Number));
                QueueRatingOffers(title,r,e.Item,rootWasCompleted,seasonWasCredited,now);
                Save(title,Root(e.Item),profile:user.Id);
                RecordStatisticsCompletion(user.Id,e.Item,title,r,now,itemWasWatched,rootWasCompleted,seasonWasCredited);
            }
            else if(item.State!="watched" && e.PlaybackPositionTicks is long pos && (stop || Math.Abs(pos-item.Position)>=TimeSpan.TicksPerSecond*15)) { item.Position=Math.Max(0,pos); Save(title,Root(e.Item),false,user.Id); }
            else if(stop) Save(title,Root(e.Item),false,user.Id); // accepted playback stop, even if already credited
            if(stop){_active.Remove(key);_closed[key]=now;}
        }
    }
    public int? CurrentRound(Guid userId, BaseItem item)
    { try{return Read(userId,item)?.Round;}catch(Exception ex){_log.LogWarning(ex,"MisioFlix history unavailable");return null;} }
    public void CompleteNext(User user, BaseItem item, int? round)
    {
        Safe(()=> { lock(_gate) {
            if(round is null || !Db.TryGetValue(user.Id,out var titles) || !titles.TryGetValue(Root(item),out var t)) return;
            var r=t.Rounds[^1]; if(r.Number!=round || !r.Items.TryGetValue(item.Id,out var e) || e.State=="watched") return;
            var rootWasCompleted=r.Completed.HasValue;var seasonWasCredited=r.CreditedSeasons.Contains(SeasonOf(item));
            var at=DateTimeOffset.UtcNow;Credit(e);Recalculate(t,r);t.Changes.Add(new(at,item.Id,"next",r.Number));Save(t,Root(item),profile:user.Id);
            RecordStatisticsCompletion(user.Id,item,t,r,at,false,rootWasCompleted,seasonWasCredited);
        }});
    }
    private static bool Pending(Title t,Guid root,Guid id,Entry entry,bool? oneSeason=null)
    {
        if(!t.MalStates.TryGetValue(entry.Season!=Guid.Empty?entry.Season:root,out var remote) &&
            (!(oneSeason??(t.Rounds[^1].Items.Values.Select(e=>e.Season).Distinct().Count()==1)) || !t.MalStates.TryGetValue(root,out remote)))return false;
        if(entry.Count<=remote.Count)return false;
        return !(entry.Season!=Guid.Empty && entry.Count==remote.Count+1 && entry.Number>0 && remote.Episodes>=entry.Number &&
            (remote.Rewatching || remote.Status is "watching" or "on_hold" or "dropped"));
    }
    private static string? PausedStatus(Title t, Guid scope)
    {
        if(!t.MalStates.TryGetValue(scope,out var remote) || remote.Status is not ("on_hold" or "dropped"))return null;
        return t.MalResumedStatuses.GetValueOrDefault(scope)==remote.Status?null:remote.Status;
    }
    // Search reads only title/season summaries, never Jellyfin episode rows.
    // Older databases are indexed once in memory; subsequent actual writes persist the index.
    private static Dictionary<Guid,SearchSummary> BuildSearchSummaries(Title t,Guid root)
    {
        var result=new Dictionary<Guid,SearchSummary>();
        if(t.Rounds.Count==0)return result;
        var r=t.Rounds[^1];
        var local=t.Changes.Any(c=>c.Action!="mal-import") || r.LastPlayback.HasValue || r.Items.Values.Any(e=>e.LastStarted.HasValue || e.Position>0);
        if(r.Items.TryGetValue(root,out var movie) && movie.Season==Guid.Empty) {
            result[root]=new(movie.State,movie.Count,r.Number,local,Pending(t,root,root,movie,true),movie.State!="watched"?PausedStatus(t,root):null);
            return result;
        }
        var groups=r.Items.Values.GroupBy(e=>e.Season).ToArray();
        var oneSeason=groups.Length==1;
        string State(IEnumerable<Entry> entries)=>entries.All(e=>e.State=="watched")?"watched":entries.Any(e=>e.State!="unwatched")?"started":"unwatched";
        bool PendingScope(Guid scope,int count,IEnumerable<Entry> entries)=>(t.MalCounts.TryGetValue(scope,out var remoteCount)&&count>remoteCount)||entries.Any(e=>Pending(t,root,scope,e,oneSeason));
        foreach(var group in groups) {
            var state=State(group);
            var scope=group.Key;
            var paused=state=="watched"?null:PausedStatus(t,scope);
            if(paused is null && state!="watched" && oneSeason && !t.MalStates.ContainsKey(scope))paused=PausedStatus(t,root);
            if(state=="unwatched" && (paused is not null || (!local && t.MalStates.TryGetValue(scope,out var remote) && remote.Status=="watching")))state="started";
            var count=t.SeasonCounts.GetValueOrDefault(scope);
            if(scope!=Guid.Empty)result[scope]=new(state,count,r.Number,local,PendingScope(scope,count,group),paused);
        }
        if(r.Items.Count>0) {
            var entries=r.Items.Values;
            var state=State(entries);
            var scoped=groups.Any(g=>t.MalStates.ContainsKey(g.Key));
            var paused=state=="watched"||scoped?null:PausedStatus(t,root);
            if(paused is null && state!="watched") {
                var scopes=groups.Where(g=>g.Any(e=>e.State!="watched")).Select(g=>PausedStatus(t,g.Key)).ToArray();
                paused=scopes.Contains("dropped")?"dropped":scopes.Contains("on_hold")?"on_hold":null;
            }
            if(state=="unwatched" && (paused is not null || (!local &&
                ((t.MalStates.TryGetValue(root,out var own)&&own.Status=="watching") || groups.Any(g=>t.MalStates.TryGetValue(g.Key,out var remote)&&remote.Status=="watching")))))state="started";
            result[root]=new(state,t.Count,r.Number,local,PendingScope(root,t.Count,entries),paused);
        }
        return result;
    }
    public sealed record RootHistory(SearchSummary Summary, DateTimeOffset? LastPlayed);
    // Only genuine playback timestamps previously recorded by MisioFlix.
    // "next", automatic finale credit/repair, manual and MAL changes are not
    // evidence of playback time. Round.Started/Completed may also be synthetic.
    private static DateTimeOffset? PlaybackDate(Title t) => t.Rounds.Select(r=>r.LastPlayback)
        .Concat(t.Changes.Where(c=>c.Action is "start" or "complete").Select(c=>(DateTimeOffset?)c.At)).Max();
    // All callers hold _gate. No historical DB migration or writes on reads.
    private Dictionary<Guid,DateTimeOffset> PlaybackRoots(Guid userId)
    {
        if(_playbackRoots.TryGetValue(userId,out var cached))return cached;
        var roots=new Dictionary<Guid,DateTimeOffset>();
        if(Db.TryGetValue(userId,out var titles))
            foreach(var (id,title) in titles)
                if(PlaybackDate(title) is DateTimeOffset date)roots[id]=date;
        _playbackRoots[userId]=roots;
        return roots;
    }
    private void RecordPlayback(Guid userId,Guid root,Round round,DateTimeOffset at)
    {
        round.LastPlayback=at;
        if(_playbackRoots.TryGetValue(userId,out var roots) &&
            (!roots.TryGetValue(root,out var previous) || at>previous))roots[root]=at;
    }
    // A snapshot of positive root IDs and current watch summaries only.
    // Never enumerates Jellyfin episodes or touches MAL during listing.
    public Dictionary<Guid,RootHistory> ReadPlaybackRoots(Guid userId)
    {
        lock(_gate) {
            var result=new Dictionary<Guid,RootHistory>();
            if(!Db.TryGetValue(userId,out var titles))return result;
            foreach(var (id,date) in PlaybackRoots(userId)) {
                if(!titles.TryGetValue(id,out var t))continue;
                t.SearchSummaries??=BuildSearchSummaries(t,id);
                if(t.SearchSummaries.TryGetValue(id,out var summary))result[id]=new(summary,date);
            }
            return result;
        }
    }
#if UNITED_ENGINE_DEVELOPMENT
    // Pure durable-side adapter: use the same summary and positive playback
    // semantics as the live service, without touching Db, _gate or caches.
    internal static global::MisioFlix.United.Development.PlaybackHistoryInput? ObserveStoredPlayback(Guid root,string json)
    {
        var title=JsonSerializer.Deserialize<Title>(json)??throw new IOException("Invalid stored history");
        if(PlaybackDate(title) is not DateTimeOffset date)return null;
        var summaries=title.SearchSummaries??BuildSearchSummaries(title,root);
        if(!summaries.TryGetValue(root,out var s))return null;
        return new(date,s.State,s.Count,s.Round,s.MalPending,s.MalStatus);
    }
#endif
    public RootHistory? ReadRootHistory(Guid userId, BaseItem item)
    {
        if(item is not (Movie or Series))return null;
        lock(_gate) {
            if(!Db.TryGetValue(userId,out var titles)||!titles.TryGetValue(item.Id,out var t))return null;
            t.SearchSummaries??=BuildSearchSummaries(t,item.Id);
            if(!t.SearchSummaries.TryGetValue(item.Id,out var summary))return null;
            return new(summary,PlaybackRoots(userId).TryGetValue(item.Id,out var date)?date:null);
        }
    }
    public SearchSummary? ReadSearchSummary(Guid userId,BaseItem item)
    {
        if(item is not (Movie or Series or Season))return null;
        lock(_gate) {
            var root=Root(item);
            if(!Db.TryGetValue(userId,out var titles)||!titles.TryGetValue(root,out var t))return null;
            t.SearchSummaries??=BuildSearchSummaries(t,root);
            return t.SearchSummaries.GetValueOrDefault(item.Id);
        }
    }
    // A single locked read of the already-authorized startup roots/seasons.
    // Do not look up Jellyfin entities, query episode rows, repair history or
    // write to the canonical DB. No other user's titles enter the result.
    internal Dictionary<Guid,SearchSummary> ReadStartupSummaries(Guid userId, IReadOnlyDictionary<Guid,Guid> itemRoots)
    {
        lock (_gate)
        {
            var result = new Dictionary<Guid,SearchSummary>();
            try
            {
                if (!Db.TryGetValue(userId, out var titles)) return result;
                foreach (var (id,root) in itemRoots)
                {
                    if (!titles.TryGetValue(root, out var title)) continue;
                    title.SearchSummaries ??= BuildSearchSummaries(title,root);
                    if (title.SearchSummaries.TryGetValue(id,out var summary)) result[id]=summary;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex,"MisioFlix startup history unavailable");
                result.Clear(); // unknown, never "unwatched"
            }
            return result;
        }
    }
    // Only the three fields used by recommendation frames are read from the
    // existing saved aggregate. Old finale rules must still go through Read.
#if UNITED_ENGINE_DEVELOPMENT
    internal static global::MisioFlix.United.Development.StoredRecommendationInput ObserveStoredRecommendation(Guid root,string json)
    {
        var t=JsonSerializer.Deserialize<Title>(json)??throw new IOException("Invalid stored recommendation history");
        if(t.FinaleRulesVersion<176)return new(true,null);
        var s=(t.SearchSummaries??BuildSearchSummaries(t,root)).GetValueOrDefault(root);
        if(s is null)return new(true,null);
        if(!s.HasLocalActivity&&t.Rounds.Count>0)
        {
            var round=t.Rounds[^1];
            if(round.LastPlayback.HasValue||round.Items.Values.Any(e=>e.LastStarted.HasValue||e.Position>0))return new(true,null);
        }
        return new(false,new(s.State,s.MalStatus,s.HasLocalActivity));
    }
#endif
    public bool TryReadRecommendationSummary(Guid userId, BaseItem item, out SearchSummary? summary)
    {
        summary = null;
        if (item is not (Movie or Series)) return false;
        lock (_gate)
        {
            if (!Db.TryGetValue(userId, out var titles) || !titles.TryGetValue(Root(item), out var t)) return true;
            if (t.FinaleRulesVersion < 176) return false;
            t.SearchSummaries ??= BuildSearchSummaries(t, Root(item));
            summary = t.SearchSummaries.GetValueOrDefault(item.Id);
            if (summary is null) return false;
            // Position-only saves may skip rebuilding the aggregate. Never
            // turn an actual local viewing activity into an imported-only one.
            if (!summary.HasLocalActivity && t.Rounds.Count > 0)
            {
                var round = t.Rounds[^1];
                if (round.LastPlayback.HasValue || round.Items.Values.Any(e => e.LastStarted.HasValue || e.Position > 0))
                    return false; // Recompute state and activity together from the canonical round.
            }
            return true;
        }
    }
    public Snapshot? Read(Guid userId, BaseItem item, bool includeNext = true)
    {
        lock(_gate) {
            if(!Db.TryGetValue(userId,out var titles) || !titles.TryGetValue(Root(item),out var t)) return null;
            if(t.FinaleRulesVersion<176 && _users.GetUserById(userId) is User user)UpgradeFinales(user,item,t);
            var r=t.Rounds[^1];
            bool localActivity=t.Changes.Any(c=>c.Action!="mal-import") || r.LastPlayback.HasValue || r.Items.Values.Any(e=>e.LastStarted.HasValue || e.Position>0);
            if(item is Movie or Episode) return r.Items.TryGetValue(item.Id,out var e)?new(e.State,e.Count,r.Number,e.Position,Pending(t,Root(item),item.Id,e),item is Movie && e.State!="watched"?PausedStatus(t,item.Id):null,HasLocalActivity:localActivity):null;
            // A whole Series can use the existing dictionary value collection under
            // _gate; only a Season needs a filtered snapshot. No new retained cache.
            ICollection<Entry> entries=item is Season ? r.Items.Values.Where(e=>e.Season==item.Id).ToArray() : r.Items.Values;
            if(entries.Count==0)return null;
            var state=entries.All(e=>e.State=="watched")?"watched":entries.Any(e=>e.State!="unwatched")?"started":"unwatched";
            var count=item is Season?t.SeasonCounts.GetValueOrDefault(item.Id):t.Count;
            var next=includeNext ? r.Items.Where(k=>(item is not Season || k.Value.Season==item.Id) && k.Value.State!="watched")
                .Select(k=>(Id:k.Key,Entry:k.Value,Episode:_library.GetItemById(k.Key) as Episode))
                .Where(x=>x.Episode is not null)
                .OrderByDescending(x=>x.Entry.State=="started").ThenByDescending(x=>x.Entry.LastStarted)
                .ThenBy(x=>x.Episode!.ParentIndexNumber is >0?x.Episode.ParentIndexNumber:int.MaxValue)
                .ThenBy(x=>x.Episode!.IndexNumber??int.MaxValue).FirstOrDefault() : default;
            var root=Root(item);
            bool? oneSeason=null;
            bool IsOneSeason() { oneSeason ??= r.Items.Values.Select(e=>e.Season).Distinct().Take(2).Count()==1; return oneSeason.Value; }
            bool PendingEntry(Entry entry) {
                var scope=entry.Season!=Guid.Empty?entry.Season:root;
                if(t.MalStates.ContainsKey(scope))return Pending(t,root,item.Id,entry);
                return t.MalStates.ContainsKey(root)&&Pending(t,root,item.Id,entry,IsOneSeason());
            }
            var scopedSeries=item is Series && entries.Any(e=>t.MalStates.ContainsKey(e.Season));
            var paused=state=="watched" || scopedSeries?null:PausedStatus(t,item.Id);
            if(paused is null && state!="watched" && item is Series) {
                var scopes=entries.Where(e=>e.State!="watched").Select(e=>e.Season).Distinct().Select(id=>PausedStatus(t,id)).ToArray();
                paused=scopes.Contains("dropped")?"dropped":scopes.Contains("on_hold")?"on_hold":null;
            }
            // A one-season series may use the root MAL mapping for its season.
            if(paused is null && state!="watched" && item is Season && !t.MalStates.ContainsKey(item.Id) && IsOneSeason())
                paused=PausedStatus(t,root);
            if(state=="unwatched" && (paused is not null || (!localActivity && (
                (t.MalStates.TryGetValue(item.Id,out var own) && own.Status=="watching") ||
                (item is Series && entries.Any(e=>t.MalStates.TryGetValue(e.Season,out var scoped) && scoped.Status=="watching"))))))state="started";
            return new(state,count,r.Number,0,(t.MalCounts.TryGetValue(item.Id,out var remoteCount)&&count>remoteCount)||entries.Any(PendingEntry),paused,
                state=="started" && next.Episode is not null?next.Id:null,next.Episode is not null?next.Entry.Position:0,localActivity);
        }
    }
    public bool IsLocallyWatched(Guid userId, BaseItem item,bool requireComplete=false)
    { try{return Read(userId,item,false)?.State=="watched";}catch(Exception ex) when(!requireComplete){_log.LogWarning(ex,"MisioFlix watch history unavailable for native resume filtering");return false;} }
    public sealed record ResumeCandidate(Guid Catalog,Guid Item,long Position,DateTimeOffset LastPlayback);
#if UNITED_ENGINE_DEVELOPMENT
    internal static global::MisioFlix.United.Development.ResumeNativeIdentity? ObserveResumeIdentity(BaseItem? item)
        =>item switch
        {
            Movie m=>new(m.Id,m.Id,"Movie",0,0),
            Episode e=>new(e.Id,e.SeriesId,"Episode",e.ParentIndexNumber??int.MaxValue,e.IndexNumber??int.MaxValue),
            _=>null
        };
    internal static global::MisioFlix.United.Development.StoredResumeTitle ObserveStoredResumeHistory(Guid root,string json)
    {
        var title=JsonSerializer.Deserialize<Title>(json)??throw new IOException("Invalid stored resume history");
        if(root==Guid.Empty||title.Rounds.Count==0)throw new IOException("Invalid stored resume round");
        var latest=title.Rounds[^1];
        return new(latest.LastPlayback,latest.Items.Select(x=>new global::MisioFlix.United.Development.StoredResumeEntry(
            x.Key,x.Value.State,x.Value.Position,x.Value.LastStarted)).ToArray());
    }
#endif
    public ResumeCandidate[] ResumeCandidates(Guid userId,bool requireComplete=false
#if UNITED_ENGINE_DEVELOPMENT
        ,Action<Guid,Guid,BaseItem?>? observeLookup=null
#endif
        )
    {
        try { lock(_gate) {
            if(!Db.TryGetValue(userId,out var titles))return Array.Empty<ResumeCandidate>();
            var result=new List<ResumeCandidate>();
            foreach(var (id,t) in titles) {
                if(t.FinaleRulesVersion<176 && _users.GetUserById(userId) is User user && _library.GetItemById(id) is BaseItem root)UpgradeFinales(user,root,t);
                var r=t.Rounds[^1];if(r.LastPlayback is not DateTimeOffset last)continue;
                BaseItem? Resolve(Guid item)
                {
                    var native=_library.GetItemById(item);
#if UNITED_ENGINE_DEVELOPMENT
                    observeLookup?.Invoke(id,item,native);
#endif
                    return native;
                }
                var next=r.Items.Where(k=>k.Value.State!="watched").Select(k=>(Item:Resolve(k.Key),Entry:k.Value))
                    .Where(x=>x.Item is Movie or Episode)
                    .OrderByDescending(x=>x.Entry.State=="started").ThenByDescending(x=>x.Entry.LastStarted)
                    .ThenBy(x=>x.Item is Episode ep?ep.ParentIndexNumber??int.MaxValue:0)
                    .ThenBy(x=>x.Item is Episode ep?ep.IndexNumber??int.MaxValue:0).FirstOrDefault();
                if(next.Item is not null)result.Add(new(id,next.Item.Id,next.Entry.Position,last));
            }
            return result.OrderByDescending(x=>x.LastPlayback).ToArray();
        }}catch(Exception ex) when(!requireComplete){_log.LogWarning(ex,"MisioFlix watch history resume unavailable");return Array.Empty<ResumeCandidate>();}
    }
    public void ImportMal(Guid userId, BaseItem item,MalProgress progress)
    {
        var count=progress.Count;
        if(count<0 || item is not (Movie or Series or Season))return;
        var user=_users.GetUserById(userId);if(user is null)return;
        lock(_gate) {
            var t=Ensure(user,item);var r=t.Rounds[^1];bool changed=!t.MalStates.TryGetValue(item.Id,out var oldRemote)||oldRemote!=progress;
            if(oldRemote?.Status!=progress.Status)t.MalResumedStatuses.Remove(item.Id);
            if(oldRemote is null && (progress.Status is "on_hold" or "dropped") && r.Items.Values.Any(e=>(item is not Season || e.Season==item.Id) && e.State=="started" && (e.LastStarted.HasValue || e.Position>0)))
                t.MalResumedStatuses[item.Id]=progress.Status;
            t.MalCounts[item.Id]=count;t.MalStates[item.Id]=progress;
            // Only establish an imported baseline before any local viewing/manual edit.
            // Never change a locally active round or a native resumable position.
            bool baseline=r.LastPlayback is null && !t.Changes.Any(c=>c.Action!="mal-import") && !r.Items.Values.Any(e=>e.State=="started");
            bool partial=progress.Rewatching || progress.Status is "watching" or "on_hold" or "dropped";
            // MAL episodes are sequential within one mapped season. Do not spread a
            // remote episode count across several seasons or guess duplicate numbering.
            var scope=r.Items.Values.Where(e=>item is not Season || e.Season==item.Id).ToArray();
            bool numbered=scope.Length>0 && scope.Select(e=>e.Season).Distinct().Count()==1 && scope.All(e=>e.Number>0) && scope.Select(e=>e.Number).Distinct().Count()==scope.Length;
            bool partialBaseline=item is not Movie && baseline && partial && numbered && progress.Episodes is >=0;
            bool remoteIncomplete=partialBaseline && scope.Any(e=>e.Number>progress.Episodes);
            // If all items already represent an older completed baseline, open a
            // remote rewatch only when the remote progress is actually incomplete.
            // Never reopen a locally played or manually changed title.
            if(remoteIncomplete && count>0 && scope.All(e=>e.State=="watched" && e.Count<=count)) {
                if(r.Completed is not null && r.Items.Values.All(e=>e.State=="watched")) {r=Next(t,r);changed=true;}
                else {
                    foreach(var e in scope){e.State="unwatched";e.Credited=false;e.Position=0;}
                    foreach(var season in scope.Select(e=>e.Season).Distinct())r.CreditedSeasons.Remove(season);
                    changed=true;
                }
            }

            if((item is Series or Movie) && t.Count<count){t.Count=count;changed=true;}
            foreach(var group in r.Items.Values.Where(e=>item is not Season || e.Season==item.Id).GroupBy(e=>e.Season)) {
                if(group.Key!=Guid.Empty && t.SeasonCounts.GetValueOrDefault(group.Key)<count){t.SeasonCounts[group.Key]=count;changed=true;}
                foreach(var e in group){
                    if(e.Count<count){e.Count=count;changed=true;}
                    if(partialBaseline && e.Number<=progress.Episodes && e.State!="watched") {
                        e.Count=Math.Max(e.Count,count+1);e.State="watched";e.Credited=true;e.Position=0;changed=true;
                    } else if(baseline && count>0 && !partial && e.State!="watched") {e.State="watched";e.Credited=true;e.Position=0;changed=true;}
                    else if(partialBaseline && e.Number<=progress.Episodes && e.Count<count+1){e.Count=count+1;changed=true;}
                }
                if(baseline && group.Key!=Guid.Empty && group.All(e=>e.State=="watched")) {
                    r.CreditedSeasons.Add(group.Key);
                    var floor=group.Min(e=>e.Count);if(t.SeasonCounts.GetValueOrDefault(group.Key)<floor){t.SeasonCounts[group.Key]=floor;changed=true;}
                }
            }
            var seasons=r.Items.Values.Select(e=>e.Season).Where(id=>id!=Guid.Empty).Distinct().ToArray();
            if(seasons.Length>0) {
                var floor=seasons.Min(id=>t.SeasonCounts.GetValueOrDefault(id));
                if(t.Count<floor){t.Count=floor;changed=true;}
            }
            if(baseline && r.Items.Count>0 && r.Items.Values.All(e=>e.State=="watched"))r.Completed??=DateTimeOffset.UtcNow;
            if(changed){t.Changes.Add(new(DateTimeOffset.UtcNow,item.Id,"mal-import",r.Number));Save(t,Root(item),profile:userId);}
        }
    }
    private void Manual(object? sender,UserDataSaveEventArgs e) => Safe(()=> {
        if(NativeToggleDepth.Value>0 || Plugin.Instance?.Configuration.Enabled!=true || e.SaveReason.ToString()!="TogglePlayed" || e.Item is not (Movie or Episode) || Root(e.Item)==Guid.Empty)return;
        var user=_users.GetUserById(e.UserId);if(user is null)return;
        lock(_gate) {
            var t=Ensure(user,e.Item,!e.UserData.Played);var r=t.Rounds[^1];
            if(!r.Items.TryGetValue(e.Item.Id,out var entry))r.Items[e.Item.Id]=entry=Seed(user,e.Item,!e.UserData.Played);
            if(e.UserData.Played) {Credit(entry);Recalculate(t,r);}
            else {entry.State="unwatched";entry.Position=0;}
            t.Changes.Add(new(DateTimeOffset.UtcNow,e.Item.Id,e.UserData.Played?"manual-watched":"manual-unwatched",r.Number));Save(t,Root(e.Item),profile:user.Id);
        }
    });
    private void Safe(Action a){try{a();}catch(Exception ex){_log.LogWarning(ex,"MisioFlix watch history operation failed");}}
    private void Start(object? s,PlaybackProgressEventArgs e){Safe(()=>ObserveStatistics(e,true,false));Safe(()=>Playback(e,true,false,false));}
    private void Progress(object? s,PlaybackProgressEventArgs e){Safe(()=>ObserveStatistics(e,false,false));Safe(()=>Playback(e,false,false,false));}
    private void Stop(object? s,PlaybackStopEventArgs e){Safe(()=>ObserveStatistics(e,false,true));Safe(()=>Playback(e,false,true,e.PlayedToCompletion));}
    public Task StartAsync(CancellationToken c){Safe(()=>{lock(_gate){_ = Statistics;FlushStatistics();}});_sessions.PlaybackStart+=Start;_sessions.PlaybackProgress+=Progress;_sessions.PlaybackStopped+=Stop;_data.UserDataSaved+=Manual;return Task.CompletedTask;}
    public Task StopAsync(CancellationToken c){_sessions.PlaybackStart-=Start;_sessions.PlaybackProgress-=Progress;_sessions.PlaybackStopped-=Stop;_data.UserDataSaved-=Manual;Safe(()=>{lock(_gate){FlushStatistics();_statActive.Clear();}});return Task.CompletedTask;}
}
