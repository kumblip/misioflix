using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Common.Configuration;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.MisioFlix.Services;

/// <summary>
/// Uses Jellyfin's OWN authenticated /Items API to determine what each caller may see.
/// Only then looks up the matching Jellyfin BaseItem.Path to read anime NFO.
/// No bulk filesystem listing and no NFO write operation.
/// </summary>
public sealed partial class MisioFlixCatalogService
{
    private readonly HttpClient _client;
    private readonly ILibraryManager _library;
    private readonly ICollectionManager _collections;
    private readonly IUserManager _users;
    private readonly IMediaSourceManager _mediaSources;
    private readonly MisioFlixWatchHistoryService _history;
    private readonly MisioFlixMalService _mal;
    private readonly MisioFlixMalArchiveService _malArchive;
    private readonly MisioFlixBackupService _backup;
    // Only successfully parsed NFO is cached, and only while file metadata is unchanged.
    // No user state, access tokens, watched statuses or collection memberships live here.
    private static readonly ConcurrentDictionary<string, NfoCacheEntry> ParsedNfoCache = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly TechnicalNfoIndex _technicalNfoIndex;
    private readonly string _homePreferencesPath;
    private static readonly SemaphoreSlim HomePreferencesGate = new(1, 1);
    private readonly string _hiddenResumePath;
    private readonly string _removedResumePath;
    private readonly string _languageFlagsPath;
    private static readonly SemaphoreSlim HiddenGate = new(1, 1);
    // Typed HTTP clients are transient; share only import coordination, never
    // a caller's auth token or catalog. Recheck on new archives and daily.
    private static readonly ConcurrentDictionary<Guid,SemaphoreSlim> WatchlistImportGates = new();
    private sealed record WatchlistImportStamp(int Account, string Input, string Result, DateTimeOffset Checked);
    private static readonly ConcurrentDictionary<Guid,WatchlistImportStamp> WatchlistImports = new();

    public MisioFlixCatalogService(HttpClient client, ILibraryManager library, IApplicationPaths applicationPaths,
        ICollectionManager collections, IUserManager users, IMediaSourceManager mediaSources, MisioFlixWatchHistoryService history, MisioFlixMalService mal, MisioFlixMalArchiveService malArchive, MisioFlixBackupService backup)
    {
        _client = client;
        _library = library;
        _collections = collections;
        _users = users;
        _mediaSources = mediaSources;
        _history=history; _mal=mal; _malArchive=malArchive; _backup=backup;
        // Separate JSON state, never the Jellyfin database, media or NFO files.
        _technicalNfoIndex = new TechnicalNfoIndex(Path.Combine(applicationPaths.DataPath, "misioflix", "technical-nfo-index.json"));
        _homePreferencesPath = Path.Combine(applicationPaths.DataPath, "misioflix", "home-preferences.json");
        _hiddenResumePath = Path.Combine(applicationPaths.DataPath, "misioflix", "hidden-resume.json");
        _removedResumePath = Path.Combine(applicationPaths.DataPath, "misioflix", "removed-resume.json");
        _languageFlagsPath = Path.Combine(applicationPaths.DataPath, "misioflix", "language-flags-index.json");
    }

    public sealed record HomePreferences(string[] Pins, string[]? Genres, string[]? Libraries = null, string[]? GenreOrder = null, Dictionary<string, string[]>? GenreLanguages = null, JsonElement[]? CustomCarousels = null, JsonElement? Appearance = null);
    public sealed record HomePreferenceEdit(
        [property: System.Text.Json.Serialization.JsonPropertyName("action")] string Action,
        [property: System.Text.Json.Serialization.JsonPropertyName("key")] string? Key = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("pinned")] bool? Pinned = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("genres")] string[]? Genres = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("order")] string[]? Order = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("genreLanguages")] Dictionary<string, string[]>? GenreLanguages = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("customCarousels")] JsonElement[]? CustomCarousels = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("appearance")] JsonElement? Appearance = null);

    private UnitedCatalogStore PreferencesDb=>UnitedCatalogStore.ForDataRoot(Path.GetDirectoryName(_homePreferencesPath)!);
    private Task<Dictionary<Guid,HomePreferences>> ReadHomePreferencesFileAsync(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();return Task.FromResult(PreferencesDb.ReadProfileSource<HomePreferences>("home-preferences",_homePreferencesPath));
    }

    // Only membership-affecting profile settings are part of the proof.
    // Do not load all profiles' preferences on each verification.
    private JsonElement ReadUnitedCarouselRules(Guid user)
    {
        var db=PreferencesDb;
        if(!db.SourceImported("home-preferences"))_ = db.ReadProfileSource<HomePreferences>("home-preferences",_homePreferencesPath);
        var row=db.ReadSourceRecord("home-preferences",user.ToString("N"),"state");
        var state=row is null?null:UnitedCatalogStore.ReadSourceValue<HomePreferences>(row);
        return ProjectUnitedCarouselRules(state,out _);
    }

#if UNITED_ENGINE_DEVELOPMENT
    internal static global::MisioFlix.United.Development.CarouselPreferenceInput ObserveStoredCarouselPreferences(string? json)
    {
        var state=json is null?null:JsonSerializer.Deserialize<HomePreferences>(json)??throw new IOException("Invalid stored preferences");
        var rules=ProjectUnitedCarouselRules(state,out var unsupported);
        return new(rules,unsupported);
    }
