using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Configuration affects classification; store only a hash, never paths or credentials.
    internal static string SharedHomeStamp()
    {
        var config = Plugin.Instance?.Configuration;
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 2, configured = config?.LibraryPathsConfigured, revision = config?.LibraryPathsRevision, libraries = config?.LibraryPaths,
            animeRoot = config?.AnimeRoot, animeOriginalRoot = config?.AnimeOriginalRoot
        })));
    }

    internal static string SharedHomeLanguageRevision => _languageIndex.Revision;
    internal string SharedHomeStorageFolder => _sharedHomeCatalog.Folder;
    internal bool SharedHomePreferredStorage => string.Equals(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(_sharedHomeCatalog.Folder)),
        "misioflix-catalog-cache-v1", StringComparison.Ordinal);
    private StartupCatalogRow? ProjectSharedHomeRow(BaseItem item, LanguageIndexSnapshot languageSnapshot, long generation, StartupCatalogRow? previous = null)
    {
        var type = item switch { Movie => "Movie", Series => "Series", Season => "Season", _ => "" };
        if (type.Length == 0) return null;
        var folders = _library.GetCollectionFolders(item).ToArray();
        var membership = folders.Select(folder => folder.Id.ToString("N")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var anime = AnimeSourceForLibraryMembership(membership, item.Path).Length != 0 ||
            (Plugin.Instance?.Configuration?.LibraryPathsConfigured != true && folders.Any(folder => folder.Name.Contains("anime", StringComparison.OrdinalIgnoreCase)));
        // Keep ordinary seasons as skip markers; the Home wire contract still
        // excludes them. This avoids a native membership lookup for each one.
        // The disk projection's NFO values are only hints: HTTP never consumes
        // them without a current path/file check. On restart avoid re-reading
        // unchanged rows merely to reproduce those hints.
        var reuseHint = anime && previous is { anime: true } && previous.type == type &&
            previous.library_ids.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(membership);
        var local = anime && !reuseHint ? ReadNfo(item.Path, type, copyGenres: false, technicalIndex: _technicalNfoIndex,
            technicalGeneration: generation, technicalItem: item.Id, rememberParsed: false) : null;
        var id = item.Id.ToString("N");
        return new StartupCatalogRow(id, membership, anime, type,
            item is Season season ? season.SeriesId.ToString("N") : string.Empty,
            anime ? (reuseHint ? previous!.genres : local?.Genres.ToArray() ?? Array.Empty<string>()) : item.Genres?.ToArray() ?? Array.Empty<string>(),
            item.DateCreated.ToString("O", CultureInfo.InvariantCulture),
            KnownPolishAudio(id, languageSnapshot), KnownSubtitles(id, "pl", languageSnapshot),
            KnownSubtitles(id, "en", languageSnapshot), KnownOtherLanguage(id, false, languageSnapshot),
            KnownOtherLanguage(id, true, languageSnapshot), reuseHint ? previous!.mal_id : local?.MalId);
    }

    // One technical projection shared by all profiles, with no user tokens, grants,
    // playback history or user data. HTTP consumption separately authorizes each row.
    internal async Task<(int Rows, int Nfo, bool Saved)> PrepareSharedHomeCatalogAsync(CancellationToken cancel, Func<bool> busy)
    {
        const int maxItems = 8192;
        cancel.ThrowIfCancellationRequested();
        var started = DateTimeOffset.UtcNow;
        var sharedGeneration = _sharedHomeCatalog.Begin();
        var generation = _technicalNfoIndex.Begin();
        await EnsureLanguageIndexAsync(cancel).ConfigureAwait(false);
        var languageSnapshot = _languageIndex;
        var stamp = SharedHomeStamp();
        if (busy() || !_sharedHomeCatalog.CanWriteShared()) return (0, 0, false);
        var previousRows = _sharedHomeCatalog.ReadShared(stamp, languageSnapshot.Revision)?.Rows
            .ToDictionary(row => Guid.Parse(row.id));
        var items = _library.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series, BaseItemKind.Season },
            EnableTotalRecordCount = false,
            Limit = maxItems + 1
        });
        if (items.Count > maxItems) return (0, 0, false);
        var rows = new List<StartupCatalogRow>(items.Count);
        var seen = new HashSet<Guid>();
        var warmed = 0;
        var scanned = 0;
        foreach (var item in items)
        {
            cancel.ThrowIfCancellationRequested();
            if (++scanned % 32 == 0) await Task.Delay(20, cancel).ConfigureAwait(false);
            if (Plugin.Instance?.Configuration is not { Enabled: true, WebHomeEnabled: true }) return (rows.Count, warmed, false);
            if (busy()) return (rows.Count, warmed, false);
            if (!seen.Add(item.Id)) continue;
            StartupCatalogRow? previous = null;
            previousRows?.TryGetValue(item.Id, out previous);
            var row = ProjectSharedHomeRow(item, languageSnapshot, generation, previous);
            if (row is null) continue;
            if (row.anime) warmed++;
            rows.Add(row);
        }
        cancel.ThrowIfCancellationRequested();
        if (busy()) return (rows.Count, warmed, false);
        _technicalNfoIndex.Flush(generation);
        // Never replace a complete snapshot after a configuration/index change,
        // reset, partial scan or cancellation.
        if (stamp != SharedHomeStamp() || languageSnapshot.Revision != _languageIndex.Revision ||
            Plugin.Instance?.Configuration is not { Enabled: true, WebHomeEnabled: true }) return (rows.Count, warmed, false);
        var saved = _sharedHomeCatalog.SaveShared(sharedGeneration, stamp, languageSnapshot.Revision, started, rows.ToArray());
        return (rows.Count, warmed, saved);
    }
    internal async Task<bool> UpdateSharedHomeCatalogAsync(Guid[] ids, CancellationToken cancel, Func<bool> busy)
    {
        if (busy() || !_sharedHomeCatalog.CanWriteShared()) return false;
        await EnsureLanguageIndexAsync(cancel).ConfigureAwait(false);
        var language = _languageIndex;
        var stamp = SharedHomeStamp();
        var sharedGeneration = _sharedHomeCatalog.Begin();
        var generation = _technicalNfoIndex.Begin();
        var saved = _sharedHomeCatalog.ReadShared(stamp, language.Revision);
        if (saved is null) { MisioFlixCatalogWarmupHostedService.Changes.RequestFull(); return false; }
        var started = DateTimeOffset.UtcNow;
        var rows = saved.Rows.ToDictionary(row => Guid.Parse(row.id));
        var pending = ids.ToHashSet();
        // A series can move or disappear with its seasons. Recheck its old
        // children and its current native seasons, not the entire library.
        foreach (var id in ids)
        {
            cancel.ThrowIfCancellationRequested();
            if (busy()) return false;
            var item = _library.GetItemById(id);
            if (item is Series || (rows.TryGetValue(id, out var previous) && previous.type == "Series"))
            {
                foreach (var old in saved.Rows)
                    if (old.type == "Season" && Guid.TryParse(old.parent_series_id, out var parent) && parent == id)
                        pending.Add(Guid.Parse(old.id));
                if (item is Series)
                {
                    var seasons = _library.GetItemList(new InternalItemsQuery
                    {
                        ParentId = id, Recursive = false, IncludeItemTypes = new[] { BaseItemKind.Season },
                        EnableTotalRecordCount = false, Limit = 8193
                    });
                    if (seasons.Count > 8192) { MisioFlixCatalogWarmupHostedService.Changes.RequestFull(); return false; }
                    foreach (var season in seasons) pending.Add(season.Id);
                }
            }
        }
        var scanned = 0;
        foreach (var id in pending)
        {
            cancel.ThrowIfCancellationRequested();
            if (busy() || Plugin.Instance?.Configuration is not { Enabled: true, WebHomeEnabled: true }) return false;
            if (++scanned % 32 == 0) await Task.Delay(20, cancel).ConfigureAwait(false);
            var item = _library.GetItemById(id);
            var row = item is null ? null : ProjectSharedHomeRow(item, language, generation);
            if (row is null) rows.Remove(id); else rows[id] = row;
        }
        // Orphaned seasons must never survive a deleted series.
        foreach (var row in rows.Values.Where(row => row.type == "Season" &&
            (!Guid.TryParse(row.parent_series_id, out var parent) || !rows.ContainsKey(parent))).ToArray())
            rows.Remove(Guid.Parse(row.id));
        cancel.ThrowIfCancellationRequested();
        if (busy() || stamp != SharedHomeStamp() || language.Revision != _languageIndex.Revision) return false;
        _technicalNfoIndex.Flush(generation);
        return _sharedHomeCatalog.SaveShared(sharedGeneration, stamp, language.Revision, started, rows.Values.ToArray());
    }

}

