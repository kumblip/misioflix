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
    private static string SharedHash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    // A real virtual-library mapping change can affect every row. Ordinary
    // folder notifications must not be mistaken for such a configuration change.
    private string SharedTopologyStamp() => SharedHash(_library.GetVirtualFolders(false)
        .OrderBy(folder => folder.Name, StringComparer.Ordinal).ThenBy(folder => folder.ItemId, StringComparer.Ordinal)
        .Select(folder => new { folder.Name, folder.ItemId, folder.CollectionType,
            Locations = folder.Locations.OrderBy(path => path, StringComparer.Ordinal).ToArray() }).ToArray());

    // One bounded, request-local native inventory. Revisions compare cheap
    // native metadata and ancestry, without reading NFO or deriving membership
    // for every unchanged title. Cache ancestor lookups within this batch only.
    private sealed class SharedNativeInventory
    {
        private readonly ILibraryManager _library;
        private readonly Dictionary<Guid, BaseItem?> _items = new();
        private readonly Dictionary<Guid, string> _ancestors = new();
        internal SharedNativeInventory(ILibraryManager library, IEnumerable<BaseItem>? items = null)
        {
            _library = library;
            if (items is not null)
                foreach (var item in items) _items.TryAdd(item.Id, item);
        }
        internal BaseItem? Find(Guid id)
        {
            if (!_items.TryGetValue(id, out var item)) _items[id] = item = _library.GetItemById(id);
            return item;
        }
        private string Ancestry(Guid id, int depth)
        {
            if (id == Guid.Empty) return "";
            if (_ancestors.TryGetValue(id, out var cached)) return cached;
            // Do not publish a supposedly complete revision of a cyclic tree.
            if (depth >= 64) throw new InvalidOperationException("Invalid shared Home native ancestry");
            var item = Find(id);
            var result = item is null ? SharedHash(new { id, missing = true }) :
                SharedHash(new { id, item.Path, item.ParentId, item.OwnerId,
                    parent = Ancestry(item.ParentId, depth + 1), owner = Ancestry(item.OwnerId, depth + 1) });
            return _ancestors[id] = result;
        }
        internal string Revision(BaseItem item) => SharedHash(new
        {
            item.Id, item.Path, item.ParentId, item.OwnerId, item.DateCreated, item.DateModified,
            item.Genres, type = item.GetType().Name, series = item is Season season ? season.SeriesId : Guid.Empty,
            parent = Ancestry(item.ParentId, 0), owner = Ancestry(item.OwnerId, 0)
        });
    }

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
    internal async Task<(int Rows, int Nfo, bool Saved)> PrepareSharedHomeCatalogAsync(CancellationToken cancel, Func<bool> busy, Func<Action, bool> publish)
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
        var topology = SharedTopologyStamp();
        var items = _library.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series, BaseItemKind.Season },
            EnableTotalRecordCount = false,
            Limit = maxItems + 1
        });
        if (items.Count > maxItems) return (0, 0, false);
        var inventory = new SharedNativeInventory(_library, items);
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
            rows.Add(row with { SharedNativeRevision = inventory.Revision(item) });
        }
        cancel.ThrowIfCancellationRequested();
        if (busy()) return (rows.Count, warmed, false);
        _technicalNfoIndex.Flush(generation);
        // Never replace a complete snapshot after a configuration/index change,
        // reset, partial scan or cancellation.
        if (stamp != SharedHomeStamp() || languageSnapshot.Revision != _languageIndex.Revision ||
            Plugin.Instance?.Configuration is not { Enabled: true, WebHomeEnabled: true } || topology != SharedTopologyStamp()) return (rows.Count, warmed, false);
        var saved = _sharedHomeCatalog.SaveShared(sharedGeneration, stamp, languageSnapshot.Revision, started, rows.ToArray(), commit =>
        {
            cancel.ThrowIfCancellationRequested();
            return !busy() && stamp == SharedHomeStamp() && languageSnapshot.Revision == _languageIndex.Revision &&
                Plugin.Instance?.Configuration is { Enabled: true, WebHomeEnabled: true } && publish(commit);
        }, topology: topology);
        return (rows.Count, warmed, saved);
    }
    internal async Task<(bool Saved, int Changed, int Inventory)> UpdateSharedHomeCatalogAsync(Guid[] ids, bool reconcile,
        CancellationToken cancel, Func<bool> busy, Func<Action, bool> publish)
    {
        if (busy() || !_sharedHomeCatalog.CanWriteShared()) return (false, 0, 0);
        await EnsureLanguageIndexAsync(cancel).ConfigureAwait(false);
        var language = _languageIndex;
        var stamp = SharedHomeStamp();
        var sharedGeneration = _sharedHomeCatalog.Begin();
        var generation = _technicalNfoIndex.Begin();
        var saved = _sharedHomeCatalog.ReadShared(stamp, language.Revision);
        if (saved is null || saved.SharedTopology is null)
        {
            MisioFlixCatalogWarmupHostedService.Changes.RequestFull(reason: "missing compatible shared snapshot");
            return (false, 0, 0);
        }
        var started = DateTimeOffset.UtcNow;
        var rows = saved.Rows.ToDictionary(row => Guid.Parse(row.id));
        var pending = ids.ToHashSet();
        var topology = saved.SharedTopology;
        var inventoryCount = 0;
        var inventory = new SharedNativeInventory(_library);
        Dictionary<Guid, BaseItem>? current = null;
        Dictionary<Guid, string>? revisions = null;
        if (reconcile)
        {
            if (busy()) return (false, 0, 0);
            if (topology != SharedTopologyStamp())
            {
                MisioFlixCatalogWarmupHostedService.Changes.RequestFull(reason: "virtual library mapping changed");
                return (false, 0, 0);
            }
            // Read only the bounded native inventory. Do not call ProjectSharedHomeRow,
            // GetCollectionFolders or ReadNfo for titles whose revision is unchanged.
            const int maxItems = 8192;
            var items = _library.GetItemList(new InternalItemsQuery
            {
                Recursive = true,
                IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series, BaseItemKind.Season },
                EnableTotalRecordCount = false, Limit = maxItems + 1
            });
            if (items.Count > maxItems) return (false, 0, items.Count);
            current = new Dictionary<Guid, BaseItem>();
            foreach (var item in items) current.TryAdd(item.Id, item);
            inventoryCount = current.Count;
            inventory = new SharedNativeInventory(_library, current.Values);
            revisions = new Dictionary<Guid, string>(current.Count);
            var compared = 0;
            foreach (var (id, item) in current)
            {
                cancel.ThrowIfCancellationRequested();
                if (busy()) return (false, 0, inventoryCount);
                if (++compared % 64 == 0) await Task.Delay(10, cancel).ConfigureAwait(false);
                revisions[id] = inventory.Revision(item);
            }
            pending = SharedHomeChanges.ReconcileIds(rows, revisions, ids);
        }
        var oldSeasonsByParent = saved.Rows.Where(row => row.type == "Season" && Guid.TryParse(row.parent_series_id, out _))
            .ToLookup(row => Guid.Parse(row.parent_series_id));
        var currentSeasonsByParent = current?.Values.OfType<Season>().ToLookup(season => season.SeriesId);
        BaseItem? CurrentItem(Guid id) => current is null ? inventory.Find(id) :
            current.TryGetValue(id, out var item) ? item : null;
        // A series can move or disappear with its seasons. Recheck its old
        // children and its current native seasons, not the entire library.
        foreach (var id in pending.ToArray())
        {
            cancel.ThrowIfCancellationRequested();
            if (busy()) return (false, 0, inventoryCount);
            var item = CurrentItem(id);
            if (item is Series || (rows.TryGetValue(id, out var previous) && previous.type == "Series"))
            {
                foreach (var old in oldSeasonsByParent[id]) pending.Add(Guid.Parse(old.id));
                if (item is Series)
                {
                    if (currentSeasonsByParent is not null)
                        foreach (var season in currentSeasonsByParent[id]) pending.Add(season.Id);
                    else
                    {
                        var seasons = _library.GetItemList(new InternalItemsQuery
                        {
                            ParentId = id, Recursive = false, IncludeItemTypes = new[] { BaseItemKind.Season },
                            EnableTotalRecordCount = false, Limit = 8193
                        });
                        if (seasons.Count > 8192)
                        {
                            MisioFlixCatalogWarmupHostedService.Changes.RequestFull(reason: "series season limit");
                            return (false, 0, inventoryCount);
                        }
                        foreach (var season in seasons) pending.Add(season.Id);
                    }
                }
            }
        }
        var scanned = 0;
        foreach (var id in pending)
        {
            cancel.ThrowIfCancellationRequested();
            if (busy() || Plugin.Instance?.Configuration is not { Enabled: true, WebHomeEnabled: true })
                return (false, scanned, inventoryCount);
            if (++scanned % 32 == 0) await Task.Delay(20, cancel).ConfigureAwait(false);
            var item = CurrentItem(id);
            var row = item is null ? null : ProjectSharedHomeRow(item, language, generation);
            if (row is null) rows.Remove(id);
            else rows[id] = row with { SharedNativeRevision = revisions is not null && revisions.TryGetValue(id, out var revision)
                ? revision : inventory.Revision(item!) };
        }
        // Orphaned seasons must never survive a deleted series.
        foreach (var row in rows.Values.Where(row => row.type == "Season" &&
            (!Guid.TryParse(row.parent_series_id, out var parent) || !rows.ContainsKey(parent))).ToArray())
        {
            var id = Guid.Parse(row.id);
            rows.Remove(id);
            pending.Add(id);
        }
        cancel.ThrowIfCancellationRequested();
        if (busy() || stamp != SharedHomeStamp() || language.Revision != _languageIndex.Revision)
            return (false, pending.Count, inventoryCount);
        if (reconcile && topology != SharedTopologyStamp())
        {
            MisioFlixCatalogWarmupHostedService.Changes.RequestFull(reason: "virtual library mapping changed");
            return (false, pending.Count, inventoryCount);
        }
        _technicalNfoIndex.Flush(generation);
        var accepted = _sharedHomeCatalog.SaveShared(sharedGeneration, stamp, language.Revision, started, rows.Values.ToArray(), commit =>
        {
            cancel.ThrowIfCancellationRequested();
            return !busy() && stamp == SharedHomeStamp() && language.Revision == _languageIndex.Revision &&
                Plugin.Instance?.Configuration is { Enabled: true, WebHomeEnabled: true } && publish(commit);
        }, topology: topology);
        return (accepted, pending.Count, inventoryCount);
    }


}

