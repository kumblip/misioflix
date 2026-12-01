using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MisioFlix.Services;

// A read-only MAL integration: capture Jellyfin's own persisted user data.
// This journal never changes Jellyfin user data or calls MAL.
public sealed class MisioFlixMalLocalWatchService : IHostedService
{
    public sealed record Change(int MalId, Guid ItemId, Guid CatalogId, Guid? SeasonId,
        int? Episode, string Title, bool Played, bool Resuming, bool Manual, DateTimeOffset At,
        int? BaselineEpisodes=null, int? BaselineTotal=null, bool Settled=false);
    public sealed record Rewatch(int MalId, Guid CatalogId, Guid? SeasonId, string Title,
        bool FirstCompletion, int? Target, DateTimeOffset At, Guid LastCompletion);
    private sealed record Active(Guid Token, string User, int Account, int MalId, Guid CatalogId, Guid? SeasonId, string Title, int Episode, int? Total, DateTimeOffset StartedAt, bool WasCompleted, int? BaselineCount);
    private readonly Dictionary<string,Active> _active=new(StringComparer.Ordinal);
    private readonly ISessionManager _sessions;
    private readonly IUserDataManager _data;
    private readonly ILibraryManager _library;
    private readonly MisioFlixMalService _mal;
    private readonly MisioFlixMalArchiveService _archive;
    private readonly Dictionary<string,(DateTimeOffset At,Dictionary<int,MalFrameEntry> Entries)> _baselines = new();
    private readonly ILogger<MisioFlixMalLocalWatchService> _log;
    private readonly string _root;
    private readonly object _gate = new();
    public MisioFlixMalLocalWatchService(ISessionManager sessions, IUserDataManager data, ILibraryManager library,
        MisioFlixMalService mal, MisioFlixMalArchiveService archive, IApplicationPaths paths, ILogger<MisioFlixMalLocalWatchService> log)
    { _sessions=sessions; _data=data; _library=library; _mal=mal; _archive=archive; _log=log; _root=Path.Combine(paths.DataPath,"misioflix","mal","local-watch"); }
    public Task StartAsync(CancellationToken cancel) { _data.UserDataSaved += Saved; _sessions.PlaybackStart += Started; _sessions.PlaybackStopped += Stopped; return Task.CompletedTask; }
    public Task StopAsync(CancellationToken cancel) { _data.UserDataSaved -= Saved; _sessions.PlaybackStart -= Started; _sessions.PlaybackStopped -= Stopped; lock(_gate)_active.Clear(); return Task.CompletedTask; }
    private string Folder(string user, int account) => Path.Combine(_root, Guid.Parse(user).ToString("N"), account.ToString(System.Globalization.CultureInfo.InvariantCulture));
    private string RewatchFile(string user,int account,int malId) => Path.Combine(Folder(user,account),"rewatches",malId.ToString(System.Globalization.CultureInfo.InvariantCulture)+".json");
    private static string? PlaybackKey(Guid user, PlaybackProgressEventArgs e)
    {
        var device=!string.IsNullOrWhiteSpace(e.DeviceId)?e.DeviceId:e.Session?.Id;
        return string.IsNullOrWhiteSpace(device)||e.Item is null?null:$"{user:N}:{device}:{e.Item.Id:N}";
    }
    private void Started(object? sender, PlaybackProgressEventArgs e)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true||e.Item is not Episode&&e.Item is not Movie||e.Users is null)return;
        try
        {
            BaseItem target=e.Item; Guid catalog=target.Id; Guid? season=null; int episode=0;
            if(e.Item is Episode ep)
            {
                if(ep.IndexNumber.GetValueOrDefault()<=0||ep.ParentIndexNumber.GetValueOrDefault()<=0||ep.SeriesId==Guid.Empty||ep.SeasonId==Guid.Empty||_library.GetItemById(ep.SeasonId) is not Season actual)return;
                target=actual;catalog=ep.SeriesId;season=ep.SeasonId;episode=ep.IndexNumber!.Value;
            }
            var id=MisioFlixCatalogService.LocalMalWatchId(_library,target,season.HasValue?"Season":"Movie");
            if(id is not >0)return;
            foreach(var player in e.Users)
            {
                var user=player.Id.ToString("N");var key=PlaybackKey(player.Id,e);var account=_mal.LinkedMalAccountId(user);
                if(key is null||account<=0)continue;
                lock(_gate)
                {
                    foreach(var stale in _active.Where(x=>x.Value.StartedAt<DateTimeOffset.UtcNow.AddHours(-12)).Select(x=>x.Key).ToArray())_active.Remove(stale);
                    if(_active.ContainsKey(key))continue;
                    var known=KnownAtStart(user,account,id.Value);
                    // Do not assume the highest locally available episode is the finale.
                    if(season.HasValue&&(known?.TotalEpisodes is not >0||episode!=known.TotalEpisodes))continue;
                    // Concurrent playback of the same MAL finale (including PL/ENG)
                    // is one pending completion, not two. A later new start after
                    // all stops receives a new token.
                    var concurrent=_active.Values.FirstOrDefault(x=>x.User==user&&x.Account==account&&x.MalId==id.Value);
                    if(concurrent is not null){_active[key]=concurrent;continue;}
                    known=Known(user,account,id.Value);
                    if(season.HasValue&&(known?.TotalEpisodes is not >0||episode!=known.TotalEpisodes))continue;
                    var previous=MisioFlixMalJournalFiles.Read<Rewatch>(RewatchFile(user,account,id.Value));
                    var first=previous?.FirstCompletion==true;
                    // Migration: existing 168 completion evidence is retained, not
                    // turned into an invented historical count.
                    if(!first&&known?.Status!="completed"&&previous is null)
                    {
                        var rows=Read(user,account).Where(x=>x.MalId==id.Value&&x.Played).ToArray();
                        first=season.HasValue?rows.GroupBy(x=>x.SeasonId).Any(g=>
                        {
                            var prefix=g.Max(x=>x.BaselineEpisodes??0);
                            var numbers=g.Select(x=>x.Episode).ToHashSet();
                            while(prefix<episode&&numbers.Contains(prefix+1))prefix++;
                            return prefix>=episode&&numbers.Contains(episode);
                        }):rows.Any(x=>x.Episode is null);
                    }
                    var completed=known?.Status=="completed";
                    int? count=known?.TimesRewatched;
                    if(previous?.Target is int pending)count=Math.Max(pending,count??0);
                    else if(first&&!completed)count??=0; // previous first local completion, no completed rewatch yet
                    _active[key]=new Active(Guid.NewGuid(),user,account,id.Value,catalog,season,target.Name??"",episode,known?.TotalEpisodes,DateTimeOffset.UtcNow,completed||first||previous?.Target.HasValue==true,count);
                }
            }
        }
        catch(Exception ex){_log.LogWarning(ex,"MisioFlix MAL: cannot track playback start");}
    }
    private MalFrameEntry? KnownAtStart(string user,int account,int id)
    {
        var key=user+":"+account;
        if(!_baselines.TryGetValue(key,out var baseline)||baseline.At<DateTimeOffset.UtcNow.AddMinutes(-2))
        {
            baseline=(DateTimeOffset.UtcNow,_archive.ReadCombinedFrameEntries(user,account)??new());
            _baselines[key]=baseline;
        }
        return baseline.Entries.GetValueOrDefault(id);
    }
    private MalFrameEntry? Known(string user,int account,int id) => _archive.ReadCombinedFrameEntries(user,account)?.GetValueOrDefault(id);
    private void Stopped(object? sender,PlaybackStopEventArgs e)
    {
        if(e.Users is null)return;
        try
        {
            foreach(var player in e.Users)
            {
                var key=PlaybackKey(player.Id,e);if(key is null)continue;
                lock(_gate)
                {
                    if(!_active.Remove(key,out var active)||!e.PlayedToCompletion||Plugin.Instance?.Configuration.Enabled!=true)continue;
                    var user=player.Id.ToString("N");var account=active.Account;
                    if(_mal.LinkedMalAccountId(user)!=account)continue;
                    var known=Known(user,account,active.MalId);
                    if(active.SeasonId.HasValue&&(active.Total is not >0||active.Episode!=active.Total||known?.TotalEpisodes is >0&&known.TotalEpisodes!=active.Total))continue;
                    var file=RewatchFile(user,account,active.MalId);
                    var previous=MisioFlixMalJournalFiles.Read<Rewatch>(file);
                    if(previous?.LastCompletion==active.Token)continue;
                    var first=previous?.FirstCompletion==true;
                    var target=previous?.Target;
                    // Count against the state before this playback, not a remote
                    // edit made during it. A missing completed counter is unknown.
                    if(active.WasCompleted)
                    {
                        if(active.BaselineCount is not >=0)continue;
                        target=Math.Max(target??0,checked(active.BaselineCount.Value+1));
                    }
                    else first=true;
                    MisioFlixMalJournalFiles.Write(file,new Rewatch(active.MalId,active.CatalogId,active.SeasonId,active.Title,first,target,DateTimeOffset.UtcNow,active.Token));
                    // Other simultaneous clients already represent this completion.
                    foreach(var duplicate in _active.Where(x=>x.Value.Token==active.Token).Select(x=>x.Key).ToArray())_active.Remove(duplicate);
                }
            }
        }
        catch(Exception ex){_log.LogWarning(ex,"MisioFlix MAL: cannot record completed playback");}
    }
    public Rewatch[] ReadRewatches(string user,int account,Dictionary<int,MalFrameEntry>? entries)
    {
        lock(_gate)
        {
            if(account<=0||_mal.LinkedMalAccountId(user)!=account)return Array.Empty<Rewatch>();
            var folder=Path.Combine(Folder(user,account),"rewatches");var result=new List<Rewatch>();
            foreach(var file in MisioFlixMalJournalFiles.Paths(folder))
            {
                var row=MisioFlixMalJournalFiles.Read<Rewatch>(file);if(row is null)continue;
                if(entries?.TryGetValue(row.MalId,out var confirmed)==true&&confirmed.Status=="completed"&&confirmed.ObservedAt>=row.At)
                {
                    var first=false;
                    var countAt=confirmed.RewatchObservedAt??(confirmed.TimesRewatched.HasValue?confirmed.ObservedAt:null);
                    int? target=row.Target.HasValue&&!(countAt>=row.At&&confirmed.TimesRewatched>=row.Target)?row.Target:null;
                    if(first!=row.FirstCompletion||target!=row.Target)
                    {
                        row=row with {FirstCompletion=first,Target=target};
                        // Retain a tiny receipt, never resurrect an acknowledged update from an old backup.
                        MisioFlixMalJournalFiles.Write(file,row);
                    }
                }
                if(row.FirstCompletion||row.Target.HasValue)result.Add(row);
            }
            return result.ToArray();
        }
    }
    private void Saved(object? sender, UserDataSaveEventArgs e)
    {
        if (Plugin.Instance?.Configuration.Enabled != true || e.UserId == Guid.Empty || e.Item is null || e.UserData is null) return;
        var manual=e.SaveReason==UserDataSaveReason.TogglePlayed;
        if (!manual && e.SaveReason!=UserDataSaveReason.PlaybackProgress && e.SaveReason!=UserDataSaveReason.PlaybackFinished) return;
        if (e.Item is not Movie && e.Item is not Episode) return;
        try
        {
            var user=e.UserId.ToString("N");
            var account=_mal.LinkedMalAccountId(user);
            if (account<=0) return; // never attach unidentified playback to a different MAL account
            var played=e.UserData.Played;
            var resuming=e.UserData.PlaybackPositionTicks>0;
            BaseItem target=e.Item;
            Guid catalog=e.Item.Id;
            Guid? season=null;
            int? episode=null;
            if (e.Item is Episode ep)
            {
                // No first-season fallback: exact season.nfo only.
                if (ep.IndexNumber.GetValueOrDefault()<=0 || ep.SeasonId==Guid.Empty || ep.SeriesId==Guid.Empty) return;
                if (_library.GetItemById(ep.SeasonId) is not Season actualSeason) return;
                target=actualSeason; catalog=ep.SeriesId; season=ep.SeasonId; episode=ep.IndexNumber;
            }
            var malId=MisioFlixCatalogService.LocalMalWatchId(_library,target,season.HasValue?"Season":"Movie");
            if (!malId.HasValue || malId.Value<=0) return;
            var folder=Folder(user,account);
            var file=Path.Combine(folder,e.Item.Id.ToString("N")+".json");
            lock (_gate)
            {
                Change? old=null;
                old=MisioFlixMalJournalFiles.Read<Change>(file);
                // Do not create a pending change on an unsuccessful / zero-position start.
                if (!manual && !played && !resuming && old is null) return;
                if (old is not null && old.MalId==malId.Value && old.Played==played && old.Resuming==resuming && !manual) return;
                if (_mal.LinkedMalAccountId(user)!=account) return;
                // Keep the last confirmed prefix seen before the local change, not a
                // guessed count based on the episode number. A stale online refresh
                // must not erase a newer local advance. No network I/O here.
                int? baselineEpisodes=old?.MalId==malId.Value?old.BaselineEpisodes:null;
                int? baselineTotal=old?.MalId==malId.Value?old.BaselineTotal:null;
                if (season.HasValue && (played||resuming) && (!baselineEpisodes.HasValue||!baselineTotal.HasValue))
                {
                    var key=user+":"+account;
                    if(!_baselines.TryGetValue(key,out var baseline)||baseline.At<DateTimeOffset.UtcNow.AddMinutes(-2))
                    {
                        try { baseline=(DateTimeOffset.UtcNow,_archive.ReadCombinedFrameEntries(user,account)??new()); }
                        catch(Exception ex) when(ex is IOException or JsonException or UnauthorizedAccessException) { baseline=(DateTimeOffset.UtcNow,new()); }
                        _baselines[key]=baseline;
                    }
                    if(baseline.Entries.TryGetValue(malId.Value,out var known))
                    {
                        baselineEpisodes??=known.Listed?known.EpisodesWatched:0;
                        baselineTotal??=known.TotalEpisodes;
                    }
                }
                var change=new Change(malId.Value,e.Item.Id,catalog,season,episode,target.Name??"",played,resuming,manual,DateTimeOffset.UtcNow,baselineEpisodes,baselineTotal);
                MisioFlixMalJournalFiles.Write(file,change);
            }
        }
        catch(Exception ex) { _log.LogWarning(ex,"MisioFlix MAL: local playback journal save failed"); }
    }
    public Change[] Read(string user, int account, Dictionary<int,MalFrameEntry>? entries=null)
    {
        if (account<=0 || _mal.LinkedMalAccountId(user)!=account) return Array.Empty<Change>();
        lock (_gate)
        {
            var folder=Folder(user,account);
            if (!Directory.Exists(folder)) return Array.Empty<Change>();
            var changes=new List<Change>();
            foreach(var file in MisioFlixMalJournalFiles.Paths(folder))
            {
                var value=MisioFlixMalJournalFiles.Read<Change>(file);
                if(value is null||value.Settled)continue;
                if(value.Played&&!value.Resuming&&entries?.TryGetValue(value.MalId,out var confirmed)==true&&confirmed.Status=="completed"&&confirmed.ObservedAt>=value.At)
                { MisioFlixMalJournalFiles.Write(file,value with {Settled=true});continue; }
                changes.Add(value);
            }
            return _mal.LinkedMalAccountId(user)==account ? changes.OrderBy(x=>x.ItemId).ToArray() : Array.Empty<Change>();
        }
    }
}
