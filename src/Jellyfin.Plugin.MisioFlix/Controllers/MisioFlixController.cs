using System.Collections.Generic;
using System.Linq;
using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MisioFlix.Services;
using Microsoft.AspNetCore.Authorization;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MisioFlix.Controllers;

[ApiController]
[Route("MisioFlix")]
public sealed class MisioFlixController : ControllerBase
{
    private readonly MisioFlixCatalogService _catalog;
    private readonly MisioFlixMalService _mal;
    private readonly MisioFlixMalArchiveService _malArchive;

    public MisioFlixController(MisioFlixCatalogService catalog,MisioFlixMalService mal,
        MisioFlixMalArchiveService malArchive)
    {
        _catalog = catalog;
        _mal = mal;
        _malArchive = malArchive;
    }

    [HttpGet("api/health")]
    public IActionResult Health() => Ok(new { plugin = "MisioFlix",
        version = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "unknown",
        enabled = Plugin.Instance?.Configuration.Enabled ?? false });

    [HttpGet("assets/{filename}")]
    [AllowAnonymous]
    public IActionResult Asset(string filename)
    {
        // No arbitrary path segments; all files are embedded in the DLL.
        var (resource, contentType) = filename switch
        {
            "startup.js" => ("Web.startup.js", "text/javascript; charset=utf-8"),
            "catalog-rules.js" => ("Web.catalog-rules.js", "text/javascript; charset=utf-8"),
            "marks.js" => ("Web.marks.js", "text/javascript; charset=utf-8"),
            "client.js" => ("Web.client.js", "text/javascript; charset=utf-8"),
            "diagnostics.js" => ("Web.diagnostics.js", "text/javascript; charset=utf-8"),
            "appearance.js" => ("Web.appearance.js", "text/javascript; charset=utf-8"),
            "united-catalog.js" => ("Web.united-catalog.js", "text/javascript; charset=utf-8"),
            "united-views.js" => ("Web.united-views.js", "text/javascript; charset=utf-8"),
            "home.js" => ("Web.home.js", "text/javascript; charset=utf-8"),
            "details.js" => ("Web.details.js", "text/javascript; charset=utf-8"),
            "library-scroll.js" => ("Web.library-scroll.js", "text/javascript; charset=utf-8"),
            "next-episode-watch.js" => ("Web.next-episode-watch.js", "text/javascript; charset=utf-8"),
            "player-back.js" => ("Web.player-back.js", "text/javascript; charset=utf-8"),
            "local-watch.js" => ("Web.local-watch.js", "text/javascript; charset=utf-8"),
            "mal.js" => ("Web.mal.js", "text/javascript; charset=utf-8"),
            "mal-archive.css" => ("Web.mal-archive.css", "text/css; charset=utf-8"),
            "mal-frames.css" => ("Web.mal-frames.css", "text/css; charset=utf-8"),
            "theme.css" => ("Web.theme.css", "text/css; charset=utf-8"),
            "language-flags.css" => ("Web.language-flags.css", "text/css; charset=utf-8"),
            "language-flags.js" => ("Web.language-flags.js", "text/javascript; charset=utf-8"),
            "logo.png" => ("Web.assets.logo.png", "image/png"),
            "mark.png" => ("Web.assets.mark.png", "image/png"),
            "background.png" => ("Web.assets.background.png", "image/png"),
            _ => (null, null)
        };
        if (resource is null || contentType is null) return NotFound();
        var assembly = typeof(Plugin).Assembly;
        using var stream = assembly.GetManifestResourceStream("Jellyfin.Plugin.MisioFlix." + resource);
        if (stream is null) return NotFound();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        // Embedded JS/CSS/images contain no private user information. Their
        // injected URLs include the immutable DLL assembly version; only those
        // exact-version requests may use a longer cache. Versionless/foreign
        // URLs preserve the previous 1-hour policy, avoiding stale upgrades.
        var requestedVersion = Request.Query["v"].ToString();
        var actualVersion = assembly.GetName().Version?.ToString() ?? string.Empty;
        Response.Headers.CacheControl = !string.IsNullOrEmpty(actualVersion) &&
            requestedVersion == actualVersion
            ? "public, max-age=604800, immutable"
            : "public, max-age=3600";
        return File(memory.ToArray(), contentType);
    }

    [HttpGet("api/viewing-history/{id:guid}")]
    [Authorize]
    [MisioFlixMeasure("viewingHistory")]
    public async Task<IActionResult> ViewingHistory(Guid id,[FromQuery] int? malId,[FromQuery] bool summaryOnly,CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try{return Ok(new {history=await _catalog.ReadViewingHistoryAsync(Request,id,malId,summaryOnly,cancel).ConfigureAwait(false)});}
        catch(OperationCanceledException) when(HttpContext.RequestAborted.IsCancellationRequested){return new EmptyResult();}
        catch(UnauthorizedAccessException){return Unauthorized();}
        catch(HttpRequestException){return StatusCode(502,new {error="Niedostępne dane Jellyfin"});}
        catch(Exception ex) when(ex is IOException or System.Text.Json.JsonException or InvalidOperationException){return StatusCode(503,new {error="Niedostępna historia oglądania"});}
    }
    [HttpGet("api/home/pending-mal")]
    [Authorize]
    [MisioFlixMeasure("pendingMal")]
    public async Task<IActionResult> PendingMal([FromQuery] bool countOnly,CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try{return Ok(await _catalog.ReadPendingMalAsync(Request,countOnly,cancel).ConfigureAwait(false));}
        catch(OperationCanceledException) when(HttpContext.RequestAborted.IsCancellationRequested){return new EmptyResult();}
        catch(UnauthorizedAccessException){return Unauthorized();}
        catch(HttpRequestException){return StatusCode(502,new {error="Niedostępne dane Jellyfin"});}
        catch(Exception ex) when(ex is IOException or System.Text.Json.JsonException or InvalidOperationException){return StatusCode(503,new {error="Niedostępny stan MAL"});}
    }
    private async Task<JsonElement[]> ReadUnitedRows(CancellationToken cancel)
    {
        var packet=await _catalog.ReadUnitedCatalogAsync(Request,UnitedCatalogStore.Schema,null,cancel).ConfigureAwait(false);
        if(packet.Mode!="full"||packet.Changed.Length!=packet.Count)throw new InvalidOperationException("United snapshot incomplete");
        return packet.Changed.Select(x=>JsonSerializer.Deserialize<JsonElement>(x.Json)).ToArray();
    }

    [HttpGet("api/home/finish-facts")]
    [Authorize]
    [MisioFlixMeasure("finishFacts")]
    public async Task<IActionResult> FinishFacts(CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try{var rows=await ReadUnitedRows(cancel).ConfigureAwait(false);return Ok(new{items=rows.Where(r=>r.TryGetProperty("nativeType",out var t)&&t.GetString()=="Series"&&r.TryGetProperty("facts",out var f)&&f.ValueKind==JsonValueKind.Object&&f.TryGetProperty("watch_status",out var w)&&w.GetString()=="started"&&f.TryGetProperty("remaining",out var n)&&n.ValueKind==JsonValueKind.Number&&n.GetInt32()>0).Select(r=>r.GetProperty("facts")).ToArray()});}
        catch(OperationCanceledException) when(HttpContext.RequestAborted.IsCancellationRequested){return new EmptyResult();}
        catch(UnauthorizedAccessException){return Unauthorized();}
        catch(HttpRequestException){return StatusCode(502);}
        catch(Exception ex) when(ex is IOException or System.Text.Json.JsonException or InvalidOperationException){return StatusCode(503);}
    }

    [HttpGet("api/home/carousel-facts")]
    [Authorize]
    [MisioFlixMeasure("carouselFacts")]
    public async Task<IActionResult> CarouselFacts(CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try{var rows=await ReadUnitedRows(cancel).ConfigureAwait(false);return Ok(new{items=rows.Where(r=>r.TryGetProperty("facts",out var f)&&f.ValueKind==JsonValueKind.Object).Select(r=>r.GetProperty("facts")).ToArray(),planned=rows.Where(r=>r.TryGetProperty("plannedAt",out var a)&&a.ValueKind==JsonValueKind.String).Select(r=>r.GetProperty("id").GetString()).ToArray()});}
        catch(UnauthorizedAccessException){return Unauthorized();}
        catch(HttpRequestException){return StatusCode(502);}
        catch(Exception ex) when(ex is IOException or System.Text.Json.JsonException or InvalidOperationException){return StatusCode(503);}
    }