public sealed class MisioFlixCatalogWarmupHostedService : BackgroundService
{
    internal static readonly SharedHomeChanges Changes = new();
    private static long _pauseUntil;
    internal static void PauseAfterDiagnosticReset()
    {
        Interlocked.Exchange(ref _pauseUntil, DateTime.UtcNow.AddMinutes(2).Ticks);
        Changes.RequestFull();
    }
    private static bool ResetPause => DateTime.UtcNow.Ticks < Interlocked.Read(ref _pauseUntil);
    private readonly IServiceScopeFactory _scopes;
    private readonly ILibraryManager _library;
    private readonly ISessionManager _sessions;
    private readonly ILogger<MisioFlixCatalogWarmupHostedService> _logger;
    private readonly ITaskManager _tasks;
    private readonly MisioFlixNfoCollectionsService _nfo;
    public MisioFlixCatalogWarmupHostedService(IServiceScopeFactory scopes, ILibraryManager library,
        ISessionManager sessions, ITaskManager tasks, MisioFlixNfoCollectionsService nfo, ILogger<MisioFlixCatalogWarmupHostedService> logger)
    { _scopes = scopes; _library = library; _sessions = sessions; _tasks = tasks; _nfo = nfo; _logger = logger; }

    private sealed record MemoryTrimResult(DateTimeOffset LastRunUtc, int RemovedNfo, int RemovedSeasons,
        long WorkingSetBefore, long WorkingSetAfter, long ManagedBefore, long ManagedAfter);
    private static volatile MemoryTrimResult? _lastMemoryTrim;
    private static int _memoryRequested;
    private static int _memoryRunning;
    internal static object MemoryMaintenanceState(string? outcome = null) => new
    {
        queued = Volatile.Read(ref _memoryRequested) != 0,
        automatic = Plugin.Instance?.Configuration.AutoTrimIdleMemory == true, last = _lastMemoryTrim, outcome
    };
    internal static object RequestMemoryMaintenance()
    {
        Interlocked.Exchange(ref _memoryRequested, 1);
        return MemoryMaintenanceState();
    }
    private bool MemoryBusy(bool requireIdle)
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-5);
        // An explicit immediate request ignores only recent session activity.
        // Paused/playing video, scans, background tasks and catalog work always block.
        return ResetPause || _library.IsScanRunning || _nfo.IsBusy ||
            (Plugin.Instance?.Configuration.WebHomeEnabled == true && !Changes.IsReady) ||
            _tasks.ScheduledTasks.Any(task => task.State != TaskState.Idle) ||
            _sessions.Sessions.Any(session => session.NowPlayingItem is not null ||
                (requireIdle && (session.LastActivityDate > cutoff || session.LastPlaybackCheckIn > cutoff)));
    }
    internal object RunMemoryMaintenanceNow(CancellationToken cancel)
        => MemoryMaintenanceState(RunMemoryMaintenance(requireIdle: false, cancel));
    private string RunMemoryMaintenance(bool requireIdle, CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return "disabled";
        // Never run two trims at once, including a scheduled trim racing an admin request.
        if (Interlocked.CompareExchange(ref _memoryRunning, 1, 0) != 0) return "running";
        var queued = false;
        var completed = false;
        try
        {
            cancel.ThrowIfCancellationRequested();
            if (MemoryBusy(requireIdle)) return "blocked";
            queued = Interlocked.Exchange(ref _memoryRequested, 0) != 0;
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var before = process.WorkingSet64;
            var managedBefore = GC.GetTotalMemory(false);
            var interrupted = false;
            bool CheckBusy()
            {
                if (interrupted) return true;
                interrupted = Plugin.Instance?.Configuration.Enabled != true || MemoryBusy(requireIdle);
                return interrupted;
            }
            // Same one-hour expiry policy and periodic native busy checks for both modes.
            var removed = MisioFlixCatalogService.TrimIdleMetadata(CheckBusy, cancel);
            process.Refresh();
            var result = new MemoryTrimResult(DateTimeOffset.UtcNow, removed.Nfo, removed.Seasons,
                before, process.WorkingSet64, managedBefore, GC.GetTotalMemory(false));
            _lastMemoryTrim = result;
            completed = !interrupted;
            if (!requireIdle || queued || removed.Nfo != 0 || removed.Seasons != 0)
                _logger.LogInformation("MisioFlix memory maintenance: expired NFO={Nfo}, season probes={Seasons}, working set before/after={Before}/{After} bytes, managed before/after={ManagedBefore}/{ManagedAfter} bytes; no forced GC",
                    result.RemovedNfo, result.RemovedSeasons, result.WorkingSetBefore, result.WorkingSetAfter, result.ManagedBefore, result.ManagedAfter);
            return completed ? "completed" : "interrupted";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "MisioFlix memory maintenance skipped/failed");
            return "failed";
        }
        finally
        {
            // Keep a previously queued request if the run was interrupted or failed.
            // A new request arriving during a successful run is not consumed here.
            if (queued && !completed) Interlocked.Exchange(ref _memoryRequested, 1);
            Volatile.Write(ref _memoryRunning, 0);
        }
    }
    private void TryMemoryMaintenance(CancellationToken cancel, ref DateTimeOffset nextCheck, ref DateTimeOffset nextManualCheck)
    {
        var now = DateTimeOffset.UtcNow;
        var config = Plugin.Instance?.Configuration;
        var requested = Volatile.Read(ref _memoryRequested) != 0;
        if (config?.Enabled != true || (!(config.AutoTrimIdleMemory && now >= nextCheck) && !(requested && now >= nextManualCheck))) return;
        nextCheck = now.AddMinutes(15);
        nextManualCheck = now.AddSeconds(30);
        RunMemoryMaintenance(requireIdle: true, cancel);
    }

    private bool Busy() => ResetPause || _sessions.Sessions.Any(session => session.NowPlayingItem is not null);
    private void OnChanged(object? sender, ItemChangeEventArgs args)
    {
        // Only enqueue identifiers; no filesystem or database work in the
        // Jellyfin event thread. Structural folders need a fresh projection.
        if (args.Item is Movie or Series or Season) Changes.Add(args.Item.Id);
        else if (args.Item is Episode episode) Changes.Add(episode.SeriesId);
        else if (args.Item is Folder) Changes.RequestFull();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _library.ItemAdded += OnChanged;
        _library.ItemUpdated += OnChanged;
        _library.ItemRemoved += OnChanged;
        try
        {
            Changes.RequestFull();
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false);
            string? lastStamp = null, lastLanguage = null;
            var retryAfter = DateTimeOffset.MinValue;
            var failureCount = 0;
            var storageLogged = false;
            var nextMemoryCheck = DateTimeOffset.UtcNow.AddMinutes(15);
            var nextManualMemoryCheck = DateTimeOffset.MinValue;
            while (!stoppingToken.IsCancellationRequested)
            {
                if (Plugin.Instance?.Configuration is { Enabled: true, WebHomeEnabled: true })
                {
                    var stamp = MisioFlixCatalogService.SharedHomeStamp();
                    var language = MisioFlixCatalogService.SharedHomeLanguageRevision;
                    if (stamp != lastStamp || language != lastLanguage) Changes.RequestFull();
                    if (DateTimeOffset.UtcNow >= retryAfter && !Busy() && Changes.Take() is { } batch)
                    {
                        var success = false;
                        var operation = batch.Full ? "sharedHomePrepare" : "sharedHomeUpdate";
                        var measure = MisioFlixDiagnostics.Begin(operation);
                        var workStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                        try
                        {
                            using var scope = _scopes.CreateScope();
                            var catalog = scope.ServiceProvider.GetRequiredService<MisioFlixCatalogService>();
                            if (!storageLogged)
                            {
                                _logger.LogInformation("MisioFlix shared Home storage: {Folder}, preferred={Preferred}",
                                    catalog.SharedHomeStorageFolder, catalog.SharedHomePreferredStorage);
                                storageLogged = true;
                            }
                            if (batch.Full)
                            {
                                var result = await catalog.PrepareSharedHomeCatalogAsync(stoppingToken, Busy).ConfigureAwait(false);
                                success = result.Saved;
                                _logger.LogInformation("MisioFlix shared Home preparation: {Rows} rows, {Anime} anime rows, persisted={Saved}",
                                    result.Rows, result.Nfo, result.Saved);
                            }
                            else
                            {
                                success = await catalog.UpdateSharedHomeCatalogAsync(batch.Ids, stoppingToken, Busy).ConfigureAwait(false);
                                _logger.LogDebug("MisioFlix shared Home update: {Count} changed IDs, persisted={Saved}", batch.Ids.Length, success);
                            }
                            if (success) { lastStamp = stamp; lastLanguage = MisioFlixCatalogService.SharedHomeLanguageRevision; }
                        }
                        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                        catch (Exception ex) { _logger.LogWarning(ex, "MisioFlix shared Home preparation/update failed; ordinary reads remain available"); }
                        finally
                        {
                            Changes.Finish(batch, success);
                            failureCount = success ? 0 : Math.Min(failureCount + 1, 5);
                            retryAfter = success ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow.AddSeconds(Math.Min(900, 60 * (1 << (failureCount - 1))));
                            if (measure is long gen)
                            {
                                MisioFlixDiagnostics.Complete(operation, gen, System.Diagnostics.Stopwatch.GetElapsedTime(workStarted).TotalMilliseconds, !success);
                                MisioFlixDiagnostics.CountWork(gen, ("sharedHomePublished", success ? 1 : 0),
                                    ("sharedHomeDeferredOrFailed", success ? 0 : 1));
                            }
                        }
                    }
                }
                else { Changes.RequestFull(); lastStamp = null; lastLanguage = null; }
                TryMemoryMaintenance(stoppingToken, ref nextMemoryCheck, ref nextManualMemoryCheck);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            _library.ItemAdded -= OnChanged;
            _library.ItemUpdated -= OnChanged;
            _library.ItemRemoved -= OnChanged;
            Changes.RequestFull();
        }
    }
}