#endif
    private static JsonElement ProjectUnitedCarouselRules(HomePreferences? state,out int unsupported)
    {
        unsupported=0;
        // Legacy or extended definitions that cannot be safely interpreted by
        // the server are omitted from this optional accelerator, not from Home.
        var defs=new List<JsonElement>();
        var fields=new HashSet<string>(StringComparer.Ordinal){"key","name","kind","kinds","status","audio","subtitles","planned","favorite","pending","episodeScope","sort","dateFrom","dateTo","hidden","unrated","libraries","genres","ranges"};
        foreach(var def in state?.CustomCarousels??Array.Empty<JsonElement>())
        {
            try
            {
                ValidateCustomCarousels(new[]{def});
                if(def.EnumerateObject().All(p=>fields.Contains(p.Name)))defs.Add(def);
                else unsupported++;
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or JsonException){unsupported++;/* keep unsupported definitions local */}
        }
        return JsonSerializer.SerializeToElement(new{genreOrder=(state?.GenreOrder??Array.Empty<string>()).Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal).ToArray(),genres=(state?.Genres??Array.Empty<string>()).Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal).ToArray(),genreLanguages=(state?.GenreLanguages??new Dictionary<string,string[]>()).OrderBy(x=>x.Key,StringComparer.Ordinal).ToDictionary(x=>x.Key,x=>x.Value),customCarousels=defs.OrderBy(x=>x.GetProperty("key").GetString(),StringComparer.Ordinal).ToArray()});
    }

    public async Task<HomePreferences> HomePreferencesAsync(HttpRequest caller, HomePreferenceEdit? edit, CancellationToken cancel)
    {
        var user = Guid.Parse(await GetAuthenticatedUserIdAsync(caller, cancel).ConfigureAwait(false));
        await HomePreferencesGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var all = await ReadHomePreferencesFileAsync(cancel).ConfigureAwait(false);
            var state = all.GetValueOrDefault(user) ?? new HomePreferences(Array.Empty<string>(), Array.Empty<string>(), null, Array.Empty<string>());
            if (edit is null) return state;
            switch (edit.Action)
            {
                case "pin":
                    var key = edit.Key;
                    if (string.IsNullOrEmpty(key) || key.Length > 20000 ||
                        !(key.StartsWith("library:", StringComparison.Ordinal) || key.StartsWith("genre:", StringComparison.Ordinal)) || edit.Pinned is null)
                        throw new ArgumentException("Nieprawidłowa pinezka");
                    var pins = state.Pins.Where(x => x != key).ToList();
                    if (edit.Pinned == true)
                    {
                        if (pins.Count >= 100) throw new ArgumentException("Limit 100 przypiętych karuzel");
                        pins.Add(key);
                    }
                    state = state with { Pins = pins.ToArray() };
                    break;
                case "library-layout":
                    if (edit.Order is not null && (edit.Order.Length > 4096 || edit.Order.Any(x =>
                        string.IsNullOrEmpty(x) || !x.StartsWith("library:", StringComparison.Ordinal) ||
                        (x != "library:collections" && !Guid.TryParseExact(x[8..], "N", out _)))))
                        throw new ArgumentException("Nieprawidłowa kolejność bibliotek");
                    state = state with { Libraries = edit.Order?.Distinct(StringComparer.Ordinal).ToArray(),
                        Pins = state.Pins.Where(x => !x.StartsWith("library:", StringComparison.Ordinal)).ToArray() };
                    break;
                case "genre-layout":
                    var custom = edit.CustomCarousels ?? state.CustomCarousels ?? Array.Empty<JsonElement>();
                    var customKeys = ValidateCustomCarousels(custom);
                    if (edit.Genres is not null && (edit.Genres.Length > 4096 || edit.Genres.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 1024)))
                        throw new ArgumentException("Nieprawidłowa lista gatunków (limit bezpieczeństwa 4096)");
                    if (edit.Order is null || edit.Order.Length > 4096 || edit.Order.Any(x => string.IsNullOrEmpty(x) || x.Length > 20000 || (!x.StartsWith("genre:", StringComparison.Ordinal) && !customKeys.Contains(x))))
                        throw new ArgumentException("Nieprawidłowa kolejność gatunków");
                    var genreKeys = edit.Order.ToHashSet(StringComparer.Ordinal);
                    var languageKeys = new[] { "pl_audio", "pl_subtitles", "other_audio", "other_subtitles" };
                    if (edit.GenreLanguages is not null && (edit.GenreLanguages.Count > 4096 || edit.GenreLanguages.Any(pair =>
                        !genreKeys.Contains(pair.Key) || pair.Value is null || pair.Value.Length is < 1 or > 4 ||
                        pair.Value.Any(value => !languageKeys.Contains(value, StringComparer.Ordinal)))))
                        throw new ArgumentException("Nieprawidłowe języki karuzel");
                    var languages = (edit.GenreLanguages ?? state.GenreLanguages ?? new Dictionary<string, string[]>())
                        .Where(pair => genreKeys.Contains(pair.Key) && pair.Value is not null)
                        .Select(pair => new { pair.Key, Values = languageKeys.Where(key => pair.Value.Contains(key, StringComparer.Ordinal)).ToArray() })
                        .Where(pair => pair.Values.Length is > 0 and < 4)
                        .ToDictionary(pair => pair.Key, pair => pair.Values, StringComparer.Ordinal);
                    state = state with { Genres = edit.Genres?.Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                        GenreOrder = edit.Order.Distinct(StringComparer.Ordinal).Concat(customKeys.Where(key => !edit.Order.Contains(key, StringComparer.Ordinal))).ToArray(), GenreLanguages = languages, CustomCarousels = custom.Select(x => x.Clone()).ToArray() };
                    break;
                case "appearance":
                    state = state with { Appearance = ValidateAppearance(edit.Appearance) };
                    break;
                case "genres":
                    if (edit.Genres is null || edit.Genres.Length > 4096 || edit.Genres.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 100))
                        throw new ArgumentException("Nieprawidłowa lista gatunków (limit bezpieczeństwa 4096)");
                    state = state with { Genres = edit.Genres.Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() };
                    break;
                case "defaults":
                    state = state with { Genres = null };
                    break;
                default: throw new ArgumentException("Nieznana operacja");
            }
            PreferencesDb.WriteOwnedSource("home-preferences",UnitedCatalogStore.Source(user,"state",state));
            if(edit.Action is "genre-layout" or "genres" or "defaults")UnitedSourceClock.NotifyProfile(user,"carousel-preferences");
            return state;
        }
        finally { HomePreferencesGate.Release(); }
    }

    public async Task<CatalogResponse> ReadForAuthenticatedUserAsync(HttpRequest caller, CancellationToken cancel, Guid? libraryId = null, bool light = false, bool carouselFacts = false, bool watchlistMapping = false, IReadOnlySet<Guid>? watchlistRoots = null, bool includeWatchlist = false, IReadOnlySet<int>? watchlistPlanIds = null, IReadOnlySet<Guid>? watchlistRelevantRoots = null, UnitedCapture? united = null, Guid? targetItem = null)
    {
        // A complete catalogue is produced only through United. Targeted details
        // and the MAL watchlist mapping are not independent catalogue snapshots.
        if(united is null&&!targetItem.HasValue&&!watchlistMapping)
            throw new InvalidOperationException("United required for full catalog reads");
        var catalogDiagnostic = watchlistMapping ? null : MisioFlixDiagnostics.Begin("catalog");
        var catalogStarted = catalogDiagnostic.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        double catalogQueryMs = 0, catalogProjectionMs = 0;
        var auth = caller.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(auth))
        {
            throw new UnauthorizedAccessException("Missing Jellyfin Authorization header");
        }

        var config = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("MisioFlix is not initialized");
        var origin = new Uri(config.JellyfinLoopbackUrl.TrimEnd('/') + "/", UriKind.Absolute);
        if (origin.Scheme != Uri.UriSchemeHttp ||
            (origin.Host != "localhost" && origin.Host != "127.0.0.1" && origin.Host != "::1"))
        {
            throw new InvalidOperationException("JellyfinLoopbackUrl must be HTTP loopback");
        }

        string userId;
        if (united is not null)
        {
            var session = united.Session(caller);
            if (session.origin != origin || session.auth != auth) throw new UnauthorizedAccessException("United request origin changed");
            userId = session.userId;
        }
        else
        {
            using var me = await GetJsonAsync(origin, "Users/Me", auth, cancel).ConfigureAwait(false);
            userId = Text(Get(me.RootElement, "Id"));
            if (!Guid.TryParse(userId, out _)) throw new UnauthorizedAccessException("Jellyfin did not recognize the caller");
        }

        if (catalogDiagnostic is long userGen)
            MisioFlixDiagnostics.Complete("catalogAuthorization", userGen, System.Diagnostics.Stopwatch.GetElapsedTime(catalogStarted).TotalMilliseconds, false);
        var viewsStarted = catalogDiagnostic.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        // An optional library scope is accepted only when visible to the caller.
        // Include mixed Jellyfin Folder items ONLY for an explicitly anime-scoped
        // catalogue, never for the global movie/series search.
        // Use the same currently visible library IDs and administrator roles as
        // the Home carousels. Media paths may lag behind a Jellyfin folder rename.
        // Load the administrator-maintained index explicitly before projecting rows.
        // Mapping does not use flags. The views helper skips the already loaded index.
        // No media stream probing or media/NFO writes happen here. Compact metadata may be saved to the derived technical index.
        if (!watchlistMapping) await EnsureLanguageIndexAsync(cancel).ConfigureAwait(false);
        var allowed = united?.Input?.TakeViews() ?? (watchlistMapping
            ? await GetHomeLibrariesAsync(origin, auth, userId, cancel, includeLanguageRevision: false).ConfigureAwait(false)
            : await GetHomeLibrariesAsync(origin, auth, userId, cancel).ConfigureAwait(false));
        var languageSnapshot = _languageIndex; // One immutable generation after the normal index load.
        if (united is not null) { united.Profile = Guid.Parse(userId); united.Views = allowed; }
        var unitedVisible = united is null ? null : allowed.Select(view=>view.id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var animeLibraryIds = allowed.Where(view => view.category == "anime")
            .Select(view => view.id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var includeAnimeFolders = false;
        var scopedAnimeSource = string.Empty;
        if (libraryId.HasValue)
        {
            var selected = allowed.FirstOrDefault(view => view.id.Equals(libraryId.Value.ToString("N"), StringComparison.OrdinalIgnoreCase));
            if (selected is null) throw new UnauthorizedAccessException("Requested library is not accessible");
            includeAnimeFolders = selected.category == "anime";
            // The authenticated ParentId scope is itself authoritative. A Season
            // or mixed Folder can have incomplete/ambiguous CollectionFolder membership.
            // A configured PL/ENG role for this exact view takes precedence over it.
            if (includeAnimeFolders)
                scopedAnimeSource = AnimeSourceForLibraryMembership(new[] { selected.id }, null);
        }
        if (catalogDiagnostic is long viewsGen)
            MisioFlixDiagnostics.Complete("catalogViews", viewsGen, System.Diagnostics.Stopwatch.GetElapsedTime(viewsStarted).TotalMilliseconds, false);
        var result = new List<CatalogItem>();
        // Only consult the existing offline MAL archive for missing NFO air dates.
        // Never start a MAL request or use personal viewing dates for release filters.
        MisioFlixMalArchiveService.ArchivedWatchStatuses? airArchive = null;
        bool airArchiveRead = false;
        const int pageSize = 400;
        // Page through the authenticated result, not an arbitrary item ceiling.
        // Keep only GUIDs as a progress guard; each JSON page is disposed before the next.
        var seen = new HashSet<Guid>();
        var deferredMappingSeasons = new List<(Guid Id, string ItemId, string Parent)>();
        var targetedMapping = watchlistMapping && watchlistPlanIds is not null && watchlistRoots is null && !libraryId.HasValue;
        var technicalGeneration = light || watchlistMapping ? _technicalNfoIndex.Begin() : -1;
        // Retain references only within this authorized traversal, never on disk.
        var mappingCandidates = new List<(Guid Id, string ItemId, string Type, string Parent, BaseItem Local, int? MalId)>();
        var mappingDiagnostic = watchlistMapping ? MisioFlixDiagnostics.Begin("watchlistMapping") : null;
        double mappingQueryMs = 0, mappingMembershipMs = 0, mappingNfoMs = 0;
        var start = 0;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var path = $"Items?UserId={Uri.EscapeDataString(userId)}" +
                       (libraryId.HasValue ? $"&ParentId={libraryId.Value:N}" : string.Empty) +
                       (targetItem.HasValue ? $"&Ids={targetItem.Value:N}&CollapseBoxSetItems=false" : string.Empty) +
                       "&Recursive=true&IncludeItemTypes=Movie,Series,Season" +
                       (united is not null ? ",Folder,BoxSet&CollapseBoxSetItems=false" : includeAnimeFolders ? ",Folder" : string.Empty) +
                       (watchlistMapping
                           ? "&Fields=ParentId&EnableUserData=false&EnableImages=false"
                           : light ? "&Fields=Genres,DateCreated,ParentId&EnableUserData=false&EnableImages=false"
                           : "&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount,ParentId&EnableUserData=true") +
                       "&EnableTotalRecordCount=false" +
                       "&SortBy=SortName&SortOrder=Ascending" +
                       $"&StartIndex={start}&Limit={(targetItem.HasValue ? 1 : pageSize)}";
#if UNITED_ENGINE_DEVELOPMENT
            var nativeObservation=!light&&!watchlistMapping?united?.Input?.NativeObservation:null;
            var nativeKey=targetItem.HasValue
                ?new global::MisioFlix.United.Development.NativeListingKey(global::MisioFlix.United.Development.NativeListingKind.Target,libraryId??Guid.Empty,targetItem.Value)
                :new global::MisioFlix.United.Development.NativeListingKey(global::MisioFlix.United.Development.NativeListingKind.Main,libraryId??Guid.Empty);
            if(nativeObservation is not null)path=global::MisioFlix.United.Development.NativeListingObservation.QueryPath(Guid.Parse(userId),nativeKey,start);
#endif
            var queryStarted = (mappingDiagnostic.HasValue || catalogDiagnostic.HasValue) ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            using var doc = united is null ? await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false) : await ReadUnitedPageAsync(origin,path,auth,cancel,united.Input!).ConfigureAwait(false);
            if (mappingDiagnostic.HasValue) mappingQueryMs += System.Diagnostics.Stopwatch.GetElapsedTime(queryStarted).TotalMilliseconds;
            if (catalogDiagnostic.HasValue) catalogQueryMs += System.Diagnostics.Stopwatch.GetElapsedTime(queryStarted).TotalMilliseconds;
            var projectionStarted = catalogDiagnostic.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            var items = Get(doc.RootElement, "Items");
            if (items.ValueKind != JsonValueKind.Array)
                throw new HttpRequestException("Jellyfin returned an invalid catalog page.");

#if UNITED_ENGINE_DEVELOPMENT
            if(nativeObservation is not null)
            {
                if(!nativeObservation.Page(Guid.Parse(userId),nativeKey,start,items,Get(doc.RootElement,"TotalRecordCount"),cancel))
                    throw new HttpRequestException("Incomplete United native listing observation");
            }
#endif
            var received = items.GetArrayLength();
            if (received == 0) break;
            var seenBefore = seen.Count;
            foreach (var json in items.EnumerateArray())
            {
                cancel.ThrowIfCancellationRequested();
                var itemId = Text(Get(json, "Id"));
                if (!Guid.TryParse(itemId, out var guid) || targetItem.HasValue && guid != targetItem.Value || !seen.Add(guid)) continue;

                // Removal-only reconciliation cannot import new roots. Filter the fresh
                // authorized result before expensive membership and filesystem lookups.
                if (watchlistMapping && watchlistRoots is not null)
                {
                    var mappingType = Text(Get(json, "Type"));
                    var mappingRoot = mappingType == "Season"
                        ? NormalizeCatalogGuid(Get(json, "SeriesId"), Get(json, "ParentId")) : itemId;
                    if (!Guid.TryParse(mappingRoot, out var rootId) || !watchlistRoots.Contains(rootId)) continue;
                }
                if (targetedMapping)
                {
                    var type = Text(Get(json, "Type"));
                    if (type is not ("Movie" or "Series" or "Season")) continue;
                    var local = _library.GetItemById(guid);
                    if (local is null) continue;
                    var nfoStarted = mappingDiagnostic.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    var mid = ReadCompactNfo(guid, local.Path, type, technicalGeneration, copyGenres: false)?.MalId;
                    if (mappingDiagnostic.HasValue) mappingNfoMs += System.Diagnostics.Stopwatch.GetElapsedTime(nfoStarted).TotalMilliseconds;
                    mappingCandidates.Add((guid, itemId, type, type == "Season" ? NormalizeCatalogGuid(Get(json, "SeriesId"), Get(json, "ParentId")) : string.Empty, local, mid));
                    continue;
                }
                if (watchlistMapping && Text(Get(json, "Type")) == "Season")
                {
                    deferredMappingSeasons.Add((guid, itemId, NormalizeCatalogGuid(Get(json, "SeriesId"), Get(json, "ParentId"))));
                    continue;
                }
                var membershipStarted = mappingDiagnostic.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                // The GUID originates from the already-authorized /Items result.
                var originalItem = _library.GetItemById(guid);
                if (originalItem is null) { if(united is not null)UnitedSourceTrace.Current?.Invalidate(); continue; }
                // Resolve membership through Jellyfin's own physical library mapping, never
                // the display name or a guessed path. These IDs also scope genre proposals.
                var libraryIds = _library.GetCollectionFolders(originalItem)
                    .Select(folder => folder.Id.ToString("N"))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var mediaPath = originalItem.Path;
                if(united is not null)UnitedSourceTrace.Current?.Membership(guid,mediaPath,libraryIds);
                if (united is not null)
                {
                    libraryIds = libraryIds.Where(unitedVisible!.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (Text(Get(json,"Type")) == "BoxSet")
                    {
                        united.AddNative(guid,json);
                        result.Add(new CatalogItem { id = guid.ToString("N"), type = "BoxSet", title = Text(Get(json,"Name")),
                            library_ids = libraryIds, date_added = Text(Get(json,"DateCreated")), genres = Strings(Get(json,"Genres")),
                            plot = Text(Get(json,"Overview")), has_image = HasPrimaryImage(json) });
                        continue;
                    }
                    if(libraryId.HasValue&&targetItem.HasValue&&!libraryIds.Contains(libraryId.Value.ToString("N"),StringComparer.OrdinalIgnoreCase))libraryIds.Add(libraryId.Value.ToString("N"));
                    if (libraryIds.Count == 0) continue;
                }
                // The authoritative membership is the same view ID used by Home.
                // A library rename/move must not reclassify anime as ordinary media.
                var inAnimeLibrary = libraryIds.Any(animeLibraryIds.Contains);
                if (includeAnimeFolders) inAnimeLibrary = true;
                var animeSource = scopedAnimeSource.Length != 0
                    ? scopedAnimeSource
                    : AnimeSourceForLibraryMembership(libraryIds, mediaPath);
                var isAnime = inAnimeLibrary || animeSource.Length != 0;
                if (inAnimeLibrary && animeSource.Length == 0)
                    animeSource = "both"; // Anime is known, audio type is not: never guess PL.
                if (mappingDiagnostic.HasValue) mappingMembershipMs += System.Diagnostics.Stopwatch.GetElapsedTime(membershipStarted).TotalMilliseconds;
                var itemType = Text(Get(json, "Type"));
                // Mixed Jellyfin libraries can expose a media root as Type=Folder
                // even though the directory has tvshow.nfo/movie.nfo. Never guess
                // that a generic folder is anime: require actual local media NFO.
                if (itemType == "Folder")
                {
                    if (!isAnime && united is null) continue;
                    itemType = AnimeFolderMediaType(mediaPath,guid);
                    if (itemType.Length == 0) continue;
                }
                if (united is not null)
                {
                    if (itemType is not ("Movie" or "Series" or "Season")) continue;
                    if (united.Native.Count >= UnitedCatalogStore.MaxRows) throw new InvalidOperationException("United row budget exceeded");
                    united.AddNative(guid,json);
                }
                if (watchlistMapping)
                {
                    // Reuse the exact authorized classification and NFO mapping,
                    // without building flags, genre sets or sorting fields for import.
                    if (!isAnime || itemType is not ("Movie" or "Series" or "Season")) continue;
                    var nfoStarted = mappingDiagnostic.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    result.Add(new CatalogItem
                    {
                        id = itemId, anime = true, type = itemType,
                        parent_series_id = itemType == "Season"
                            ? NormalizeCatalogGuid(Get(json, "SeriesId"), Get(json, "ParentId")) : string.Empty,
                        mal_id = ReadCompactNfo(guid, mediaPath, itemType, technicalGeneration, copyGenres: false)?.MalId
                    });
                    if (mappingDiagnostic.HasValue) mappingNfoMs += System.Diagnostics.Stopwatch.GetElapsedTime(nfoStarted).TotalMilliseconds;
                    continue;
                }
                if (light)
                {
                    // Same authorized pool, without search-only metadata.
                    if (!isAnime && itemType == "Season") continue;
                    var local = isAnime ? ReadCompactNfo(guid, mediaPath, itemType, technicalGeneration) : null;
                    result.Add(new CatalogItem
                    {
                        id = itemId, library_ids = libraryIds, anime = isAnime, type = itemType,
                        parent_series_id = isAnime && itemType == "Season"
                            ? NormalizeCatalogGuid(Get(json, "SeriesId"), Get(json, "ParentId")) : string.Empty,
                        genres = isAnime ? local?.Genres ?? new List<string>() : Strings(Get(json, "Genres")),
                        mal_id = local?.MalId,
                        date_added = Text(Get(json, "DateCreated")),
                        pl_audio = KnownPolishAudio(itemId, languageSnapshot), pl_subtitles = KnownSubtitles(itemId, "pl", languageSnapshot),
                        en_subtitles = KnownSubtitles(itemId, "en", languageSnapshot),
                        other_audio = KnownOtherLanguage(itemId, false, languageSnapshot), other_subtitles = KnownOtherLanguage(itemId, true, languageSnapshot)
                    });
                    continue;
                }
                if (isAnime)
                {
                    var local = ReadNfo(mediaPath, itemType);
                    var airYear = local?.AirYear;
                    var airSeason = local?.AirSeason ?? string.Empty;
                    if (airSeason.Length == 0 && local?.MalId is int airMalId)
                    {
                        if (!airArchiveRead) { airArchive = united is null ? _malArchive.ReadWatchStatuses(userId) : united.Archive(_malArchive,userId); airArchiveRead = true; }
                        if (airArchive?.PremiereDates.TryGetValue(airMalId, out var malPremiere) == true)
                        {
                            var (malYear, malSeason) = ParseAirDate(malPremiere);
                            // NFO year takes priority; do not combine conflicting years and seasons.
                            if (airYear is null || malYear == airYear) { airYear ??= malYear; airSeason = malSeason; }
                        }
                    }
                    // Even missing NFO must NEVER fall back to Jellyfin metadata.
                    result.Add(new CatalogItem
                    {
                        id = itemId,
                        library_ids = libraryIds,
                        anime = true,
                        pl_audio = KnownPolishAudio(itemId, languageSnapshot),
                        pl_subtitles = KnownSubtitles(itemId, "pl", languageSnapshot),
                        en_subtitles = KnownSubtitles(itemId, "en", languageSnapshot),
                        other_audio = KnownOtherLanguage(itemId, false, languageSnapshot), other_subtitles = KnownOtherLanguage(itemId, true, languageSnapshot),
                        anime_source = animeSource,
                        type = itemType,
                        // Season -> its Jellyfin Series GUID, never a title-based guess.
                        // The parent still must be present in the user's authorised catalog
                        // before the client may display a parent Series result.
                        parent_series_id = itemType == "Season"
                            ? NormalizeCatalogGuid(Get(json, "SeriesId"), Get(json, "ParentId"))
                            : string.Empty,
                        // Both alternatives come from the same NFO, never from Jellyfin's
                        // potentially unrelated/translated season Name.
                        search_titles = local is null
                            ? new List<string>()
                            : new[] { local.OriginalTitle, local.DisplayTitle }
                                .Where(x => !string.IsNullOrWhiteSpace(x))
                                .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                        title = local?.OriginalTitle ?? "Brak tytułu w NFO",
                        year = local?.Year ?? string.Empty,
                        air_year = airYear,
                        air_season = airSeason,
                        plot = local?.Plot ?? string.Empty,
                        kind = local?.Kind ?? string.Empty,
                        // Use exactly <seasonnumber> in this season.nfo, not a
                        // sequential guess, the TV-season name or Series ChildCount.
                        season_number = itemType == "Season" ? local?.SeasonNumber : null,
                        genres = local?.Genres ?? new List<string>(),
                        has_image = HasPrimaryImage(json),
                        date_added = Text(Get(json, "DateCreated")),
                        progress_percent = Progress(json),
                        // A season does not contain N seasons: Jellyfin ChildCount
                        // is the number of episodes. Only a Series has seasons.
                        season_count = itemType == "Series"
                            ? PositiveInt(Get(json, "ChildCount")) : null,
                        episode_count = PositiveInt(Get(json, "RecursiveItemCount"))
                            ?? (itemType == "Season" ? PositiveInt(Get(json, "ChildCount")) : null),
                        rating = PersonalRating(json),
                        rating_known = Get(json, "UserData").ValueKind == JsonValueKind.Object,
                        community_rating = PositiveRating(Get(json, "CommunityRating")),
                        duration_minutes = Number(Get(json, "RunTimeTicks")) > 0 ? Number(Get(json, "RunTimeTicks")) / TimeSpan.TicksPerMinute : null,
                        favorite = Get(Get(json, "UserData"), "IsFavorite").ValueKind is JsonValueKind.True or JsonValueKind.False ? Get(Get(json, "UserData"), "IsFavorite").GetBoolean() : null,
                        last_played = Text(Get(Get(json, "UserData"), "LastPlayedDate")),
                        remaining = NonnegativeInt(Get(Get(json, "UserData"), "UnplayedItemCount")),
                        mal_id = local?.MalId,
                        watch_status = WatchStatus(json)
                    });
                }
                else
                {
                    var type = united is not null ? itemType : Text(Get(json, "Type"));
                    if(united is not null&&type is ("Movie" or "Series" or "Season"))
                    {
                        if(!string.IsNullOrWhiteSpace(mediaPath))UnitedSourceTrace.Current?.Track(mediaPath);
                        foreach(var nfoPath in NfoCandidates(mediaPath,type))UnitedSourceTrace.Current?.Track(nfoPath);
                    }
                    // Search Seasons/Specials only for anime, where each season has its own NFO.
                    if (!carouselFacts) { if (type == "Season") continue; }
                    result.Add(new CatalogItem
                    {
                        id = itemId,
                        library_ids = libraryIds,
                        anime = false,
                        parent_series_id = type == "Season" ? NormalizeCatalogGuid(Get(json, "SeriesId"), Get(json, "ParentId")) : string.Empty,
                        pl_audio = KnownPolishAudio(itemId, languageSnapshot),
                        pl_subtitles = KnownSubtitles(itemId, "pl", languageSnapshot),
                        en_subtitles = KnownSubtitles(itemId, "en", languageSnapshot),
                        other_audio = KnownOtherLanguage(itemId, false, languageSnapshot), other_subtitles = KnownOtherLanguage(itemId, true, languageSnapshot),
                        type = type,
                        title = Text(Get(json, "Name")),
                        year = Text(Get(json, "ProductionYear")),
                        plot = Text(Get(json, "Overview")),
                        kind = type == "Movie" ? "Film" : "Serial",
                        genres = Strings(Get(json, "Genres")),
                        has_image = HasPrimaryImage(json),
                        date_added = Text(Get(json, "DateCreated")),
                        progress_percent = Progress(json),
                        season_count = type == "Series" ? PositiveInt(Get(json, "ChildCount")) : null,
                        episode_count = type == "Series" ? PositiveInt(Get(json, "RecursiveItemCount")) : type == "Season" ? PositiveInt(Get(json, "ChildCount")) ?? PositiveInt(Get(json, "RecursiveItemCount")) : null,
                        rating = PersonalRating(json),
                        rating_known = Get(json, "UserData").ValueKind == JsonValueKind.Object,
                        community_rating = PositiveRating(Get(json, "CommunityRating")),
                        duration_minutes = Number(Get(json, "RunTimeTicks")) > 0 ? Number(Get(json, "RunTimeTicks")) / TimeSpan.TicksPerMinute : null,
                        favorite = Get(Get(json, "UserData"), "IsFavorite").ValueKind is JsonValueKind.True or JsonValueKind.False ? Get(Get(json, "UserData"), "IsFavorite").GetBoolean() : null,
                        last_played = Text(Get(Get(json, "UserData"), "LastPlayedDate")),
                        remaining = NonnegativeInt(Get(Get(json, "UserData"), "UnplayedItemCount")),
                        watch_status = WatchStatus(json)
                    });
                }
            }
            // A targeted query has exactly one possible authorized ID. No terminal empty-page request.
            if (targetItem.HasValue)
            {
                if (catalogDiagnostic.HasValue) catalogProjectionMs += System.Diagnostics.Stopwatch.GetElapsedTime(projectionStarted).TotalMilliseconds;
                break;
            }
            // A non-empty page without new IDs is not a successful end. Fail rather
            // than loop forever or publish a silently incomplete catalog to IndexedDB.
            if (seen.Count == seenBefore)
                throw new HttpRequestException("Jellyfin catalog pagination did not advance.");
            // Advance by the raw page length, including filtered seasons and duplicates.
            // Some servers return fewer than Limit; only an empty page confirms the end.
            start = checked(start + received);
            if (catalogDiagnostic.HasValue) catalogProjectionMs += System.Diagnostics.Stopwatch.GetElapsedTime(projectionStarted).TotalMilliseconds;
        }

        if (targetedMapping)
        {
            // Every authorized root/season was examined for current NFO IDs. Only
            // roots that could add a plan or reconcile an existing entry need the
            // expensive reverse membership lookup. Include ALL links of those roots.
            var wanted = WatchlistMalMappingIndex.SelectRelevantRoots(mappingCandidates.Select(row => (row.Id, row.Type, row.Parent, row.MalId)),
                watchlistPlanIds!, watchlistRelevantRoots ?? new HashSet<Guid>());
            var accepted = new HashSet<Guid>();
            bool AddMapped((Guid Id, string ItemId, string Type, string Parent, BaseItem Local, int? MalId) row)
            {
                cancel.ThrowIfCancellationRequested();
                var started = mappingDiagnostic.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                var memberships = CollectionLibraryIds(_library, row.Local).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var anime = memberships.Any(animeLibraryIds.Contains) || AnimeSourceForLibraryMembership(memberships, row.Local.Path).Length != 0;
                if (mappingDiagnostic.HasValue) mappingMembershipMs += System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (!anime) return false;
                result.Add(new CatalogItem { id = row.ItemId, anime = true, type = row.Type, parent_series_id = row.Parent, mal_id = row.MalId });
                return true;
            }
            foreach (var row in mappingCandidates)
                if (row.Type != "Season" && wanted.Contains(row.Id) && AddMapped(row)) accepted.Add(row.Id);
            int seasonRows = 0, skipped = 0;
            foreach (var row in mappingCandidates)
            {
                if (row.Type != "Season") continue;
                seasonRows++;
                if (!row.MalId.HasValue || !Guid.TryParse(row.Parent, out var parent) || !accepted.Contains(parent)) { skipped++; continue; }
                AddMapped(row);
            }
            if (mappingDiagnostic is long targetedGen)
            {
                MisioFlixDiagnostics.CountWork(targetedGen, ("watchlistSeasonRows", seasonRows), ("watchlistSkippedSeasons", skipped),
                    ("watchlistTargetedRoots", wanted.Count));
                MisioFlixDiagnostics.Complete("watchlistMappingQuery", targetedGen, mappingQueryMs, false);
                MisioFlixDiagnostics.Complete("watchlistMappingMembership", targetedGen, mappingMembershipMs, false);
                MisioFlixDiagnostics.Complete("watchlistMappingNfo", targetedGen, mappingNfoMs, false);
            }
            _technicalNfoIndex.Flush(technicalGeneration);
            return new CatalogResponse(result, new GenreSets(Array.Empty<string>(), Array.Empty<string>()), languageSnapshot.Revision);
        }
        if (watchlistMapping)
        {
            var roots = result.Where(x => x.type is "Movie" or "Series").Select(x => Guid.Parse(x.id)).ToHashSet();
            var skippedSeasons = 0;
            foreach (var season in deferredMappingSeasons)
            {
                cancel.ThrowIfCancellationRequested();
                if (!Guid.TryParse(season.Parent, out var root) || !roots.Contains(root)) { skippedSeasons++; continue; }
                var membershipStarted = mappingDiagnostic.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                var local = _library.GetItemById(season.Id);
                if (local is null) continue;
                if (mappingDiagnostic.HasValue) mappingMembershipMs += System.Diagnostics.Stopwatch.GetElapsedTime(membershipStarted).TotalMilliseconds;
                // A season without a MAL ID contributes no link to either full or
                // incremental mapping. Keep root rows (including roots without IDs)
                // and re-read NFO for every eligible season before deciding.
                var nfoStarted = mappingDiagnostic.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                var malId = ReadCompactNfo(season.Id, local.Path, "Season", technicalGeneration, copyGenres: false)?.MalId;
                if (mappingDiagnostic.HasValue) mappingNfoMs += System.Diagnostics.Stopwatch.GetElapsedTime(nfoStarted).TotalMilliseconds;
                if (!malId.HasValue) { skippedSeasons++; continue; }
                membershipStarted = mappingDiagnostic.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                var memberships = _library.GetCollectionFolders(local).Select(folder => folder.Id.ToString("N")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var anime = includeAnimeFolders || memberships.Any(animeLibraryIds.Contains) || scopedAnimeSource.Length != 0 || AnimeSourceForLibraryMembership(memberships, local.Path).Length != 0;
                if (mappingDiagnostic.HasValue) mappingMembershipMs += System.Diagnostics.Stopwatch.GetElapsedTime(membershipStarted).TotalMilliseconds;
                if (!anime) continue;
                result.Add(new CatalogItem { id = season.ItemId, anime = true, type = "Season", parent_series_id = season.Parent, mal_id = malId });
            }
            if (mappingDiagnostic is long gen)
            {
                MisioFlixDiagnostics.CountWork(gen, ("watchlistSeasonRows", deferredMappingSeasons.Count), ("watchlistSkippedSeasons", skippedSeasons));
                MisioFlixDiagnostics.Complete("watchlistMappingQuery", gen, mappingQueryMs, false);
                MisioFlixDiagnostics.Complete("watchlistMappingMembership", gen, mappingMembershipMs, false);
                MisioFlixDiagnostics.Complete("watchlistMappingNfo", gen, mappingNfoMs, false);
            }
            _technicalNfoIndex.Flush(technicalGeneration);
            return new CatalogResponse(result, new GenreSets(Array.Empty<string>(), Array.Empty<string>()), languageSnapshot.Revision);
        }
        if (technicalGeneration >= 0) _technicalNfoIndex.Flush(technicalGeneration);
        if (catalogDiagnostic is long catalogGen)
        {
            MisioFlixDiagnostics.Complete("catalogQuery", catalogGen, catalogQueryMs, false);
            MisioFlixDiagnostics.Complete("catalogProjection", catalogGen, catalogProjectionMs, false);
        }
        var animeGenres = result.Where(x => x.anime).SelectMany(x => x.genres)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var mediaGenres = result.Where(x => !x.anime).SelectMany(x => x.genres)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var response = new CatalogResponse(result, new GenreSets(animeGenres, mediaGenres), languageSnapshot.Revision);
        // Reuse only this request's complete authorized light projection, never
        // a persisted catalog or a permission result from another request.
        if (includeWatchlist && light && !libraryId.HasValue && !carouselFacts && !watchlistMapping)
        {
            var uid = Guid.Parse(userId);
            var measure = MisioFlixDiagnostics.Begin("watchlist");
            var started = measure.HasValue && catalogDiagnostic == measure && catalogStarted != 0
                ? catalogStarted : System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                await ImportMalWatchlistAsync(caller, userId, uid, cancel, response).ConfigureAwait(false);
                response = response with { StartupWatchlist = _history.ReadWatchlist(uid) };
                if (measure is long gen) MisioFlixDiagnostics.Complete("watchlist", gen, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, false);
            }
            catch (OperationCanceledException) { if (measure is long gen) MisioFlixDiagnostics.Cancel("watchlist", gen); throw; }
            catch (WatchlistImportBusyException) { if (measure is long gen) MisioFlixDiagnostics.Cancel("watchlist", gen); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Failure must not hide proposals; client uses ordinary watchlist route.
                if (measure is long gen) MisioFlixDiagnostics.Complete("watchlist", gen, 0, true);
            }
        }
        return response;
    }

    // An unknown/incomplete index entry is not proof of original-language audio.
    // This method reads the already loaded in-memory index only (O(1) per item).
    private static bool? KnownPolishAudio(string itemId, LanguageIndexSnapshot snapshot)
    {
        if (!Guid.TryParse(itemId, out var id) ||
            !snapshot.Items.TryGetValue(id.ToString("N"), out var flags)) return null;
        return KnownPolishAudio(flags);
    }

    private static bool? KnownPolishAudio(LanguageFlagInfo? flags)
    {
        if (flags is null) return null;
        if (flags.pl is "audio" or "both") return true;
        return flags.partial ? null : false;
    }

    // Read subtitle presence from the SAME durable index as card flags and
    // pl_audio. A partial/unknown entry is not evidence of subtitles.
    private static bool? KnownSubtitles(string itemId, string language, LanguageIndexSnapshot snapshot)
    {
        if (!Guid.TryParse(itemId, out var id) ||
            !snapshot.Items.TryGetValue(id.ToString("N"), out var flags)) return null;
        return KnownSubtitles(flags, language);
    }

    private static bool? KnownSubtitles(LanguageFlagInfo? flags, string language)
    {
        if (flags is null) return null;
        var availability = language == "pl" ? flags.pl : flags.en;
        if (availability is "subtitles" or "both") return true;
        return flags.partial ? null : false;
    }

    // A positive legacy EN flag is evidence of a non-PL track. A known non-PL
    // audio-only title is also safe to match before the next index refresh.
    private static bool? KnownOtherLanguage(string itemId, bool subtitles, LanguageIndexSnapshot snapshot)
    {
        if (!Guid.TryParse(itemId, out var id) ||
            !snapshot.Items.TryGetValue(id.ToString("N"), out var flags)) return null;
        return KnownOtherLanguage(flags, subtitles);
    }

    private static bool? KnownOtherLanguage(LanguageFlagInfo? flags, bool subtitles)
    {
        if (flags is null) return null;
        if (subtitles)
        {
            if (flags.en is "subtitles" or "both") return true;
            return flags.other_subtitles;
        }
        if (flags.en is "audio" or "both") return true;
        if (flags.other_audio is not null) return flags.other_audio;
        return !flags.partial && flags.pl is not ("audio" or "both") ? true : null;
    }

    // Home shelves are small, server-side filtered queries, NEVER a second catalogue scan.
    // User /Views scopes the allowed ParentId to libraries actually visible to the caller.
    public async Task<List<HomeLibrary>> ReadHomeLibrariesAsync(HttpRequest caller, CancellationToken cancel)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        return await GetHomeLibrariesAsync(origin, auth, userId, cancel).ConfigureAwait(false);
    }

    private async Task<List<HomeLibrary>> GetHomeLibrariesAsync(Uri origin, string auth, string userId, CancellationToken cancel, bool includeLanguageRevision = true)
    {
        if (includeLanguageRevision && !_languageFlagsLoaded) await EnsureLanguageIndexAsync(cancel).ConfigureAwait(false);
        using var doc = await GetJsonAsync(origin, $"Users/{Uri.EscapeDataString(userId)}/Views", auth, cancel).ConfigureAwait(false);
        var views = Get(doc.RootElement, "Items");
        var result = new List<HomeLibrary>();
        if (views.ValueKind != JsonValueKind.Array)
            throw new HttpRequestException("Jellyfin returned an invalid library registry.");
        foreach (var view in views.EnumerateArray())
        {
            var id = Text(Get(view, "Id"));
            if (!Guid.TryParse(id, out var guid)) continue;
            var name = Text(Get(view, "Name"));
            var collection = Text(Get(view, "CollectionType")).ToLowerInvariant();
            // Prefer the explicit admin library-ID classification. Renames do not change IDs.
            // Libraries not yet registered keep the prior naming heuristic until saved.
            var settings = Plugin.Instance?.Configuration;
            var mapped = settings?.LibraryPathsConfigured == true
                ? settings.LibraryPaths?.FirstOrDefault(x =>
                    Guid.TryParse(x.LibraryId, out var mappedId) && mappedId == guid)
                : null;
            var isAnime = mapped is null
                ? (settings?.LibraryPathsConfigured != true && name.Contains("anime", StringComparison.OrdinalIgnoreCase))
                : mapped.Role is "anime_pl" or "anime_eng" or "anime_both";
            // No arbitrary view types, no top-level global search, no special collections.
            var category = isAnime ? "anime" : collection switch
            {
                "movies" => "movies",
                "tvshows" => "series",
                // An ordinary Jellyfin mixed library can contain both movies and series.
                "mixed" when NormalizeLibraryRole(mapped?.Role) == "other" => "mixed",
                "boxsets" => "collections",
                // Every user-visible Jellyfin library gets a Home shelf, even when
                // Jellyfin omits CollectionType (as with Anime PL/ENG after a rename).
                // The admin role changes enrichment/integrations, not discovery.
                _ => "mixed"
            };
            var kind = collection switch
            {
                "movies" => "movies",
                "tvshows" => "tv",
                "boxsets" => "boxsets",
                _ => "mixed"
            };
            var href = $"#/" + kind + $"?topParentId={guid:N}&collectionType={Uri.EscapeDataString(collection)}";
            // The user's home page should be library-specific, not alphabetically mixed.
            // A manual flags-index refresh must also invalidate the browser's
            // persisted recommendation catalog on every client device.
            var revision = (Plugin.Instance?.Configuration?.LibraryPathsRevision ?? string.Empty)
                + ":audio:" + _languageIndex.Revision;
            // Expose the configured role of this authenticated view to the search UI.
            // Do not infer a role from physical membership of individual items.
            var animeRole = isAnime ? mapped?.Role ?? string.Empty : string.Empty;
            result.Add(new HomeLibrary(guid.ToString("N"), name, category, href, revision, animeRole));
        }
        return result;
    }

    // v0.4.90: Membership is read from Jellyfin's real collection manager,
    // not guessed from series names, genres, TMDb tags or other metadata.
    // The same *authenticated* Jellyfin user is used for membership and size.
    // One number is shown per media card; if an item belongs to multiple
    // collections, use the first alphabetical collection for a stable badge.
    // Only overlapping requests share a read. No completed counts, raw credentials,
    // or permission results are cached. Every consumer rechecks visible membership.
    private static readonly ConcurrentDictionary<(string Origin, string User, Guid Collection, string Credential), TaskCompletionSource<int>> CollectionReads = new();
    private async Task<int> ReadCollectionCountAsync(Uri origin, string auth, string userId, Guid collectionId, CancellationToken cancel,bool strict=false)
    {
        var path = $"Items?UserId={Uri.EscapeDataString(userId)}" +
            $"&ParentId={collectionId:N}&Recursive=false&CollapseBoxSetItems=false" +
            "&EnableTotalRecordCount=true&EnableUserData=false&EnableImages=false&Limit=1";
        using var doc = await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false);
        var total = Get(doc.RootElement, "TotalRecordCount");
        if(total.ValueKind==JsonValueKind.Number&&total.TryGetInt32(out var size)&&size>=0)return size;
        if(strict)throw new IOException("United collection count observation invalid");
        return 0;
    }

    private async Task<int> JoinCollectionCountAsync(Uri origin, string auth, string userId, Guid collectionId, string credential, CancellationToken cancel)
    {
        var key = (origin.AbsoluteUri, userId, collectionId, credential);
        var own = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = CollectionReads.GetOrAdd(key, own);
        if (!ReferenceEquals(current, own))
        {
            try { return await current.Task.WaitAsync(cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            { return await ReadCollectionCountAsync(origin, auth, userId, collectionId, cancel).ConfigureAwait(false); }
        }
        try
        {
            var count = await ReadCollectionCountAsync(origin, auth, userId, collectionId, cancel).ConfigureAwait(false);
            CollectionReads.TryRemove(key, out _); own.TrySetResult(count); return count;
        }
        catch (OperationCanceledException)
        {
            CollectionReads.TryRemove(key, out _); own.TrySetCanceled(); throw;
        }
        catch (Exception ex)
        {
            CollectionReads.TryRemove(key, out _); own.TrySetException(ex); _ = own.Task.Exception; throw;
        }
    }

    private async Task<Dictionary<Guid, (int Count, string Name)>> ReadCollectionMembershipAsync(
        Uri origin, string auth, string userId, IEnumerable<Guid> ids, CancellationToken cancel, IReadOnlyDictionary<Guid,(Guid Id,string Name)[]>? memberships = null,
        Dictionary<Guid,int>? observedCounts=null)
    {
        var result = new Dictionary<Guid, (int Count, string Name)>();
        if (!Guid.TryParse(userId, out var userGuid)) return result;
        var user = _users.GetUserById(userGuid);
        if (user is null) return result;
        var chosen = new Dictionary<Guid, (Guid CollectionId, string Name)>();
        foreach (var itemId in ids.Distinct())
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                // The manager enforces collection visibility for the authenticated user.
                if(memberships is not null){if(memberships.TryGetValue(itemId,out var saved)&&saved.Length!=0)chosen[itemId]=(saved[0].Id,saved[0].Name);continue;}
                var boxSet = _collections.GetCollectionsContainingItem(user, itemId)
                    .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(c => c.Id)
                    .FirstOrDefault();
                if (boxSet is not null) chosen[itemId] = (boxSet.Id, boxSet.Name);
            }
            catch (Exception) when (!cancel.IsCancellationRequested)
            {
                // Bad/legacy BoxSet metadata must never break the user's
                // existing home shelf or the native Jellyfin poster overlays.
            }
        }
        if (chosen.Count == 0) return result;
        // A bounded number of requests; join concurrent counts per user because one BoxSet
        // commonly appears across many home and native library cards.
        var unique = chosen.Values.Select(x => x.CollectionId).Distinct().ToArray();
        var credential = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(auth)));
        // Three concurrent Jellyfin requests MAX, instead of N serial round trips.
        // Counts are fetched afresh every time: no stale collection size or
        // cross-user leakage after editing BoxSets in the native Jellyfin UI.
        using var limiter = new SemaphoreSlim(3, 3);
        var countJobs = unique.Select(async collectionId =>
        {
            await limiter.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                var count = observedCounts is null
                    ?await JoinCollectionCountAsync(origin, auth, userId, collectionId, credential, cancel).ConfigureAwait(false)
                    :await ReadCollectionCountAsync(origin,auth,userId,collectionId,cancel,strict:true).ConfigureAwait(false);
                return (CollectionId: collectionId, Count: count);
            }
            catch (HttpRequestException) when(observedCounts is null)
            {
                // Decorative collection badge must not interrupt home or overlays.
                return (CollectionId: collectionId, Count: 0);
            }
            finally { limiter.Release(); }
        }).ToArray();
        var completed = await Task.WhenAll(countJobs).ConfigureAwait(false);
        if(observedCounts is not null)foreach(var entry in completed)observedCounts.Add(entry.CollectionId,entry.Count);
        var counts = completed.Where(x => x.Count > 0)
            .ToDictionary(x => x.CollectionId, x => x.Count);
        foreach (var (itemId, entry) in chosen)
            if (counts.TryGetValue(entry.CollectionId, out var count) && count > 0)
                result[itemId] = (count, entry.Name);
        return result;
    }

    public async Task<HomeShelfResponse> ReadHomeShelfAsync(HttpRequest caller, Guid libraryId,
        string? mode, int startIndex, int limit, CancellationToken cancel)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var views = await GetHomeLibrariesAsync(origin, auth, userId, cancel).ConfigureAwait(false);
        var view = views.FirstOrDefault(v => v.id.Equals(libraryId.ToString("N"), StringComparison.OrdinalIgnoreCase));
        if (view is null) throw new UnauthorizedAccessException("Library is not accessible to this user");
        return await ReadHomeShelfAuthorizedAsync(origin, auth, userId, view, libraryId, mode, startIndex, limit, cancel)
            .ConfigureAwait(false);
    }

    // The same authorization-scoped shelf builder is reused by the batch API;
    // only the caller's /Views lookup is shared, never cached across requests.
    private async Task<HomeShelfResponse> ReadHomeShelfAuthorizedAsync(
        Uri origin, string auth, string userId, HomeLibrary view, Guid libraryId,
        string? mode, int startIndex, int limit, CancellationToken cancel)
    {
        if (startIndex < 0 || startIndex > 40000) throw new ArgumentOutOfRangeException(nameof(startIndex));
        if (limit < 1 || limit > 25) throw new ArgumentOutOfRangeException(nameof(limit));
        var random = string.Equals(mode, "random", StringComparison.OrdinalIgnoreCase);
        const int randomCount = 5;
        var resultLimit = random ? randomCount : limit;
        var collections = view.category == "collections";
        var types = view.category switch
        {
            "movies" => "Movie",
            "series" => "Series",
            _ => "Series,Movie"
        };
        // One common, library-ID-based discovery route for ALL shelves.
        // Match the direct user-visible library contents in native Jellyfin,
        // regardless of whether its role is anime, ordinary media or not yet configured.
        // No library-wide scan and no tag inspection are needed to find cards.
        var directScope = $"Items?UserId={Uri.EscapeDataString(userId)}" +
            $"&ParentId={libraryId:N}&Recursive=false&CollapseBoxSetItems=false" +
            $"&SortBy={(random ? "Random" : "DateCreated")}&SortOrder=Descending" +
            "&EnableUserData=true&EnableTotalRecordCount=false" +
            "&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount" +
            $"&StartIndex={(random ? 0 : startIndex)}&Limit={(random ? 60 : limit + 1)}";
        using var doc = await GetJsonAsync(origin, directScope, auth, cancel).ConfigureAwait(false);
        var items = Get(doc.RootElement, "Items");
        var list = new List<HomeTile>();
        // An authorized Folder can represent a media title in mixed libraries.
        // An actual local tvshow.nfo/movie.nfo is needed only to identify this
        // Folder's media kind; it is NOT a gate for discovering the library.
        var examined = 0;
        void Collect(JsonElement entries)
        {
            examined = 0;
            if (entries.ValueKind != JsonValueKind.Array) return;
            foreach (var item in entries.EnumerateArray())
            {
                if (list.Count >= resultLimit) break;
                examined++;
                var tile = MakeHomeTile(item, view.category)
                    ?? MakeLibraryFolderTile(item, view.category);
                if (tile is not null) list.Add(tile);
            }
        }
        Collect(items);
        var pageCount = items.ValueKind == JsonValueKind.Array ? items.GetArrayLength() : 0;
        // Some libraries expose actual Series/Movie items only recursively.
        // Use the SAME fallback for every library, not an anime-only branch.
        if (!collections && list.Count == 0)
        {
            var recursiveScope = $"Items?UserId={Uri.EscapeDataString(userId)}" +
                $"&ParentId={libraryId:N}&Recursive=true&IncludeItemTypes={types}&CollapseBoxSetItems=false" +
                $"&SortBy={(random ? "Random" : "DateCreated")}&SortOrder=Descending" +
                "&EnableUserData=true&EnableTotalRecordCount=false" +
                "&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount" +
                $"&StartIndex={(random ? 0 : startIndex)}&Limit={(random ? 60 : limit + 1)}";
            using var recursivePage = await GetJsonAsync(origin, recursiveScope, auth, cancel).ConfigureAwait(false);
            var recursiveItems = Get(recursivePage.RootElement, "Items");
            Collect(recursiveItems);
            pageCount = recursiveItems.ValueKind == JsonValueKind.Array ? recursiveItems.GetArrayLength() : 0;
        }
        // Jellyfin's legacy user-scoped route can expose mixed-folder media
        // that /Items omits. Still restricted to the authenticated user's view.
        if (!collections && list.Count == 0)
        {
            var userFolderScope = $"Users/{Uri.EscapeDataString(userId)}/Items?" +
                $"ParentId={libraryId:N}&Recursive=false&CollapseBoxSetItems=false" +
                $"&SortBy={(random ? "Random" : "DateCreated")}&SortOrder=Descending" +
                "&EnableUserData=true&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount" +
                $"&StartIndex={(random ? 0 : startIndex)}&Limit={(random ? 60 : limit + 1)}";
            try
            {
                using var userPage = await GetJsonAsync(origin, userFolderScope, auth, cancel).ConfigureAwait(false);
                var userItems = Get(userPage.RootElement, "Items");
                Collect(userItems);
                pageCount = userItems.ValueKind == JsonValueKind.Array ? userItems.GetArrayLength() : 0;
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                // Unsupported on some versions; the first routes stay valid.
            }
        }
        if (!collections)
        {
            var membership = await ReadCollectionMembershipAsync(origin, auth, userId,
                list.Where(t => t.type is "Movie" or "Series").Select(t => Guid.Parse(t.id)), cancel).ConfigureAwait(false);
            foreach (var tile in list)
                if (Guid.TryParse(tile.id, out var id) && membership.TryGetValue(id, out var details))
                { tile.memberCollectionCount = details.Count; tile.memberCollectionName = details.Name; }
        }
        // A mixed library can contain non-media folders. Use the actual number
        // of examined Jellyfin items, not the number of emitted cards, to avoid
        // repeating or skipping entries on the next carousel page.
        var hasMore = !random && (pageCount > examined || pageCount >= limit + 1);
        return new HomeShelfResponse(view.id, view.name, random ? "random" : "latest", startIndex, hasMore, list,
            random ? null : startIndex + examined);
    }

    // Initial latest shelves can be loaded in one authorized round trip.
    // No user privileges are cached: authentication and /Views run for every
    // batch request; inaccessible GUIDs are NEVER returned.
    public async Task<List<HomeShelfResponse>> ReadHomeShelvesAsync(
        HttpRequest caller, IReadOnlyList<Guid> libraryIds, CancellationToken cancel)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var views = await GetHomeLibrariesAsync(origin, auth, userId, cancel).ConfigureAwait(false);
        var requested = libraryIds.Distinct().Take(12).ToArray();
        var allowed = requested.Select(id => (Id: id, View: views.FirstOrDefault(v =>
                v.id.Equals(id.ToString("N"), StringComparison.OrdinalIgnoreCase))))
            .Where(x => x.View is not null).ToArray();
        using var limiter = new SemaphoreSlim(3, 3); // never flood a small NAS
        var jobs = allowed.Select(async entry =>
        {
            await limiter.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                return await ReadHomeShelfAuthorizedAsync(origin, auth, userId,
                    entry.View!, entry.Id, "latest", 0, 10, cancel).ConfigureAwait(false);
            }
            finally { limiter.Release(); }
        }).ToArray();
        return (await Task.WhenAll(jobs).ConfigureAwait(false)).ToList();
    }

    // Collections do not need a separate "BoxSets" user-view/library. Jellyfin
    // stores BoxSets globally, even when no corresponding view is present in
    // Users/{id}/Views. Query only user-visible BoxSets; never return folders.
    public async Task<HomeShelfResponse> ReadHomeCollectionsAsync(HttpRequest caller,
        string? mode, int startIndex, int limit, CancellationToken cancel)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        if (startIndex < 0 || startIndex > 40000) throw new ArgumentOutOfRangeException(nameof(startIndex));
        if (limit < 1 || limit > 25) throw new ArgumentOutOfRangeException(nameof(limit));
        var random = string.Equals(mode, "random", StringComparison.OrdinalIgnoreCase);
        var wanted = random ? 5 : limit;
        // Crucially: NO ParentId. A collections library need not be present
        // in /Views, and ParentId+IncludeItemTypes=BoxSet is buggy in Jellyfin 12.
        var path = $"Items?UserId={Uri.EscapeDataString(userId)}" +
                   "&Recursive=true&IncludeItemTypes=BoxSet&CollapseBoxSetItems=false" +
                   $"&SortBy={(random ? "Random" : "DateCreated")}&SortOrder=Descending" +
                   "&EnableUserData=true&Fields=Genres,Overview,DateCreated,ChildCount" +
                   $"&StartIndex={(random ? 0 : startIndex)}&Limit={(random ? 60 : limit + 1)}";
        using var doc = await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false);
        var items = Get(doc.RootElement, "Items");
        var tiles = new List<HomeTile>();
        if (items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (tiles.Count >= wanted) break;
                var tile = MakeHomeTile(item, "collections");
                if (tile is not null) tiles.Add(tile);
            }
        }
        var more = !random && items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > limit;
        return new HomeShelfResponse("collections", "Kolekcje", random ? "random" : "latest", startIndex, more, tiles);
    }

    private HomeTile? MakeHomeTile(JsonElement item, string category, BaseItem? authorizedLocal = null,
        string[]? libraryIds = null)
    {
        var id = Text(Get(item, "Id"));
        if (!Guid.TryParse(id, out var guid)) return null;
        var type = Text(Get(item, "Type"));
        var collection = category == "collections";
        if (collection ? type != "BoxSet" : type != "Series" && type != "Movie") return null;
        var isAnime = category == "anime";
        LocalNfo? nfo = null;
        var local = collection ? null : authorizedLocal ?? _library.GetItemById(guid);
        if (isAnime)
        {
            // The authenticated library ID already determines anime membership.
            // A renamed media root must not hide an otherwise valid Jellyfin card.
            if (local is not null) nfo = ReadNfo(local.Path, type);
        }
        var title = isAnime
            ? (!string.IsNullOrWhiteSpace(nfo?.OriginalTitle) ? nfo.OriginalTitle : "Brak tytułu w NFO")
            : Text(Get(item, "Name"));
        return new HomeTile
        {
            id = guid.ToString("N"),
            serverId = Text(Get(item, "ServerId")),
            type = type,
            anime = isAnime,
            title = title,
            year = isAnime ? nfo?.Year ?? "" : Text(Get(item, "ProductionYear")),
            format = isAnime ? nfo?.Kind ?? "" : "",
            description = isAnime ? nfo?.Plot ?? "" : Text(Get(item, "Overview")),
            // Supply the complete authorized genre list for the on-demand info
            // preview. Poster chips still render only the first three in home.js.
            genres = (isAnime ? nfo?.Genres ?? new List<string>() : Strings(Get(item, "Genres"))).ToList(),
            hasPrimary = HasPrimaryImage(item),
            seasons = type == "Series" ? PositiveInt(Get(item, "ChildCount")) : null,
            episodes = type == "Series" ? PositiveInt(Get(item, "RecursiveItemCount")) : null,
            collectionCount = collection ? PositiveInt(Get(item, "ChildCount")) : null,
            userRating = PersonalRating(item),
            positionTicks = Math.Max(0L, (long)Number(Get(Get(item, "UserData"), "PlaybackPositionTicks"))),
            watchStatus = WatchStatus(item),
            malId = isAnime ? nfo?.MalId : null
        };
    }

    // In Jellyfin mixed libraries a tvshow folder may be a generic Folder item.
    // No guessed labels and no raw filesystem scan: one authorized item ID and
    // one trusted NFO file under the administrator-configured anime root.
    private static string AnimeFolderMediaType(string? path,Guid folder=default)
    {
        // Preserve the legacy cold-proof file/directory stamps in addition
        // to the experimental content-based classification observation.
        if(!string.IsNullOrWhiteSpace(path)){UnitedSourceTrace.Current?.Track(path);UnitedSourceTrace.Current?.Track(Path.Combine(path,"tvshow.nfo"));UnitedSourceTrace.Current?.Track(Path.Combine(path,"movie.nfo"));}
#if UNITED_ENGINE_DEVELOPMENT
        if(UnitedSourceTrace.Current?.NfoObservation is { } observation)
        {
            if(string.IsNullOrWhiteSpace(path))throw new IOException("Missing United folder classifier path");
            return observation.ClassifyFolder(folder,path);
        }
#endif
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return string.Empty;
        if (File.Exists(Path.Combine(path, "tvshow.nfo"))) return "Series";
        if (File.Exists(Path.Combine(path, "movie.nfo"))) return "Movie";
        return string.Empty;
    }

    private HomeTile? MakeLibraryFolderTile(JsonElement item, string category)
    {
        if (Text(Get(item, "Type")) != "Folder") return null;
        if (!Guid.TryParse(Text(Get(item, "Id")), out var id)) return null;
        var local = _library.GetItemById(id);
        if (local is null) return null;
        var type = AnimeFolderMediaType(local.Path,id);
        if (type.Length == 0) return null; // Never invent a media kind for an arbitrary folder.
        var anime = category == "anime";
        var nfo = anime ? ReadNfo(local.Path, type) : null;
        // The NFO is metadata, not a prerequisite for displaying this folder.
        return new HomeTile
        {
            id = id.ToString("N"),
            serverId = Text(Get(item, "ServerId")),
            type = type,
            anime = anime,
            title = anime ? (!string.IsNullOrWhiteSpace(nfo?.OriginalTitle)
                ? nfo.OriginalTitle : nfo?.DisplayTitle ?? "Brak tytułu w NFO")
                : Text(Get(item, "Name")),
            year = anime ? nfo?.Year ?? "" : Text(Get(item, "ProductionYear")),
            format = anime ? nfo?.Kind ?? "" : "",
            description = anime ? nfo?.Plot ?? "" : Text(Get(item, "Overview")),
            genres = (anime ? nfo?.Genres ?? new List<string>() : Strings(Get(item, "Genres"))).ToList(),
            hasPrimary = HasPrimaryImage(item),
            seasons = type == "Series" ? PositiveInt(Get(item, "ChildCount")) : null,
            episodes = type == "Series" ? PositiveInt(Get(item, "RecursiveItemCount")) : null,
            userRating = PersonalRating(item),
            positionTicks = Math.Max(0L, (long)Number(Get(Get(item, "UserData"), "PlaybackPositionTicks"))),
            watchStatus = WatchStatus(item),
            malId = anime ? nfo?.MalId : null
        };
    }

    public sealed record RatingOfferRow(Guid offerId,Guid rootId,Guid id,string type,string title,bool anime,int round,int? episodeCount);
    public async Task<RatingOfferRow[]> ReadRatingOffersAsync(HttpRequest caller,CancellationToken cancel)
    {
        var (origin,auth,userId)=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
        var config=Plugin.Instance?.Configuration;
        if(config?.WebSkinEnabled!=true || !config.WebDetailsEnabled)return Array.Empty<RatingOfferRow>();
        var pending=_history.ReadRatingOffers(Guid.Parse(userId));
        var candidates=new List<(MisioFlixWatchHistoryService.RatingOffer Offer,Guid Target,bool Anime)>();
        foreach(var offer in pending) {
            cancel.ThrowIfCancellationRequested();
            if(_library.GetItemById(offer.RootId) is not BaseItem root)continue;
            var anime=AnimeSourceForItem(_library,root).Length!=0;
            var season=offer.TargetId!=offer.RootId;
            // Never send an anime to Jellyfin's local score, even without MAL ID.
            if(anime && !config.WebMalEnabled || !anime && season)continue;
            if(anime && !season && root is MediaBrowser.Controller.Entities.TV.Series)continue;
            var target=offer.TargetId;
            if(season) {
                if(_library.GetItemById(target) is not MediaBrowser.Controller.Entities.TV.Season local || local.SeriesId!=offer.RootId)continue;
                // A missing season identity is not permission to edit the root's MAL entry.
                if(ReadNfo(local.Path,"Season",requireMalId:true)?.MalId is not >0)continue;
            }
            candidates.Add((offer,target,anime));
            if(candidates.Count>=24)break;
        }
        if(candidates.Count==0)return Array.Empty<RatingOfferRow>();
        // Authorize every actual editor target with the caller's own Jellyfin token.
        var ids=candidates.SelectMany(x=>new[]{x.Target,x.Offer.RootId,x.Offer.TargetId}).Distinct().ToArray();
        using var doc=await GetJsonAsync(origin,$"Items?UserId={Uri.EscapeDataString(userId)}&Ids={Uri.EscapeDataString(string.Join(',',ids.Select(x=>x.ToString("N"))))}"+
            $"&Recursive=true&IncludeItemTypes=Movie,Series,Season&CollapseBoxSetItems=false&EnableImages=false&EnableUserData=false&Fields=ChildCount,RecursiveItemCount&Limit={ids.Length}",auth,cancel).ConfigureAwait(false);
        var rows=Get(doc.RootElement,"Items");
        if(rows.ValueKind!=JsonValueKind.Array)throw new HttpRequestException("Invalid rating offers response");
        var allowed=new Dictionary<Guid,(string Type,string Name,int? EpisodeCount)>();
        foreach(var row in rows.EnumerateArray())if(Guid.TryParse(Text(Get(row,"Id")),out var id)&&ids.Contains(id))
            allowed[id]=(Text(Get(row,"Type")),Text(Get(row,"Name")),PositiveInt(Get(row,"ChildCount")) ?? PositiveInt(Get(row,"RecursiveItemCount")));
        var result=new List<RatingOfferRow>();
        foreach(var (offer,target,anime) in candidates) {
            if(!allowed.TryGetValue(target,out var item)||!allowed.TryGetValue(offer.RootId,out var root) ||
               root.Type is not ("Movie" or "Series") || (target==offer.RootId ? item.Type!=root.Type : item.Type!="Season"))continue;
            var title=target==offer.RootId?root.Name:root.Name+" — "+item.Name;
            // The episode count belongs to the actual authorized completed season.
            int? episodeCount=anime && allowed.TryGetValue(offer.TargetId,out var completedSeason) && completedSeason.Type=="Season"
                ? completedSeason.EpisodeCount : null;
            result.Add(new(offer.Id,offer.RootId,target,item.Type,title,anime,offer.Round,episodeCount));
        }
        return result.Take(8).ToArray();
    }
    public async Task DismissRatingOfferAsync(HttpRequest caller,Guid root,Guid offerId,CancellationToken cancel)
    {
        var user=Guid.Parse(await GetAuthenticatedUserIdAsync(caller,cancel).ConfigureAwait(false));
        _history.DismissRatingOffer(user,root,offerId);
    }

    // 182: History and recent carousels share the positive playback index.
    // Authorize only those roots; no full catalog, episode or native date scan.
    public async Task<List<HistoryIndexRow>> ReadHistoryIndexAsync(HttpRequest caller, CancellationToken cancel)
    {
        var (origin,auth,userId)=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
        var uid=Guid.Parse(userId);
        var roots=_history.ReadPlaybackRoots(uid);
        var output=new List<HistoryIndexRow>();
        if(roots.Count==0)return output;
        var views=await GetHomeLibrariesAsync(origin,auth,userId,cancel).ConfigureAwait(false);
        var visible=views.Select(v=>v.id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<Guid>();
        foreach(var batch in roots.Keys.Chunk(80)) {
            cancel.ThrowIfCancellationRequested();
            var path=$"Items?UserId={Uri.EscapeDataString(userId)}&Ids={Uri.EscapeDataString(string.Join(',',batch.Select(id=>id.ToString("N"))))}"+
                "&Recursive=true&IncludeItemTypes=Movie,Series&CollapseBoxSetItems=false"+
                $"&EnableUserData=false&EnableImages=false&EnableTotalRecordCount=false&Limit={batch.Length}";
            using var doc=await GetJsonAsync(origin,path,auth,cancel).ConfigureAwait(false);
            var rows=Get(doc.RootElement,"Items");
            if(rows.ValueKind!=JsonValueKind.Array)throw new HttpRequestException("Invalid history index page");
            var allowed=batch.ToHashSet();
            foreach(var row in rows.EnumerateArray()) {
                cancel.ThrowIfCancellationRequested();
                if(!Guid.TryParse(Text(Get(row,"Id")),out var id)||!allowed.Contains(id)||!seen.Add(id)||
                    !roots.TryGetValue(id,out var history)||history.LastPlayed is not DateTimeOffset date)continue;
                var type=Text(Get(row,"Type"));if(type is not ("Movie" or "Series"))continue;
                if(_library.GetItemById(id) is not BaseItem local)continue;
                var memberships=CollectionLibraryIds(_library,local).ToArray();
                var libs=memberships.Where(visible.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var anime=AnimeSourceForLibraryMembership(memberships,local.Path).Length != 0;
                var summary=history.Summary;
                // A manual reset does not erase real playback history. Status
                // and MAL counts remain sourced from the normal saved summary.
                output.Add(new(id.ToString("N"),type,summary.State,summary.Count,summary.Round,
                    summary.MalPending,summary.MalStatus,date,libs,Text(Get(row,"Name")),anime));
            }
        }
        return output.OrderByDescending(x=>x.lastPlayed)
            .ThenBy(x=>x.name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.id,StringComparer.Ordinal).ToList();
    }

    // Only returns item IDs already visible through the caller's authenticated
    // Jellyfin Items API. The genre order comes from the caller's own catalog,
    // never a user-supplied filesystem path. This API does not scan the library.
    public async Task<List<HomeTile>> ReadHomeRecommendationCardsAsync(HttpRequest caller,
        string? ids, CancellationToken cancel)
    {
        var requested = (ids ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => Guid.TryParse(x, out _)).Select(Guid.Parse).Distinct().Take(25).ToArray();
        if (requested.Length == 0) return new List<HomeTile>();
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var path = $"Items?UserId={Uri.EscapeDataString(userId)}" +
            $"&Ids={Uri.EscapeDataString(string.Join(",", requested.Select(x => x.ToString("N"))))}" +
            "&IncludeItemTypes=Movie,Series&Recursive=true&CollapseBoxSetItems=false" +
            "&EnableUserData=true&EnableTotalRecordCount=false&Fields=Genres,Overview,Tags,ChildCount,RecursiveItemCount" +
            $"&Limit={requested.Length}";
        using var doc = await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false);
        var rows = Get(doc.RootElement, "Items");
        if (rows.ValueKind != JsonValueKind.Array) return new List<HomeTile>();
        var allowed = requested.ToHashSet();
        var found = new Dictionary<Guid, HomeTile>();
        foreach (var item in rows.EnumerateArray())
        {
            if (!Guid.TryParse(Text(Get(item, "Id")), out var id) || !allowed.Contains(id) || found.ContainsKey(id)) continue;
            var media = _library.GetItemById(id);
            if (media is null) continue;
            cancel.ThrowIfCancellationRequested();
            var libraryIds = CollectionLibraryIds(_library, media).ToArray();
            var category = AnimeSourceForLibraryMembership(libraryIds, media.Path).Length != 0 ? "anime" : "movies";
            var tile = MakeHomeTile(item, category, media, libraryIds);
            if (tile is not null) found[id] = tile;
        }
        if (found.Count != 0)
        {
            var membership = await ReadCollectionMembershipAsync(origin, auth, userId, found.Keys, cancel)
                .ConfigureAwait(false);
            foreach (var (id, info) in membership)
                if (found.TryGetValue(id, out var tile))
                { tile.memberCollectionCount = info.Count; tile.memberCollectionName = info.Name; }
        }
        return requested.Where(found.ContainsKey).Select(id => found[id]).ToList();
    }

    // Independent library pages: hydrate only IDs from the current authorized
    // parent scope, including the NFO-backed folders used by mixed anime libraries.
    // Never use a cached permission result or fall back to an unscoped ID query.
    public async Task<List<HomeTile>> ReadOwnLibraryCardsAsync(HttpRequest caller, Guid libraryId,
        string? ids, CancellationToken cancel)
    {
        var requested = (ids ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => Guid.TryParse(x, out _)).Select(Guid.Parse).Distinct().Take(25).ToArray();
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var views = await GetHomeLibrariesAsync(origin, auth, userId, cancel).ConfigureAwait(false);
        var view = views.FirstOrDefault(x => x.id.Equals(libraryId.ToString("N"), StringComparison.OrdinalIgnoreCase));
        if (view is null || view.category is not ("anime" or "movies" or "series" or "mixed"))
            throw new UnauthorizedAccessException("Requested library is not accessible");
        if (requested.Length == 0) return new List<HomeTile>();
        var path = $"Items?UserId={Uri.EscapeDataString(userId)}&ParentId={libraryId:N}" +
            $"&Ids={Uri.EscapeDataString(string.Join(",", requested.Select(x => x.ToString("N"))))}" +
            "&IncludeItemTypes=Movie,Series,Folder&Recursive=true&CollapseBoxSetItems=false" +
            "&EnableUserData=true&EnableTotalRecordCount=false&Fields=Genres,Overview,Tags,ChildCount,RecursiveItemCount,ParentId" +
            $"&Limit={requested.Length}";
        using var doc = await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false);
        var rows = Get(doc.RootElement, "Items");
        if (rows.ValueKind != JsonValueKind.Array)
            throw new HttpRequestException("Jellyfin returned an invalid library card page.");
        var allowed = requested.ToHashSet();
        var found = new Dictionary<Guid, HomeTile>();
        foreach (var item in rows.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            if (!Guid.TryParse(Text(Get(item, "Id")), out var id) || !allowed.Contains(id) || found.ContainsKey(id)) continue;
            if (_library.GetItemById(id) is not BaseItem media) continue;
            var memberships = CollectionLibraryIds(_library, media).ToArray();
            // Enforce the parent membership independently of the query string.
            if (!memberships.Contains(libraryId.ToString("N"), StringComparer.OrdinalIgnoreCase)) continue;
            var tile = MakeHomeTile(item, view.category, media, memberships)
                ?? MakeLibraryFolderTile(item, view.category);
            if (tile is not null) found[id] = tile;
        }
        if (found.Count != 0)
        {
            var membership = await ReadCollectionMembershipAsync(origin, auth, userId, found.Keys, cancel)
                .ConfigureAwait(false);
            foreach (var (id, info) in membership)
                if (found.TryGetValue(id, out var tile))
                { tile.memberCollectionCount = info.Count; tile.memberCollectionName = info.Name; }
        }
        return requested.Where(found.ContainsKey).Select(id => found[id]).ToList();
    }

    // Read only the currently requested, authenticated Jellyfin items. The
    // native fallback is merged with the persistent, user-scoped history.
    public async Task<List<LocalWatchInfo>> ReadLocalWatchStatusesAsync(
        HttpRequest caller, string ids, CancellationToken cancel, bool includeNative = false, bool summaryOnly = false, UnitedCapture? united = null)
    {
        var requested = ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => Guid.TryParse(x, out _)).Select(Guid.Parse).Distinct().Take(80).ToHashSet();
        if(united is not null)
        {
            if(!summaryOnly)throw new ArgumentException("United LocalWatch must be read-only");
            requested=united.Native.Keys.ToHashSet();
        }
        var result = new List<LocalWatchInfo>();
        MisioFlixMalArchiveService.ArchivedWatchStatuses? archive=null;
        bool archiveRead=false;
        if (requested.Count == 0) return result;
        var (origin, auth, userId) = united is null ? await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false) : united.Session(caller);
        var userGuid=Guid.Parse(userId);
        IEnumerable<JsonElement> items;
        if(united is not null)
        {
            if(united.Profile!=userGuid)throw new UnauthorizedAccessException("United LocalWatch profile changed");
            items=united.Native.Values.Where(row=>Text(Get(row,"Type")) is "Movie" or "Series" or "Season");
        }
        else
        {
        var path = $"Items?UserId={Uri.EscapeDataString(userId)}&Ids={Uri.EscapeDataString(string.Join(',', requested.Select(id => id.ToString("N"))))}" +
            (summaryOnly ? "&IncludeItemTypes=Movie,Series,Season&EnableUserData=false&Fields=ChildCount" :
                "&IncludeItemTypes=Movie,Series,Season,Episode&EnableUserData=true&Fields=RecursiveItemCount,ChildCount") +
            "&CollapseBoxSetItems=false&EnableImages=false&EnableTotalRecordCount=false" +
            $"&Limit={requested.Count}";
        using var doc = await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false);
        var rawItems = Get(doc.RootElement, "Items");
        if (rawItems.ValueKind != JsonValueKind.Array) throw new HttpRequestException("Invalid local watch response.");
        items = rawItems.EnumerateArray().Select(row=>row.Clone()).ToArray();

        }
        var watchUser = _users.GetUserById(userGuid);
        var seasonLists = new Dictionary<Guid, BaseItem[]>();
        BaseItem[] WatchSeasons(Guid root)
        {
            if (watchUser is null) return Array.Empty<BaseItem>();
            if (!seasonLists.TryGetValue(root, out var saved))
            {
                saved = united is null ? _library.GetItemList(new InternalItemsQuery(watchUser) { ParentId=root, Recursive=false,
                    IncludeItemTypes=new[]{BaseItemKind.Season}, EnableTotalRecordCount=false })
                    .OfType<MediaBrowser.Controller.Entities.TV.Season>().Cast<BaseItem>().ToArray() : UnitedSeasons(united,userId,root);
                seasonLists[root] = saved;
            }
            return saved;
        }
        var summaryItems=new Dictionary<Guid,(BaseItem Item,MisioFlixWatchHistoryService.SearchSummary? Summary)>();
        var nativeFallback=new Dictionary<Guid,JsonElement>();
        if(summaryOnly) {
            // Authorization query above deliberately disables Jellyfin user-data aggregation.
            // Only roots missing a saved aggregate need the native root DTO fallback.
            foreach(var item in items) {
                cancel.ThrowIfCancellationRequested();
                if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!requested.Contains(id))continue;
                if(Text(Get(item,"Type")) is not ("Movie" or "Series" or "Season"))continue;
                if(_library.GetItemById(id) is not BaseItem local)continue;
                summaryItems[id]=(local,_history.ReadSearchSummary(userGuid,local));
            }
            var missing=summaryItems.Where(x=>x.Value.Summary is null).Select(x=>x.Key).ToArray();
            if(united is not null) { foreach(var id in missing)nativeFallback[id]=united.Native[id]; }
            else if(missing.Length>0) {
                var fallbackPath=$"Items?UserId={Uri.EscapeDataString(userId)}&Ids={Uri.EscapeDataString(string.Join(',',missing.Select(id=>id.ToString("N"))))}"+
                    "&IncludeItemTypes=Movie,Series,Season&EnableUserData=true&CollapseBoxSetItems=false&EnableImages=false&EnableTotalRecordCount=false"+
                    $"&Fields=RecursiveItemCount,ChildCount&Limit={missing.Length}";
                using var fallbackDoc=await GetJsonAsync(origin,fallbackPath,auth,cancel).ConfigureAwait(false);
                var fallbackRows=Get(fallbackDoc.RootElement,"Items");
                if(fallbackRows.ValueKind!=JsonValueKind.Array)throw new HttpRequestException("Invalid native watch summary response.");
                var allowed=missing.ToHashSet();
                foreach(var row in fallbackRows.EnumerateArray())
                    if(Guid.TryParse(Text(Get(row,"Id")),out var id)&&allowed.Contains(id))nativeFallback[id]=row.Clone();
            }
        }
        foreach (var item in items)
        {
            if (!Guid.TryParse(Text(Get(item, "Id")), out var id) || !requested.Contains(id)) continue;
            var type = Text(Get(item, "Type"));
            if (type is not ("Movie" or "Series" or "Season" or "Episode") || (summaryOnly && type=="Episode")) continue;
            cancel.ThrowIfCancellationRequested();
            var indexed=summaryItems.GetValueOrDefault(id);
            var local = summaryOnly?indexed.Item:_library.GetItemById(id);
            if (local is null) continue;
            var rootId = local switch
            {
                MediaBrowser.Controller.Entities.TV.Episode watchEpisode => watchEpisode.SeriesId,
                MediaBrowser.Controller.Entities.TV.Season watchSeason => watchSeason.SeriesId,
                _ => id
            };
            var watchRoot = rootId == Guid.Empty ? null : rootId.ToString("N");
            var summary=indexed.Summary;
            var remoteSummaries=new List<MisioFlixWatchHistoryService.MalProgress>();
            var comparedPending=new List<bool?>();
            int expectedMappings=0;
#if UNITED_ENGINE_DEVELOPMENT
            var observeViewing=united?.Input?.NativeObservation is not null;
            var observedMappings=observeViewing?new List<global::MisioFlix.United.Development.ViewingMalMapping>():null;
            var observedComparisons=observeViewing?new List<global::MisioFlix.United.Development.ViewingMalComparison>():null;
#endif
            var anime=AnimeSourceForItem(_library, local).Length != 0;
            if(anime) {
                // MAL entries usually describe one anime season, not every season of a Jellyfin series.
                // A multi-season title imports only distinct, explicitly mapped season IDs.
                var targets=new List<(BaseItem Item,string Type)>();
                if(local is MediaBrowser.Controller.Entities.TV.Episode ep) {
                    var season=_library.GetItemById(ep.SeasonId);
                    if(season is not null)targets.Add((season,"Season"));
                }else if(type=="Series") {
                    targets.AddRange(WatchSeasons(id).Select(season=>(season,"Season")));
                }else targets.Add((local,type));
                var mapped=targets.Select(t=>(t.Item,MalId:ReadNfo(t.Item.Path,t.Type,requireMalId:true,copyGenres:false)?.MalId)).ToList();
                // Root-only anime can use its own identity, never assign that ID to a season.
                if(type=="Series" && mapped.Count==0 && Number(Get(item,"ChildCount"))==0)
                    mapped.Add((local,ReadNfo(local.Path,"Series",requireMalId:true,copyGenres:false)?.MalId));
                var mappings=mapped.Where(t=>t.MalId>0).GroupBy(t=>t.MalId!.Value).Where(g=>g.Count()==1).Select(g=>g.Single());
                expectedMappings=mapped.Count;
#if UNITED_ENGINE_DEVELOPMENT
                if(observedMappings is not null)foreach(var m in mapped)
                    observedMappings.Add(new(m.Item.Id,m.Item is MediaBrowser.Controller.Entities.TV.Season?"Season":type,m.MalId));
#endif
                foreach(var target in mappings) {
                    var mid=target.MalId!.Value;
                    if(!archiveRead){archive=united is null ? _malArchive.ReadWatchStatuses(userId) : united.Archive(_malArchive,userId);archiveRead=true;}
                    MisioFlixWatchHistoryService.MalProgress? remote=null;
                    if(archive is not null){ if(archive.Progress.TryGetValue(mid,out var saved))remote=saved;else if(archive.Complete&&!archive.Entries.ContainsKey(mid))remote=new(0,null,false,"not_in_list"); }
                    if(remote is not null) {
                        if(summaryOnly){
                            var comparison=ViewingPending(userGuid,target.Item,remote,united);
                            comparedPending.Add(comparison);
#if UNITED_ENGINE_DEVELOPMENT
                            observedComparisons?.Add(new(target.Item.Id,new(remote.Count,remote.Episodes,remote.Rewatching,remote.Status),comparison));
#endif
                            remoteSummaries.Add(remote);continue;
                        }
                        // Search may examine thousands of unplayed titles. Do not initialize
                        // empty histories just to classify a title with no remote/local progress.
                        if(includeNative && remote.Count==0 && (remote.Episodes??0)==0 && !remote.Rewatching &&
                            (remote.Status is "not_in_list" or "plan_to_watch") &&
                            _history.Read(Guid.Parse(userId),target.Item,false) is null)continue;
                        _history.ImportMal(Guid.Parse(userId),target.Item,remote);
                        comparedPending.Add(ViewingPending(userGuid,target.Item,remote));
                    }
                }
            }
            var nativeItem=summaryOnly?nativeFallback.GetValueOrDefault(id):item;
            var native=summary?.State??WatchStatus(nativeItem);
            if(summaryOnly) {
#if UNITED_ENGINE_DEVELOPMENT
                if(observeViewing)united!.LocalWatchInputs.Add(id,new(rootId,type,anime,
                    Get(Get(item,"UserData"),"Played").ValueKind==JsonValueKind.True,MisioFlixWatchHistoryService.ObserveSearchSummary(summary),
                    observedMappings!,observedComparisons!));
#endif
                // No ImportMal, Ensure, episode lookup, resume scan or history write on search.
                // Use the canonical local aggregate; read-only MAL fallback for previously
                // unimported titles and a monotonic historical count floor for mapped seasons.
                var count=summary?.Count??(native=="watched"||Get(Get(nativeItem,"UserData"),"Played").ValueKind==JsonValueKind.True?1:0);
                var state=summary?.State??native;
                var allMapped=expectedMappings>0 && remoteSummaries.Count==expectedMappings;
                if(allMapped)count=Math.Max(count,remoteSummaries.Min(x=>x.Count));
                var paused=summary?.MalStatus;
                if(summary is null || !summary.HasLocalActivity) {
                    var remoteStarted=remoteSummaries.Any(x=>x.Rewatching||(x.Status is "watching" or "on_hold" or "dropped")||x.Count>0||(x.Episodes??0)>0);
                    var allCompleted=allMapped&&remoteSummaries.All(x=>x.Count>0 && x.Status=="completed"&&!x.Rewatching);
                    if(allCompleted){state="watched";paused=null;}
                    else if(remoteSummaries.Any(x=>x.Rewatching) || (state!="watched"&&remoteStarted))state="started";
                    if(state!="watched" && remoteSummaries.Count>0)paused=remoteSummaries.Any(x=>x.Status=="dropped")?"dropped":remoteSummaries.Any(x=>x.Status=="on_hold")?"on_hold":null;
                }
                var pending=(summary?.MalPending??false)||(allMapped && count>remoteSummaries.Min(x=>x.Count));
                pending=ComparedPending(pending,comparedPending,expectedMappings);
                result.Add(new LocalWatchInfo(id.ToString("N"),type,state,count,summary?.Round??0,malPending:pending,malStatus:paused,rootId:watchRoot));
                continue;
            }
            var history=_history.Read(userGuid,local,requested.Count==1 && !includeNative);
            // Until a local round exists, preserve the existing MAL decoration.
            if(anime && history is null && !includeNative)continue;
            result.Add(new LocalWatchInfo(id.ToString("N"), type, history?.State??native,
                history?.Count??(native=="watched"||Get(Get(item,"UserData"),"Played").ValueKind==JsonValueKind.True?1:0),history?.Round??0,history?.Position??(long)Number(Get(Get(item,"UserData"),"PlaybackPositionTicks")),type=="Episode"?(history?.MalPending??false):ComparedPending(history?.MalPending??false,comparedPending,expectedMappings),history?.MalStatus,history?.NextItem?.ToString("N"),history?.NextPosition??0,watchRoot));
        }
        if(summaryOnly)return result;
        // A series/season can have no aggregate resume position while one of
        // its episodes is in progress. Read the actual local resumable episodes,
        // not NextUp or visibility of the Home continue-watching shelf.
        // A parent already marked started needs no identical decoration from
        // the global resume scan. Completed/unwatched/unknown still qualify.
        var parents = result.Where(x => x.round==0 && x.watchStatus!="started" && (x.type is "Series" or "Season")).Select(x => x.id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (parents.Count != 0)
        {
            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // The parents come from the already authenticated requested item
            // response, not from arbitrary client-provided root identifiers.
            // One scoped scan per series (or season when its root is unknown).
            var authorizedSeries=result.Where(x=>x.type=="Series").Select(x=>Guid.Parse(x.id)).ToHashSet();
            var parentScopes=result.Where(x=>parents.Contains(x.id)).Select(x=>
                x.type=="Season"&&Guid.TryParse(x.rootId,out var root)&&authorizedSeries.Contains(root)?root:Guid.Parse(x.id)).Distinct().ToArray();
            const int pageSize = 200;
            foreach(var parentScope in parentScopes)
            {
            var seen = new HashSet<Guid>();
            for (int offset = 0; ;)
            {
                cancel.ThrowIfCancellationRequested();
                var resumePath = $"Items?UserId={Uri.EscapeDataString(userId)}&ParentId={parentScope:N}&Recursive=true&Filters=IsResumable&IncludeItemTypes=Episode" +
                    "&EnableUserData=true&EnableImages=false&EnableTotalRecordCount=false&SortBy=DatePlayed&SortOrder=Descending" +
                    $"&StartIndex={offset}&Limit={pageSize}";
                using var page = await GetJsonAsync(origin, resumePath, auth, cancel).ConfigureAwait(false);
                var episodes = Get(page.RootElement, "Items");
                if (episodes.ValueKind != JsonValueKind.Array) throw new HttpRequestException("Invalid local resume response.");
                int count = episodes.GetArrayLength();
                if (count == 0) break;
                var before = seen.Count;
                foreach (var episode in episodes.EnumerateArray())
                {
                    if (!Guid.TryParse(Text(Get(episode, "Id")), out var episodeId) || !seen.Add(episodeId)) continue;
                    if (Number(Get(Get(episode, "UserData"), "PlaybackPositionTicks")) <= 0) continue;
                    var hasSeries = Guid.TryParse(Text(Get(episode, "SeriesId")), out var seriesId);
                    var hasSeason = Guid.TryParse(Text(Get(episode, "SeasonId")), out var seasonId);
                    if ((!hasSeries || !hasSeason) && _library.GetItemById(episodeId) is MediaBrowser.Controller.Entities.TV.Episode localEpisode)
                    {
                        if (!hasSeries) seriesId = localEpisode.SeriesId;
                        if (!hasSeason) seasonId = localEpisode.SeasonId;
                    }
                    if (seriesId != Guid.Empty && parents.Contains(seriesId.ToString("N"))) active.Add(seriesId.ToString("N"));
                    if (seasonId != Guid.Empty && parents.Contains(seasonId.ToString("N"))) active.Add(seasonId.ToString("N"));
                }
                if (seen.Count == before) throw new HttpRequestException("Repeated local resume page.");
                offset += count;
                if (count < pageSize || active.Count == parents.Count) break;
            }
            if(active.Count==parents.Count)break;
            }
            for (int i = 0; i < result.Count; i++)
                if (result[i].round == 0 && active.Contains(result[i].id)) result[i] = result[i] with { watchStatus = "started" };
        }
        return result;
    }

    // Same inputs as the poster decorators, for the complete authorized pool.
    // No remote MAL calls; only local Jellyfin data is read.
    public async Task<Dictionary<string, RecommendationFrameInput>> ReadRecommendationWatchStatusesAsync(
        HttpRequest caller, CancellationToken cancel, Guid[]? ids = null, UnitedCapture? united = null, ResumeResponse? sharedResume = null)
    {
        var (origin, auth, userId) = united is null ? await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false) : united.Session(caller);
        var result = new Dictionary<string, RecommendationFrameInput>(StringComparer.OrdinalIgnoreCase);
        var requestedIds = ids?.ToHashSet();
        if (requestedIds?.Count == 0) return result;
        var profileId = Guid.Parse(userId);
        var malEnabled = Plugin.Instance?.Configuration.WebMalEnabled != false;
        // Exactly the visible Resume entries used by both frame decorators.
        var measure = MisioFlixDiagnostics.Begin("recommendationWatchStatus");
        var phase = System.Diagnostics.Stopwatch.GetTimestamp();
        var resume = sharedResume ?? await ReadResumeAsync(origin, auth, userId, cancel, actualOnly: true).ConfigureAwait(false);
        if (measure is long gen) MisioFlixDiagnostics.Complete("recommendationWatchResume", gen, System.Diagnostics.Stopwatch.GetElapsedTime(phase).TotalMilliseconds, false);
        double queryMs = 0, projectionMs = 0;
        var localResuming = resume.items.Concat(resume.hidden).Where(x => !x.next_up && x.position_ticks > 0)
            .Select(x => Guid.TryParse(x.catalog_id, out var id) ? id.ToString("N") : x.catalog_id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var resuming = resume.items.Where(x => !x.next_up && x.position_ticks > 0)
            .Select(x => Guid.TryParse(x.catalog_id, out var id) ? id.ToString("N") : x.catalog_id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        const int pageSize = 400;
        async Task ReadPages(string filters, Action<JsonElement, Guid> consume)
        {
            var seen = new HashSet<Guid>();
            var offset = 0;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                var path = $"Items?UserId={Uri.EscapeDataString(userId)}&Recursive=true" + filters +
                    (ids is null ? string.Empty : "&Ids=" + Uri.EscapeDataString(string.Join(',', ids.Select(id => id.ToString("N"))))) +
                    "&EnableUserData=true&EnableTotalRecordCount=false&EnableImages=false" +
                    "&SortBy=SortName&SortOrder=Ascending" + $"&StartIndex={offset}&Limit={pageSize}";
                var queryStarted = measure.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                using var doc = await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false);
                if (measure.HasValue) queryMs += System.Diagnostics.Stopwatch.GetElapsedTime(queryStarted).TotalMilliseconds;
                var items = Get(doc.RootElement, "Items");
                if (items.ValueKind != JsonValueKind.Array)
                    throw new HttpRequestException("Invalid playback status page.");
                var count = items.GetArrayLength();
                if (count == 0) break;
                var before = seen.Count;
                foreach (var item in items.EnumerateArray())
                {
                    cancel.ThrowIfCancellationRequested();
                    if (Guid.TryParse(Text(Get(item, "Id")), out var id) && (requestedIds is null || requestedIds.Contains(id)) && seen.Add(id))
                    {
                        var projectionStarted = measure.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                        consume(item, id);
                        if (measure.HasValue) projectionMs += System.Diagnostics.Stopwatch.GetElapsedTime(projectionStarted).TotalMilliseconds;
                    }
                }
                if (seen.Count == before) throw new HttpRequestException("Repeated playback status page.");
                offset += count;
                if (count < pageSize) break;
            }
        }
        void Project(JsonElement item, Guid id)
        {
            var local = _library.GetItemById(id);
            if (local is null) return;
            var type = Text(Get(item, "Type"));
            if (type != "Movie" && type != "Series") return;
            var key = id.ToString("N");
            var anime = AnimeSourceForItem(_library, local).Length != 0;
            // Same independent NFO MAL identity as MakeHomeTile.
            int? malId = anime && malEnabled ? ReadNfo(local.Path, type, copyGenres: false)?.MalId : null;
            var fallback = WatchStatus(item);
            if (!anime && localResuming.Contains(key)) fallback = "started";
            // The filter needs state/pause/activity, not episode lists or
            // pending-MAL calculations. Preserve the legacy repair fallback.
            var hasSummary = _history.TryReadRecommendationSummary(profileId, local, out var summary);
            var history = hasSummary ? null : _history.Read(profileId,local,false);
            var state = hasSummary ? summary?.State : history?.State;
            var paused = hasSummary ? summary?.MalStatus : history?.MalStatus;
            var activity = hasSummary ? summary?.HasLocalActivity : history?.HasLocalActivity;
#if UNITED_ENGINE_DEVELOPMENT
            if(united?.Input?.NativeObservation is not null)
                united.RecommendationInputs.Add(id,new(anime,malId,!hasSummary,
                    state is null&&paused is null&&activity is null?null:new(state,paused,activity)));
#endif
            result[key] = new RecommendationFrameInput(anime, malId, fallback, anime ? resuming.Contains(key) : localResuming.Contains(key),
                paused is "on_hold" or "dropped" ? "started" :
                state is not null && (!anime || activity == true || state != "unwatched") ? state : null);
        }
        if (united is null)
            await ReadPages("&IncludeItemTypes=Movie,Series&CollapseBoxSetItems=false&Fields=RecursiveItemCount", Project).ConfigureAwait(false);
        else
        {
            if (united.Profile != profileId) throw new UnauthorizedAccessException("United profile changed");
            foreach (var (id,item) in united.Native) { cancel.ThrowIfCancellationRequested(); Project(item,id); }
        }
        if (measure is long projectionGen)
        {
            MisioFlixDiagnostics.Complete("recommendationWatchQuery", projectionGen, queryMs, false);
            MisioFlixDiagnostics.Complete("recommendationWatchProjection", projectionGen, projectionMs, false);
        }
        return result;
    }

    public async Task<HomeResumeResponse> ReadHomeResumeAsync(HttpRequest caller, CancellationToken cancel)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var entries = await ReadResumeAsync(origin, auth, userId, cancel).ConfigureAwait(false);
        var all = entries.items.Concat(entries.hidden).ToList();
        var cards = new Dictionary<string, HomeTile>(StringComparer.OrdinalIgnoreCase);
        // One bounded Items call per batch, no entire-library lookup or NFO scan.
        for (var i = 0; i < all.Count; i += 80)
        {
            var batch = all.Skip(i).Take(80).Select(e => e.catalog_id).Distinct().ToArray();
            var path = $"Items?UserId={Uri.EscapeDataString(userId)}" +
                       $"&Ids={Uri.EscapeDataString(string.Join(',', batch))}" +
                       "&EnableUserData=true&Fields=Genres,Overview,ChildCount,RecursiveItemCount" +
                       $"&Limit={batch.Length}";
            using var doc = await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false);
            var items = Get(doc.RootElement, "Items");
            if (items.ValueKind != JsonValueKind.Array) continue;
            foreach (var json in items.EnumerateArray())
            {
                var id = Text(Get(json, "Id"));
                if (!Guid.TryParse(id, out var guid)) continue;
                var local = _library.GetItemById(guid);
                var category = local is not null && AnimeSourceForItem(_library, local).Length > 0 ? "anime" : "movies";
                var tile = MakeHomeTile(json, category, local);
                if (tile is not null) cards[id] = tile;
            }
        }
        HomeResumeTile? Project(ResumeItem entry)
        {
            if (!cards.TryGetValue(entry.catalog_id, out var tile)) return null;
            return new HomeResumeTile(tile, entry.id, entry.progress_percent,
                entry.season, entry.episode, entry.next_up, entry.position_ticks, entry.resume_type);
        }
        return new HomeResumeResponse(
            entries.items.Select(Project).Where(e => e is not null).Cast<HomeResumeTile>().ToList(),
            entries.hidden.Select(Project).Where(e => e is not null).Cast<HomeResumeTile>().ToList());
    }

    /// <summary>
    /// Small, permission-filtered batch of overlay metadata. Unlike /api/catalog this
    /// never scans the full library. Max 18 items; anime text/genres come ONLY from NFO.
    /// The Jellyfin /Items query with UserId and the caller's own token acts as the
    /// authorisation gate. Item paths/identifiers are never accepted as filesystem paths.
    /// </summary>
    public async Task<List<OverlayInfo>> ReadOverlaysForAuthenticatedUserAsync(
        HttpRequest caller, string? ids, CancellationToken cancel)
    {
        var requested = (ids ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => Guid.TryParse(x, out _))
            .Select(Guid.Parse).Distinct().Take(18).ToList();
        if (requested.Count == 0) return new List<OverlayInfo>();
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var query = $"Items?UserId={Uri.EscapeDataString(userId)}" +
            $"&Ids={Uri.EscapeDataString(string.Join(",", requested.Select(g => g.ToString("N"))))}" +
            "&Fields=Genres,Overview,Tags,ChildCount,RecursiveItemCount" +
            "&EnableUserData=true&Limit=18";
        using var doc = await GetJsonAsync(origin, query, auth, cancel).ConfigureAwait(false);
        var items = Get(doc.RootElement, "Items");
        var output = new List<OverlayInfo>();
        var mediaIds = new HashSet<Guid>();
        if (items.ValueKind != JsonValueKind.Array) return output;
        var allowedIds = requested.ToHashSet();
        foreach (var item in items.EnumerateArray())
        {
            if (!Guid.TryParse(Text(Get(item,"Id")), out var id) || !allowedIds.Contains(id)) continue;
            var libItem = _library.GetItemById(id);
            if (libItem is null) continue;
            var type = Text(Get(item,"Type"));
            if (type is "Movie" or "Series") mediaIds.Add(id);
            var anime = AnimeSourceForItem(_library, libItem).Length > 0;
            var nfo = anime ? ReadNfo(libItem.Path, type) : null;
            // A few Jellyfin 12 item DTOs omit SeriesId/IndexNumber for Season.
            // Use the matching authorized local item, never a guessed title.
            Guid seasonParentId = Guid.Empty;
            int? seasonIndex = null;
            // A season's exact Jellyfin parent/index can also be used by the
            // independent, read-only MAL resume-frame decorator. No MAL writes.
            if (type == "Season")
            {
                if (!Guid.TryParse(Text(Get(item,"SeriesId")), out seasonParentId))
                {
                    if (libItem.GetType().GetProperty("SeriesId")?.GetValue(libItem) is Guid parentId)
                        seasonParentId = parentId;
                }
                var rawIndex = Get(item,"IndexNumber");
                if (rawIndex.ValueKind == JsonValueKind.Number)
                    seasonIndex = (int)Number(rawIndex);
                else if (libItem.GetType().GetProperty("IndexNumber")?.GetValue(libItem) is int localIndex)
                    seasonIndex = localIndex;
                if (seasonIndex < 0) seasonIndex = null;
            }
            var genres = anime ? (nfo?.Genres ?? new List<string>()) : Strings(Get(item,"Genres"));
            var info = new OverlayInfo
            {
                id = id.ToString("N"),
                type = type,
                anime = anime,
                year = anime ? (nfo?.Year ?? string.Empty) : Text(Get(item,"ProductionYear")),
                format = anime ? (nfo?.Kind ?? string.Empty) : string.Empty,
                genres = genres.ToList(),
                description = (anime ? (nfo?.Plot ?? string.Empty) : Text(Get(item,"Overview"))).Trim(),
                hasPrimary = HasPrimaryImage(item),
                seasons = type == "Series" ? PositiveInt(Get(item,"ChildCount")) : null,
                // A season contains episodes, not sub-seasons. Return its actual
                // total to the same decorative paw overlay used by series cards.
                // The native pink badge is UNPLAYED count, not total episodes.
                episodes = type == "Series" ? PositiveInt(Get(item,"RecursiveItemCount"))
                    : type == "Season" ? PositiveInt(Get(item,"ChildCount"))
                        ?? PositiveInt(Get(item,"RecursiveItemCount"))
                    : null,
                malSeriesId = anime && seasonParentId != Guid.Empty ? seasonParentId.ToString("N") : null,
                malSeasonNumber = anime ? seasonIndex : null,
                userRating = PersonalRating(item),
                malId = anime ? nfo?.MalId : null,
                watchStatus = WatchStatus(item)
            };
            output.Add(info);
        }
        var membership = await ReadCollectionMembershipAsync(origin, auth, userId,
            mediaIds, cancel).ConfigureAwait(false);
        foreach (var info in output)
            if (Guid.TryParse(info.id, out var id) && membership.TryGetValue(id, out var details))
            { info.memberCollectionCount = details.Count; info.memberCollectionName = details.Name; }
        return output;
    }

    // Durable server-side language index. No per-card TTL or write on view.
    // The full index is refreshed manually or by scheduled server work.
    // Store only availability flags, never file paths, tokens or watched state.
    private sealed record LanguageIndexSnapshot(IReadOnlyDictionary<string, LanguageFlagInfo> Items, DateTimeOffset? UpdatedUtc)
    {
        public string Revision => UpdatedUtc?.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture) ?? "0";
    }
    // Publish index and revision together. Never clear a dictionary that readers still use.
    private static volatile LanguageIndexSnapshot _languageIndex = new(
        new Dictionary<string, LanguageFlagInfo>(StringComparer.OrdinalIgnoreCase), null);
    private static IReadOnlyDictionary<string, LanguageFlagInfo> LanguageFlagsCache => _languageIndex.Items;
    private static readonly SemaphoreSlim LanguageFlagsGate = new(1, 1);
    private static volatile bool _languageFlagsLoaded;
    private static DateTimeOffset? _languageFlagsUpdatedUtc => _languageIndex.UpdatedUtc;
    private static DateTimeOffset? _lastLanguageAutomaticAttemptUtc;
    public sealed class LanguageIndexFile
    {
        public int Schema { get; set; } = 2;
        public DateTimeOffset? UpdatedUtc { get; set; }
        public Dictionary<string, LanguageFlagInfo> Items { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private async Task EnsureLanguageIndexAsync(CancellationToken cancel)
    {
        if (_languageFlagsLoaded) return;
        await LanguageFlagsGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (_languageFlagsLoaded) return;
            try
            {
                if (File.Exists(_languageFlagsPath))
                {
                    await using var source = File.OpenRead(_languageFlagsPath);
                    var disk = await JsonSerializer.DeserializeAsync<LanguageIndexFile>(source, cancellationToken:cancel)
                        .ConfigureAwait(false);
                    if (disk?.Schema == 2 && disk.Items is not null)
                    {
                        var loaded = new Dictionary<string, LanguageFlagInfo>(StringComparer.OrdinalIgnoreCase);
                        foreach (var (key, value) in disk.Items)
                            if (Guid.TryParse(key, out var guid) && value is not null) loaded[guid.ToString("N")] = value;
                        _languageIndex = new LanguageIndexSnapshot(loaded, disk.UpdatedUtc);
                    }
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                // Corrupt/inaccessible index must not break the existing Jellyfin UI.
                // Keep the in-memory results; do not automatically overwrite the file.
                // The last published generation remains intact.
            }
            _languageFlagsLoaded = true;
        }
        finally { LanguageFlagsGate.Release(); }
    }

#if UNITED_ENGINE_DEVELOPMENT
    private static string? UnitedCatalogConfigurationDigest()
    {
        var config=Plugin.Instance?.Configuration;
        return config is null?null:Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(config.UnitedCatalogSourceBytes()));
    }

    private async Task<global::MisioFlix.United.Development.LanguageContentEvidence?> ReadUnitedLanguageEvidenceAsync(LanguageIndexSnapshot expected,CancellationToken cancel)
    {
        await LanguageFlagsGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if(!ReferenceEquals(expected,_languageIndex))return null;
            string? raw=null;
            try
            {
                using var stream=File.OpenRead(_languageFlagsPath);
                if(stream.Length>128L*1024*1024)throw new IOException("United language source budget exceeded");
                using var reader=new StreamReader(stream);
                raw=await reader.ReadToEndAsync(cancel).ConfigureAwait(false);
            }
            catch(FileNotFoundException){}
            catch(DirectoryNotFoundException){}
            var rows=new List<global::MisioFlix.United.Development.LanguageSourceRow>(expected.Items.Count);
            foreach(var (key,value) in expected.Items)
            {
                cancel.ThrowIfCancellationRequested();
                if(!Guid.TryParse(key,out var id)||!Guid.TryParse(value.id,out var actual)||actual!=id)return null;
                rows.Add(new(id,value.pl,value.en,value.partial,value.other_audio,value.other_subtitles));
            }
            return global::MisioFlix.United.Development.LanguageContentObservation.Observe(raw,expected.UpdatedUtc,rows,cancel);
        }
        finally{LanguageFlagsGate.Release();}
    }