    [HttpGet("api/home/viewing-statistics")]
    [Authorize]
    [MisioFlixMeasure("viewingStatistics")]
    public async Task<IActionResult> ViewingStatistics([FromQuery] string period="all",[FromQuery] string kind="all",CancellationToken cancel=default)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try{return Ok(await _catalog.ReadViewingStatisticsAsync(Request,period,kind,cancel).ConfigureAwait(false));}
        catch(OperationCanceledException) when(HttpContext.RequestAborted.IsCancellationRequested){return new EmptyResult();}
        catch(UnauthorizedAccessException){return Unauthorized();}
        catch(ArgumentException){return BadRequest(new {error="Nieprawidłowy filtr"});}
        catch(HttpRequestException){return StatusCode(502,new {error="Niedostępne dane Jellyfin"});}
        catch(Exception ex) when(ex is IOException or System.Text.Json.JsonException or InvalidOperationException){return StatusCode(503,new {error="Niedostępne statystyki"});}
    }

    [HttpGet("api/local-watch")]
    [Authorize]
    [MisioFlixMeasure("localWatch")]
    public async Task<IActionResult> LocalWatch([FromQuery] string? ids, CancellationToken cancel, [FromQuery] bool includeNative = false, [FromQuery] bool summaryOnly = false)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        if (string.IsNullOrWhiteSpace(ids) || ids.Length > 3000 || ids.Split(',').Length > 80)
            return BadRequest(new { error = "Nieprawidłowa lista identyfikatorów" });
        Response.Headers.CacheControl = "private, no-store";
        try { return Ok(await _catalog.ReadLocalWatchStatusesAsync(Request, ids, cancel, includeNative, summaryOnly).ConfigureAwait(false)); }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { return new EmptyResult(); }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "Nie można odczytać lokalnego stanu Jellyfin" }); }
        catch (InvalidOperationException) { return StatusCode(503, new { error = "Niedostępny stan oglądania" }); }
        catch (IOException) { return StatusCode(503,new {error="Niedostępna historia oglądania"}); }
        catch (System.Text.Json.JsonException) { return StatusCode(503,new {error="Uszkodzona historia oglądania"}); }
    }

    [HttpGet("api/overlays")]
    [Authorize]
    [MisioFlixMeasure("overlays")]
    public async Task<IActionResult> Overlays([FromQuery] string? ids, CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            return Ok(await _catalog.ReadOverlaysForAuthenticatedUserAsync(Request,ids,cancel).ConfigureAwait(false));
        }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (HttpRequestException) { return StatusCode(502,new {error="Błąd odczytu Jellyfin"}); }
        catch (InvalidOperationException) { return StatusCode(503,new {error="Niedostępne metadane"}); }
    }

    [HttpGet("api/language-flags")]
    [Authorize]
    [MisioFlixMeasure("languageFlags")]
    public async Task<IActionResult> LanguageFlags([FromQuery] string? ids, CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        if (string.IsNullOrWhiteSpace(ids) || ids.Length > 1000 ||
            ids.Split(',', StringSplitOptions.RemoveEmptyEntries).Length > 24)
            return BadRequest(new { error = "Nieprawidłowe identyfikatory kart" });
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            var batch = await _catalog.ReadLanguageFlagsForAuthenticatedUserAsync(Request, ids, cancel).ConfigureAwait(false);
            Response.Headers["X-MisioFlix-Language-Revision"] = batch.revision;
            return Ok(batch.items);
        }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "Błąd odczytu ścieżek mediów" }); }
        catch (InvalidOperationException) { return StatusCode(503, new { error = "Metadane niedostępne" }); }
    }

    // Tiny authenticated generation check; no item queries, no paths and no scanning.
    [HttpGet("api/language-flags/revision")]
    [Authorize]
    [MisioFlixMeasure("languageRevision")]
    public async Task<IActionResult> LanguageFlagsRevision(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        return Ok(new { revision = await _catalog.ReadLanguageFlagsRevisionAsync(cancel).ConfigureAwait(false) });
    }

    [HttpPost("api/performance-cache/reset")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> ResetPerformanceCaches(CancellationToken cancel, [FromQuery] bool full = true)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            if (full) await _catalog.ResetPerformanceCachesAsync(Request, cancel).ConfigureAwait(false);
            else await _catalog.ResetPerformanceCachesAsync(Request, cancel, full:false).ConfigureAwait(false);
            return Ok(new { cleared = true });
        }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
    }

    [HttpGet("api/language-flags/index-status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> LanguageFlagsIndexStatus(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl="private, no-store";
        return Ok(await _catalog.ReadLanguageFlagsIndexStatusAsync(cancel).ConfigureAwait(false));
    }

    [HttpPost("api/language-flags/refresh")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> RefreshLanguageFlagsIndex(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try { return Ok(await _catalog.RefreshLanguageFlagsIndexAsync(Request,cancel).ConfigureAwait(false)); }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (InvalidOperationException ex) { return Conflict(new {error=ex.Message}); }
        catch (HttpRequestException) { return StatusCode(502,new {error="Nie można pobrać listy mediów Jellyfina"}); }
    }

    // Original Jellyfin home only. These endpoints return small user-authorized
    // content rows and do not create a parallel Jellyfin app or catalogue.
    [HttpGet("api/home/libraries")]
    [MisioFlixMeasure("libraries")]
    [Authorize]
    public async Task<IActionResult> HomeLibraries(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        try { return Ok(await _catalog.ReadHomeLibrariesAsync(Request, cancel).ConfigureAwait(false)); }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (HttpRequestException) { return StatusCode(502, new { error="Biblioteki Jellyfin są niedostępne" }); }
    }

    // Safe layout only: no credentials or private admin configuration are exposed.
    [HttpGet("api/home/carousel-layout")]
    [Authorize]
    [MisioFlixMeasure("carouselLayout")]
    public IActionResult HomeCarouselLayout()
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        var config = Plugin.Instance.Configuration;
        static bool Allowed(string? id) => id == "collections" || Guid.TryParse(id, out _);
        Response.Headers.CacheControl = "private, no-store";
        return Ok(new
        {
            order = (config.HomeCarouselOrder ?? new List<string>()).Where(Allowed).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray(),
            hidden = (config.HiddenHomeCarousels ?? new List<string>()).Where(Allowed).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray()
        });
    }

    [HttpGet("api/home/preferences")]
    [Authorize]
    [MisioFlixMeasure("preferences")]
    public Task<IActionResult> ReadHomePreferences(CancellationToken cancel) => HomePreferencesResult(null, cancel);

    [HttpPost("api/home/preferences")]
    [Authorize]
    [RequestSizeLimit(131072)]
    public Task<IActionResult> EditHomePreferences([FromBody] MisioFlixCatalogService.HomePreferenceEdit edit, CancellationToken cancel) => HomePreferencesResult(edit, cancel);

    private async Task<IActionResult> HomePreferencesResult(MisioFlixCatalogService.HomePreferenceEdit? edit, CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            var state = await _catalog.HomePreferencesAsync(Request, edit, cancel).ConfigureAwait(false);
            // Stable wire contract, independent of Jellyfin's global serializer settings.
            return Content(System.Text.Json.JsonSerializer.Serialize(new { pins = state.Pins, genres = state.Genres, libraries = state.Libraries, genreOrder = state.GenreOrder, genreLanguages = state.GenreLanguages, customCarousels = state.CustomCarousels, appearance = state.Appearance }),
                "application/json");
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        catch (IOException) { return StatusCode(503, new { error = "Nie można odczytać lub zapisać preferencji" }); }
        catch (System.Text.Json.JsonException) { return StatusCode(503, new { error = "Uszkodzone preferencje" }); }
        catch (HttpRequestException) { return StatusCode(502); }
    }

    [HttpGet("api/home/watchlist")]
    [Authorize]
    [MisioFlixMeasure("watchlist")]
    public async Task<IActionResult> HomeWatchlist(CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try{return Ok(await _catalog.ReadWatchlistAsync(Request,cancel).ConfigureAwait(false));}
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { return new EmptyResult(); }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(IOException){return StatusCode(503,new{error="Lista niedostępna"});}
        catch(HttpRequestException){return StatusCode(502);}
    }
    [HttpGet("api/home/watchlist/ready")]
    [Authorize]
    public async Task<IActionResult> HomeWatchlistReady(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try { return Ok(await _catalog.ReadReadyWatchlistAsync(Request, cancel).ConfigureAwait(false)); }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { return new EmptyResult(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or HttpRequestException)
        { return Ok(new { ready = false }); }
    }
    public sealed record WatchlistEdit(bool Planned);
    [HttpPost("api/home/watchlist/{id:guid}")]
    [Authorize]
    public async Task<IActionResult> HomeWatchlistEdit(Guid id,[FromBody] WatchlistEdit input,CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        try{var (planned,mal,plannedAt)=await _catalog.SetWatchlistAsync(Request,id,input.Planned,cancel).ConfigureAwait(false);return Ok(new{planned,mal,plannedAt});}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(ArgumentException ex){return BadRequest(new{error=ex.Message});}
        catch(IOException){return StatusCode(503,new{error="Nie zapisano listy"});}
        catch(HttpRequestException){return StatusCode(502);}
    }

    [HttpGet("api/rating-offers")]
    [Authorize]
    [MisioFlixMeasure("ratingOffers")]
    public async Task<IActionResult> RatingOffers(CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try{return Ok(await _catalog.ReadRatingOffersAsync(Request,cancel).ConfigureAwait(false));}
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { return new EmptyResult(); }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(IOException){return StatusCode(503);}
        catch(HttpRequestException){return StatusCode(502);}
    }
    [HttpPost("api/rating-offers/{root:guid}/{offerId:guid}/dismiss")]
    [Authorize]
    public async Task<IActionResult> DismissRatingOffer(Guid root,Guid offerId,CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        if(root==Guid.Empty||offerId==Guid.Empty)return BadRequest();
        try{await _catalog.DismissRatingOfferAsync(Request,root,offerId,cancel).ConfigureAwait(false);return Ok(new{success=true});}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(IOException){return StatusCode(503);}
        catch(HttpRequestException){return StatusCode(502);}
    }

    [HttpGet("api/home/history-index")]
    [Authorize]
    [MisioFlixMeasure("historyIndex")]
    public async Task<IActionResult> HomeHistoryIndex(CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try { return Ok(await _catalog.ReadHistoryIndexAsync(Request,cancel).ConfigureAwait(false)); }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(HttpRequestException){return StatusCode(502,new {error="Nie udało się odczytać historii"});}
        catch(InvalidOperationException){return StatusCode(503,new {error="Historia niedostępna"});}
    }

    [HttpGet("api/home/shelf")]
    [MisioFlixMeasure("shelf")]
    [Authorize]
    public async Task<IActionResult> HomeShelf([FromQuery] Guid libraryId,
        [FromQuery] string? mode, [FromQuery] int startIndex=0,
        [FromQuery] int limit=12, CancellationToken cancel=default,
        [FromQuery] bool cardSync = false, [FromQuery] string? known = null)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        if (libraryId == Guid.Empty || startIndex < 0 || startIndex > 40000 || limit < 1 || limit > 25)
            return BadRequest(new { error="Nieprawidłowe parametry karuzeli" });
        Response.Headers.CacheControl = "private, no-store";
        if (cardSync && known?.Length > 2600) return BadRequest();
        try {
            var shelf = await _catalog.ReadHomeShelfAsync(Request, libraryId, mode, startIndex, limit, cancel).ConfigureAwait(false);
            return Ok(cardSync ? ShelfCardSyncResponse(shelf, known, cancel) : shelf);
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (ArgumentOutOfRangeException) { return BadRequest(); }
        catch (HttpRequestException) { return StatusCode(502, new { error="Nie udało się odczytać biblioteki" }); }
        catch (InvalidOperationException) { return StatusCode(503, new { error="Niedostępny katalog NFO" }); }
    }

    // v0.4.140: first pages of several visible Home carousels in one request.
    // The catalog service verifies the caller and their /Views once per request.
    [HttpGet("api/home/shelves")]
    [MisioFlixMeasure("shelves")]
    [Authorize]
    public async Task<IActionResult> HomeShelves([FromQuery] string? ids, CancellationToken cancel,
        [FromQuery] bool cardSync = false, [FromQuery] string? known = null)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        var pieces=(ids ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ids is null || ids.Length > 500 || pieces.Length is < 1 or > 12 ||
            pieces.Any(id => !Guid.TryParse(id, out _)))
            return BadRequest(new { error="Nieprawidłowa lista bibliotek" });
        var libraryIds=pieces.Select(Guid.Parse).Distinct().ToArray();
        if (libraryIds.Any(id => id == Guid.Empty)) return BadRequest();
        Response.Headers.CacheControl = "private, no-store";
        if (cardSync && known?.Length > 2600) return BadRequest();
        try {
            var shelves = await _catalog.ReadHomeShelvesAsync(Request, libraryIds, cancel).ConfigureAwait(false);
            if (!cardSync) return Ok(shelves);
            return Ok(new { cardSync = 1, shelves = shelves.Select(shelf => ShelfCardSyncResponse(shelf, known, cancel)).ToArray() });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (HttpRequestException) { return StatusCode(502, new { error="Nie udało się odczytać bibliotek" }); }
        catch (InvalidOperationException) { return StatusCode(503, new { error="Niedostępne dane bibliotek" }); }
    }

    // Public to authenticated Home users: genre labels and boolean match mode,
    // NEVER any admin credentials or private MAL configuration.
    [HttpGet("api/home/recommendation-genres")]
    [MisioFlixMeasure("recommendationGenres")]
    [Authorize]
    public IActionResult HomeRecommendationGenres()
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        var config = Plugin.Instance.Configuration;
        var sets = (config.RecommendationSets ?? new List<Jellyfin.Plugin.MisioFlix.Configuration.MisioFlixRecommendationSet>())
            .Take(48)
            .Select(x => new {
                genres = (x?.Genres ?? new List<string>()).Where(g => !string.IsNullOrWhiteSpace(g) && g.Length <= 100)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(52).ToArray(),
                matchAll = x?.MatchAll == true,
                allLibraries = x?.AllLibraries != false,
                libraryIds = (x?.LibraryIds ?? new List<string>()).Where(id => Guid.TryParse(id, out _))
                    .Select(id => Guid.Parse(id).ToString("N")).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray(),
                excludedLibraryIds = (x?.ExcludedLibraryIds ?? new List<string>()).Where(id => Guid.TryParse(id, out _))
                    .Select(id => Guid.Parse(id).ToString("N")).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray()
            })
            .Where(x => x.genres.Length != 0).ToArray();
        // Existing installations keep their selected rails until the administrator saves
        // the first multi-genre preset. No data migration/writes on Home read.
        if (sets.Length == 0 && (config.RecommendationSets?.Count ?? 0) == 0)
        {
            sets = (config.RecommendationGenres ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 100)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(48)
                .Select(x => new { genres = new[] { x }, matchAll = false, allLibraries = true, libraryIds = Array.Empty<string>(), excludedLibraryIds = Array.Empty<string>() }).ToArray();
        }
        return Ok(new { proposals = sets });
    }

    // Only used when the administrator opens the plugin settings page.
    // The costly full NFO scan is deliberately NOT run by Home recommendation rows.
    [HttpGet("api/home/recommendation-options")]
    [Authorize]
    [MisioFlixMeasure("recommendationOptions")]
    public async Task<IActionResult> HomeRecommendationOptions(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            var rows=await ReadUnitedRows(cancel).ConfigureAwait(false);
            string[] Genres(bool anime)=>rows.Where(r=>r.TryGetProperty("anime",out var a)&&a.ValueKind==(anime?JsonValueKind.True:JsonValueKind.False)&&r.TryGetProperty("type",out var t)&&(t.GetString() is "Movie" or "Series"||anime&&t.GetString()=="Season")&&r.TryGetProperty("genres",out var g)&&g.ValueKind==JsonValueKind.Array).SelectMany(r=>r.GetProperty("genres").EnumerateArray()).Where(g=>g.ValueKind==JsonValueKind.String).Select(g=>g.GetString()!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(g=>g,StringComparer.CurrentCultureIgnoreCase).ToArray();
            return Ok(new GenreSets(Genres(true),Genres(false)));
        }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "Nie można odczytać gatunków Jellyfina" }); }
        catch (InvalidOperationException) { return StatusCode(503, new { error = "Niedostępny katalog" }); }
    }

    // Turn small catalog-ID pages into EXACT home tiles with MAL isolation,
    // permissions and original posters/paws. No arbitrary paths or NFO writes.
    [HttpGet("api/home/recommendation-cards")]
    [MisioFlixMeasure("recommendationCards")]
    [Authorize]
    public async Task<IActionResult> HomeRecommendationCards([FromQuery] string? ids, CancellationToken cancel,
        [FromQuery] bool cardSync = false, [FromQuery] string? known = null)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        if (string.IsNullOrWhiteSpace(ids) || ids.Length > 1024 ||
            ids.Split(',', StringSplitOptions.RemoveEmptyEntries).Length > 25)
            return BadRequest(new { error = "Zbyt wiele identyfikatorów kart" });
        Response.Headers.CacheControl = "private, no-store";
        if (cardSync && known?.Length > 2600) return BadRequest();
        try {
            var cards = await _catalog.ReadHomeRecommendationCardsAsync(Request, ids, cancel).ConfigureAwait(false);
            return Ok(cardSync ? CardSyncResponse(cards, known, cancel) : cards);
        }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "Nie można odczytać propozycji" }); }
        catch (InvalidOperationException) { return StatusCode(503, new { error = "Niedostępne dane" }); }
    }

    [HttpGet("api/home/library-cards")]
    [MisioFlixMeasure("libraryCards")]
    [Authorize]
    public async Task<IActionResult> HomeLibraryCards([FromQuery] Guid libraryId,
        [FromQuery] string? ids, CancellationToken cancel,
        [FromQuery] bool cardSync = false, [FromQuery] string? known = null)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        if (libraryId == Guid.Empty || string.IsNullOrWhiteSpace(ids) || ids.Length > 1024 ||
            ids.Split(',', StringSplitOptions.RemoveEmptyEntries).Length > 25)
            return BadRequest(new { error = "Nieprawidłowe identyfikatory biblioteki lub kart" });
        Response.Headers.CacheControl = "private, no-store";
        if (cardSync && known?.Length > 2600) return BadRequest();
        try {
            var cards = await _catalog.ReadOwnLibraryCardsAsync(Request, libraryId, ids, cancel).ConfigureAwait(false);
            return Ok(cardSync ? CardSyncResponse(cards, known, cancel) : cards);
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "Nie można odczytać kart biblioteki" }); }
        catch (InvalidOperationException) { return StatusCode(503, new { error = "Niedostępne dane" }); }
    }

    // The full tile (including personal status, collection data and ratings)
    // is fingerprinted only AFTER the normal authenticated, scoped read.
    // This is a transfer optimization, never a cached permission decision.
    public sealed record ShelfSyncRequest(Guid[]? Ids, Dictionary<string,string>? Known);
    [HttpPost("api/home/shelves/sync")]
    [Authorize]
    [RequestSizeLimit(40_000)]
    [MisioFlixMeasure("shelves")]
    public async Task<IActionResult> HomeShelvesSync([FromBody] ShelfSyncRequest input, CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        if (input.Ids is null || input.Ids.Length is < 1 or > 12 || input.Ids.Any(id=>id==Guid.Empty) ||
            input.Known is null || input.Known.Count > 300 || input.Known.Any(x=>!Guid.TryParseExact(x.Key,"N",out _) || x.Value is null || x.Value.Length!=64 || !x.Value.All(Uri.IsHexDigit))) return BadRequest();
        try {
            var shelves = await _catalog.ReadHomeShelvesAsync(Request,input.Ids.Distinct().ToArray(),cancel).ConfigureAwait(false);
            return Ok(new { cardSync = 1, shelves = shelves.Select(shelf => ShelfCardSyncPacket(shelf,input.Known,cancel)).ToArray() });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (HttpRequestException) { return StatusCode(502); }
        catch (InvalidOperationException) { return StatusCode(503); }
    }

    private static readonly JsonSerializerOptions CardSyncJson = new(JsonSerializerDefaults.Web);
    private static object ShelfCardSyncResponse(HomeShelfResponse shelf, string? known, CancellationToken cancel) => new
    {
        shelf.libraryId, shelf.libraryName, shelf.mode, shelf.startIndex, shelf.hasMore, shelf.nextStartIndex,
        order = shelf.items.Select(tile => tile.id).ToArray(),
        cardPayload = CardSyncResponse(shelf.items, known, cancel)
    };
    private static object ShelfCardSyncPacket(HomeShelfResponse shelf, IReadOnlyDictionary<string,string> known, CancellationToken cancel) => new
    {
        shelf.libraryId, shelf.libraryName, shelf.mode, shelf.startIndex, shelf.hasMore, shelf.nextStartIndex,
        order = shelf.items.Select(tile => tile.id).ToArray(),
        cardPayload = CardSyncPacket(shelf.items, known, cancel)
    };
    private static object CardSyncResponse(List<HomeTile> cards, string? known, CancellationToken cancel)
    {
        var fingerprints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var piece in (known ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Take(25))
        {
            var parts = piece.Split(':');
            if (parts.Length == 2 && Guid.TryParseExact(parts[0], "N", out var id) &&
                parts[1].Length == 64 && parts[1].All(Uri.IsHexDigit))
                fingerprints[id.ToString("N")] = parts[1];
        }
        return CardSyncPacket(cards, fingerprints, cancel);
    }
    private static object CardSyncPacket(List<HomeTile> cards, IReadOnlyDictionary<string,string> fingerprints, CancellationToken cancel)
    {
        var unchanged = new List<string>();
        var changed = new List<object>();
        foreach (var tile in cards)
        {
            cancel.ThrowIfCancellationRequested();
            var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(tile, CardSyncJson))).ToLowerInvariant();
            if (fingerprints.TryGetValue(tile.id, out var previous) && StringComparer.OrdinalIgnoreCase.Equals(previous, hash))
                unchanged.Add(tile.id);
            else changed.Add(new { hash, item = tile });
        }
        return new { cardSync = 1, unchanged, changed };
    }

    [HttpGet("api/home/recommendation-watch-status")]
    [Authorize]
    [MisioFlixMeasure("recommendationWatchStatus")]
    public async Task<IActionResult> HomeRecommendationWatchStatus(CancellationToken cancel, [FromQuery] string? ids = null)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            if (ids is null) return Ok(await _catalog.ReadRecommendationWatchStatusesAsync(Request, cancel).ConfigureAwait(false));
            var parts = ids.Split(',');
            if (parts.Length is < 1 or > 80 || parts.Any(x => !Guid.TryParse(x, out var id) || id == Guid.Empty)) return BadRequest();
            return Ok(await _catalog.ReadRecommendationWatchStatusesAsync(Request, cancel, parts.Select(Guid.Parse).Distinct().ToArray()).ConfigureAwait(false));
        }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "Nie można odczytać statusów oglądania" }); }
        catch (InvalidOperationException) { return StatusCode(503, new { error = "Niedostępne dane" }); }
    }

    [HttpGet("api/home/collections")]
    [MisioFlixMeasure("collections")]
    [Authorize]
    public async Task<IActionResult> HomeCollections([FromQuery] string? mode,
        [FromQuery] int startIndex=0, [FromQuery] int limit=12,
        CancellationToken cancel=default, [FromQuery] bool cardSync = false, [FromQuery] string? known = null)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        if (startIndex < 0 || startIndex > 40000 || limit < 1 || limit > 25)
            return BadRequest(new { error="Nieprawidłowe parametry kolekcji" });
        Response.Headers.CacheControl = "private, no-store";
        if (cardSync && known?.Length > 2600) return BadRequest();
        try {
            var shelf = await _catalog.ReadHomeCollectionsAsync(Request, mode, startIndex, limit, cancel).ConfigureAwait(false);
            return Ok(cardSync ? ShelfCardSyncResponse(shelf, known, cancel) : shelf);
        }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (HttpRequestException) { return StatusCode(502, new { error="Nie udało się pobrać kolekcji" }); }
    }

    [HttpGet("api/home/resume")]
    [MisioFlixMeasure("resume")]
    [Authorize]
    public async Task<IActionResult> HomeResume(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try { return Ok(await _catalog.ReadHomeResumeAsync(Request, cancel).ConfigureAwait(false)); }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (HttpRequestException) { return StatusCode(502, new { error="Nie udało się odczytać postępu oglądania" }); }
    }

    [HttpGet("api/device/appearance")]
    [Authorize]
    public Task<IActionResult> ReadDeviceAppearance(CancellationToken cancel) => DeviceAppearanceResult(null,cancel);

    [HttpPost("api/device/appearance")]
    [Authorize]
    [RequestSizeLimit(131072)]
    public Task<IActionResult> EditDeviceAppearance([FromBody] MisioFlixCatalogService.DeviceAppearanceEdit edit,CancellationToken cancel) => DeviceAppearanceResult(edit,cancel);

    private async Task<IActionResult> DeviceAppearanceResult(MisioFlixCatalogService.DeviceAppearanceEdit? edit,CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try{return Content(JsonSerializer.Serialize(await _catalog.DeviceAppearanceAsync(Request,edit,cancel).ConfigureAwait(false)),"application/json");}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(ArgumentException ex){return BadRequest(new{error=ex.Message});}
        catch(Exception ex) when(ex is IOException or JsonException or Microsoft.Data.Sqlite.SqliteException){return StatusCode(503,new{error="Nie można zapisać ustawień urządzenia"});}
        catch(HttpRequestException){return StatusCode(502);}
    }

    [HttpGet("api/catalog")]
    [MisioFlixMeasure("catalog")]
    [Authorize]
    public IActionResult Catalog([FromQuery] Guid? libraryId, CancellationToken cancellationToken, [FromQuery] bool light = false, [FromQuery] bool includeWatchlist = false)
    {
        Response.Headers.CacheControl="private, no-store";
        return StatusCode(410,new {error="Stary katalog wycofany — użyj United"});
    }

    [HttpPost("api/catalog/united/prepare")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> UnitedPrepare([FromQuery] bool refresh,CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try{return Ok(await _catalog.PrepareUnitedDatabaseAsync(Request,refresh,cancel).ConfigureAwait(false));}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(InvalidOperationException ex){return Conflict(new{error=ex.Message});}
        catch(HttpRequestException){return StatusCode(502,new{error="Brak odpowiedzi Jellyfin."});}
        catch(IOException){return StatusCode(503,new{error="Nie potwierdzono zapisu bazy lub kopii migracyjnej."});}
    }

    [HttpPost("api/catalog/united/mal-refresh")]
    [HttpPost("api/mal/refresh")]
    [Authorize]
    public async Task<IActionResult> UnitedMalRefresh(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try { return Ok(await _catalog.RefreshUnitedMalAsync(Request,cancel).ConfigureAwait(false)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (HttpRequestException) { return StatusCode(502); }
        catch (InvalidOperationException ex) { return BadRequest(new {error=ex.Message}); }
        catch (IOException) { return StatusCode(503,new {error="Nie można zapisać lokalnego archiwum MAL"}); }
    }

    [HttpGet("api/catalog/united/changes")]
    [Authorize]
    public async Task UnitedChanges(CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true){Response.StatusCode=404;return;}
        try{await _catalog.StreamUnitedChangesAsync(Request,Response,cancel).ConfigureAwait(false);}
        catch(UnauthorizedAccessException){if(!Response.HasStarted)Response.StatusCode=403;else HttpContext.Abort();}
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
    }

#if UNITED_ENGINE_DEVELOPMENT
    // Deliberately test-build only. No untrusted profile or server argument.
    // 409 is the same result for a missing, oversized or unprovable slice.
    public sealed record UnitedPartialRequest(string Kind,string? Revision,string[]? Ids,string? Key,int? Limit=null,string? Seed=null,string? Mode=null,bool IncludeMalFrames=false);
    [HttpPost("api/catalog/united/partial")]
    [Authorize]
    [RequestSizeLimit(32000)]
    public async Task<IActionResult> UnitedPartial([FromBody] UnitedPartialRequest input,CancellationToken cancel)
    {
        Response.Headers.CacheControl="private, no-store";
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        if(input.Revision is { } revision&&(revision.Length!=64||revision.Any(c=>!(c is >= '0' and <= '9' or >= 'a' and <= 'f'))))return BadRequest();
        if(input.Limit is not null&&(input.Kind is not ("latest" or "random" or "history")||input.Limit is not (10 or 25))||
            input.Seed is not null&&(input.Kind!="random"||input.Seed.Length!=32||
                input.Seed.Any(c=>!(c is >= '0' and <= '9' or >= 'a' and <= 'f'))||!Guid.TryParseExact(input.Seed,"N",out var seedId)||seedId==Guid.Empty)||
            input.Kind=="random"&&input.Seed is null||
            input.Kind=="history"&&input.Mode is not ("recent" or "finish" or "oldest-played" or "rewatches")||
            input.Kind!="history"&&input.Mode is not null)return BadRequest();
        if(input.IncludeMalFrames&&(input.Kind=="startup"||input.Revision is null))return BadRequest();
        Func<bool>? guard=null;
        void Capture(Func<bool> current)=>guard=current;
        object? payload=null;
        try
        {
            if(input.Kind=="startup"&&input.Ids is null&&input.Key is null)
            {
                var p=await _catalog.ReadUnitedEngineStartupAsync(Request,input.Revision,cancel,Capture).ConfigureAwait(false);
                if(p is not null)payload=new{kind="startup",server=p.Scope.Server.ToString("N"),profile=p.Scope.Profile.ToString("N"),
                    revision=p.Revision,malAccount=p.MalAccount,metadataJson=p.MetadataJson,resumeDeferred=p.ResumeDeferred,
                    reconciliationPending=p.ReconciliationPending,previewOnly=p.PreviewOnly,rows=p.ResumeRows.Select(r=>new{id=r.Id.ToString("N"),json=r.Json}).ToArray()};
            }
            else if(input.Kind=="slice"&&input.Key is null&&input.Ids is {Length:>=1 and <=128})
            {
                var ids=new List<Guid>();
                foreach(var id in input.Ids){if(!Guid.TryParseExact(id,"N",out var parsed)||parsed==Guid.Empty||ids.Contains(parsed))return BadRequest();ids.Add(parsed);}
                var p=await _catalog.ReadUnitedEngineSliceAsync(Request,ids,input.Revision,cancel,Capture,includeMalFrames:input.IncludeMalFrames).ConfigureAwait(false);
                if(p is not null)payload=new{kind="slice",server=p.Scope.Server.ToString("N"),profile=p.Scope.Profile.ToString("N"),
                    revision=p.Revision,malAccount=p.MalAccount,reconciliationPending=p.ReconciliationPending,malFrames=p.MalFrames,
                    rows=p.Rows.Select(r=>new{id=r.Id.ToString("N"),json=r.Json}).ToArray()};
            }
            else if(input.Kind is ("latest" or "random" or "history")&&input.Ids is null&&input.Key is {Length:>0 and <=20064} rankKey&&input.Revision is not null)
            {
                int limit=input.Limit??10;
                var p=await _catalog.ReadUnitedEngineViewAsync(Request,rankKey,0,limit,input.Revision,cancel,Capture,
                    latestPreview:input.Kind=="latest",randomSeed:input.Seed,historyMode:input.Mode,includeMalFrames:input.IncludeMalFrames).ConfigureAwait(false);
                if(p is not null&&p.NextOffset is null&&(!p.ReconciliationPending||p.PreviewOnly&&input.Kind=="latest"))
                    payload=new{kind=input.Kind,server=p.Scope.Server.ToString("N"),profile=p.Scope.Profile.ToString("N"),
                        revision=p.Revision,malAccount=p.MalAccount,key=p.Key,offset=0,nextOffset=(int?)null,seed=input.Seed,mode=input.Mode,limit,
                        reconciliationPending=p.ReconciliationPending,previewOnly=p.PreviewOnly,malFrames=p.MalFrames,rows=p.Rows.Select(r=>new{id=r.Id.ToString("N"),json=r.Json}).ToArray()};
            }
            else if(input.Kind=="view"&&input.Ids is null&&input.Key is {Length:>0 and <=20064} key&&input.Revision is not null)
            {
                // Canonical ID order is not UI ranking. Only a complete
                // bounded view is suitable for the existing latest sorter.
                var p=await _catalog.ReadUnitedEngineViewAsync(Request,key,0,128,input.Revision,cancel,Capture,wholeView:true,includeMalFrames:input.IncludeMalFrames).ConfigureAwait(false);
                if(p is not null&&p.NextOffset is null&&!p.ReconciliationPending)
                    payload=new{kind="view",server=p.Scope.Server.ToString("N"),profile=p.Scope.Profile.ToString("N"),
                        revision=p.Revision,malAccount=p.MalAccount,key=p.Key,offset=p.Offset,nextOffset=p.NextOffset,
                        reconciliationPending=p.ReconciliationPending,malFrames=p.MalFrames,rows=p.Rows.Select(r=>new{id=r.Id.ToString("N"),json=r.Json}).ToArray()};
            }
            else return BadRequest();
            cancel.ThrowIfCancellationRequested();
            return payload is not null&&guard is not null&&guard()?new UnitedPartialResult(payload,guard):Conflict();
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or JsonException or HttpRequestException){return Conflict();}
    }

    // Recheck the same authenticated request/source/access ticket after
    // serialization and immediately before writing. If invalidated after
    // headers start, abort instead of writing a stale payload.
    private sealed class UnitedPartialResult(object payload,Func<bool> guard):IActionResult
    {
        public async Task ExecuteResultAsync(ActionContext context)
        {
            var http=context.HttpContext;var response=http.Response;var cancel=http.RequestAborted;
            if(!guard()){response.StatusCode=409;return;}
            var bytes=JsonSerializer.SerializeToUtf8Bytes(payload);
            if(!guard()){response.StatusCode=409;return;}
            response.ContentType="application/json; charset=utf-8";
            response.Headers.CacheControl="private, no-store";
            response.ContentLength=bytes.Length;
            await response.StartAsync(cancel).ConfigureAwait(false);
            if(!guard()){http.Abort();return;}
            await response.Body.WriteAsync(bytes,cancel).ConfigureAwait(false);
        }
    }
#endif

    public sealed record UnitedSyncRequest(int SchemaVersion,string? Revision,bool Fresh=false,bool FullCheck=false,bool CompactHeader=false,bool HeaderDelta=false,bool Startup=false,bool AcceptGzip=false);
    [HttpPost("api/catalog/united/sync")]
    [Authorize]
    [RequestSizeLimit(4096)]
    public async Task<IActionResult> UnitedSync([FromBody] UnitedSyncRequest input,CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            var packet = await _catalog.ReadUnitedCatalogAsync(Request,input.SchemaVersion,input.Revision,cancel,input.Fresh,input.FullCheck,input.CompactHeader,input.HeaderDelta,input.Startup).ConfigureAwait(false);
            // Only negotiated, explicitly opted-in, full cold snapshots.
            // No compression of partial responses, deltas or other endpoints.
            if (input.AcceptGzip && input.Startup && string.IsNullOrEmpty(input.Revision) && packet.Mode == "full")
            {
                Response.Headers.Append("Vary", "Accept-Encoding");
                if (!Response.Headers.ContainsKey("Content-Encoding") &&
                    UnitedWireEncoding.AcceptsGzip(Request.Headers.AcceptEncoding.ToString()))
                    return new UnitedGzipResult(packet);
            }
            return new JsonResult(packet, UnitedCatalogPacket.WireJson);
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (ArgumentException) { return BadRequest(); }
        catch (HttpRequestException) { return StatusCode(502); }
        catch (InvalidOperationException) { return StatusCode(503); }
        catch (InvalidDataException) { return StatusCode(503); }
        catch (IOException) { return StatusCode(503); }
    }

    private sealed class UnitedGzipResult(UnitedCatalogPacket packet) : IActionResult
    {
        public async Task ExecuteResultAsync(ActionContext context)
        {
            var http = context.HttpContext;
            var response = http.Response;
            response.ContentType = "application/json; charset=utf-8";
            response.Headers.CacheControl = "private, no-store";
            response.Headers.ContentEncoding = "gzip";
            response.ContentLength = null;
            await UnitedWireEncoding.WriteGzipAsync(response.Body, packet, UnitedCatalogPacket.WireJson, http.RequestAborted).ConfigureAwait(false);
        }
    }

    public sealed record CachedShelfAccessRequest(Dictionary<string,Dictionary<string,string>>? Groups, bool Hydrate = false);
    [HttpPost("api/catalog/shelf-access")]
    [Authorize]
    [RequestSizeLimit(600_000)]
    public async Task<IActionResult> CachedShelfAccess([FromBody] CachedShelfAccessRequest input, CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        if (input.Groups is null || input.Groups.Count is < 1 or > 128) return BadRequest();
        var groups = new Dictionary<string,Dictionary<Guid,string>>(StringComparer.Ordinal);
        var total = 0;
        foreach (var (key, rows) in input.Groups)
        {
            var scope = key;
            if (scope != "collections")
            {
                if (!Guid.TryParse(scope,out var lib) || lib == Guid.Empty) return BadRequest();
                scope = lib.ToString("N");
            }
            if (rows is null || rows.Count == 0 || (total += rows.Count) > 6000) return BadRequest();
            var types = new Dictionary<Guid,string>();
            foreach (var (id,type) in rows)
                if (!Guid.TryParse(id,out var parsed) || parsed == Guid.Empty || type is not ("Movie" or "Series" or "BoxSet") || !types.TryAdd(parsed,type)) return BadRequest();
            if (!groups.TryAdd(scope,types)) return BadRequest();
        }
        if (input.Hydrate && total > 25) return BadRequest();
        try { return Ok(await _catalog.ReadCachedShelfAccessAsync(Request,groups,input.Hydrate,cancel).ConfigureAwait(false)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (HttpRequestException) { return StatusCode(502); }
        catch (InvalidOperationException) { return StatusCode(503); }
    }

    public sealed record CachedCatalogAccessRequest(string? LibraryId, string[]? Ids, Dictionary<string,string>? Types, Dictionary<string,string>? Parents);
    [HttpPost("api/catalog/access")]
    [Authorize]
    [RequestSizeLimit(2_000_000)]
    public async Task<IActionResult> CachedCatalogAccess([FromBody] CachedCatalogAccessRequest input, CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        if (input.Ids is null || input.Ids.Length is < 1 or > 30000 || input.Types is null || input.Types.Count != input.Ids.Length || (input.Parents?.Count ?? 0) > input.Ids.Length) return BadRequest();
        Guid? libraryId = null;
        if (input.LibraryId is not null)
        {
            if (!Guid.TryParse(input.LibraryId, out var lib) || lib == Guid.Empty) return BadRequest();
            libraryId = lib;
        }
        var ids = new HashSet<Guid>();
        var types = new Dictionary<Guid,string>();
        var parents = new Dictionary<Guid,Guid>();
        foreach (var id in input.Ids)
            if (!Guid.TryParse(id, out var parsed) || parsed == Guid.Empty || !ids.Add(parsed)) return BadRequest();
        foreach (var (id,type) in input.Types)
            if (!Guid.TryParse(id,out var parsed) || !ids.Contains(parsed) || type is not ("Movie" or "Series" or "Season") || !types.TryAdd(parsed,type)) return BadRequest();
        foreach (var (id,parent) in input.Parents ?? new Dictionary<string,string>())
            if (!Guid.TryParse(id,out var parsed) || !ids.Contains(parsed) || !Guid.TryParse(parent,out var root) || !ids.Contains(root) || !parents.TryAdd(parsed,root)) return BadRequest();
        try { return Ok(await _catalog.ReadCachedCatalogAccessAsync(Request, libraryId, ids.ToArray(), types, parents, cancel).ConfigureAwait(false)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (HttpRequestException) { return StatusCode(502); }
        catch (InvalidOperationException) { return StatusCode(503); }
    }

    [HttpGet("api/catalog/startup")]
    [Authorize]
    [MisioFlixMeasure("catalog")]
    public IActionResult StartupCatalog(CancellationToken cancel)
    {
        Response.Headers.CacheControl="private, no-store";
        return StatusCode(410,new {error="Stary katalog wycofany — użyj United"});
    }

    public sealed record StartupCatalogRefreshRequest(Dictionary<string,string>? Known, bool RecheckCatalog, int KnownMalAccount = 0, Dictionary<int,string>? KnownMal = null);
    [HttpPost("api/catalog/startup/validate")]
    [Authorize]
    [RequestSizeLimit(4_000_000)]
    [MisioFlixMeasure("catalog")]
    public IActionResult StartupCatalogValidate([FromBody] StartupCatalogRefreshRequest input, CancellationToken cancel)
    {
        Response.Headers.CacheControl="private, no-store";
        return StatusCode(410,new {error="Stary katalog wycofany — użyj United"});
    }

    [HttpPost("api/catalog/startup/refresh")]
    [Authorize]
    [RequestSizeLimit(4_000_000)]
    public IActionResult StartupCatalogRefresh([FromBody] StartupCatalogRefreshRequest input, CancellationToken cancel)
    {
        Response.Headers.CacheControl="private, no-store";
        return StatusCode(410,new {error="Stary katalog wycofany — użyj United"});
    }

    private static bool ValidStartupMalKnown(Dictionary<int,string>? known) => known is null ||
        (known.Count <= 20000 && known.All(x => x.Key > 0 && x.Value is not null && x.Value.Length == 64));
    public sealed record StartupMalRefreshRequest(int KnownMalAccount = 0, Dictionary<int,string>? KnownMal = null);
    [HttpGet("api/home/startup-mal")]
    [Authorize]
    public async Task<IActionResult> StartupMal(CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return NotFound();
        Response.Headers.CacheControl="private, no-store";
        try{return Ok(await _catalog.ReadStartupMalAsync(Request,cancel).ConfigureAwait(false));}
        catch(UnauthorizedAccessException){return Unauthorized();}
        catch(HttpRequestException){return StatusCode(502);}
        catch(Exception ex) when(ex is IOException or JsonException or InvalidOperationException){return StatusCode(503);}
    }
    [HttpPost("api/home/startup-mal/refresh")]
    [Authorize]
    [RequestSizeLimit(2_000_000)]
    public IActionResult StartupMalRefresh([FromBody] StartupMalRefreshRequest input, CancellationToken cancel)
    {
        Response.Headers.CacheControl="private, no-store";
        return StatusCode(410,new {error="Stary katalog wycofany — użyj United"});
    }

    public sealed record OwnCatalogSyncRequest(Guid LibraryId, Dictionary<string, string>? Known);

    [HttpPost("api/catalog/sync")]
    [Authorize]
    [RequestSizeLimit(2_000_000)]
    [MisioFlixMeasure("catalog")]
    public IActionResult OwnCatalogSync([FromBody] OwnCatalogSyncRequest input, CancellationToken cancel)
    {
        Response.Headers.CacheControl="private, no-store";
        return StatusCode(410,new {error="Stary katalog wycofany — użyj United"});
    }

    [HttpGet("api/resume")]
    [Authorize]
    [MisioFlixMeasure("nativeResume")]
    public async Task<IActionResult> Resume(CancellationToken cancellationToken, [FromQuery] bool includeRemoved=false)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        try
        {
            return Ok(await _catalog.ReadResumeForAuthenticatedUserAsync(Request, cancellationToken, includeRemoved).ConfigureAwait(false));
        }
        catch (UnauthorizedAccessException)
        {
            return Unauthorized();
        }
        catch (HttpRequestException)
        {
            return StatusCode(502, new { error = "Nie można pobrać postępu oglądania z Jellyfin." });
        }
    }

    // Visual-only consumers do not need the potentially expensive Shows/NextUp list.
    [HttpGet("api/resume/active")]
    [Authorize]
    [MisioFlixMeasure("actualResume")]
    public async Task<IActionResult> ActiveResume(CancellationToken cancellationToken)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            return Ok(await _catalog.ReadResumeForAuthenticatedUserAsync(Request, cancellationToken, actualOnly: true).ConfigureAwait(false));
        }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "Nie można pobrać postępu oglądania z Jellyfin." }); }
    }

    // No modification of Jellyfin UserData: dismiss/restore controls only MisioFlix presentation.
    public sealed record ResumeVisibilityRequest(Guid CatalogId);

    [HttpPost("api/resume/hide")]
    [Authorize]
    public async Task<IActionResult> HideResume([FromBody] ResumeVisibilityRequest request, CancellationToken cancellationToken)
        => await SetResumeVisibility(request.CatalogId, true, cancellationToken).ConfigureAwait(false);

    [HttpPost("api/resume/restore")]
    [Authorize]
    public async Task<IActionResult> RestoreResume([FromBody] ResumeVisibilityRequest request, CancellationToken cancellationToken)
        => await SetResumeVisibility(request.CatalogId, false, cancellationToken).ConfigureAwait(false);

    // Removes only the current user's "Continue Watching" entry/resume point,
    // never a media file, library item or another user's history.
    public sealed record ResumeRemoveRequest(Guid CatalogId, Guid ResumeId);
    [HttpPost("api/resume/remove")]
    [Authorize]
    public async Task<IActionResult> RemoveResume([FromBody] ResumeRemoveRequest request, CancellationToken cancellationToken)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        if (request.CatalogId == Guid.Empty || request.ResumeId == Guid.Empty) return BadRequest();
        try
        {
            await _catalog.RemoveResumeForAuthenticatedUserAsync(Request,
                request.CatalogId, request.ResumeId, cancellationToken).ConfigureAwait(false);
            return Ok(new { success = true });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (HttpRequestException) { return StatusCode(502, new { error="Nie można zaktualizować postępu Jellyfin" }); }
        catch (IOException) { return StatusCode(500, new { error="Nie można zapisać listy usuniętych" }); }
    }

    private async Task<IActionResult> SetResumeVisibility(Guid catalogId, bool hide, CancellationToken cancellationToken)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        if (catalogId == Guid.Empty) return BadRequest();
        try
        {
            await _catalog.HideResumeForAuthenticatedUserAsync(Request, catalogId, hide, cancellationToken).ConfigureAwait(false);
            return Ok(new { success = true });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (HttpRequestException) { return StatusCode(502); }
    }

    // Numeric personal rating — Jellyfin UserData.Rating, NOT CommunityRating.
    public sealed record RatingRequest(double? Rating,Guid? SeasonId);
    [HttpGet("api/item/{id:guid}/rating")]
    [Authorize]
    [MisioFlixMeasure("itemRating")]
    public async Task<IActionResult> ReadRating(Guid id,CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled != true)return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try {
            var (eligible,rating)=await _catalog.ReadPersonalRatingAsync(Request,id,cancel).ConfigureAwait(false);
            return Ok(new {eligible,rating});
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(HttpRequestException){return StatusCode(502);}
    }
    [HttpPost("api/item/{id:guid}/rating")]
    [Authorize]
    public async Task<IActionResult> Rating(Guid id,[FromBody] RatingRequest request,CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled != true)return NotFound();
        try
        {
            if(request.SeasonId.HasValue)return BadRequest(new {error="Ocena dotyczy pozycji wskazanej w adresie"});
            var value=await _catalog.SetPersonalRatingAsync(Request,id,request.Rating,cancel).ConfigureAwait(false);
            return Ok(new {rating=value});
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(ArgumentOutOfRangeException){return BadRequest(new {error="Ocena 1–10 (liczba całkowita)"});}
        catch(HttpRequestException){return StatusCode(502,new{error="Nie udało się zapisać oceny w Jellyfin"});}
    }

    [HttpGet("api/mal/status")]
    [Authorize]
    [MisioFlixMeasure("malStatus")]
    public async Task<IActionResult> MalStatus([FromQuery] bool refresh,CancellationToken cancel)
    {
        try
        {
            var user=await _catalog.GetAuthenticatedUserIdAsync(Request,cancel).ConfigureAwait(false);
            var connection=await _mal.ReadLocalConnectionAsync(user,cancel).ConfigureAwait(false);
            if(!connection.Connected)return Ok(new {connected=false,malUserId=(int?)null,username=(string?)null,entries=new Dictionary<int,MalEntry>()});
            var entries=await _mal.ReadAllAsync(user,refresh,cancel).ConfigureAwait(false);
            if(_mal.LinkedMalAccountId(user)!=connection.MalUserId)return Forbid();
            return Ok(new{connected=true,malUserId=connection.MalUserId,username=connection.Username,complete=_mal.LocalArchiveComplete(user),entries});
        }
        catch(UnauthorizedAccessException){return Unauthorized();}
        catch(HttpRequestException){return StatusCode(502,new{error="Nie można pobrać listy MAL"});}
        catch(InvalidOperationException e){return BadRequest(new{error=e.Message});}
    }

    // MAL archive: read-only endpoints. Downloading a historical JSON NEVER imports it
    // into Jellyfin, never writes MAL, and never reads another Jellyfin user's backup.
    [HttpGet("api/mal/archive/status")]
    [Authorize]
    public async Task<IActionResult> MalArchiveStatus(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            var user = await _catalog.GetAuthenticatedUserIdAsync(Request, cancel).ConfigureAwait(false);
            return Ok(_malArchive.GetInfo(user));
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (IOException) { return StatusCode(503, new { error = "Nie można odczytać archiwum MAL" }); }
    }

    // Lightweight fallback for the anime "Obejrzane" search filter.
    // Authenticated per Jellyfin user; returns only MAL IDs and statuses,
    // never OAuth tokens, full notes, or another user's archive.
    [HttpGet("api/mal/archive/watch-status")]
    [Authorize]
    public async Task<IActionResult> MalArchiveWatchStatus(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            var user = await _catalog.GetAuthenticatedUserIdAsync(Request, cancel).ConfigureAwait(false);
            var data = _malArchive.ReadWatchStatuses(user);
            if (data is null) return Ok(new { available = false });
            return Ok(new { available = true, source = "archive", malUserId = data.MalUserId,
                username = data.Username, exportedAtUtc = data.ExportedAtUtc,
                entries = data.Entries });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (IOException) { return StatusCode(503, new { error = "Nie można odczytać kopii MAL" }); }
    }

    [HttpGet("api/mal/archive/download")]
    [Authorize]
    public async Task<IActionResult> MalArchiveDownload([FromQuery] string? kind,
        [FromQuery] string? key, CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        try
        {
            var user = await _catalog.GetAuthenticatedUserIdAsync(Request, cancel).ConfigureAwait(false);
            var file = await _malArchive.DownloadAsync(user, kind ?? "", key ?? "", cancel)
                .ConfigureAwait(false);
            return file is null ? NotFound() : File(file.Value.Content, "application/json", file.Value.Name);
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (IOException) { return StatusCode(503, new { error = "Nie można pobrać kopii MAL" }); }
    }

    // Lightweight connection check for the home banner: never loads the MAL list.
    [HttpGet("api/mal/connection")]
    [Authorize]
    public async Task<IActionResult> MalConnection(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            var user = await _catalog.GetAuthenticatedUserIdAsync(Request, cancel).ConfigureAwait(false);
            var connection = await _mal.ReadLocalConnectionAsync(user, cancel).ConfigureAwait(false);
            return Ok(new { connected = connection.Connected, username = connection.Connected ? connection.Username : null });
        }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (InvalidOperationException e) { return BadRequest(new { error = e.Message }); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "Nie można sprawdzić połączenia MAL" }); }
    }

    [HttpGet("api/mal/connection/local")]
    [Authorize]
    public async Task<IActionResult> MalConnectionLocal(CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        try {
            var user = await _catalog.GetAuthenticatedUserIdAsync(Request, cancel).ConfigureAwait(false);
            var connection = await _mal.ReadLocalConnectionAsync(user, cancel).ConfigureAwait(false);
            return Ok(new { connected = connection.Connected, username = connection.Username, malUserId = connection.MalUserId });
        } catch (UnauthorizedAccessException) { return Unauthorized(); }
    }

    // Fast user-scoped NFO lookup; does not load a whole Jellyfin catalogue or MAL list.
    [HttpGet("api/mal/resolve")]
    [Authorize]
    [MisioFlixMeasure("malResolve")]
    public async Task<IActionResult> MalResolve([FromQuery] Guid catalogId,
        [FromQuery] Guid? seasonId, CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        if (catalogId == Guid.Empty || seasonId == Guid.Empty) return BadRequest();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            var malId = await _catalog.AuthorizedMalIdAsync(Request, catalogId, seasonId, cancel)
                .ConfigureAwait(false);
            return Ok(new { anime = true, malId });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (ArgumentException e) { return BadRequest(new { error = e.Message }); }
        catch (InvalidOperationException e) { return BadRequest(new { error = e.Message }); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "Nie można pobrać NFO z Jellyfin" }); }
    }

    // MAL entry is tied exclusively to an anime/season ID verified against the
    // authenticated user's Jellyfin library and MAL ID stored in the NFO.
    // This route always reads the durable local account archive. The legacy
    // refresh query parameter does not authorize an external MAL request.
    [HttpGet("api/mal/item")]
    [Authorize]
    [MisioFlixMeasure("malItem")]
    public async Task<IActionResult> MalItem([FromQuery] Guid catalogId,
        [FromQuery] Guid? seasonId, [FromQuery] bool refresh=false,
        CancellationToken cancel=default)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        if (catalogId == Guid.Empty || seasonId == Guid.Empty) return BadRequest();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            var (user, malId) = await _catalog.AuthorizedMalTargetAsync(Request, catalogId, seasonId, cancel).ConfigureAwait(false);
            var connection = await _mal.ReadLocalConnectionAsync(user, cancel).ConfigureAwait(false);
            if (!connection.Connected) return Ok(new { connected = false, malId, entry = (MalEntry?)null });
            // Read only the selected entry of the durable local account archive.
            var account=_mal.LinkedMalAccountId(user);
            if(account<=0||account!=connection.MalUserId)return Forbid();
            var (entry,totalEpisodes) = _mal.ReadLocalItem(user, malId, cancel);
            if(_mal.LinkedMalAccountId(user)!=account)return Forbid();
            return Ok(new { connected = true, malId, malAccount=account, entry, totalEpisodes, connection=new{connected=true,malUserId=account,username=connection.Username} });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (ArgumentException e) { return BadRequest(new { error = e.Message }); }
        catch (InvalidOperationException e) { return BadRequest(new { error = e.Message }); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "Nie udało się odczytać danych MAL" }); }
    }

    // Strictly on-demand debug endpoint: requires the same user-scoped NFO
    // authorization as /item and never exposes MAL credentials or raw JSON.
    [HttpGet("api/mal/diagnostics")]
    [Authorize]
    public async Task<IActionResult> MalDiagnostics([FromQuery] Guid catalogId,
        [FromQuery] Guid? seasonId, CancellationToken cancel)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        if (catalogId == Guid.Empty || seasonId == Guid.Empty) return BadRequest();
        Response.Headers.CacheControl = "private, no-store";
        try
        {
            var malId = await _catalog.AuthorizedMalIdAsync(Request, catalogId, seasonId, cancel)
                .ConfigureAwait(false);
            if (malId <= 0) return BadRequest(new { error = "Nie znaleziono MAL ID w NFO" });
            var user = await _catalog.GetAuthenticatedUserIdAsync(Request, cancel)
                .ConfigureAwait(false);
            var connection = await _mal.ReadLocalConnectionAsync(user, cancel).ConfigureAwait(false);
            if (!connection.Connected) return BadRequest(new { error = "MAL nie jest połączony" });
            return Ok(await _mal.DiagnoseItemAsync(user, malId, cancel).ConfigureAwait(false));
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (ArgumentException e) { return BadRequest(new { error = e.Message }); }
        catch (InvalidOperationException e) { return BadRequest(new { error = e.Message }); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "Błąd pobierania diagnostyki MAL" }); }
    }

    [HttpGet("api/mal/connect")]
    [Authorize]
    public async Task<IActionResult> MalConnect(CancellationToken cancel)
    {
        try
        {
            var user=await _catalog.GetAuthenticatedUserIdAsync(Request,cancel).ConfigureAwait(false);
            var link=_mal.Start(user);
            return Ok(new{url=link.url,message=link.message,manual=link.manual});
        }
        catch(InvalidOperationException e){return BadRequest(new{error=e.Message});}
        catch(UnauthorizedAccessException){return Unauthorized();}
    }

    // Manual OAuth is accepted only from the authenticated user who initiated the PKCE
    // session, never anonymously. The one-time code is submitted in the JSON POST body.
    public sealed record MalCompleteRequest(string RedirectUrl);
    [HttpPost("api/mal/complete")]
    [Authorize]
    public async Task<IActionResult> MalComplete([FromBody] MalCompleteRequest input, CancellationToken cancel)
    {
        try
        {
            var user = await _catalog.GetAuthenticatedUserIdAsync(Request, cancel).ConfigureAwait(false);
            await _mal.FinishManualAsync(user, input.RedirectUrl ?? "", cancel).ConfigureAwait(false);
            var archiveReady=await InitialMalPullAsync(user,cancel).ConfigureAwait(false);
            return Ok(new { connected = true, archiveReady });
        }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (ArgumentException e) { return BadRequest(new { error = e.Message }); }
        catch (InvalidOperationException e) { return BadRequest(new { error = e.Message }); }
        catch (HttpRequestException) { return StatusCode(502, new { error = "MAL nie zaakceptował kodu. Rozpocznij nowe logowanie." }); }
    }

    // OAuth callback receives a state-bound one-time code; NEVER an access token in the URL.
    [HttpGet("api/mal/callback")]
    [AllowAnonymous]
    public async Task<IActionResult> MalCallback([FromQuery] string? code,[FromQuery] string? state,CancellationToken cancel)
    {
        try
        {
            var user=await _mal.FinishAsync(code??"",state??"",cancel).ConfigureAwait(false);
            var archiveReady=await InitialMalPullAsync(user,cancel).ConfigureAwait(false);
            return Content("<!doctype html><html lang=pl><meta charset=utf-8><title>MisioFlix MAL</title>"+
                "<body style='background:#201320;color:#ffe5f1;font:18px system-ui;padding:3rem'>"+
                (archiveReady?"MyAnimeList połączone i dane zapisane lokalnie.":"MyAnimeList połączone. Nie udało się pobrać listy; użyj Odśwież MAL w bibliotece.")+" Zamknij to okno i wróć do MisioFlix.</body></html>","text/html");
        }
        catch(Exception e) when(e is InvalidOperationException or UnauthorizedAccessException or HttpRequestException or ArgumentException)
        {
            // Do not echo external OAuth details or user credentials in a public callback.
            return BadRequest("Nie udało się połączyć MyAnimeList. Wróć do MisioFlix i ponów połączenie.");
        }
    }

    private async Task<bool> InitialMalPullAsync(string user,CancellationToken cancel)
    {
        try{await _malArchive.RefreshNowAsync(user,cancel).ConfigureAwait(false);return true;}
        catch(Exception ex) when(ex is HttpRequestException or UnauthorizedAccessException or InvalidOperationException or IOException or System.Text.Json.JsonException){return false;}
    }

    [HttpPost("api/mal/disconnect")]
    [Authorize]
    public async Task<IActionResult> MalDisconnect(CancellationToken cancel)
    {
        try
        {
            var user=await _catalog.GetAuthenticatedUserIdAsync(Request,cancel).ConfigureAwait(false);
            await _mal.DisconnectAsync(user,cancel).ConfigureAwait(false);
            return Ok(new{connected=false});
        }
        catch(UnauthorizedAccessException){return Unauthorized();}
    }

    private void RememberWatchlistStatus(string user,int account,int malId,string status)
    {
        try { _catalog.ObserveMalWatchlistStatus(user,account,malId,status); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        // Do not turn a successful MAL read/write into an error because of local storage.
    }

    public sealed record MalEditRequest(Guid CatalogId,Guid? SeasonId,string? Status,int? Score,
        int? EpisodesWatched,int? TimesRewatched,int MalAccount=0,int ExpectedMalId=0);
    [HttpPost("api/mal/update")]
    [Authorize]
    public async Task<IActionResult> MalUpdate([FromBody] MalEditRequest input,CancellationToken cancel)
    {
        try
        {
            var (user,malId)=await _catalog.AuthorizedMalTargetAsync(Request,input.CatalogId,input.SeasonId,cancel).ConfigureAwait(false);
            if(input.ExpectedMalId<=0||input.ExpectedMalId!=malId)return Conflict(new{error="MAL ID w NFO zmieniło się. Otwórz ponownie edytor."});
            var account=_mal.LinkedMalAccountId(user);
            if(account<=0||account!=input.MalAccount)return Forbid();
            var saved=await _malArchive.UpdateItemAsync(user,malId,
                new MalUpdate(input.Status,input.Score,input.EpisodesWatched,input.TimesRewatched),input.MalAccount,cancel).ConfigureAwait(false);
            var entry=saved.Entry;
            if(_mal.LinkedMalAccountId(user)!=account)return Forbid();
            if(saved.LocalSaved&&saved.NeedsPlanObservation)RememberWatchlistStatus(user,account,malId,entry.status);
            if(saved.LocalSaved && input.Score.HasValue && _mal.LinkedMalAccountId(user)==account)_catalog.ObserveViewingMalRating(user,input.SeasonId??input.CatalogId,malId,entry.score);
            // No second remote read. Report local persistence separately from
            // the already committed manual MAL write.
            return Ok(new {entry.mal_id,entry.status,entry.score,entry.episodes_watched,entry.times_rewatched,entry.is_rewatching,localSaved=saved.LocalSaved});
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(ArgumentException e){return BadRequest(new{error=e.Message});}
        catch(InvalidOperationException e){return BadRequest(new{error=e.Message});}
        catch(HttpRequestException){return StatusCode(502,new{error="MAL nie zapisał zmian"});}
    }

    [HttpGet("api/item/{id:guid}")]
    [Authorize]
    [MisioFlixMeasure("itemDetails")]
    public async Task<IActionResult> Item(Guid id, CancellationToken cancellationToken)
    {
        if (Plugin.Instance?.Configuration.Enabled != true) return NotFound();
        try
        {
            var catalog = await _catalog.ReadForAuthenticatedUserAsync(Request, cancellationToken, targetItem:id).ConfigureAwait(false);
            var item = catalog.items.Find(x => Guid.TryParse(x.id, out var foundId) && foundId == id);
            if(item is null)return NotFound();
            var seasons = new System.Collections.Generic.List<SeasonInfo>();
            var episodes = new System.Collections.Generic.List<EpisodeInfo>();
            if (item.type == "Series")
            {
                try
                {
                    seasons = await _catalog.ReadSeasonsAsync(Request,id,cancellationToken,item).ConfigureAwait(false);
                }
                catch (HttpRequestException e) when (e.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.BadRequest)
                {
                    // Keep the details view usable when the optional seasons API is unavailable.
                }
                try
                {
                    episodes = await _catalog.ReadEpisodesAsync(Request,id,item.anime,cancellationToken).ConfigureAwait(false);
                }
                catch (HttpRequestException e) when (e.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.BadRequest)
                {
                    // The series details page must remain usable without an episode listing.
                }
            }
            return Ok(new { item, seasons, episodes });
        }
        catch (UnauthorizedAccessException)
        {
            return Unauthorized();
        }
        catch (HttpRequestException)
        {
            return StatusCode(502, new { error = "Nie można połączyć się z lokalnym API Jellyfin." });
        }
    }
}