public sealed partial class MisioFlixCatalogWarmupHostedService : BackgroundService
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
        ISessionManager sessions, ITaskManager tasks, MisioFlixNfoCollectionsService nfo,
        IHostApplicationLifetime lifetime, MediaBrowser.Common.Configuration.IApplicationPaths paths,
        ILogger<MisioFlixCatalogWarmupHostedService> logger)
    {
        _scopes = scopes; _library = library; _sessions = sessions; _tasks = tasks; _nfo = nfo; _logger = logger;
        _lifetime = lifetime;
        _memoryRestartMarker = System.IO.Path.Combine(paths.DataPath, "misioflix", "memory-restart.json");
    }

    private bool Busy()
    {
        var scan = _library.IsScanRunning;
        Changes.ObserveScan(scan);
        return ResetPause || _sessions.Sessions.Any(session => session.NowPlayingItem is not null) || scan || _nfo.IsBusy;
    }
    private void OnChanged(object? sender, ItemChangeEventArgs args)
    {
        // Only enqueue identifiers; no filesystem or database work in the
        // Jellyfin event thread. BoxSets are not part of this technical projection.
        // Structural folders request inventory reconciliation, not a full projection.
        if (args.Item is Movie or Series or Season) Changes.Add(args.Item.Id);
        else if (args.Item is Episode episode) Changes.Add(episode.SeriesId);
        else if (args.Item is BoxSet) Changes.NoteLibraryChange();
        else if (args.Item is Folder) Changes.ReconcileLibrary();
        else Changes.NoteLibraryChange();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _library.ItemAdded += OnChanged;
        _library.ItemUpdated += OnChanged;
        _library.ItemRemoved += OnChanged;
        try
        {
            Changes.RequestFull(reason: "startup");
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false);
            string? lastStamp = null, lastLanguage = null;
            var retryAfter = DateTimeOffset.MinValue;
            var failureCount = 0;
            var storageLogged = false;
            while (!stoppingToken.IsCancellationRequested)
            {
                if (Plugin.Instance?.Configuration is { Enabled: true, WebHomeEnabled: true })
                {
                    var stamp = MisioFlixCatalogService.SharedHomeStamp();
                    var language = MisioFlixCatalogService.SharedHomeLanguageRevision;
                    if (stamp != lastStamp || language != lastLanguage)
                        Changes.RequestFull(reason: lastStamp is null ? "startup" : stamp != lastStamp ? "configuration changed" : "language index changed");
                    var busy = Busy(); // Observe scan end even during retry backoff.
                    if (DateTimeOffset.UtcNow >= retryAfter && !busy && Changes.Take() is { } batch)
                    {
                        var success = false;
                        bool Blocked() => Busy() || !Changes.CanContinue(batch);
                        bool Publish(Action commit) => !Busy() && Changes.TryCommit(batch, commit);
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
                                var result = await catalog.PrepareSharedHomeCatalogAsync(stoppingToken, Blocked, Publish).ConfigureAwait(false);
                                success = result.Saved;
                                _logger.LogInformation("MisioFlix shared Home preparation: {Rows} rows, {Anime} anime rows, accepted={Saved}, reason={Reason}, elapsedMs={Elapsed:F0}",
                                    result.Rows, result.Nfo, result.Saved, batch.FullReason, System.Diagnostics.Stopwatch.GetElapsedTime(workStarted).TotalMilliseconds);
                            }
                            else
                            {
                                var result = await catalog.UpdateSharedHomeCatalogAsync(batch.Ids, batch.Reconcile, stoppingToken, Blocked, Publish).ConfigureAwait(false);
                                success = result.Saved;
                                _logger.LogInformation("MisioFlix shared Home update: {Count} changed IDs, accepted={Saved}, queued={Queued}, reconciled={Reconciled}, inventory={Inventory}, elapsedMs={Elapsed:F0}",
                                    result.Changed, success, batch.Ids.Length, batch.Reconcile, result.Inventory, System.Diagnostics.Stopwatch.GetElapsedTime(workStarted).TotalMilliseconds);
                            }
                            if (success) { lastStamp = stamp; lastLanguage = MisioFlixCatalogService.SharedHomeLanguageRevision; }
                        }
                        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                        catch (Exception ex) { _logger.LogWarning(ex, "MisioFlix shared Home preparation/update failed; ordinary reads remain available"); }
                        finally
                        {
                            // A new library event/scan is a deferral, not an I/O failure.
                            // The queue's quiet period already controls the next attempt.
                            var deferred = !success && Blocked();
                            Changes.Finish(batch, success);
                            failureCount = success || deferred ? 0 : Math.Min(failureCount + 1, 5);
                            retryAfter = success || deferred ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow.AddSeconds(Math.Min(900, 60 * (1 << (failureCount - 1))));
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
                TryMemoryMaintenance(stoppingToken);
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