#endif

    private async Task SaveLanguageIndexUnderGateAsync(CancellationToken cancel,
        Dictionary<string, LanguageFlagInfo>? replacing = null, DateTimeOffset? refreshedUtc = null)
    {
        var folder = Path.GetDirectoryName(_languageFlagsPath)!;
        Directory.CreateDirectory(folder);
        var temporary = _languageFlagsPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, useAsync:true))
            {
                var index = new LanguageIndexFile
                {
                    UpdatedUtc = refreshedUtc ?? _languageFlagsUpdatedUtc,
                    Items = replacing ?? LanguageFlagsCache.ToDictionary(entry=>entry.Key, entry=>entry.Value,
                        StringComparer.OrdinalIgnoreCase)
                };
                await JsonSerializer.SerializeAsync(output, index, cancellationToken:cancel).ConfigureAwait(false);
                await output.FlushAsync(cancel).ConfigureAwait(false);
            }
            File.Move(temporary, _languageFlagsPath, overwrite:true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public async Task<LanguageFlagIndexStatus> ReadLanguageFlagsIndexStatusAsync(CancellationToken cancel)
    {
        await EnsureLanguageIndexAsync(cancel).ConfigureAwait(false);
        var snapshot = _languageIndex;
        return new LanguageFlagIndexStatus(snapshot.Items.Count, snapshot.UpdatedUtc);
    }

    public async Task<string> ReadLanguageFlagsRevisionAsync(CancellationToken cancel)
    {
        await EnsureLanguageIndexAsync(cancel).ConfigureAwait(false);
        return _languageIndex.Revision;
    }

    public async Task<LanguageFlagBatch> ReadLanguageFlagsForAuthenticatedUserAsync(
        HttpRequest caller, string? ids, CancellationToken cancel)
    {
        var requested = (ids ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => Guid.TryParse(x, out _))
            .Select(Guid.Parse).Distinct().Take(24).ToArray();
        if (requested.Length == 0) return new LanguageFlagBatch(new List<LanguageFlagInfo>(), await ReadLanguageFlagsRevisionAsync(cancel).ConfigureAwait(false));
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        // Always verify permissions for this exact Jellyfin user BEFORE reading a
        // shared cache entry. The lookup itself contains no heavy stream fields.
        using var verified = await GetJsonAsync(origin,
            $"Items?UserId={Uri.EscapeDataString(userId)}" +
            $"&Ids={Uri.EscapeDataString(string.Join(',', requested.Select(x => x.ToString("N"))))}" +
            "&EnableUserData=false&Limit=24", auth, cancel).ConfigureAwait(false);
        var found = Get(verified.RootElement, "Items");
        var output = new List<LanguageFlagInfo>();
        await EnsureLanguageIndexAsync(cancel).ConfigureAwait(false);
        var snapshot = _languageIndex;
        if (found.ValueKind != JsonValueKind.Array) return new LanguageFlagBatch(output, snapshot.Revision);
        var requestedSet = requested.ToHashSet();
        foreach (var item in found.EnumerateArray())
        {
            if (!Guid.TryParse(Text(Get(item, "Id")), out var id) || !requestedSet.Contains(id)) continue;
            var type = Text(Get(item, "Type"));
            if (type is not ("Movie" or "Episode" or "Video" or "Series" or "Season")) continue;
            var key = id.ToString("N");
            // v128: the card endpoint is STRICTLY READ ONLY. It must never start
            // a media/episode scan or rewrite the whole JSON index while posters
            // are loading. Index changes are made by manual/scheduled refresh.
            // An unknown item returns an empty availability object, so the web
            // client can memoize it instead of polling repeatedly on navigation.
            // Authorization was validated above, even for cached objects.
            if (snapshot.Items.TryGetValue(key, out var cached)) output.Add(cached);
            else output.Add(new LanguageFlagInfo(key, null, null, true));
        }
        return new LanguageFlagBatch(output, snapshot.Revision);
    }

    private async Task<LanguageFlagInfo> CalculateLanguageFlagsAsync(Uri origin, string auth,
        string userId, Guid id, string type, CancellationToken cancel)
    {
        var availability = new TrackAvailability();
        var partial = false;
        if (type is "Movie" or "Episode" or "Video")
        {
            using var detailed = await GetJsonAsync(origin,
                $"Items/{id:N}?UserId={Uri.EscapeDataString(userId)}&Fields=MediaSources,MediaStreams",
                auth, cancel).ConfigureAwait(false);
            availability.AddItem(detailed.RootElement, LibraryAudioHint(id));
            partial = !availability.AudioClassificationComplete;
        }
        else
        {
            // Aggregate actual episode streams. Do not decide the language of
            // all episodes merely from the Series/Season's own name.
            const int pageSize = 250;
            const int maxEpisodes = 30000;
            for (var offset = 0; offset < maxEpisodes; offset += pageSize)
            {
                using var page = await GetJsonAsync(origin,
                    $"Items?UserId={Uri.EscapeDataString(userId)}" +
                    $"&ParentId={id:N}&Recursive=true&IncludeItemTypes=Episode" +
                    "&Fields=MediaSources,MediaStreams&EnableUserData=false" +
                    $"&StartIndex={offset}&Limit={pageSize}",auth,cancel).ConfigureAwait(false);
                var episodes=Get(page.RootElement,"Items");
                if (episodes.ValueKind != JsonValueKind.Array) { partial=true; break; }
                foreach (var episode in episodes.EnumerateArray())
                {
                    if (!Guid.TryParse(Text(Get(episode,"Id")),out var episodeId)) continue;
                    var episodeFlags = new TrackAvailability();
                    episodeFlags.AddItem(episode, LibraryAudioHint(episodeId));
                    if (!episodeFlags.SawStreamInfo)
                    {
                        try
                        {
                            using var detail=await GetJsonAsync(origin,
                                $"Items/{episodeId:N}?UserId={Uri.EscapeDataString(userId)}" +
                                "&Fields=MediaSources,MediaStreams",auth,cancel).ConfigureAwait(false);
                            episodeFlags.AddItem(detail.RootElement, LibraryAudioHint(episodeId));
                        }
                        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
                        { partial=true; }
                    }
                    availability.Merge(episodeFlags);
                    if (!episodeFlags.AudioClassificationComplete) partial=true;
                }
                if (episodes.GetArrayLength() < pageSize) break;
                if (offset+pageSize >= maxEpisodes) partial=true;
            }
        }
        return new LanguageFlagInfo(id.ToString("N"), availability.Mode("pl"), availability.Mode("en"), partial, availability.OtherAudio, availability.OtherSubtitles);
    }

    // The name comes from the real Jellyfin CollectionFolder(s) containing
    // this exact item. It is not inferred from the title, path or NFO.
    // Where multiple libraries disagree, do not force an audio language.
    private string LibraryAudioHint(Guid itemId)
    {
        var item = _library.GetItemById(itemId);
        if (item is null) return string.Empty;
        try
        {
            var settings = Plugin.Instance?.Configuration;
            var folders = _library.GetCollectionFolders(item).ToArray();
            // Explicit mapping survives library renames and distinguishes single-track audio
            // without relying on an outdated display name.
            if (settings?.LibraryPathsConfigured == true)
            {
                var mapped = folders.Select(folder => (settings.LibraryPaths ?? new())
                    .FirstOrDefault(mapping => Guid.TryParse(mapping.LibraryId, out var libId)
                        && libId == folder.Id))
                    .Where(mapping => mapping is not null)
                    .Select(mapping => mapping!.AudioLanguage switch
                    {
                        "pl" => "pl", "en" => "en",
                        // An anime-pl/eng role already expresses the library default.
                        // Only used for a SINGLE audio track; never invent a second one.
                        _ => mapping.Role switch { "anime_pl" => "pl", "anime_eng" => "en", _ => string.Empty }
                    })
                    .Where(language => language.Length != 0).Distinct().Take(2).ToArray();
                if (mapped.Length == 1) return mapped[0];
                if (mapped.Length > 1) return string.Empty;
            }
            var hints = folders
                .Select(folder=>folder.Name?.Trim() ?? string.Empty)
                .Select(name=>name.EndsWith("PL",StringComparison.OrdinalIgnoreCase) ? "pl" :
                    name.EndsWith("ENG",StringComparison.OrdinalIgnoreCase) ? "en" : "")
                .Where(x=>x.Length!=0).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            return hints.Length==1 ? hints[0] : string.Empty;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        { return string.Empty; }
    }

    // Manual endpoint remains elevated; scheduled work reads only native server metadata.
    public async Task<LanguageFlagIndexStatus> RefreshLanguageFlagsIndexAsync(
        HttpRequest caller, CancellationToken cancel)
    {
        await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
        return await RefreshLanguageFlagsNativeAsync(cancel).ConfigureAwait(false);
    }

    internal async Task<LanguageFlagIndexStatus> RefreshLanguageFlagsNativeAsync(
        CancellationToken cancel, bool onlyIfDue = false)
    {
        await EnsureLanguageIndexAsync(cancel).ConfigureAwait(false);
        if (!await LanguageFlagsGate.WaitAsync(0, cancel).ConfigureAwait(false))
            throw new InvalidOperationException("Odświeżanie indeksu języków już trwa.");
        try
        {
            if (onlyIfDue)
            {
                var now = DateTimeOffset.UtcNow;
                if (!MisioFlixMaintenanceSchedule.IsDue(_languageFlagsUpdatedUtc, now) ||
                    !MisioFlixMaintenanceSchedule.RetryAllowed(_lastLanguageAutomaticAttemptUtc, now))
                    return new LanguageFlagIndexStatus(LanguageFlagsCache.Count, _languageFlagsUpdatedUtc);
                _lastLanguageAutomaticAttemptUtc = now;
            }
            var fresh = new Dictionary<string, LanguageFlagInfo>(StringComparer.OrdinalIgnoreCase);
            var parents = new Dictionary<string, TrackAvailability>(StringComparer.OrdinalIgnoreCase);
            var incomplete = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var items = _library.GetItemList(new InternalItemsQuery {
                Recursive = true, IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Video,
                    BaseItemKind.Series, BaseItemKind.Season, BaseItemKind.Episode }, Limit = 50001, EnableTotalRecordCount = false }).ToArray();
            if (items.Length > 50000 || (items.Length == 0 && LanguageFlagsCache.Count != 0))
                throw new InvalidOperationException("Niepełny katalog — zachowano poprzedni indeks języków.");
            TrackAvailability Parent(Guid id)
            {
                var key = id.ToString("N");
                if (!parents.TryGetValue(key, out var value)) parents[key] = value = new TrackAvailability();
                return value;
            }
            foreach (var item in items)
            {
                cancel.ThrowIfCancellationRequested();
                if (item.Id == Guid.Empty || item is MediaBrowser.Controller.Entities.TV.Series or MediaBrowser.Controller.Entities.TV.Season) continue;
                var flags = new TrackAvailability();
                // Static sources include alternate versions; no playback, probing or file writes.
                var sources = _mediaSources.GetStaticMediaSources(item, false);
                var dto = JsonSerializer.SerializeToElement(new { MediaSources = sources.Select(source => new {
                    MediaStreams = source.MediaStreams?.Select(stream => new {
                        Type = stream.Type.ToString(), stream.Language, stream.Title, stream.DisplayTitle
                    }) }) });
                flags.AddItem(dto, LibraryAudioHint(item.Id));
                var key = item.Id.ToString("N");
                fresh[key] = new LanguageFlagInfo(key, flags.Mode("pl"), flags.Mode("en"), !flags.AudioClassificationComplete, flags.OtherAudio, flags.OtherSubtitles);
                if (item is MediaBrowser.Controller.Entities.TV.Episode ep)
                {
                    var seriesId = ep.SeriesId;
                    if (seriesId == Guid.Empty && ep.SeasonId != Guid.Empty && _library.GetItemById(ep.SeasonId) is MediaBrowser.Controller.Entities.TV.Season season)
                        seriesId = season.SeriesId;
                    foreach (var parentId in new[] { ep.SeasonId, seriesId }.Where(id => id != Guid.Empty).Distinct())
                    {
                        Parent(parentId).Merge(flags);
                        if (!flags.AudioClassificationComplete) incomplete.Add(parentId.ToString("N"));
                    }
                }
            }
            foreach (var item in items)
            {
                if (item is not (MediaBrowser.Controller.Entities.TV.Series or MediaBrowser.Controller.Entities.TV.Season)) continue;
                var key = item.Id.ToString("N");
                var union = Parent(item.Id);
                fresh[key] = new LanguageFlagInfo(key, union.Mode("pl"), union.Mode("en"),
                    incomplete.Contains(key) || !union.AudioClassificationComplete, union.OtherAudio, union.OtherSubtitles);
            }
            var refreshedUtc = DateTimeOffset.UtcNow;
#if UNITED_ENGINE_DEVELOPMENT
            MisioFlixUnitedChanges.LanguageChanged();
#endif
            await SaveLanguageIndexUnderGateAsync(cancel,fresh,refreshedUtc).ConfigureAwait(false);
            _languageIndex = new LanguageIndexSnapshot(fresh, refreshedUtc);
#if UNITED_ENGINE_DEVELOPMENT
            MisioFlixUnitedChanges.LanguageChanged();
#endif
            UnitedSourceClock.NotifyShared();
            return new LanguageFlagIndexStatus(fresh.Count,refreshedUtc);
        }
        finally { LanguageFlagsGate.Release(); }
    }

    private sealed class TrackAvailability
    {
        private bool _plAudio,_plSubs,_enAudio,_enSubs,_otherAudio,_otherSubs;
        public bool? OtherAudio => _otherAudio || _enAudio ? true : null;
        public bool? OtherSubtitles => _otherSubs || _enSubs ? true : null;
        private bool _sawAudioTrack, _unclassifiedAudio;
        public bool SawStreamInfo { get; private set; }
        // An empty stream list or undecipherable audio language is NOT
        // confirmation that Polish audio is absent.
        public bool AudioClassificationComplete => _sawAudioTrack && !_unclassifiedAudio;
        public string? Mode(string language)
        {
            var audio=language=="pl" ? _plAudio : _enAudio;
            var subs=language=="pl" ? _plSubs : _enSubs;
            return audio && subs ? "both" : audio ? "audio" : subs ? "subtitles" : null;
        }
        public void Merge(TrackAvailability other)
        {
            _plAudio |= other._plAudio; _enAudio |= other._enAudio;
            _plSubs |= other._plSubs; _enSubs |= other._enSubs;
            _otherAudio |= other._otherAudio; _otherSubs |= other._otherSubs;
            SawStreamInfo |= other.SawStreamInfo;
            _sawAudioTrack |= other._sawAudioTrack;
            _unclassifiedAudio |= other._unclassifiedAudio;
        }
        public void AddItem(JsonElement item,string libraryHint)
        {
            // Versions may each carry their own streams. Use MediaSources first
            // and the item-level stream list only when source streams are absent.
            var sources=Get(item,"MediaSources");
            var hadSourceStreams=false;
            if (sources.ValueKind==JsonValueKind.Array)
                foreach (var source in sources.EnumerateArray())
                {
                    var tracks=Get(source,"MediaStreams");
                    if (tracks.ValueKind!=JsonValueKind.Array) continue;
                    hadSourceStreams=true;
                    AddStreams(tracks,libraryHint);
                }
            if (!hadSourceStreams) AddStreams(Get(item,"MediaStreams"),libraryHint);
        }
        private void AddStreams(JsonElement streams,string libraryHint)
        {
            if (streams.ValueKind!=JsonValueKind.Array) return;
            SawStreamInfo=true;
            var audioTracks=streams.EnumerateArray().Where(e=>Text(Get(e,"Type"))=="Audio").ToArray();
            foreach (var stream in streams.EnumerateArray())
            {
                var type=Text(Get(stream,"Type"));
                if (type is not ("Audio" or "Subtitle")) continue;
                var lang=type=="Audio" && audioTracks.Length==1 && libraryHint.Length>0
                    ? libraryHint : LanguageOf(stream);
                if (type=="Audio")
                {
                    _sawAudioTrack=true;
                    if (lang.Length==0) _unclassifiedAudio=true;
                }
                if (lang=="pl")
                { if (type=="Audio") _plAudio=true; else _plSubs=true; }
                else if (lang=="en")
                { if (type=="Audio") _enAudio=true; else _enSubs=true; }
                else if (lang=="other")
                { if (type=="Audio") _otherAudio=true; else _otherSubs=true; }
            }
        }
        private static string LanguageOf(JsonElement stream)
        {
            var specified=Text(Get(stream,"Language"));
            if (!string.IsNullOrWhiteSpace(specified))
            {
                var resolved=NormalizeLanguage(specified);
                if (resolved.Length!=0) return resolved;
                if (specified.Trim().ToLowerInvariant() is not ("und" or "unk" or "unknown"))
                {
                    // A standard non-PL/non-EN language tag (ja/jpn/deu/etc.)
                    // is known non-Polish; an unparseable free-form value is not.
                    var tag = specified.Trim();
                    if (tag.Length is >= 2 and <= 12 && tag.All(c => char.IsLetter(c) || c == '-'))
                        return "other";
                    return string.Empty;
                }
            }
            foreach (var key in new[]{"DisplayLanguage","Title","DisplayTitle"})
            {
                var parsed=NormalizeLanguage(Text(Get(stream,key)));
                if (parsed.Length!=0) return parsed;
            }
            return string.Empty;
        }
        private static string NormalizeLanguage(string? raw)
        {
            var value=(raw??string.Empty).Trim().ToLowerInvariant().Replace('_','-');
            if (value is "pl" or "pol" or "polish" or "polski" ||
                value.StartsWith("pl-",StringComparison.Ordinal) ||
                value.StartsWith("pol-",StringComparison.Ordinal) ||
                value.StartsWith("polish ",StringComparison.Ordinal) ||
                value.StartsWith("polski ",StringComparison.Ordinal)) return "pl";
            if (value is "en" or "eng" or "english" or "angielski" ||
                value.StartsWith("en-",StringComparison.Ordinal) ||
                value.StartsWith("eng-",StringComparison.Ordinal) ||
                value.StartsWith("english ",StringComparison.Ordinal) ||
                value.StartsWith("angielski ",StringComparison.Ordinal)) return "en";
            return string.Empty;
        }
    }

    /// <summary>
    /// Playback items are resolved via the current Jellyfin Resume and NextUp endpoints.
    /// Text/genre metadata still comes only from the authorised catalogue / anime NFO.
    /// Hidden entries are per user and never alter Jellyfin's playback history.
    /// </summary>
    public async Task<ResumeResponse> ReadResumeForAuthenticatedUserAsync(HttpRequest caller, CancellationToken cancel, bool includeRemoved=false, bool actualOnly=false)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        return await ReadResumeAsync(origin, auth, userId, cancel, includeRemoved, actualOnly).ConfigureAwait(false);
    }

    // Callers already authenticated by this service reuse that identity for this
    // request only. No cross-request cache of playback positions or credentials.
    private async Task<ResumeResponse> ReadResumeAsync(Uri origin, string auth, string userId,
        CancellationToken cancel, bool includeRemoved=false, bool actualOnly=false
#if UNITED_ENGINE_DEVELOPMENT
        ,global::MisioFlix.United.Development.NativeResumeObservation? observation=null
#endif
        )
    {
        var result = new List<ResumeItem>();
        var byCatalog = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

#if UNITED_ENGINE_DEVELOPMENT
        if(observation is not null)
        {
            if(includeRemoved||actualOnly)throw new ArgumentException("United resume observation requires the full private read");
            var profile=Guid.Parse(userId);
            async Task ReadObservedPages(global::MisioFlix.United.Development.NativeResumeKind kind,string query,bool isNextUp,bool legacyResumeFallback=false)
            {
                int offset=0;
                while(true)
                {
                    cancel.ThrowIfCancellationRequested();
                    JsonDocument doc;
                    var suffix=$"&EnableTotalRecordCount=true&StartIndex={offset}&Limit=200";
                    try{doc=await GetJsonAsync(origin,query+suffix,auth,cancel).ConfigureAwait(false);}
                    catch(HttpRequestException ex) when(legacyResumeFallback&&offset==0&&ex.StatusCode==HttpStatusCode.NotFound)
                    {
                        query=query.Replace("UserItems/Resume",$"Users/{Uri.EscapeDataString(userId)}/Items/Resume",StringComparison.Ordinal);
                        doc=await GetJsonAsync(origin,query+suffix,auth,cancel).ConfigureAwait(false);
                    }
                    using(doc)
                    {
                        var rows=Get(doc.RootElement,"Items");
                        if(!observation.Page(profile,kind,offset,rows,Get(doc.RootElement,"TotalRecordCount"),cancel))
                            throw new HttpRequestException("Incomplete United resume observation");
                        if(rows.GetArrayLength()==0)break;
                        foreach(var item in rows.EnumerateArray())
                        {
                            var entry=ToResumeItem(item,isNextUp);
                            if(entry is not null&&byCatalog.Add(entry.catalog_id))result.Add(entry);
                        }
                        offset=checked(offset+rows.GetArrayLength());
                    }
                }
            }
            var user=Uri.EscapeDataString(userId);
            await ReadObservedPages(global::MisioFlix.United.Development.NativeResumeKind.Resume,
                $"UserItems/Resume?UserId={user}&MediaTypes=Video&Recursive=true&IncludeItemTypes=Movie,Episode&EnableUserData=true",false,true).ConfigureAwait(false);
            if(!observation.RequireFallback(profile,result.Count==0))throw new InvalidOperationException("United resume fallback observation missing");
            if(result.Count==0)
                await ReadObservedPages(global::MisioFlix.United.Development.NativeResumeKind.ResumableFallback,
                    $"Items?UserId={user}&Recursive=true&Filters=IsResumable&IncludeItemTypes=Movie,Episode&MediaTypes=Video&EnableUserData=true&SortBy=DatePlayed&SortOrder=Descending",false).ConfigureAwait(false);
            await ReadObservedPages(global::MisioFlix.United.Development.NativeResumeKind.NextUp,
                $"Shows/NextUp?UserId={user}&EnableUserData=true",true).ConfigureAwait(false);
        }
        else
#endif
        {
        // Jellyfin 12 uses UserItems/Resume. The older endpoint is a fallback for installations
        // still exposing it. Paginate so that the banner is NOT limited to 12 or 3 entries.
        try
        {
            await ReadResumePages("UserItems/Resume", origin, auth, userId, result, byCatalog, cancel).ConfigureAwait(false);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            result.Clear(); byCatalog.Clear();
            await ReadResumePages($"Users/{Uri.EscapeDataString(userId)}/Items/Resume", origin,
                auth, userId, result, byCatalog, cancel).ConfigureAwait(false);
        }

        // Some Jellyfin builds may return an empty Resume response despite
        // resumable user-data positions. Query the regular, user-scoped Items API
        // only in this case; do not double-scan on successful Resume requests.
        if (result.Count == 0)
        {
            try
            {
                using var fallback = await GetJsonAsync(origin,
                    $"Items?UserId={Uri.EscapeDataString(userId)}" +
                    "&Recursive=true&Filters=IsResumable&IncludeItemTypes=Movie,Episode" +
                    "&MediaTypes=Video&EnableUserData=true&Limit=100&SortBy=DatePlayed" +
                    "&SortOrder=Descending", auth, cancel).ConfigureAwait(false);
                var candidates = Get(fallback.RootElement, "Items");
                if (candidates.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in candidates.EnumerateArray())
                    {
                        var entry = ToResumeItem(item, isNextUp: false);
                        if (entry is not null && byCatalog.Add(entry.catalog_id)) result.Add(entry);
                    }
                }
            }
            catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                // A server without the fallback route still gets native NextUp.
            }
        }

        // A visual resume indicator only consumes real positions. NextUp
        // cannot contribute to it; keep the full query for playback consumers.
        if (!actualOnly)
        {
            // Shows/NextUp also contains serials between episodes where no specific episode
            // has a resumable position. Resume entries take precedence for each series.
            try
            {
                const int batchSize = 200;
                for (var offset = 0; offset < 3000; offset += batchSize)
                {
                    using var doc = await GetJsonAsync(origin,
                        $"Shows/NextUp?UserId={Uri.EscapeDataString(userId)}&StartIndex={offset}&Limit={batchSize}&EnableUserData=true",
                        auth, cancel).ConfigureAwait(false);
                    var items = Get(doc.RootElement, "Items");
                    if (items.ValueKind != JsonValueKind.Array) break;
                    var received = 0;
                    foreach (var item in items.EnumerateArray())
                    {
                        received++;
                        var entry = ToResumeItem(item, isNextUp: true);
                        if (entry is not null && byCatalog.Add(entry.catalog_id)) result.Add(entry);
                    }
                    if (received < batchSize) break;
                }
            }
            catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                // Do not break the resumable movie list if the NextUp route is unavailable.
            }
        }

        }
        // A rewatch may have no native NextUp because all episodes are already marked Played.
        // Resolve every candidate through the authenticated Items API before adding it.
        // ResumeCandidates yields at most one candidate per catalogue root.
        // In visual-only mode a zero position with no existing native entry
        // cannot survive the final filter, nor supersede a native position.
        // Still resolve zero-position candidates that can replace native
        // entries: skipping those would resurrect an obsolete resume point.
        var nativeResumeRoots = actualOnly ? result.Select(x => Guid.TryParse(x.catalog_id, out var root) ? root : Guid.Empty).ToHashSet() : null;
        var historyCandidates=_history.ResumeCandidates(Guid.Parse(userId)
#if UNITED_ENGINE_DEVELOPMENT
            ,requireComplete:observation is not null,
            observeLookup:observation is null?null:(root,id,media)=>observation.RecordHistoryLookup(root,id,MisioFlixWatchHistoryService.ObserveResumeIdentity(media))
#endif
            ).Where(x => !actualOnly || x.Position > 0 || nativeResumeRoots!.Contains(x.Catalog)).ToArray();
