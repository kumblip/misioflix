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
public sealed class MisioFlixWatchHistoryService : IHostedService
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
        public Dictionary<Guid,int> SeasonCounts { get; set; } = new();
        public List<Round> Rounds { get; set; } = new();
        public List<Change> Changes { get; set; } = new();
        public Dictionary<Guid,int> MalCounts { get; set; } = new();
        public Dictionary<Guid,MalProgress> MalStates { get; set; } = new();
    }
    public sealed record Change(DateTimeOffset At, Guid Item, string Action, int Round);
    public sealed record Snapshot(string State, int Count, int Round, long Position, bool MalPending = false);
    public sealed record MalProgress(int Count,int? Episodes,bool Rewatching,string Status);
    private static readonly AsyncLocal<int> NativeToggleDepth = new();
    public void NativeNextMark(Action action){NativeToggleDepth.Value++;try{action();}finally{NativeToggleDepth.Value--;}}
    private readonly Dictionary<(Guid,string,Guid),DateTimeOffset> _closed = new();
    private readonly object _gate = new();
    private readonly string _path;
    private readonly ILibraryManager _library;
    private readonly IUserDataManager _data;
    private readonly IUserManager _users;
    private readonly ISessionManager _sessions;
    private readonly ILogger<MisioFlixWatchHistoryService> _log;
    private Dictionary<Guid, Dictionary<Guid, Title>>? _db;
    // Session identifiers are only used to reject late/duplicate events; never own a round.
    private readonly Dictionary<(Guid,string,Guid),(int Round,DateTimeOffset Seen)> _active = new();
    public MisioFlixWatchHistoryService(IApplicationPaths paths, ILibraryManager library, IUserDataManager data,
        IUserManager users, ISessionManager sessions, ILogger<MisioFlixWatchHistoryService> log)
    { _path = Path.Combine(paths.DataPath,"misioflix","watch-history.json"); _library=library; _data=data; _users=users; _sessions=sessions; _log=log; }
    private Dictionary<Guid, Dictionary<Guid, Title>> Db => _db ??= File.Exists(_path)
        ? JsonSerializer.Deserialize<Dictionary<Guid, Dictionary<Guid, Title>>>(File.ReadAllText(_path)) ?? throw new IOException("Invalid watch history")
        : new();
    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path+".tmp";
        try {
            using(var stream = new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None)) {
                JsonSerializer.Serialize(stream,Db); stream.Flush(true);
            }
            if(File.Exists(_path)) {
                File.Copy(_path,_path+".bak.tmp",true); File.Move(_path+".bak.tmp",_path+".bak",true);
            }
            File.Move(tmp,_path,true);
            try {
                var dir=Path.Combine(Path.GetDirectoryName(_path)!,"watch-history-backups");Directory.CreateDirectory(dir);
                var daily=Path.Combine(dir,DateTime.UtcNow.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)+".json");
                if(!File.Exists(daily)) {
                    File.Copy(_path,daily+".tmp",true);File.Move(daily+".tmp",daily,true);
                    foreach(var old in Directory.GetFiles(dir,"????-??-??.json").OrderByDescending(x=>x,StringComparer.Ordinal).Skip(14))File.Delete(old);
                }
            } catch(Exception ex){_log.LogWarning(ex,"MisioFlix watch history daily backup failed");}
        } catch { _db=null; _active.Clear(); throw; }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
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
        if(titles.TryGetValue(root,out var title)) return title;
        title=new Title(); var r=new Round();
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
                _active[key]=(savedRound.Number,now);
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
                _active[key]=(r.Number,now);
                var entry=r.Items[e.Item.Id]; if(entry.State!="watched") { if(entry.State=="unwatched"&&entry.Credited)entry.Credited=false; entry.State="started"; }
                entry.LastStarted=now; r.LastPlayback=now;
                if(entry.State!="watched" && e.PlaybackPositionTicks is long startPos && startPos>0)entry.Position=startPos;
                title.Changes.Add(new(DateTimeOffset.UtcNow,e.Item.Id,"start",r.Number)); Save();
            }
            if(!_active.TryGetValue(key,out var round) || round.Round!=r.Number) { if(stop){_active.Remove(key);_closed[key]=now;} continue; }
            _active[key]=(r.Number,now);
            var item=r.Items[e.Item.Id];
            if(completed && item.State!="watched") { Credit(item); Recalculate(title,r); title.Changes.Add(new(DateTimeOffset.UtcNow,e.Item.Id,"complete",r.Number)); Save(); }
            else if(item.State!="watched" && e.PlaybackPositionTicks is long pos && (stop || Math.Abs(pos-item.Position)>=TimeSpan.TicksPerSecond*15)) { item.Position=Math.Max(0,pos); Save(); }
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
            Credit(e);Recalculate(t,r);t.Changes.Add(new(DateTimeOffset.UtcNow,item.Id,"next",r.Number));Save();
        }});
    }
    private static bool Pending(Title t,Guid root,Guid id,Entry entry)
    {
        if(!t.MalStates.TryGetValue(entry.Season!=Guid.Empty?entry.Season:root,out var remote) && !t.MalStates.TryGetValue(root,out remote))return false;
        if(entry.Count<=remote.Count)return false;
        return !(entry.Season!=Guid.Empty && entry.Count==remote.Count+1 && entry.Number>0 && remote.Episodes>=entry.Number &&
            (remote.Rewatching || (remote.Count==0 && remote.Status=="watching")));
    }
    public Snapshot? Read(Guid userId, BaseItem item)
    {
        lock(_gate) {
            if(!Db.TryGetValue(userId,out var titles) || !titles.TryGetValue(Root(item),out var t)) return null;
            var r=t.Rounds[^1];
            if(item is Movie or Episode) return r.Items.TryGetValue(item.Id,out var e)?new(e.State,e.Count,r.Number,e.Position,Pending(t,Root(item),item.Id,e)):null;
            var entries=r.Items.Values.Where(e=>item is not Season || e.Season==item.Id).ToArray();
            if(entries.Length==0)return null;
            var state=entries.All(e=>e.State=="watched")?"watched":entries.Any(e=>e.State!="unwatched")?"started":"unwatched";
            var count=item is Season?t.SeasonCounts.GetValueOrDefault(item.Id):t.Count;
            return new(state,count,r.Number,0,(t.MalCounts.TryGetValue(item.Id,out var remoteCount)&&count>remoteCount)||entries.Any(e=>Pending(t,Root(item),item.Id,e)));
        }
    }
    public sealed record ResumeCandidate(Guid Catalog,Guid Item,long Position,DateTimeOffset LastPlayback);
    public ResumeCandidate[] ResumeCandidates(Guid userId)
    {
        try { lock(_gate) {
            if(!Db.TryGetValue(userId,out var titles))return Array.Empty<ResumeCandidate>();
            var result=new List<ResumeCandidate>();
            foreach(var (id,t) in titles) {
                var r=t.Rounds[^1];if(r.LastPlayback is not DateTimeOffset last)continue;
                var next=r.Items.Where(k=>k.Value.State!="watched").Select(k=>(Item:_library.GetItemById(k.Key),Entry:k.Value))
                    .Where(x=>x.Item is Movie or Episode)
                    .OrderByDescending(x=>x.Entry.State=="started").ThenByDescending(x=>x.Entry.LastStarted)
                    .ThenBy(x=>x.Item is Episode ep?ep.ParentIndexNumber??int.MaxValue:0)
                    .ThenBy(x=>x.Item is Episode ep?ep.IndexNumber??int.MaxValue:0).FirstOrDefault();
                if(next.Item is not null)result.Add(new(id,next.Item.Id,next.Entry.Position,last));
            }
            return result.OrderByDescending(x=>x.LastPlayback).ToArray();
        }}catch(Exception ex){_log.LogWarning(ex,"MisioFlix watch history resume unavailable");return Array.Empty<ResumeCandidate>();}
    }
    public void ImportMal(Guid userId, BaseItem item,MalProgress progress)
    {
        var count=progress.Count;
        if(count<0 || item is not (Movie or Series or Season))return;
        var user=_users.GetUserById(userId);if(user is null)return;
        lock(_gate) {
            var t=Ensure(user,item);var r=t.Rounds[^1];bool changed=!t.MalStates.TryGetValue(item.Id,out var oldRemote)||oldRemote!=progress;
            t.MalCounts[item.Id]=count;t.MalStates[item.Id]=progress;
            // Only establish an imported baseline before any local viewing/manual edit.
            // Never change a locally active round or a native resumable position.
            bool baseline=count>0 && r.LastPlayback is null && !t.Changes.Any(c=>c.Action!="mal-import") && !r.Items.Values.Any(e=>e.State=="started");
            if((item is Series or Movie) && t.Count<count){t.Count=count;changed=true;}
            foreach(var group in r.Items.Values.Where(e=>item is not Season || e.Season==item.Id).GroupBy(e=>e.Season)) {
                if(group.Key!=Guid.Empty && t.SeasonCounts.GetValueOrDefault(group.Key)<count){t.SeasonCounts[group.Key]=count;changed=true;}
                foreach(var e in group){
                    if(e.Count<count){e.Count=count;changed=true;}
                    if(baseline && e.State!="watched"){e.State="watched";e.Credited=true;e.Position=0;changed=true;}
                }
                if(baseline && group.Key!=Guid.Empty && group.All(e=>e.State=="watched"))r.CreditedSeasons.Add(group.Key);
            }
            var seasons=r.Items.Values.Select(e=>e.Season).Where(id=>id!=Guid.Empty).Distinct().ToArray();
            if(seasons.Length>0) {
                var floor=seasons.Min(id=>t.SeasonCounts.GetValueOrDefault(id));
                if(t.Count<floor){t.Count=floor;changed=true;}
            }
            if(baseline && r.Items.Count>0 && r.Items.Values.All(e=>e.State=="watched"))r.Completed??=DateTimeOffset.UtcNow;
            if(changed){t.Changes.Add(new(DateTimeOffset.UtcNow,item.Id,"mal-import",r.Number));Save();}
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
            t.Changes.Add(new(DateTimeOffset.UtcNow,e.Item.Id,e.UserData.Played?"manual-watched":"manual-unwatched",r.Number));Save();
        }
    });
    private void Safe(Action a){try{a();}catch(Exception ex){_log.LogWarning(ex,"MisioFlix watch history operation failed");}}
    private void Start(object? s,PlaybackProgressEventArgs e)=>Safe(()=>Playback(e,true,false,false));
    private void Progress(object? s,PlaybackProgressEventArgs e)=>Safe(()=>Playback(e,false,false,false));
    private void Stop(object? s,PlaybackStopEventArgs e)=>Safe(()=>Playback(e,false,true,e.PlayedToCompletion));
    public Task StartAsync(CancellationToken c){_sessions.PlaybackStart+=Start;_sessions.PlaybackProgress+=Progress;_sessions.PlaybackStopped+=Stop;_data.UserDataSaved+=Manual;return Task.CompletedTask;}
    public Task StopAsync(CancellationToken c){_sessions.PlaybackStart-=Start;_sessions.PlaybackProgress-=Progress;_sessions.PlaybackStopped-=Stop;_data.UserDataSaved-=Manual;return Task.CompletedTask;}
}
