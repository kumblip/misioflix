using System;
using System.Linq;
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
    // Only shared NFO facts, no user tokens, personal values or grants.
    // Foreground requests still verify current access and file fingerprints.
    internal async Task<int> WarmTechnicalCatalogAsync(CancellationToken cancel)
    {
        const int maxItems = 8192;
        cancel.ThrowIfCancellationRequested();
        var generation = _technicalNfoIndex.Begin();
        var items = _library.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series, BaseItemKind.Season },
            EnableTotalRecordCount = false,
            Limit = maxItems + 1
        });
        if (items.Count > maxItems) return 0;
        var warmed = 0;
        var scanned = 0;
        foreach (var item in items)
        {
            cancel.ThrowIfCancellationRequested();
            if (++scanned % 32 == 0) await Task.Delay(20, cancel).ConfigureAwait(false);
            if (Plugin.Instance?.Configuration is not { Enabled: true }) return warmed;
            var type = item switch { Movie => "Movie", Series => "Series", Season => "Season", _ => "" };
            if (type.Length == 0) continue;
            var membership = _library.GetCollectionFolders(item).Select(folder => folder.Id.ToString("N"));
            if (AnimeSourceForLibraryMembership(membership, item.Path).Length == 0) continue;
            if (ReadNfo(item.Path, type, copyGenres: false, technicalIndex: _technicalNfoIndex,
                technicalGeneration: generation, technicalItem: item.Id, rememberParsed: false) is not null) warmed++;
        }
        cancel.ThrowIfCancellationRequested();
        _technicalNfoIndex.Flush(generation);
        return warmed;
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
            var count = await catalog.WarmTechnicalCatalogAsync(stoppingToken).ConfigureAwait(false);
            _logger.LogInformation("MisioFlix startup technical catalog warmup completed: {Count} NFO rows", count);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex) { _logger.LogWarning(ex, "MisioFlix startup technical catalog warmup failed; ordinary reads remain available"); }
    }
}