#if UNITED_ENGINE_DEVELOPMENT
        if(observation is not null&&!observation.SetHistory(Guid.Parse(userId),historyCandidates.Select(x=>
            new global::MisioFlix.United.Development.ResumeHistoryInput(x.Catalog,x.Item,x.Position,x.LastPlayback)).ToArray(),cancel))
            throw new InvalidOperationException("United resume history observation incomplete");
#endif
        foreach(var batch in historyCandidates.Chunk(80)) {
            var candidates=batch.ToDictionary(x=>x.Item);
            var path=$"Items?UserId={Uri.EscapeDataString(userId)}&Ids={Uri.EscapeDataString(string.Join(',',candidates.Keys.Select(id=>id.ToString("N"))))}&EnableUserData=true&Limit={batch.Length}";
#if UNITED_ENGINE_DEVELOPMENT
            if(observation is not null)path+="&EnableTotalRecordCount=true";
#endif
            using var page=await GetJsonAsync(origin,path,auth,cancel).ConfigureAwait(false);
            var items=Get(page.RootElement,"Items");
#if UNITED_ENGINE_DEVELOPMENT
            if(observation is not null&&!observation.HistoryBatch(Guid.Parse(userId),candidates.Keys.ToArray(),items,Get(page.RootElement,"TotalRecordCount"),cancel))
                throw new HttpRequestException("Incomplete United resume history authorization");
#endif
            if(items.ValueKind!=JsonValueKind.Array)continue;
            foreach(var item in items.EnumerateArray()) {
                if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!candidates.TryGetValue(id,out var candidate))continue;
                var entry=ToResumeItem(item,isNextUp:true);
                if(entry is null||!Guid.TryParse(entry.catalog_id,out var parent)||parent!=candidate.Catalog)continue;
                entry.position_ticks=candidate.Position;entry.next_up=candidate.Position<=0;
                var duration=Number(Get(item,"RunTimeTicks"));
                entry.progress_percent=candidate.Position>0?(duration>0?Math.Round(Math.Clamp(100*candidate.Position/duration,0,99.9),1):1):0;
                entry.last_played=candidate.LastPlayback.ToString("O",CultureInfo.InvariantCulture);
                result.RemoveAll(x=>Guid.TryParse(x.catalog_id,out var existing)&&existing==candidate.Catalog);
                result.Add(entry);
            }
        }
        // A finale can credit skipped episodes locally. Native Jellyfin may still
        // advertise their old resume points. Keep unknown/new episodes eligible.
        #if UNITED_ENGINE_DEVELOPMENT
        var watchedForReplay=observation is null?null:new Dictionary<Guid,bool>();
