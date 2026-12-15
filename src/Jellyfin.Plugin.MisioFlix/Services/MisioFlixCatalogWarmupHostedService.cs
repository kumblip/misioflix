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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Configuration affects classification; store only a hash, never paths or credentials.
    private static string SharedHomeStamp()
    {
        var config = Plugin.Instance?.Configuration;
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            configured = config?.LibraryPathsConfigured, revision = config?.LibraryPathsRevision, libraries = config?.LibraryPaths,
            animeRoot = config?.AnimeRoot, animeOriginalRoot = config?.AnimeOriginalRoot
        })));
    }

    // One technical projection shared by all profiles, with no user tokens, grants,
    // playback history or user data. It is not served to clients until a separately
    // verified authorized consumption path is in place.
    internal async Task<(int Rows, int Nfo, bool Saved)> PrepareSharedHomeCatalogAsync(CancellationToken cancel)
    {
        const int maxItems = 8192;
        cancel.ThrowIfCancellationRequested();
        var started = DateTimeOffset.UtcNow;
        var sharedGeneration = _sharedHomeCatalog.Begin();
        var generation = _technicalNfoIndex.Begin();
        await EnsureLanguageIndexAsync(cancel).ConfigureAwait(false);
        var languageSnapshot = _languageIndex;
        var stamp = SharedHomeStamp();
        var legacyClassification = Plugin.Instance?.Configuration?.LibraryPathsConfigured != true;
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
            var type = item switch { Movie => "Movie", Series => "Series", Season => "Season", _ => "" };
            if (type.Length == 0 || !seen.Add(item.Id)) continue;
            var folders = _library.GetCollectionFolders(item).ToArray();
            var membership = folders.Select(folder => folder.Id.ToString("N")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            // The final classification must still use the caller's actual current
            // /Views, since legacy view names may differ from native folder names.
            var anime = AnimeSourceForLibraryMembership(membership, item.Path).Length != 0 ||
                (legacyClassification && folders.Any(folder => folder.Name.Contains("anime", StringComparison.OrdinalIgnoreCase)));
            if (!anime && type == "Season") continue;
            var local = anime ? ReadNfo(item.Path, type, copyGenres: false, technicalIndex: _technicalNfoIndex,
                technicalGeneration: generation, technicalItem: item.Id, rememberParsed: false) : null;
            if (local is not null) warmed++;
            var id = item.Id.ToString("N");
            rows.Add(new StartupCatalogRow(id, membership, anime, type,
                item is Season season ? season.SeriesId.ToString("N") : string.Empty,
                anime ? local?.Genres.ToArray() ?? Array.Empty<string>() : item.Genres?.ToArray() ?? Array.Empty<string>(),
                item.DateCreated.ToString("O", CultureInfo.InvariantCulture),
                KnownPolishAudio(id, languageSnapshot), KnownSubtitles(id, "pl", languageSnapshot),
                KnownSubtitles(id, "en", languageSnapshot), KnownOtherLanguage(id, false, languageSnapshot),
                KnownOtherLanguage(id, true, languageSnapshot), local?.MalId));
        }
        cancel.ThrowIfCancellationRequested();
        _technicalNfoIndex.Flush(generation);
        // Never replace a complete snapshot after a configuration/index change,
        // reset, partial scan or cancellation.
        if (stamp != SharedHomeStamp() || languageSnapshot.Revision != _languageIndex.Revision ||
            Plugin.Instance?.Configuration is not { Enabled: true, WebHomeEnabled: true }) return (rows.Count, warmed, false);
        var saved = _sharedHomeCatalog.SaveShared(sharedGeneration, stamp, languageSnapshot.Revision, started, rows.ToArray());
        return (rows.Count, warmed, saved);
    }
}

public sealed class MisioFlixCatalogWarmupHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<MisioFlixCatalogWarmupHostedService> _logger;
    public MisioFlixCatalogWarmupHostedService(IServiceScopeFactory scopes, ILogger<MisioFlixCatalogWarmupHostedService> logger)
    { _scopes = scopes; _logger = logger; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Once per server process, not a continuous whole-library scan.
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false);
            if (Plugin.Instance?.Configuration is not { Enabled: true, WebHomeEnabled: true }) return;
            using var scope = _scopes.CreateScope();
            var catalog = scope.ServiceProvider.GetRequiredService<MisioFlixCatalogService>();
            var result = await catalog.PrepareSharedHomeCatalogAsync(stoppingToken).ConfigureAwait(false);
            _logger.LogInformation("MisioFlix shared Home catalog preparation: {Rows} media rows, {Nfo} NFO rows, persisted={Saved}",
                result.Rows, result.Nfo, result.Saved);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex) { _logger.LogWarning(ex, "MisioFlix startup technical catalog warmup failed; ordinary reads remain available"); }
    }
}