#endif
        result.RemoveAll(x=>{
            var valid=Guid.TryParse(x.id,out var id);
            var media=valid?_library.GetItemById(id):null;
            var watched=media is not null && _history.IsLocallyWatched(Guid.Parse(userId),media
#if UNITED_ENGINE_DEVELOPMENT
                ,requireComplete:observation is not null
#endif
                );
#if UNITED_ENGINE_DEVELOPMENT
            if(watchedForReplay is not null)
            {
                watchedForReplay.Add(id,watched);
                observation!.RecordWatchedDecision(id,MisioFlixWatchHistoryService.ObserveResumeIdentity(media),watched);
            }
#endif
            return watched;
        });
        // Apply after local round candidates have replaced native entries.
        // A local NextUp can supersede an obsolete native resume; filtering it
        // earlier would incorrectly resurrect the old position.
        if (actualOnly) result.RemoveAll(x => x.next_up || x.position_ticks <= 0);
        if (result.Count == 0
#if UNITED_ENGINE_DEVELOPMENT
            &&observation is null
#endif
            ) return new ResumeResponse(new List<ResumeItem>(), new List<ResumeItem>());
        HashSet<string> hidden;
        Dictionary<string, RemovedResume> removed;
        await HiddenGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // Both documents form one user-specific visibility snapshot. Read in
            // parallel under the same gate; no cached preferences or stale positions.
#if UNITED_ENGINE_DEVELOPMENT
            if(observation is not null)
            {
                // Missing is distinguished from inaccessible or malformed.
                // Both files are read under the same owner gate used by writes.

                var hiddenRaw=await ReadStrictResumeVisibilityDocumentAsync(_hiddenResumePath,cancel).ConfigureAwait(false);
                var removedRaw=await ReadStrictResumeVisibilityDocumentAsync(_removedResumePath,cancel).ConfigureAwait(false);
                var snapshot=global::MisioFlix.United.Development.ResumeVisibilityInput.Parse(Guid.Parse(userId),hiddenRaw,removedRaw)
                    ??throw new IOException("Invalid United resume visibility source");
                if(!observation.Visibility(Guid.Parse(userId),snapshot))throw new IOException("Incomplete United resume visibility observation");
                hidden=snapshot.Hidden.Select(id=>id.ToString("N")).ToHashSet(StringComparer.OrdinalIgnoreCase);
                removed=snapshot.Removed.ToDictionary(x=>x.Key.ToString("N"),x=>new RemovedResume(x.Value.ResumeId.ToString("N"),x.Value.RemovedAtUtc),StringComparer.OrdinalIgnoreCase);
            }
            else
#endif
            {
                var hiddenRead = ReadHiddenForUserAsync(userId, cancel, gateHeld: true);
                var removedRead = ReadRemovedForUserAsync(userId, cancel, gateHeld: true);
                await Task.WhenAll(hiddenRead, removedRead).ConfigureAwait(false);
                hidden = await hiddenRead.ConfigureAwait(false);
                removed = await removedRead.ConfigureAwait(false);
            }
        }
        finally { HiddenGate.Release(); }
        // A removed series stays out even when other unfinished episodes exist.
        // A genuinely NEW playback later than the removal date can re-add it.
        static string NormalizedId(string value) => Guid.TryParse(value, out var parsed)
            ? parsed.ToString("N") : value;
        var hiddenKeys = new HashSet<string>(hidden.Select(NormalizedId), StringComparer.OrdinalIgnoreCase);
        result = result.Where(x => includeRemoved || !removed.TryGetValue(NormalizedId(x.catalog_id), out var state)
            || (DateTimeOffset.TryParse(x.last_played, out var latest)
                && latest.ToUniversalTime() > state.removedAtUtc)).ToList();
        var response=new ResumeResponse(result.Where(x => !hiddenKeys.Contains(NormalizedId(x.catalog_id))).ToList(),
            result.Where(x => hiddenKeys.Contains(NormalizedId(x.catalog_id))).ToList());
#if UNITED_ENGINE_DEVELOPMENT
        if(observation is not null&&!observation.VerifyReplay(Guid.Parse(userId),watchedForReplay!,JsonSerializer.SerializeToElement(response),cancel))
            throw new InvalidOperationException("United independent resume replay differs");
#endif
        return response;
    }

#if UNITED_ENGINE_DEVELOPMENT
    private static async Task<string?> ReadStrictResumeVisibilityDocumentAsync(string path,CancellationToken cancel)
    {
        try
        {
            using var stream=File.OpenRead(path);
            if(stream.Length>128L*1024*1024)throw new IOException("United resume visibility budget exceeded");
            using var reader=new StreamReader(stream);
            return await reader.ReadToEndAsync(cancel).ConfigureAwait(false);
        }
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
    }
    // Read the two owner documents once more after all profile builds.
    // No source lock or filesystem I/O inside the SQLite staging writer.
    private async Task<Dictionary<Guid,global::MisioFlix.United.Development.ResumeVisibilityEvidence>> RecheckUnitedResumeVisibilityAsync(
        Guid server,IReadOnlyCollection<Guid> profiles,CancellationToken cancel)
    {
        await HiddenGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var hidden=await ReadStrictResumeVisibilityDocumentAsync(_hiddenResumePath,cancel).ConfigureAwait(false);
            var removed=await ReadStrictResumeVisibilityDocumentAsync(_removedResumePath,cancel).ConfigureAwait(false);
            var result=new Dictionary<Guid,global::MisioFlix.United.Development.ResumeVisibilityEvidence>();
            foreach(var profile in profiles)
            {
                cancel.ThrowIfCancellationRequested();
                var input=global::MisioFlix.United.Development.ResumeVisibilityInput.Parse(profile,hidden,removed)
                    ??throw new IOException("Invalid United resume visibility source during final recheck");
                result.Add(profile,global::MisioFlix.United.Development.ResumeVisibilityEvidence.Capture(new(server,profile),input));
            }
            return result;
        }
        finally{HiddenGate.Release();}
    }
#endif

    public async Task HideResumeForAuthenticatedUserAsync(HttpRequest caller, Guid catalogId,
        bool hide, CancellationToken cancel)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        // Verify the exact target through Jellyfin's user-scoped API, without a
        // costly full catalogue scan on every dismissal or restoration.
        using (var result = await GetJsonAsync(origin,
            $"Items?UserId={Uri.EscapeDataString(userId)}&Ids={catalogId:N}&Limit=1",
            auth, cancel).ConfigureAwait(false))
        {
            var found = Get(result.RootElement, "Items");
            if (found.ValueKind != JsonValueKind.Array ||
                !found.EnumerateArray().Any(x =>
                    Text(Get(x, "Id")).Equals(catalogId.ToString("N"), StringComparison.OrdinalIgnoreCase)))
                throw new UnauthorizedAccessException("Item is not accessible to this user");
        }
        await HiddenGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var all = await ReadHiddenDocumentAsync(cancel).ConfigureAwait(false);
            if (!all.TryGetValue(userId, out var ids))
                all[userId] = ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var changed = hide ? ids.Add(catalogId.ToString()) : ids.Remove(catalogId.ToString());
            if (!changed) return;
            var folder = Path.GetDirectoryName(_hiddenResumePath)!;
            Directory.CreateDirectory(folder);
            var temp = _hiddenResumePath + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(all), cancel).ConfigureAwait(false);
#if UNITED_ENGINE_DEVELOPMENT
                MisioFlixUnitedChanges.ExternalPrivateChanged(Guid.Parse(userId));
#endif
                File.Move(temp, _hiddenResumePath, overwrite: true);
#if UNITED_ENGINE_DEVELOPMENT
                MisioFlixUnitedChanges.ExternalPrivateChanged(Guid.Parse(userId));
#endif
                UnitedSourceClock.TouchProfile(Guid.Parse(userId),catalogId);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        finally { HiddenGate.Release(); }
    }

    // Remove from the logged-in user's CONTINUE WATCHING, not from the media library.
    // Preserve resume position, played status and history. Per-user exclusion only.
    public async Task RemoveResumeForAuthenticatedUserAsync(HttpRequest caller, Guid catalogId,
        Guid resumeId, CancellationToken cancel)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        using var verified = await GetJsonAsync(origin,
            $"Items?UserId={Uri.EscapeDataString(userId)}&Ids={resumeId:N}&EnableUserData=true&Limit=1",
            auth, cancel).ConfigureAwait(false);
        var allowed = Get(verified.RootElement, "Items");
        if (allowed.ValueKind != JsonValueKind.Array)
            throw new UnauthorizedAccessException("No authorized media item");
        var item = allowed.EnumerateArray().FirstOrDefault();
        if (item.ValueKind != JsonValueKind.Object ||
            !Guid.TryParse(Text(Get(item, "Id")), out var realId) || realId != resumeId)
            throw new UnauthorizedAccessException("Item not accessible");
        var kind = Text(Get(item, "Type"));
        var validParent = Guid.TryParse(Text(Get(item, "SeriesId")), out var seriesGuid) && seriesGuid == catalogId;
        if (!validParent && kind == "Episode")
        {
            var local = _library.GetItemById(resumeId);
            validParent = local?.GetType().GetProperty("SeriesId")?.GetValue(local) is Guid parent
                && parent == catalogId;
        }
        if (!(kind == "Movie" && catalogId == resumeId) && !(kind == "Episode" && validParent))
            throw new UnauthorizedAccessException("Resume target does not match the requested title");

        // A shelf dismissal is visibility only; keep Jellyfin and MisioFlix positions.
        await HiddenGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var removed = await ReadRemovedDocumentAsync(cancel).ConfigureAwait(false);
            if (!removed.TryGetValue(userId, out var userRemoved))
                removed[userId] = userRemoved = new Dictionary<string, RemovedResume>(StringComparer.OrdinalIgnoreCase);
            userRemoved[catalogId.ToString("N")] = new RemovedResume(resumeId.ToString(), DateTimeOffset.UtcNow);
            var dir = Path.GetDirectoryName(_removedResumePath)!;
            Directory.CreateDirectory(dir);
            var temp = _removedResumePath + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(removed), cancel).ConfigureAwait(false);
#if UNITED_ENGINE_DEVELOPMENT
                MisioFlixUnitedChanges.ExternalPrivateChanged(Guid.Parse(userId));
#endif
                File.Move(temp, _removedResumePath, overwrite:true);
#if UNITED_ENGINE_DEVELOPMENT
                MisioFlixUnitedChanges.ExternalPrivateChanged(Guid.Parse(userId));
#endif
                UnitedSourceClock.TouchProfile(Guid.Parse(userId),catalogId);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            var hidden = await ReadHiddenDocumentAsync(cancel).ConfigureAwait(false);
            if (hidden.TryGetValue(userId, out var hiddenIds) && hiddenIds.Remove(catalogId.ToString()))
            {
                var tmp = _hiddenResumePath + ".tmp";
                try
                {
                    await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(hidden), cancel).ConfigureAwait(false);
#if UNITED_ENGINE_DEVELOPMENT
                    MisioFlixUnitedChanges.ExternalPrivateChanged(Guid.Parse(userId));
#endif
                    File.Move(tmp, _hiddenResumePath, overwrite:true);
#if UNITED_ENGINE_DEVELOPMENT
                    MisioFlixUnitedChanges.ExternalPrivateChanged(Guid.Parse(userId));
#endif
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
        }
        finally { HiddenGate.Release(); }
    }

    public sealed record RemovedResume(string resumeId, DateTimeOffset removedAtUtc);

    private async Task<Dictionary<string, RemovedResume>> ReadRemovedForUserAsync(string userId,
        CancellationToken cancel, bool gateHeld = false)
    {
        if (!gateHeld) await HiddenGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var doc = await ReadRemovedDocumentAsync(cancel).ConfigureAwait(false);
            return doc.TryGetValue(userId, out var items) ? items
                : new Dictionary<string, RemovedResume>(StringComparer.OrdinalIgnoreCase);
        }
        finally { if (!gateHeld) HiddenGate.Release(); }
    }

    private async Task<Dictionary<string, Dictionary<string, RemovedResume>>> ReadRemovedDocumentAsync(
        CancellationToken cancel)
    {
        if (!File.Exists(_removedResumePath))
            return new Dictionary<string, Dictionary<string, RemovedResume>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var json = await File.ReadAllTextAsync(_removedResumePath, cancel).ConfigureAwait(false);
            return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, RemovedResume>>>(json)
                ?? new Dictionary<string, Dictionary<string, RemovedResume>>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException) { return new(StringComparer.OrdinalIgnoreCase); }
        catch (IOException) { return new(StringComparer.OrdinalIgnoreCase); }
    }

    private async Task<HashSet<string>> ReadHiddenForUserAsync(string userId, CancellationToken cancel, bool gateHeld = false)
    {
        if (!gateHeld) await HiddenGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var doc = await ReadHiddenDocumentAsync(cancel).ConfigureAwait(false);
            return doc.TryGetValue(userId, out var ids) ? ids : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        finally { if (!gateHeld) HiddenGate.Release(); }
    }

    private async Task<Dictionary<string, HashSet<string>>> ReadHiddenDocumentAsync(CancellationToken cancel)
    {
        if (!File.Exists(_hiddenResumePath)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            var json = await File.ReadAllTextAsync(_hiddenResumePath, cancel).ConfigureAwait(false);
            return JsonSerializer.Deserialize<Dictionary<string, HashSet<string>>>(json)
                ?? new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException) { return new(StringComparer.OrdinalIgnoreCase); }
        catch (IOException) { return new(StringComparer.OrdinalIgnoreCase); }
    }

    private async Task ReadResumePages(string route, Uri origin, string auth, string userId,
        List<ResumeItem> result, HashSet<string> byCatalog, CancellationToken cancel)
    {
        const int batchSize = 200;
        for (var offset = 0; offset < 3000; offset += batchSize)
        {
            // Recursive is required when retrieving resumed episodes from nested
            // television/Anime folders. Return per-user watch state in the DTO.
            var path = $"{route}?UserId={Uri.EscapeDataString(userId)}&MediaTypes=Video" +
                       $"&Recursive=true&IncludeItemTypes=Movie,Episode" +
                       $"&StartIndex={offset}&Limit={batchSize}&EnableUserData=true";
            using var doc = await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false);
            var items = Get(doc.RootElement, "Items");
            if (items.ValueKind != JsonValueKind.Array) break;
            var received = 0;
            foreach (var item in items.EnumerateArray())
            {
                received++;
                var entry = ToResumeItem(item, isNextUp: false);
                if (entry is not null && byCatalog.Add(entry.catalog_id)) result.Add(entry);
            }
            if (received < batchSize) break;
        }
    }

    private ResumeItem? ToResumeItem(JsonElement item, bool isNextUp)
    {
        var id = Text(Get(item, "Id"));
        if (!Guid.TryParse(id, out _)) return null;
        var type = Text(Get(item, "Type"));
        var catalogId = type == "Movie" ? id : type == "Episode" ? Text(Get(item, "SeriesId")) : "";
        if (type == "Episode" && !Guid.TryParse(catalogId, out _))
        {
            // A minority of server versions omit SeriesId from an Episode DTO.
            // Resolve the already-authorized episode via Jellyfin's local item
            // index (without searching by the anime title or traversing NFO).
            var local = _library.GetItemById(Guid.Parse(id));
            var property = local?.GetType().GetProperty("SeriesId");
            if (property?.GetValue(local) is Guid seriesId && seriesId != Guid.Empty)
                catalogId = seriesId.ToString("N");
        }
        if (!Guid.TryParse(catalogId, out _)) return null;
        var data = Get(item, "UserData");
        var percentage = Number(Get(data, "PlayedPercentage"));
        if (percentage <= 0)
        {
            var duration = Number(Get(item, "RunTimeTicks"));
            var pos = Number(Get(data, "PlaybackPositionTicks"));
            if (duration > 0) percentage = 100.0 * pos / duration;
        }
        // Resume has a real saved position even if Jellyfin omitted RunTimeTicks.
        if (percentage <= 0 && Number(Get(data, "PlaybackPositionTicks")) > 0)
            percentage = 1;
        if (!isNextUp && (percentage <= 0 || percentage >= 100)) return null;
        return new ResumeItem
        {
            id = id,
            catalog_id = catalogId,
            progress_percent = Math.Round(Math.Clamp(percentage, 0, 100), 1),
            season = PositiveInt(Get(item, "ParentIndexNumber")),
            episode = PositiveInt(Get(item, "IndexNumber")),
            next_up = isNextUp,
            resume_type = type,
            position_ticks = (long)Number(Get(data, "PlaybackPositionTicks")),
            last_played = Text(Get(data, "LastPlayedDate"))
        };
    }

    public async Task<string> GetAuthenticatedUserIdAsync(HttpRequest caller,CancellationToken cancel)
    {
        var (_,_,userId)=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
        return userId;
    }

    // One authorized media item, not a scan of every anime in the user's library.
    // Jellyfin returns compact (N) GUIDs from Items, while ASP.NET binds the same
    // values to canonical (D) Guids. Always compare the parsed value, not strings.
    private static bool SameGuid(string? value, Guid id) =>
        Guid.TryParse(value, out var parsed) && parsed == id;

    public async Task<int> AuthorizedMalIdAsync(HttpRequest caller, Guid catalogId,
        Guid? seasonId, CancellationToken cancel)
        => (await AuthorizedMalTargetAsync(caller, catalogId, seasonId, cancel).ConfigureAwait(false)).MalId;

    internal async Task<(string UserId, int MalId)> AuthorizedMalTargetAsync(HttpRequest caller, Guid catalogId,
        Guid? seasonId, CancellationToken cancel)
    {
        if (catalogId == Guid.Empty || seasonId == Guid.Empty)
            throw new ArgumentException("Nieprawidłowy identyfikator anime/sezonu");
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var itemId = seasonId ?? catalogId;
        // Request the selected item and, for a season, its claimed parent in one
        // user-authorized query. No catalogue read and no second season request.
        var ids = seasonId.HasValue ? $"{itemId:N},{catalogId:N}" : $"{itemId:N}";
        var route = $"Items?UserId={Uri.EscapeDataString(userId)}&Ids={ids}&Recursive=true&Limit=2" +
            "&IncludeItemTypes=Series,Season,Movie&CollapseBoxSetItems=false&EnableImages=false&EnableUserData=false";
        using var result = await GetJsonAsync(origin, route, auth, cancel).ConfigureAwait(false);
        var items = Get(result.RootElement, "Items");
        if (items.ValueKind != JsonValueKind.Array)
            throw new UnauthorizedAccessException("Nie znaleziono pozycji użytkownika");
        var found = items.EnumerateArray().FirstOrDefault(row => SameGuid(Text(Get(row, "Id")), itemId));
        if (found.ValueKind != JsonValueKind.Object)
            throw new UnauthorizedAccessException("Pozycja nie jest dostępna dla użytkownika");
        var type = Text(Get(found, "Type"));
        var local = _library.GetItemById(itemId);
        if (seasonId.HasValue)
        {
            if (type != "Season" || local is not MediaBrowser.Controller.Entities.TV.Season season || season.SeriesId != catalogId ||
                !items.EnumerateArray().Any(row => SameGuid(Text(Get(row, "Id")), catalogId) && Text(Get(row, "Type")) == "Series"))
                throw new UnauthorizedAccessException("Sezon nie należy do dostępnej serii");
        }
        else if (type != "Series" && type != "Movie")
            throw new ArgumentException("Wybrana pozycja nie jest anime");
        var animeSource = local is null ? string.Empty : AnimeSourceForItem(_library, local);
        if (animeSource.Length == 0)
            throw new UnauthorizedAccessException("Pozycja jest poza biblioteką anime");
        var malId = ReadNfo(local!.Path, type, requireMalId: true)?.MalId;
        if (malId is > 0) return (userId, malId.Value);
        throw new ArgumentException(seasonId.HasValue
            ? "Brak MAL ID w season.nfo tego sezonu"
            : "Brak MAL ID w NFO tej produkcji");
    }

    // Follow the configured library role (the same classification as catalog/search).
    // Anime never gets a Jellyfin score, even without an NFO or MAL identifier.
    private async Task<(Uri origin, string auth, string userId, bool eligible, double? rating)> PersonalRatingTargetAsync(
        HttpRequest caller, Guid itemId, CancellationToken cancel)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        using var items = await GetJsonAsync(origin,
            $"Items?UserId={Uri.EscapeDataString(userId)}&Ids={itemId:N}&Recursive=true&IncludeItemTypes=Movie,Series,Season,Episode&CollapseBoxSetItems=false&EnableUserData=true&Limit=1",
            auth, cancel).ConfigureAwait(false);
        var rows = Get(items.RootElement, "Items");
        var found = rows.ValueKind == JsonValueKind.Array ? rows.EnumerateArray().FirstOrDefault(item =>
            Guid.TryParse(Text(Get(item, "Id")), out var id) && id == itemId &&
            (Text(Get(item, "Type")) is "Movie" or "Series" or "Season" or "Episode")) : default;
        if (found.ValueKind != JsonValueKind.Object)
            throw new UnauthorizedAccessException("Media not accessible");
        var local = _library.GetItemById(itemId);
        if (local is null) throw new UnauthorizedAccessException("Media not accessible");
        var eligible = AnimeSourceForItem(_library, local).Length == 0;
        return (origin, auth, userId, eligible, PersonalRating(found));
    }

    public async Task<(bool eligible, double? rating)> ReadPersonalRatingAsync(HttpRequest caller, Guid itemId, CancellationToken cancel)
    {
        var target = await PersonalRatingTargetAsync(caller, itemId, cancel).ConfigureAwait(false);
        return (target.eligible, target.eligible ? target.rating : null);
    }

    /// <summary>Update the authenticated user's local score, never the MAL score.</summary>
    public async Task<double?> SetPersonalRatingAsync(HttpRequest caller, Guid itemId, double? score, CancellationToken cancel)
    {
        if (!score.HasValue || !double.IsFinite(score.Value) || score.Value < 1 || score.Value > 10 ||
            Math.Truncate(score.Value) != score.Value)
            throw new ArgumentOutOfRangeException(nameof(score), "Ocena: 1–10, liczba całkowita");
        var (origin, auth, userId, eligible, _) = await PersonalRatingTargetAsync(caller, itemId, cancel).ConfigureAwait(false);
        if (!eligible) throw new UnauthorizedAccessException("Ocena tej pozycji należy do MAL");
        var route = $"UserItems/{itemId:N}/UserData?userId={Uri.EscapeDataString(userId)}";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, route));
        request.Headers.TryAddWithoutValidation("Authorization", auth);
        // UpdateUserItemDataDto accepts a partial update. Sending Rating alone avoids
        // overwriting play state, favorites or dates with a stale snapshot.
        request.Content = new System.Net.Http.StringContent(JsonSerializer.Serialize(new { Rating = score.Value }),
            System.Text.Encoding.UTF8, "application/json");
        using var response = await _client.SendAsync(request, cancel).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw new UnauthorizedAccessException("Jellyfin denied rating update");
        response.EnsureSuccessStatusCode();
        // Never tell the browser a score was saved until Jellyfin reads it back.
        using var saved = await GetJsonAsync(origin, route, auth, cancel).ConfigureAwait(false);
        var actual = Get(saved.RootElement, "Rating");
        if (actual.ValueKind != JsonValueKind.Number || Number(actual) != score.Value)
            throw new HttpRequestException("Jellyfin did not confirm the personal rating");
        _history.RecordStatisticRating(Guid.Parse(userId),itemId,(int)score.Value,false);
        return score.Value;
    }

    internal async Task<List<SeasonInfo>> ReadSeasonsAsync(HttpRequest caller, Guid seriesId, CancellationToken cancel, CatalogItem? authorizedSeries = null)
    {
        // The details controller passes the item just read in this authenticated request.
        // Independent callers must still perform a targeted authorized lookup.
        var series = authorizedSeries is not null && SameGuid(authorizedSeries.id, seriesId) && authorizedSeries.type == "Series"
            ? authorizedSeries
            : (await ReadForAuthenticatedUserAsync(caller, cancel, targetItem:seriesId).ConfigureAwait(false)).items.FirstOrDefault(x => SameGuid(x.id, seriesId) && x.type == "Series");
        if (series is null) throw new UnauthorizedAccessException("Series not accessible");
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        using var doc = await GetJsonAsync(origin,
            $"Shows/{seriesId}/Seasons?UserId={Uri.EscapeDataString(userId)}&EnableUserData=true", auth, cancel)
            .ConfigureAwait(false);
        var array = Get(doc.RootElement,"Items");
        var list = new List<SeasonInfo>();
        if (array.ValueKind != JsonValueKind.Array) return list;
        foreach (var it in array.EnumerateArray())
        {
            var id = Text(Get(it,"Id"));
            if (!Guid.TryParse(id,out var guid)) continue;
            var season = _library.GetItemById(guid);
            // Season metadata and identity come from the season scope, not the series scope.
            var nfo = series.anime ? ReadSeasonNfo(season?.Path) : null;
            list.Add(new SeasonInfo(id,Text(Get(it,"Name")),(int?)PositiveInt(Get(it,"IndexNumber")),
                PersonalRating(it),nfo?.MalId,WatchStatus(it)));
        }
        return list;
    }

    /// <summary>
    /// Returns episodes that Jellyfin itself authorizes for the current user.
    /// For anime, do not take episode titles or descriptions from Jellyfin:
    /// the interface displays only structural season/episode numbers.
    /// </summary>
    public async Task<List<EpisodeInfo>> ReadEpisodesAsync(HttpRequest caller, Guid seriesId, bool anime, CancellationToken cancel)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        const int pageSize = 200;
        const int maxEpisodes = 4000;
        var list = new List<EpisodeInfo>();
        for (var start = 0; start < maxEpisodes; start += pageSize)
        {
            using var doc = await GetJsonAsync(origin,
                $"Shows/{seriesId}/Episodes?UserId={Uri.EscapeDataString(userId)}" +
                $"&IsMissing=false&EnableUserData=true&StartIndex={start}&Limit={pageSize}",
                auth, cancel).ConfigureAwait(false);
            var items = Get(doc.RootElement, "Items");
            if (items.ValueKind != JsonValueKind.Array) break;
            var received = 0;
            foreach (var item in items.EnumerateArray())
            {
                received++;
                var id = Text(Get(item, "Id"));
                if (!Guid.TryParse(id, out _)) continue;
                var season = Get(item, "ParentIndexNumber");
                var episode = Get(item, "IndexNumber");
                var seasonNo = season.ValueKind == JsonValueKind.Number && season.TryGetInt32(out var sn) ? sn : (int?)null;
                var episodeNo = episode.ValueKind == JsonValueKind.Number && episode.TryGetInt32(out var en) ? en : (int?)null;
                list.Add(new EpisodeInfo(id, anime ? "" : Text(Get(item, "Name")), seasonNo, episodeNo,
                    Get(Get(item, "UserData"), "Played").ValueKind == JsonValueKind.True));
            }
            if (received < pageSize) break;
        }
        return list;
    }

    private static LocalNfo? ReadSeasonNfo(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return ReadNfo(path,"Season");
    }

    private async Task<(Uri origin, string auth, string userId)> AuthenticatedUserAsync(HttpRequest caller, CancellationToken cancel, Action<JsonElement>? captureUser = null)
    {
        var auth = caller.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(auth)) throw new UnauthorizedAccessException("Missing Jellyfin Authorization header");
        var url = Plugin.Instance?.Configuration.JellyfinLoopbackUrl
            ?? throw new InvalidOperationException("Missing Jellyfin loopback URL");
        var origin = new Uri(url.TrimEnd('/') + "/", UriKind.Absolute);
        if (origin.Scheme != Uri.UriSchemeHttp ||
            (origin.Host != "localhost" && origin.Host != "127.0.0.1" && origin.Host != "::1"))
            throw new InvalidOperationException("JellyfinLoopbackUrl must be HTTP loopback");
        using var me = await GetJsonAsync(origin, "Users/Me", auth, cancel).ConfigureAwait(false);
        var userId = Text(Get(me.RootElement, "Id"));
        if (!Guid.TryParse(userId, out _)) throw new UnauthorizedAccessException("Invalid Jellyfin user");
        captureUser?.Invoke(me.RootElement); // Request-local only; the document is disposed on return.
        return (origin, auth, userId);
    }

    private async Task<JsonDocument> GetJsonAsync(Uri origin, string path, string authorization, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, path));
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new UnauthorizedAccessException("Jellyfin denied the request");
        }
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(body, cancellationToken: cancel).ConfigureAwait(false);
    }

    // A saved map is authoritative. The library ID remains stable across renames;
    // Jellyfin-provided paths are stored in each mapping and can be refreshed by admin.
    // Resolve by the longest matching root, so nested roots never override a
    // more specific classification. No file or NFO is accessed during lookup.
    private static string ManagedLibraryRoleFromPath(string? mediaPath)
    {
        var config = Plugin.Instance?.Configuration;
        if (config?.LibraryPathsConfigured != true || string.IsNullOrWhiteSpace(mediaPath))
            return string.Empty;
        // Saved Jellyfin roots are the actual library locations, independent of
        // manually overridden/old MisioFlix paths. Match the most specific root;
        // on equal roots prefer the real Jellyfin location over a custom alias.
        var bestLength = -1;
        var bestLive = false;
        var roles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in config.LibraryPaths ?? new())
        {
            void Consider(string? path, bool live)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                try
                {
                    var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                    if (!IsBelowRoot(mediaPath, fullRoot) || fullRoot.Length < bestLength ||
                        (fullRoot.Length == bestLength && bestLive && !live)) return;
                    if (fullRoot.Length > bestLength || (live && !bestLive))
                    {
                        bestLength = fullRoot.Length;
                        bestLive = live;
                        roles.Clear();
                    }
                    roles.Add(NormalizeLibraryRole(entry.Role));
                }
                catch (ArgumentException) { /* Ignore invalid administrator paths. */ }
            }
            foreach (var path in entry.JellyfinPaths ?? new()) Consider(path, true);
            foreach (var path in entry.Paths ?? new()) Consider(path, false);
        }
        // Conflicting equal roots must not silently route a title to a provider.
        if (roles.Contains("other"))
            return roles.All(role => role == "other") ? "other" : string.Empty;
        if (roles.Contains("anime_both") || (roles.Contains("anime_pl") && roles.Contains("anime_eng")))
            return "anime_both";
        return roles.Count == 1 ? roles.First() : string.Empty;
    }

    // Catalog/search/proposals use the SAME stable Jellyfin library IDs as Home.
    // An administrator may rename/move a root while the saved path is stale.
    // Never infer audio from the path here; the language index does that separately.
    private static IEnumerable<string> CollectionLibraryIds(ILibraryManager library, BaseItem item)
        => UnitedSourceTrace.Current?.PhysicalMemberships.GetValueOrDefault(item.Id) ?? library.GetCollectionFolders(item).Select(folder => folder.Id.ToString("N"));

    // All item-level callers use the same Jellyfin membership as catalog/search.
    // Call only with an already authorized local item (or a native playback event).
    private static string AnimeSourceForItem(ILibraryManager library, BaseItem item)
        => AnimeSourceForLibraryMembership(CollectionLibraryIds(library, item), item.Path);

    // Compatibility with old saved library roles; no external provider is used.
    private static string NormalizeLibraryRole(string? role) => role == "simkl" ? "other" : role ?? string.Empty;

    private static string ManagedLibraryRoleForMembership(IEnumerable<string> libraryIds)
    {
        var config = Plugin.Instance?.Configuration;
        if (config?.LibraryPathsConfigured != true) return string.Empty;
        var ids = libraryIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roles = (config.LibraryPaths ?? new())
            .Where(mapping => Guid.TryParse(mapping.LibraryId, out var id) && ids.Contains(id.ToString("N")))
            .Select(mapping => NormalizeLibraryRole(mapping.Role))
            .ToHashSet(StringComparer.Ordinal);
        // If a title belongs to both anime and ordinary libraries, prefer the anime classification.
        if (roles.Contains("anime_both") || (roles.Contains("anime_pl") && roles.Contains("anime_eng")))
            return "anime_both";
        if (roles.Contains("anime_pl")) return "anime_pl";
        if (roles.Contains("anime_eng")) return "anime_eng";
        if (roles.Contains("other")) return "other";
        return string.Empty;
    }

    private static string AnimeSourceForLibraryMembership(IEnumerable<string> libraryIds, string? mediaPath)
    {
        var role = ManagedLibraryRoleForMembership(libraryIds);
        // A known library assignment wins over an obsolete or overlapping path.
        return role switch
        {
            "anime_pl" => "lektor",
            "anime_eng" => "original",
            "anime_both" => "both",
            "other" => string.Empty,
            _ => AnimeSource(mediaPath)
        };
    }

    // Both PL+ENG archives are eligible for either anime search audio mode.
    // For legacy installations, retain the historic two physical anime roots.
    private static string AnimeSource(string? mediaPath)
    {
        var config = Plugin.Instance?.Configuration;
        if (config?.LibraryPathsConfigured == true)
        {
            return ManagedLibraryRoleFromPath(mediaPath) switch
            {
                "anime_pl" => "lektor",
                "anime_eng" => "original",
                "anime_both" => "both",
                _ => string.Empty
            };
        }
        if (!string.IsNullOrWhiteSpace(config?.AnimeRoot) &&
            IsBelowRoot(mediaPath, Path.GetFullPath(config.AnimeRoot))) return "lektor";
        if (!string.IsNullOrWhiteSpace(config?.AnimeOriginalRoot) &&
            IsBelowRoot(mediaPath, Path.GetFullPath(config.AnimeOriginalRoot))) return "original";
        return string.Empty;
    }

    private static bool IsBelowRoot(string? mediaPath, string root)
    {
        if (string.IsNullOrWhiteSpace(mediaPath)) return false;
        try
        {
            var normalized = Path.GetFullPath(mediaPath);
            var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return normalized.Equals(root, StringComparison.Ordinal) ||
                   normalized.StartsWith(prefix, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private static List<string> NfoCandidates(string? itemPath, string type)
    {
        if (string.IsNullOrWhiteSpace(itemPath)) return new List<string>();
        var folder = Directory.Exists(itemPath) ? itemPath : Path.GetDirectoryName(itemPath);
        if (string.IsNullOrWhiteSpace(folder)) return new List<string>();
        var candidates = new List<string>();
        if (type == "Series") { candidates.Add(Path.Combine(folder, "tvshow.nfo")); candidates.Add(Path.Combine(folder, "season.nfo")); }
        else if (type == "Season") { candidates.Add(Path.Combine(folder, "season.nfo")); candidates.Add(Path.Combine(folder, "tvshow.nfo")); }
        else
        {
            candidates.Add(Path.Combine(folder, "movie.nfo"));
            candidates.Add(Path.ChangeExtension(itemPath, ".nfo"));
        }
        return candidates;
    }

    // Compact reads share the canonical parser and its exact candidate order.
    // Never use compact records for details, playback, ratings or release dates.
    private LocalNfo? ReadCompactNfo(Guid item, string? path, string type, long generation, bool copyGenres = true)
        => ReadNfo(path, type, copyGenres: copyGenres, technicalIndex: _technicalNfoIndex, technicalGeneration: generation, technicalItem: item);

    private static LocalNfo? ReadNfo(string? itemPath, string type, bool requireMalId = false, bool copyGenres = true,
        TechnicalNfoIndex? technicalIndex = null, long technicalGeneration = -1, Guid technicalItem = default)
    {
        var trace=UnitedSourceTrace.Current;
        if(trace is null||technicalIndex is not null)return ReadNfoCore(itemPath,type,requireMalId,copyGenres,technicalIndex,technicalGeneration,technicalItem);
        var key=(itemPath??string.Empty,type,requireMalId);
        if(!trace.Nfos.TryGetValue(key,out var value))
        {
            if(requireMalId&&trace.Nfos.TryGetValue((key.Item1,type,false),out var ordinary)&&ordinary?.MalId is >0)value=ordinary;
            else value=ReadNfoCore(itemPath,type,requireMalId,false,null,-1,default);
            trace.Nfos[key]=value;
        }
        return copyGenres&&value is not null?value with {Genres=new List<string>(value.Genres)}:value;
    }
    private static LocalNfo? ReadNfoCore(string? itemPath, string type, bool requireMalId, bool copyGenres,
        TechnicalNfoIndex? technicalIndex, long technicalGeneration, Guid technicalItem)
    {
        if(!string.IsNullOrWhiteSpace(itemPath))UnitedSourceTrace.Current?.Track(itemPath);
        var candidates = NfoCandidates(itemPath, type);
        foreach(var candidate in candidates)UnitedSourceTrace.Current?.Track(candidate);
        foreach (var file in candidates)
        {
            // A fallback metadata file cannot supply the MAL identity of another scope.
            // Root tvshow.nfo and season.nfo are independent even if both IDs are equal.
            var identityFile = type switch
            {
                "Series" => string.Equals(Path.GetFileName(file), "tvshow.nfo", StringComparison.OrdinalIgnoreCase),
                "Season" => string.Equals(Path.GetFileName(file), "season.nfo", StringComparison.OrdinalIgnoreCase),
                _ => true
            };
            if (requireMalId && !identityFile) continue;
            LocalNfo ScopeIdentity(LocalNfo value) => identityFile ? value : value with { MalId = null };
            byte[]? observedBytes=null;
            bool strict=false;
#if UNITED_ENGINE_DEVELOPMENT
            if(UnitedSourceTrace.Current?.NfoObservation is { } observation)
            {
                strict=true;
                observedBytes=observation.Read(file);
                if(observedBytes is null)continue;
            }
#endif
            if (!strict&&!File.Exists(file)) continue;
            try
            {
                var info = new FileInfo(file);
                if (info.Length > 3_000_000)
                {
                    if(strict)throw new IOException("United NFO content budget exceeded");
                    continue;
                }
                // File.Exists + FileInfo check stay in place on EVERY read.
                // An edited NFO invalidates the parsed value by length/time.
                // Failures are NEVER cached; a temporarily locked NFO is retried.
                var stamp = info.LastWriteTimeUtc;
                var length = info.Length;
                var created = info.CreationTimeUtc;
                void RememberCompact(LocalNfo value)
                {
                    if (technicalIndex is null || technicalGeneration < 0) return;
                    technicalIndex.Remember(technicalGeneration, technicalItem, file, length, stamp, created,
                        () => new TechnicalNfoIndex.Entry(length, stamp, created, value.OriginalTitle, value.DisplayTitle,
                            value.Year, value.Genres.ToArray(), value.MalId));
                }
                if (!strict&&ParsedNfoCache.TryGetValue(file, out var cached) &&
                    cached.Length == length && cached.ModifiedUtc == stamp && cached.CreatedUtc == created)
                {
                    RememberCompact(cached.Parsed);
                    if (requireMalId && !cached.Parsed.MalId.HasValue) continue;
                    return ScopeIdentity(copyGenres ? cached.Parsed with { Genres = new List<string>(cached.Parsed.Genres) } : cached.Parsed);
                }
                if (!strict&&technicalIndex is not null && technicalGeneration >= 0 &&
                    technicalIndex.TryRead(technicalGeneration, technicalItem, file, info, out var compact) && compact is not null)
                {
                    if (requireMalId && !compact.MalId.HasValue) continue;
                    return ScopeIdentity(new LocalNfo(compact.OriginalTitle, compact.DisplayTitle, compact.Year, "", "", new List<string>(compact.Genres),
                        null, compact.MalId, null, false, null, ""));
                }
                var xmlSettings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 3_000_000,
                    IgnoreComments = true
                };
                using var observedStream=observedBytes is null?null:new MemoryStream(observedBytes,writable:false);
                using var xmlReader=observedStream is null?XmlReader.Create(file,xmlSettings):XmlReader.Create(observedStream,xmlSettings);
                var doc = XDocument.Load(xmlReader);
                var nfo = doc.Root;
                if (nfo is null)
                {
                    if(strict)throw new XmlException("United NFO root missing");
                    continue;
                }
                string V(string name) => nfo.Element(name)?.Value.Trim() ?? string.Empty;
                var tags = nfo.Elements("tag").Select(e => e.Value.Trim()).ToArray();
                var kind = tags.FirstOrDefault(t => t.StartsWith("Typ:", StringComparison.OrdinalIgnoreCase));
                var (airYear, airSeason) = ReadNfoAirSeason(nfo);
                var parsed = new LocalNfo(
                    V("originaltitle"),
                    V("title"),
                    V("year"),
                    V("plot"),
                    kind is null ? string.Empty : kind[4..].Trim(),
                    nfo.Elements("genre").Select(e => e.Value.Trim())
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    ParseNfoRating(nfo),
                    int.TryParse(nfo.Elements("uniqueid").FirstOrDefault(e =>
                        string.Equals((string?)e.Attribute("type"), "mal", StringComparison.OrdinalIgnoreCase))?.Value,
                        NumberStyles.None, CultureInfo.InvariantCulture, out var malId) && malId > 0 ? malId : null,
                    int.TryParse(V("seasonnumber"), NumberStyles.None, CultureInfo.InvariantCulture, out var seasonOrdinal)
                        && seasonOrdinal > 0 ? seasonOrdinal : null,
                    tags.Any(t=>string.Equals(t,"Anime",StringComparison.OrdinalIgnoreCase)) ||
                    (nfo.Element("anime") is { } animeFlag &&
                        !new[]{"false","0","no","nie"}.Contains(animeFlag.Value.Trim(),StringComparer.OrdinalIgnoreCase)),
                    airYear, airSeason);
                // Strict preparation consumes exactly the verified bytes;
                // do not populate timestamp-only caches from this read.
                // Do not cache data if the file was rewritten while parsing.
                if(!strict)try
                {
                    var after = new FileInfo(file);
                    if (after.Length == length && after.LastWriteTimeUtc == stamp && after.CreationTimeUtc == created)
                    {
                        if (ParsedNfoCache.Count > 8192) ParsedNfoCache.Clear();
                        ParsedNfoCache[file] = new NfoCacheEntry(stamp, length,
                            parsed with { Genres = new List<string>(parsed.Genres) }, V("seasonnumber") == "1", created);
                        RememberCompact(parsed);
                    }
                }
                catch (IOException) { /* File changed/deleted after a valid read: still return parsed data. */ }
                if (requireMalId && !parsed.MalId.HasValue) continue;
                return ScopeIdentity(parsed);
            }
            catch (XmlException) { if(strict)throw;UnitedSourceTrace.Current?.Invalidate(); /* Invalid NFO: no guessing */ }
            catch (IOException) { if(strict)throw;UnitedSourceTrace.Current?.Invalidate(); /* File in use: retry next request */ }
            catch (UnauthorizedAccessException) { if(strict)throw;UnitedSourceTrace.Current?.Invalidate(); /* No access to NFO */ }
        }
        return null;
    }

    // Broadcast season is a calendar season, not Jellyfin's season ordinal.
    // NFO dates can be partial (YYYY-MM); a year alone never implies winter.
    private static (int? Year, string Season) ReadNfoAirSeason(XElement nfo)
    {
        static int? Year(string? raw) => int.TryParse(raw?.Trim(), NumberStyles.None,
            CultureInfo.InvariantCulture, out var y) && y is >= 1 and <= 9999 ? y : null;
        static string Season(string? raw) => raw?.Trim().ToLowerInvariant() switch
        {
            "winter" or "zima" => "winter", "spring" or "wiosna" => "spring",
            "summer" or "lato" => "summer", "fall" or "autumn" or "jesień" or "jesien" => "autumn", _ => ""
        };
        var explicitNode = nfo.Element("start_season") ?? nfo.Element("startseason");
        var explicitYear = Year(explicitNode?.Element("year")?.Value);
        var explicitSeason = Season(explicitNode?.Element("season")?.Value ??
            (explicitNode?.HasElements == false ? explicitNode.Value : null));
        if (explicitSeason.Length == 0) explicitSeason = Season(nfo.Element("season")?.Value);
        // KumaSearch NFO uses tags such as <tag>Lato 2017</tag>.
        foreach (var tag in nfo.Elements("tag"))
        {
            var parts = tag.Value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) continue;
            var named = Season(parts[0]);
            var taggedYear = Year(parts[1]);
            if (named.Length == 0 || !taggedYear.HasValue) continue;
            if (explicitSeason.Length == 0) explicitSeason = named;
            explicitYear ??= taggedYear;
            break;
        }
        var nfoYear = Year(nfo.Element("year")?.Value);
        int? dateYear = null;
        string dateSeason = "";
        foreach (var tag in new[] { "premiered", "aired", "releasedate", "startdate", "start_date" })
        {
            (dateYear, dateSeason) = ParseAirDate(nfo.Element(tag)?.Value);
            if (dateSeason.Length > 0) break;
        }
        return (explicitYear ?? dateYear ?? nfoYear, explicitSeason.Length > 0 ? explicitSeason : dateSeason);
    }

    private static (int? Year, string Season) ParseAirDate(string? value)
    {
        var raw = value?.Trim();
        if (string.IsNullOrEmpty(raw)) return (null, "");
        if (raw.Length == 7) raw += "-01";
        if (!DateTime.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date)) return (null, "");
        return (date.Year, date.Month switch { <= 3 => "winter", <= 6 => "spring", <= 9 => "summer", _ => "autumn" });
    }

    public async Task ResetPerformanceCachesAsync(HttpRequest caller, CancellationToken cancel, bool full = true)
    {
        var (_, _, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var uid = Guid.Parse(userId);
        var gate = WatchlistImportGates.GetOrAdd(uid, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // Derived caches only. Do not delete the language index, MAL archive,
            // playback history, preferences, watchlist, credentials or media files.
            if (full) { _technicalNfoIndex.Clear(); /* Preserve the pre-United startup catalogue for rollback. */ }
            else _technicalNfoIndex.DropMemory();
            ParsedNfoCache.Clear();
            WatchlistMalMappingIndex.Clear();
            // Re-evaluate the ordinary import on next read, only for this caller.
            WatchlistImports.TryRemove(uid, out _);
            await LanguageFlagsGate.WaitAsync(cancel).ConfigureAwait(false);
            try { _languageFlagsLoaded = false; }
            finally { LanguageFlagsGate.Release(); }
        }
        finally { gate.Release(); }
        if (full) await ClearUnitedSnapshotsAsync(cancel).ConfigureAwait(false);
        else DropUnitedMemory();
    }

    public async Task<object> ReadDiagnosticStorageAsync(HttpRequest caller, CancellationToken cancel)
    {
        var (_, _, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var uid = Guid.Parse(userId);
        var history = _history.ReadPlaybackRoots(uid);
        var watchlist = _history.ReadWatchlist(uid);
        return new { historyRoots = history.Count, watchlistEntries = watchlist.Count };
    }

    public async Task<object> ReadReadyWatchlistAsync(HttpRequest caller, CancellationToken cancel)
    {
        var (_, _, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var uid = Guid.Parse(userId);
        var gate = WatchlistImportGates.GetOrAdd(uid, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, cancel).ConfigureAwait(false)) return new { ready = false };
        try
        {
            var linked = _mal.LinkedMalAccountId(userId);
            var archive = _malArchive.ReadWatchStatuses(userId, watchlistOnly: true);
            var account = archive?.MalUserId ?? linked;
            if (account <= 0 && _mal.LinkedMalAccountId(userId) == linked) return new { ready = true, items = _history.ReadWatchlist(uid) };
            if (account <= 0) return new { ready = false };
            var observations = _history.ReadWatchlistObservations(uid, account, archive?.ReadStartedAtUtc ?? DateTimeOffset.MinValue);
            var input = WatchlistInput(archive, observations);
            if (!WatchlistImports.TryGetValue(uid, out var previous) || previous.Account != account || previous.Input != input.Signature ||
                DateTimeOffset.UtcNow - previous.Checked >= TimeSpan.FromHours(24) || _mal.LinkedMalAccountId(userId) != linked)
                return new { ready = false };
            // IDs are private saved list entries; card hydration freshly authorizes media.
            return new { ready = true, items = _history.ReadWatchlist(uid) };
        }
        finally { gate.Release(); }
    }

    public async Task<Dictionary<Guid,DateTimeOffset>> ReadWatchlistAsync(HttpRequest caller,CancellationToken cancel)
    {
        var (_,_,userId)=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
        var uid=Guid.Parse(userId);
        try { await ImportMalWatchlistAsync(caller,userId,uid,cancel).ConfigureAwait(false); }
        catch(Exception ex) when(ex is HttpRequestException or IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) {
            // Offline MAL or temporary catalog failure must not hide local plans.
        }
        // Own stored IDs only. Card hydration rechecks the caller's current library access.
        return _history.ReadWatchlist(uid);
    }
    // Called only with a confirmed response for the authenticated MAL account.
    public void ObserveMalWatchlistStatus(string userId,int account,int malId,string status)
    {
        if(account<=0||_mal.LinkedMalAccountId(userId)!=account)return;
        _history.ObserveWatchlistStatus(Guid.Parse(userId),account,malId,status);
    }
    private static string WatchlistSignature<T>(T value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static (Dictionary<int,string> Statuses, Dictionary<int,DateTimeOffset> Dates, string Signature) WatchlistInput(
        MisioFlixMalArchiveService.ArchivedWatchStatuses? archive,
        Dictionary<int,MisioFlixWatchHistoryService.WatchlistObservation> observations)
    {
        var statuses=archive is null?new Dictionary<int,string>():new Dictionary<int,string>(archive.Entries);
        var dates=archive is null?new Dictionary<int,DateTimeOffset>():new Dictionary<int,DateTimeOffset>(archive.PlanDates);
        foreach(var (id,observation) in observations) {
            // A confirmed edit supersedes older observations of THIS entry only.
            if(!UnitedMalDependencies.AcceptObservation(id,observation.At,archive?.EntryConfirmedAt))continue;
            statuses[id]=observation.Status;
            if(observation.Status=="plan_to_watch"&&!dates.ContainsKey(id))dates[id]=observation.At;
        }
        // Missing IDs are authoritative only with a complete archive. The export
        // timestamp itself is not a watchlist change; effective observations are.
        return (statuses,dates,WatchlistSignature(new { Complete=archive?.Complete==true,
            Statuses=statuses.OrderBy(x=>x.Key), Dates=dates.OrderBy(x=>x.Key), LegacyDates=archive?.PlanDates.OrderBy(x=>x.Key) }));
    }
    private sealed record UnitedPlanImport(Dictionary<Guid,DateTimeOffset?> Candidates,HashSet<Guid> Reconciled,HashSet<Guid> LegacyNonPlan,Dictionary<Guid,DateTimeOffset> LegacyPlanDates);
    private static UnitedPlanImport BuildMalPlanImport(Dictionary<Guid,HashSet<int>> mapped,MisioFlixMalArchiveService.ArchivedWatchStatuses? archive,
        Dictionary<int,string> statuses,Dictionary<int,DateTimeOffset> dates,HashSet<int> plans)
    {
        var candidates=new Dictionary<Guid,DateTimeOffset?>();
        var reconciled=new HashSet<Guid>();var legacyNonPlan=new HashSet<Guid>();var legacyPlanDates=new Dictionary<Guid,DateTimeOffset>();
        foreach(var (root,ids) in mapped) {
            if(archive?.Complete==true||ids.All(statuses.ContainsKey))reconciled.Add(root);
            if(archive is not null) {
                var oldDates=ids.Where(archive.PlanDates.ContainsKey).Select(mid=>archive.PlanDates[mid]).ToArray();
                if(oldDates.Length>0)legacyPlanDates[root]=oldDates.Max();
            }
            foreach(var mid in ids.Where(plans.Contains)) {
                DateTimeOffset? date=dates.TryGetValue(mid,out var timestamp)?timestamp:null;
                if(!candidates.TryGetValue(root,out var old)||date.HasValue&&(!old.HasValue||date.Value>old.Value))candidates[root]=date;
            }
            if(reconciled.Contains(root)&&!candidates.ContainsKey(root)&&ids.Any(mid=>statuses.TryGetValue(mid,out var status)&&
                status is "watching" or "completed" or "on_hold" or "dropped" or "not_in_list"))legacyNonPlan.Add(root);
        }
        return new(candidates,reconciled,legacyNonPlan,legacyPlanDates);
    }
    private sealed class WatchlistImportBusyException : Exception { }
    private async Task ImportMalWatchlistAsync(HttpRequest caller,string userId,Guid uid,CancellationToken cancel, CatalogResponse? freshLightCatalog = null, UnitedCapture? united = null)
    {
        var gate=WatchlistImportGates.GetOrAdd(uid,_=>new SemaphoreSlim(1,1));
        // A combined read already traversed the catalog. Never wait behind a
        // different import and then consume an ageing permission snapshot.
        if (freshLightCatalog is not null)
        {
            if (!await gate.WaitAsync(0, cancel).ConfigureAwait(false))
                throw new WatchlistImportBusyException();
        }
        else await gate.WaitAsync(cancel).ConfigureAwait(false);
        try {
            var linked=_mal.LinkedMalAccountId(userId);
            var archiveMeasure = MisioFlixDiagnostics.Begin("watchlistArchive");
            var archiveStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var archive=united is null ? _malArchive.ReadWatchStatuses(userId, watchlistOnly: true) : united.Archive(_malArchive,userId);
            if (archiveMeasure is long archiveGeneration)
                MisioFlixDiagnostics.Complete("watchlistArchive", archiveGeneration, System.Diagnostics.Stopwatch.GetElapsedTime(archiveStarted).TotalMilliseconds, false);
            var account=archive?.MalUserId??linked;
            if(account<=0)return;
            var observations=_history.ReadWatchlistObservations(uid,account,archive?.ReadStartedAtUtc??DateTimeOffset.MinValue);
            if(archive is null&&observations.Count==0)return;
            var input=WatchlistInput(archive, observations);
            WatchlistImports.TryGetValue(uid,out var previous);
            // An unchanged remote export is not a new import. A fresh catalog, if
            // supplied, must still be examined: newly mapped media can match old plans.
            if(freshLightCatalog is null && previous is not null && previous.Account==account&&
                previous.Input==input.Signature&&DateTimeOffset.UtcNow-previous.Checked<TimeSpan.FromHours(24))return;
            var statuses=input.Statuses;var dates=input.Dates;
            var plans=statuses.Where(x=>x.Value=="plan_to_watch").Select(x=>x.Key).ToHashSet();
            if (archiveMeasure is long planGeneration)
                MisioFlixDiagnostics.CountWork(planGeneration, ("watchlistPlans", plans.Count), ("watchlistNoPlanImports", plans.Count == 0 ? 1 : 0));
            // No candidates and no relevant existing entries means no import can change anything.
            // Never skip legacy entries or entries imported by this MAL account.
            if (plans.Count == 0 && !_history.NeedsWatchlistReconciliation(uid, account)) {
                if(_mal.LinkedMalAccountId(userId)==linked) WatchlistImports[uid]=new(account,input.Signature,"empty",DateTimeOffset.UtcNow);
                return;
            }
            // Reconcile even when the last plan disappears. The lightweight authorized
            // catalog reads NFO only, not episodes or external MAL endpoints.
            var mappingMeasure = MisioFlixDiagnostics.Begin("watchlistMapping");
            var mappingStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            // An empty remote plan set only needs to reconcile existing local roots.
            // Capture a snapshot; concurrent additions remain untouched if not reconciled.
            var reconciliationRoots = plans.Count == 0 ? _history.WatchlistReconciliationRoots(uid, account) : null;
            if (reconciliationRoots?.Count == 0) return;
            var catalog = freshLightCatalog is null
                ? (plans.Count == 0
                    ? await ReadForAuthenticatedUserAsync(caller,cancel,light:true,watchlistMapping:true,watchlistRoots:reconciliationRoots).ConfigureAwait(false)
                    : await ReadForAuthenticatedUserAsync(caller, cancel, light: true, watchlistMapping: true,
                        watchlistPlanIds: plans, watchlistRelevantRoots: _history.WatchlistReconciliationRoots(uid, account)).ConfigureAwait(false))
                : new CatalogResponse(WatchlistMalMappingIndex.ProjectFreshLightCatalog(freshLightCatalog.items, reconciliationRoots),
                    new GenreSets(Array.Empty<string>(), Array.Empty<string>()), freshLightCatalog.languageRevision);
            if (freshLightCatalog is not null && mappingMeasure is long sharedGeneration)
                MisioFlixDiagnostics.CountWork(sharedGeneration, ("watchlistSharedCatalog", 1));
            if (mappingMeasure is long mappingGeneration)
                MisioFlixDiagnostics.Complete("watchlistMapping", mappingGeneration, System.Diagnostics.Stopwatch.GetElapsedTime(mappingStarted).TotalMilliseconds, false);
            // The complete projection must be identical to reuse a map. The
            // comparison is AFTER the fresh user-scoped traversal, including NFO checks.
            var mappingIndexStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            Dictionary<Guid,HashSet<int>>? savedMap = null;
            var reusedMapping = reconciliationRoots is null && WatchlistMalMappingIndex.TryRead(uid, catalog.items, out savedMap);
            var deltaMapping = !reusedMapping && reconciliationRoots is null && WatchlistMalMappingIndex.TryUpdate(uid, catalog.items, out savedMap);
            Dictionary<Guid,HashSet<int>> mapped;
            if (reusedMapping || deltaMapping) mapped = savedMap!;
            else {
                var roots=catalog.items.Where(x=>x.anime&&(x.type is "Movie" or "Series"))
                    .Select(x=>Guid.TryParse(x.id,out var id)?id:Guid.Empty).Where(x=>x!=Guid.Empty).ToHashSet();
                mapped=new Dictionary<Guid,HashSet<int>>();
                foreach(var item in catalog.items) {
                    if(!item.anime||item.mal_id is not int mid)continue;
                    if(item.type is not ("Movie" or "Series" or "Season"))continue;
                    if(!Guid.TryParse(item.type=="Season"?item.parent_series_id:item.id,out var root)||!roots.Contains(root))continue;
                    if(!mapped.TryGetValue(root,out var ids))mapped[root]=ids=new();
                    ids.Add(mid);
                }
                if (reconciliationRoots is null) WatchlistMalMappingIndex.Store(uid, catalog.items, mapped);
            }
            if (deltaMapping) WatchlistMalMappingIndex.Store(uid, catalog.items, mapped);
            var indexOperation = reusedMapping ? "watchlistIndexReuse" : deltaMapping ? "watchlistIndexDelta" : "watchlistIndexBuild";
            if (MisioFlixDiagnostics.Begin(indexOperation) is long indexGeneration)
                MisioFlixDiagnostics.Complete(indexOperation, indexGeneration, System.Diagnostics.Stopwatch.GetElapsedTime(mappingIndexStarted).TotalMilliseconds, false);
            var (candidates,reconciled,legacyNonPlan,legacyPlanDates)=BuildMalPlanImport(mapped,archive,statuses,dates,plans);
            if (mappingMeasure is long countGeneration)
                MisioFlixDiagnostics.CountWork(countGeneration, ("watchlistMapScans", 1), ("watchlistReconcileRoots", reconciliationRoots?.Count ?? 0),
                    ("watchlistMappedRoots", mapped.Count), ("watchlistCandidates", candidates.Count), ("watchlistEmptyCandidates", candidates.Count == 0 ? 1 : 0));
            if(_mal.LinkedMalAccountId(userId)!=linked)return;
            // Only the inputs that the history transaction actually consumes matter.
            // Include removals and legacy provenance; never suppress a changed mapping.
            var resultSignature=WatchlistSignature(new {
                Candidates=candidates.OrderBy(x=>x.Key), Reconciled=reconciled.OrderBy(x=>x),
                LegacyNonPlan=legacyNonPlan.OrderBy(x=>x), LegacyPlanDates=legacyPlanDates.OrderBy(x=>x.Key) });
            if(previous is null || previous.Account!=account || previous.Result!=resultSignature)
                _history.ImportWatchlist(uid,candidates,account,reconciled,legacyNonPlan,legacyPlanDates);
            WatchlistImports[uid]=new(account,input.Signature,resultSignature,DateTimeOffset.UtcNow);
        }finally{gate.Release();}
    }
    public async Task<(bool planned, string mal, DateTimeOffset? plannedAt)> SetWatchlistAsync(HttpRequest caller,Guid id,bool add,CancellationToken cancel)
    {
        var target=await PersonalRatingTargetAsync(caller,id,cancel).ConfigureAwait(false);
        if(_library.GetItemById(id) is not (MediaBrowser.Controller.Entities.Movies.Movie or MediaBrowser.Controller.Entities.TV.Series))
            throw new ArgumentException("Lista dotyczy całej produkcji");
        // Strictly local: no MAL lookup, status update, refresh or export.
        var user=Guid.Parse(target.userId);var planned=_history.SetWatchlist(user,id,add,manual:true);
        return (planned,"local",planned&&_history.ReadWatchlist(user).TryGetValue(id,out var at)?at:null);
    }

    private static double? ParseNfoRating(XElement nfo)
    {
        // Anime descriptive ratings are NFO-only; never fall back to Jellyfin.
        var raw = nfo.Element("rating")?.Value
            ?? nfo.Element("ratings")?.Elements("rating").Select(x => x.Element("value")?.Value)
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var rating)
            && rating >= 0 && rating <= 10) return Math.Round(rating, 1);
        return null;
    }

    private static int? PositiveInt(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var value) && value > 0)
            return value;
        return null;
    }

    private static int? NonnegativeInt(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n >= 0 ? n : null;

    private static double? PersonalRating(JsonElement item)
        => PositiveRating(Get(Get(item, "UserData"), "Rating"));

    private static double? PositiveRating(JsonElement item)
    {
        var rating = Number(item);
        return rating > 0 && rating <= 10 ? Math.Round(rating, 1) : null;
    }

    private static string WatchStatus(JsonElement item)
    {
        var data = Get(item, "UserData");
        if (data.ValueKind != JsonValueKind.Object) return "unknown";
        if (Number(Get(data, "PlaybackPositionTicks")) > 0) return "started";
        var total = PositiveInt(Get(item, "RecursiveItemCount")) ??
            (Text(Get(item, "Type")) == "Season" ? PositiveInt(Get(item, "ChildCount")) : null);
        var unplayed = Get(data, "UnplayedItemCount");
        if (total.HasValue && unplayed.ValueKind == JsonValueKind.Number)
        {
            var count = Number(unplayed);
            if (count >= 0 && count <= total.Value)
            {
                if (count == 0) return "watched";
                if (count < total.Value) return "started";
                var percentage = Number(Get(data, "PlayedPercentage"));
                return percentage > 0 && percentage < 100 ? "started" : "unwatched";
            }
        }
        if (Get(data, "Played").ValueKind == JsonValueKind.True) return "watched";
        if (Number(Get(data, "PlayedPercentage")) is > 0 and < 100) return "started";
        return Get(data, "Played").ValueKind == JsonValueKind.False || unplayed.ValueKind == JsonValueKind.Number
            ? "unwatched" : "unknown";
    }

    private static bool HasPrimaryImage(JsonElement item)
    {
        var tags = Get(item, "ImageTags");
        return !string.IsNullOrWhiteSpace(Text(Get(tags, "Primary")));
    }

    private static double Progress(JsonElement item)
    {
        var position = Number(Get(Get(item, "UserData"), "PlaybackPositionTicks"));
        var duration = Number(Get(item, "RunTimeTicks"));
        return duration <= 0 ? 0 : Math.Round(Math.Clamp(100 * position / duration, 0, 100), 1);
    }

    private static double Number(JsonElement value)
    {
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : 0;
    }

    private static JsonElement Get(JsonElement value, string key)
    {
        if (value.ValueKind != JsonValueKind.Object) return default;
        if (value.TryGetProperty(key, out var result)) return result;
        var camel = char.ToLowerInvariant(key[0]) + key[1..];
        return value.TryGetProperty(camel, out result) ? result : default;
    }

    private static string Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Number => value.ToString(),
        _ => string.Empty
    };

    private static string NormalizeCatalogGuid(JsonElement primary, JsonElement fallback)
    {
        var raw = Text(primary);
        if (!Guid.TryParse(raw, out var id) || id == Guid.Empty)
        {
            raw = Text(fallback);
            if (!Guid.TryParse(raw, out id) || id == Guid.Empty) return string.Empty;
        }
        return id.ToString("N");
    }

    private static List<string> Strings(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) return new List<string>();
        return value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString() ?? string.Empty).Where(x => x.Length > 0).ToList();
    }

    private sealed record NfoCacheEntry(DateTime ModifiedUtc, long Length, LocalNfo Parsed, bool IsExactFirstSeason, DateTime CreatedUtc);
    private sealed record LocalNfo(string OriginalTitle, string DisplayTitle, string Year, string Plot, string Kind, List<string> Genres, double? Rating, int? MalId, int? SeasonNumber, bool AnimeTag, int? AirYear, string AirSeason);
}

public sealed record GenreSets(string[] anime, string[] media);
public sealed record CatalogResponse(List<CatalogItem> items, GenreSets genres, string languageRevision = "0")
{
    // Internal authenticated scope, never returned as part of the JSON protocol.
    [System.Text.Json.Serialization.JsonIgnore]
    internal Dictionary<Guid,DateTimeOffset>? StartupWatchlist { get; init; }
}

public sealed class CatalogItem
{
    internal CatalogItem CopyForFacts() => (CatalogItem)MemberwiseClone();
    public string id { get; set; } = string.Empty;
    // Same stable CollectionFolder GUIDs as /Library/VirtualFolders and User /Views.
    public List<string> library_ids { get; set; } = new();
    public bool anime { get; set; }
    // Cached, verified Polish AUDIO availability; null means unknown.
    // Subtitles alone do not count as audio. Never inferred from a folder name here.
    public bool? pl_audio { get; set; }
    // From the identical durable PL/EN language-flags index; unknown != false.
    public bool? pl_subtitles { get; set; }
    public bool? en_subtitles { get; set; }
    public bool? other_audio { get; set; }
    public bool? other_subtitles { get; set; }
    // "lektor" = animelektor (PL); "original" = anime (original audio / EN subs).
    public string anime_source { get; set; } = string.Empty;
    public string type { get; set; } = string.Empty;
    public string title { get; set; } = string.Empty;
    // Parent relationship is an actual Jellyfin SeriesId/ParentId GUID, not a name match.
    public string parent_series_id { get; set; } = string.Empty;
    // NFO title and originaltitle; helps find a series by any linked season/Special.
    public List<string> search_titles { get; set; } = new();
    public string year { get; set; } = string.Empty;
    public int? air_year { get; set; }
    public string air_season { get; set; } = string.Empty;
    public string plot { get; set; } = string.Empty;
    public string kind { get; set; } = string.Empty;
    public List<string> genres { get; set; } = new();
    public bool has_image { get; set; }
    public string date_added { get; set; } = string.Empty;
    public double progress_percent { get; set; }
    // Actual season.nfo <seasonnumber>; absent/invalid is null (never fabricated).
    public int? season_number { get; set; }
    public int? season_count { get; set; }
    public int? episode_count { get; set; }
    public double? rating { get; set; }
    public bool rating_known { get; set; }
    public double? community_rating { get; set; }
    public double? duration_minutes { get; set; }
    public bool? favorite { get; set; }
    public string last_played { get; set; } = string.Empty;
    public int? remaining { get; set; }
    public int? completed_count { get; set; }
    public int? cycle { get; set; }
    public int? mal_id { get; set; }
    public string watch_status { get; set; } = "unwatched";
}

public sealed record ResumeResponse(List<ResumeItem> items, List<ResumeItem> hidden);
public sealed class ResumeItem
{
    public string id { get; set; } = string.Empty;
    public string catalog_id { get; set; } = string.Empty;
    public double progress_percent { get; set; }
    public int? season { get; set; }
    public int? episode { get; set; }
    public bool next_up { get; set; }
    public long position_ticks { get; set; }
    public string resume_type { get; set; } = string.Empty;
    public string last_played { get; set; } = string.Empty;
}

public sealed record SeasonInfo(string id, string name, int? number, double? rating, int? mal_id, string watch_status);

public sealed record EpisodeInfo(string id, string title, int? season, int? number, bool watched);

/// <summary>Exactly the fields needed by decorative badges on existing Jellyfin cards.</summary>
public sealed record LanguageFlagInfo(string id, string? pl, string? en, bool partial, bool? other_audio = null, bool? other_subtitles = null);
public sealed record LanguageFlagIndexStatus(int indexed, DateTimeOffset? updatedUtc);
public sealed record LanguageFlagBatch(List<LanguageFlagInfo> items, string revision);

public sealed class OverlayInfo
{
    public string type { get; set; } = string.Empty;
    public string id { get; set; } = string.Empty;
    public bool anime { get; set; }
    public string year { get; set; } = string.Empty;
    public string format { get; set; } = string.Empty;
    public List<string> genres { get; set; } = new();
    public string description { get; set; } = string.Empty;
    public bool hasPrimary { get; set; }
    public int? seasons { get; set; }
    public int? episodes { get; set; }
    // Read-only poster decoration for anime; for MAL only.
    public string? malSeriesId { get; set; }
    public int? malSeasonNumber { get; set; }
    public double? userRating { get; set; }
    public long positionTicks { get; set; }
    public string watchStatus { get; set; } = string.Empty;
    public int? malId { get; set; }
    public int? memberCollectionCount { get; set; }
    public string? memberCollectionName { get; set; }
}

// Personal home rows; every instance is derived from an allowed user-scoped Jellyfin item.
public sealed record HistoryIndexRow(string id,string type,string watchStatus,int count,int round,bool malPending,string? malStatus,
    DateTimeOffset? lastPlayed,string[] libraryIds,string name,bool anime);
public sealed record HomeLibrary(string id, string name, string category, string href, string catalogRevision = "", string animeRole = "", bool catalogSync = true, bool startupCatalog = true);
public sealed record HomeShelfResponse(string libraryId, string libraryName, string mode,
    int startIndex, bool hasMore, List<HomeTile> items, int? nextStartIndex = null);
public sealed class HomeTile
{
    public string id { get; set; } = string.Empty;
    public string serverId { get; set; } = string.Empty;
    public string type { get; set; } = string.Empty;
    public bool anime { get; set; }
    public string title { get; set; } = string.Empty;
    public string year { get; set; } = string.Empty;
    public string format { get; set; } = string.Empty;
    public string description { get; set; } = string.Empty;
    public List<string> genres { get; set; } = new();
    public bool hasPrimary { get; set; }
    public int? seasons { get; set; }
    public int? episodes { get; set; }
    public int? collectionCount { get; set; }
    public int? memberCollectionCount { get; set; }
    public string? memberCollectionName { get; set; }
    public double? userRating { get; set; }
    public long positionTicks { get; set; }
    public string watchStatus { get; set; } = string.Empty;
    public int? malId { get; set; }
}
public sealed record HomeResumeTile(HomeTile item, string resumeId, double progress,
    int? season, int? episode, bool nextUp, long positionTicks, string resumeType);
public sealed record HomeResumeResponse(List<HomeResumeTile> items, List<HomeResumeTile> hidden);

public sealed record RecommendationFrameInput(bool anime, int? malId, string watchStatus,
    bool resuming, string? localState=null);

public sealed record LocalWatchInfo(string id, string type, string watchStatus, int count=0, int round=0, long positionTicks=0, bool malPending=false, string? malStatus=null, string? nextItem=null, long nextPosition=0, string? rootId=null);
