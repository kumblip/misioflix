using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Warm access and private snapshot reads carry only the fields needed for
    // verification. Fewer loopback round trips, without retaining permission results.
    private const int WarmCatalogPageSize = 800;
    private static string StartupScope(Uri origin, string user) => origin.AbsoluteUri + "|" + Guid.Parse(user).ToString("N");
    private static string StartupViews(IEnumerable<HomeLibrary> views) => JsonSerializer.Serialize(views.OrderBy(x => x.id)
        .Select(x => new { x.id, x.category, x.catalogRevision, x.animeRole }));
    private static GenreSets StartupGenres(IEnumerable<StartupCatalogRow> rows) => new(
        rows.Where(x => x.anime).SelectMany(x => x.genres).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToArray(),
        rows.Where(x => !x.anime).SelectMany(x => x.genres).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToArray());

    // Read only from already-authorized Jellyfin rows and the existing per-user
    // history aggregate. No remote MAL request, no episode traversal, no writes
    // to the canonical history. Unknown native state is not "unwatched".
    private static StartupPersonalState ReadStartupNative(JsonElement item, bool anime)
    {
        var native = Get(item, "UserData");
        var known = native.ValueKind == JsonValueKind.Object;
        var position = Get(native, "PlaybackPositionTicks");
        long? ticks = position.ValueKind == JsonValueKind.Number && position.TryGetInt64(out var value) && value >= 0 ? value : null;
        var favorite = Get(native, "IsFavorite");
        return new StartupPersonalState(known, anime ? null : PersonalRating(item), WatchStatus(item),
            NonnegativeInt(Get(native, "PlayCount")), ticks, Text(Get(native, "LastPlayedDate")),
            favorite.ValueKind == JsonValueKind.True ? true : favorite.ValueKind == JsonValueKind.False ? false : null,
            null, null, null, null, null, null);
    }

    private StartupCatalogRow[] AttachStartupHistory(Guid user, StartupCatalogRow[] rows)
    {
        // Season links are supplied by the fresh authenticated traversal; a
        // missing link is unknown, not an instruction to guess another root.
        var itemRoots = new Dictionary<Guid,Guid>();
        foreach (var row in rows)
        {
            if (!Guid.TryParse(row.id,out var id)) continue;
            if (row.type != "Season") itemRoots.TryAdd(id,id);
            else if (Guid.TryParse(row.parent_series_id,out var root)) itemRoots.TryAdd(id,root);
        }
        var summaries = _history.ReadStartupSummaries(user,itemRoots);
        // Both callers supply a new request-owned array. Avoid copying it and
        // allocating an additional catalog row when its summary is unchanged.
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.personal is not { } personal || !Guid.TryParse(row.id,out var id) || !summaries.TryGetValue(id,out var summary)) continue;
            var updated = personal with { localState = summary.State, completedCount = summary.Count, round = summary.Round,
                hasLocalActivity = summary.HasLocalActivity, malPending = summary.MalPending, malStatus = summary.MalStatus };
            if (updated != personal) rows[i] = row with { personal = updated };
        }
        return rows;
    }

    // The existing durable, account-keyed archive is the MAL startup store.
    // Do not call MAL here and do not classify missing entries from a partial archive.
    private object StartupMal(string userId, int knownAccount = 0, Dictionary<int,string>? known = null)
    {
        var account = _mal.LinkedMalAccountId(userId);
        var archive = account > 0 ? _malArchive.ReadWatchStatuses(userId) : null;
        if (archive is null || !archive.Complete || archive.MalUserId != account || _mal.LinkedMalAccountId(userId) != account)
            return new { account, complete = false };
        var entries = archive.Entries.ToDictionary(x => x.Key, x => {
            archive.Progress.TryGetValue(x.Key, out var progress);
            // Home only: raw account-specific MAL rewatch count, if present.
            int? rewatches = archive.RewatchCounts.TryGetValue(x.Key,out var count) ? count : null;
            return new MalEntry(x.Key, x.Value, archive.Scores.GetValueOrDefault(x.Key), progress?.Episodes, rewatches, progress?.Rewatching);
        });
        var versions = StartupCatalogStore.Versions(entries.Values, entry => entry.mal_id);
        var full = known is null || knownAccount != account;
        var changed = entries.Where(x => full || !known!.TryGetValue(x.Key,out var hash) || hash != versions[x.Key]).ToDictionary(x => x.Key, x => x.Value);
        var removed = full ? Array.Empty<int>() : known!.Keys.Where(x => !entries.ContainsKey(x)).ToArray();
        return new { account, complete = true, full, asOf = archive.ReadStartedAtUtc, count = entries.Count, entries = changed,
            versions = changed.Keys.ToDictionary(x => x, x => versions[x]), removed };
    }

    public async Task<object> ReadStartupMalAsync(HttpRequest caller, CancellationToken cancel)
    {
        var (_, _, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        return StartupMal(userId);
    }

    private object StartupCatalogPacket(string userId, StartupCatalogRow[] rows, GenreSets genres, string languageRevision,
        Dictionary<Guid,DateTimeOffset>? watchlist, bool snapshot, Dictionary<string,string>? known, int knownMalAccount, Dictionary<int,string>? knownMal,
        bool personalIncluded = true)
    {
        var profile = Guid.Parse(userId).ToString("N");
        var versions = StartupCatalogStore.Versions(rows);
        var mal = StartupMal(userId, knownMalAccount, knownMal);
        if (known is null) return new { profile, items = rows, genres, languageRevision, watchlist, versions, snapshot, personalIncluded, mal };
        var changed = rows.Where(row => !known.TryGetValue(row.id, out var hash) || hash != versions[row.id]).ToArray();
        var removed = known.Keys.Where(id => !versions.ContainsKey(id)).ToArray();
        return new { profile, unchanged = changed.Length == 0 && removed.Length == 0, count = rows.Length, changed, removed,
            versions = changed.ToDictionary(row => row.id, row => versions[row.id]), genres, languageRevision, watchlist, snapshot, personalIncluded, mal };
    }

    // A view-bound, fresh access check without NFO, history, fingerprints,
    // MAL HTTP or UserData aggregation. The caller cannot supply a grant.
    // A missing requested ID fails closed; the ordinary sync is the fallback.
    public async Task<object> ReadCachedCatalogAccessAsync(HttpRequest caller, Guid? libraryId, Guid[] ids, Dictionary<Guid,string>? types, Dictionary<Guid,Guid>? parents, CancellationToken cancel)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var libraries = await GetHomeLibrariesAsync(origin, auth, userId, cancel).ConfigureAwait(false);
        if (libraryId.HasValue && !libraries.Any(x => Guid.TryParse(x.id, out var view) && view == libraryId.Value && (x.category is "anime" or "movies" or "series" or "mixed")))
            throw new UnauthorizedAccessException("Requested library is not accessible");
        var known = ids.ToHashSet(); var remaining = ids.ToHashSet(); var seen = new HashSet<Guid>(); var roots = new HashSet<Guid>(); var seasons = new Dictionary<Guid,Guid>();
        var revision = _languageIndex.Revision;
        var start = 0; var newRoots = false;
        var accessMeasure = MisioFlixDiagnostics.Begin("startupAccessQuery");
        var accessQueryMs = 0d; var accessPages = 0L;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var path = $"Items?UserId={Uri.EscapeDataString(userId)}" +
                (libraryId.HasValue ? $"&ParentId={libraryId.Value:N}&Recursive=true&IncludeItemTypes=Movie,Series" : "&Recursive=true&IncludeItemTypes=Movie,Series,Season") +
                "&CollapseBoxSetItems=false&Fields=ParentId&EnableUserData=false&EnableImages=false&EnableTotalRecordCount=false&SortBy=SortName&SortOrder=Ascending" +
                $"&StartIndex={start}&Limit={WarmCatalogPageSize}";
            var pageStarted = accessMeasure.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            using var doc = await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false);
            if (accessMeasure.HasValue) { accessPages++; accessQueryMs += System.Diagnostics.Stopwatch.GetElapsedTime(pageStarted).TotalMilliseconds; }
            var items = Get(doc.RootElement, "Items");
            if (items.ValueKind != JsonValueKind.Array) throw new HttpRequestException("Invalid authorized access page");
            var count = items.GetArrayLength(); if (count == 0) break;
            var before = seen.Count;
            foreach (var item in items.EnumerateArray())
            {
                if (!Guid.TryParse(Text(Get(item,"Id")),out var id) || !seen.Add(id)) continue;
                var type = Text(Get(item,"Type"));
                if (type is not ("Movie" or "Series" or "Season")) continue;
                if (type is "Movie" or "Series") roots.Add(id);
                if ((type is "Movie" or "Series") && !known.Contains(id)) newRoots = true;
                if (types is null || !types.TryGetValue(id,out var expected) || expected != type) continue;
                if (type != "Season") remaining.Remove(id);
                else if (!libraryId.HasValue && parents is not null && parents.TryGetValue(id,out var expectedParent) &&
                    Guid.TryParse(NormalizeCatalogGuid(Get(item,"SeriesId"),Get(item,"ParentId")),out var actualParent) && actualParent == expectedParent)
                    seasons[id] = actualParent;
            }
            if (seen.Count == before) throw new HttpRequestException("Authorized access pagination did not advance");
            start = checked(start + count);
        }
        foreach (var season in seasons) if (roots.Contains(season.Value) && known.Contains(season.Value)) remaining.Remove(season.Key);
        if (accessMeasure is long accessGen)
        {
            MisioFlixDiagnostics.Complete("startupAccessQuery", accessGen, accessQueryMs, false);
            MisioFlixDiagnostics.CountWork(accessGen, ("startupAccessPages", accessPages), ("startupAccessRows", seen.Count));
        }
        return new { profile = Guid.Parse(userId).ToString("N"), allowed = remaining.Count == 0 && revision == _languageIndex.Revision,
            libraries, languageRevision = revision, malAccount = _mal.LinkedMalAccountId(userId), newRoots };
    }

    // Independently verify the exact retained shelf IDs. Unlike the proposal
    // catalog, shelves may contain BoxSets or NFO-backed mixed folders.
    // The global collections shelf has no invented parent GUID. A failed
    // group grants nothing; other groups can still be restored.
    public async Task<object> ReadCachedShelfAccessAsync(HttpRequest caller,
        Dictionary<string,Dictionary<Guid,string>> groups, bool hydrate, CancellationToken cancel)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var libraries = await GetHomeLibrariesAsync(origin, auth, userId, cancel).ConfigureAwait(false);
        var revision = _languageIndex.Revision;
        using var limiter = new SemaphoreSlim(3, 3);
        var results = await Task.WhenAll(groups.Select(async group =>
        {
            var cards = new List<HomeTile>();
            var global = group.Key == "collections";
            var view = global ? null : libraries.FirstOrDefault(x => x.id == group.Key);
            if (!global && view is null) return (Key:group.Key, Allowed:false, Cards:cards);
            var collections = global || view?.category == "collections";
            if (group.Value.Values.Any(type => collections ? type != "BoxSet" : type is not ("Movie" or "Series")))
                return (Key:group.Key, Allowed:false, Cards:cards);
            await limiter.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                foreach (var chunk in group.Value.Keys.Chunk(100))
                {
                    var remaining = chunk.ToHashSet();
                    var path = $"Items?UserId={Uri.EscapeDataString(userId)}&Ids={Uri.EscapeDataString(string.Join(",",chunk.Select(id=>id.ToString("N"))))}" +
                        (global ? "&Recursive=true&IncludeItemTypes=BoxSet" :
                            collections ? $"&ParentId={group.Key}&Recursive=false" : $"&ParentId={group.Key}&Recursive=true&IncludeItemTypes=Movie,Series,Folder") +
                        "&CollapseBoxSetItems=false&EnableTotalRecordCount=false" +
                        (hydrate ? "&EnableUserData=true&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount" : "&EnableImages=false&EnableUserData=false") + $"&Limit={chunk.Length}";
                    using var doc = await GetJsonAsync(origin, path, auth, cancel).ConfigureAwait(false);
                    var items = Get(doc.RootElement, "Items");
                    if (items.ValueKind != JsonValueKind.Array) return (Key:group.Key, Allowed:false, Cards:cards);
                    foreach (var item in items.EnumerateArray())
                    {
                        if (!Guid.TryParse(Text(Get(item,"Id")),out var id) || !remaining.Contains(id)) continue;
                        var actualType = Text(Get(item,"Type"));
                        if (actualType == "Folder" && !collections)
                        {
                            // Same trusted classifier as the original shelf.
                            // No full NFO or metadata projection in this check.
                            actualType = AnimeFolderMediaType(_library.GetItemById(id)?.Path);
                        }
                        if (actualType != group.Value[id]) continue;
                        // For ordinary library scopes match the independent
                        // membership guard used by ReadOwnLibraryCardsAsync.
                        if (!collections && (_library.GetItemById(id) is not BaseItem media ||
                            !CollectionLibraryIds(_library, media).Contains(group.Key, StringComparer.OrdinalIgnoreCase))) continue;
                        if (hydrate)
                        {
                            var category = collections ? "collections" : view!.category;
                            var tile = MakeHomeTile(item,category) ?? (!collections ? MakeLibraryFolderTile(item,category) : null);
                            if (tile is null || tile.type != actualType) continue;
                            cards.Add(tile);
                        }
                        remaining.Remove(id);
                    }
                    if (remaining.Count != 0) return (Key:group.Key, Allowed:false, Cards:cards);
                }
                if (hydrate && !collections && cards.Count != 0)
                {
                    var membership = await ReadCollectionMembershipAsync(origin, auth, userId,
                        cards.Select(tile=>Guid.Parse(tile.id)),cancel).ConfigureAwait(false);
                    foreach (var tile in cards)
                        if (membership.TryGetValue(Guid.Parse(tile.id),out var info))
                        { tile.memberCollectionCount = info.Count; tile.memberCollectionName = info.Name; }
                }
                return (Key:group.Key, Allowed:true, Cards:cards);
            }
            catch (HttpRequestException) { return (Key:group.Key, Allowed:false, Cards:cards); }
            finally { limiter.Release(); }
        })).ConfigureAwait(false);
        var stable = revision == _languageIndex.Revision;
        return new { profile = Guid.Parse(userId).ToString("N"), libraries,
            allowed = results.ToDictionary(x=>x.Key,x=>stable && x.Allowed),
            cards = hydrate ? results.Where(x=>stable && x.Allowed).ToDictionary(x=>x.Key,x=>x.Cards) : null, languageRevision = revision,
            malAccount = _mal.LinkedMalAccountId(userId) };
    }

    public async Task<object> ReadStartupCatalogAsync(HttpRequest caller, CancellationToken cancel,
        Dictionary<string,string>? known = null, int knownMalAccount = 0, Dictionary<int,string>? knownMal = null, bool technicalOnly = false)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var startupMeasure = MisioFlixDiagnostics.Begin("startupProfileRead");
        var profileReadStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        var stored = _startupCatalog.Read(StartupScope(origin, userId));
        if (startupMeasure is long profileReadGen)
            MisioFlixDiagnostics.Complete("startupProfileRead", profileReadGen, System.Diagnostics.Stopwatch.GetElapsedTime(profileReadStarted).TotalMilliseconds, false);
        if (stored is not null)
        {
            var allowed = await GetHomeLibrariesAsync(origin, auth, userId, cancel).ConfigureAwait(false);
            var revision = _languageIndex.Revision;
            var views = StartupViews(allowed);
            if (stored.Views == views && stored.LanguageRevision == revision)
            {
                // Fresh user-scoped traversal, no metadata/NFO/membership reconstruction.
                // IDs and types alone are not persisted permission decisions.
                // Initial Home only needs the technical pool. Its live cards and
                // status filters read personal state independently. Explicit opt-in
                // may omit UserData; legacy and delta callers still get current state.
                var includePersonal = !technicalOnly || known is not null;
                var storedById = includePersonal ? stored.Rows.ToDictionary(row => Guid.Parse(row.id)) : null;
                var nativeFields = includePersonal ? "ParentId,RecursiveItemCount&EnableUserData=true" : "ParentId&EnableUserData=false";
                var profile = Guid.Parse(userId);
                var authorized = new Dictionary<Guid,(string Type,string Parent,StartupPersonalState? Personal)>();
                var start = 0;
                var profileQueryMs = 0d; var profilePages = 0L;
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    var pageStarted = startupMeasure.HasValue ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    using var doc = await GetJsonAsync(origin, $"Items?UserId={Uri.EscapeDataString(userId)}&Recursive=true&IncludeItemTypes=Movie,Series,Season&Fields={nativeFields}&EnableImages=false&EnableTotalRecordCount=false&SortBy=SortName&SortOrder=Ascending&StartIndex={start}&Limit={WarmCatalogPageSize}", auth, cancel).ConfigureAwait(false);
                    if (startupMeasure.HasValue) { profilePages++; profileQueryMs += System.Diagnostics.Stopwatch.GetElapsedTime(pageStarted).TotalMilliseconds; }
                    var items = Get(doc.RootElement, "Items");
                    if (items.ValueKind != JsonValueKind.Array) throw new HttpRequestException("Invalid authorized catalog");
                    var count = items.GetArrayLength(); if (count == 0) break;
                    var before = authorized.Count;
                    foreach (var item in items.EnumerateArray())
                    {
                        if (!Guid.TryParse(Text(Get(item, "Id")), out var id) || authorized.ContainsKey(id)) continue;
                        var type = Text(Get(item, "Type"));
                        StartupPersonalState? personal = null;
                        if (includePersonal && storedById!.TryGetValue(id, out var saved) && type == saved.type)
                            personal = ReadStartupNative(item, saved.anime);
                        authorized.Add(id, (type, NormalizeCatalogGuid(Get(item,"SeriesId"),Get(item,"ParentId")), personal));
                    }
                    if (before == authorized.Count) throw new HttpRequestException("Authorized catalog pagination did not advance");
                    start = checked(start + count);
                }
                if (startupMeasure is long queryGen)
                {
                    MisioFlixDiagnostics.Complete("startupProfileQuery", queryGen, profileQueryMs, false);
                    MisioFlixDiagnostics.CountWork(queryGen, ("startupProfilePages", profilePages), ("startupProfileAuthorizedRows", authorized.Count),
                        ("startupProfileTechnicalReads", includePersonal ? 0 : 1), ("startupProfilePersonalReads", includePersonal ? 1 : 0));
                }
                var allowedViews = allowed.Select(x => Guid.Parse(x.id)).ToHashSet();
                var rows = stored.Rows.Where(row => authorized.TryGetValue(Guid.Parse(row.id), out var item) && item.Type == row.type &&
                    row.library_ids.All(id => Guid.TryParse(id, out var view) && allowedViews.Contains(view)) &&
                    (row.type != "Season" || (Guid.TryParse(row.parent_series_id, out var parent) && Guid.TryParse(item.Parent, out var currentParent) && parent == currentParent && authorized.ContainsKey(parent)))).Select(row => row with { personal = authorized[Guid.Parse(row.id)].Personal }).ToArray();
                if (revision == _languageIndex.Revision && stored.Views == views)
                {
                    if (includePersonal) rows = AttachStartupHistory(profile,rows);
                    var roots = authorized.Where(x => x.Value.Type is "Movie" or "Series").Select(x => x.Key).ToHashSet();
                    var watchlist = _history.ReadWatchlist(Guid.Parse(userId)).Where(x => roots.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
                    if (startupMeasure is long profileHitGen)
                        MisioFlixDiagnostics.CountWork(profileHitGen, ("startupProfileHits", 1), ("startupProfileRows", rows.Length));
                    return StartupCatalogPacket(userId, rows, StartupGenres(rows), revision, watchlist, true, known, knownMalAccount, knownMal, personalIncluded: includePersonal);
                }
            }
        }
        // No usable private projection: the authenticated light traversal
        // can now consume the prepared shared technical rows and attach current personal state.
        if (startupMeasure is long profileMissGen)
            MisioFlixDiagnostics.CountWork(profileMissGen, ("startupProfileMisses", 1));
        var fresh = await ReadForAuthenticatedUserAsync(caller, cancel, light:true, includeWatchlist:true, includeStartupPersonal:true).ConfigureAwait(false);
        if (fresh.StartupProfile != Guid.Parse(userId) || fresh.StartupRows is null) throw new UnauthorizedAccessException("Startup profile changed");
        var projected = fresh.StartupRows;
        return StartupCatalogPacket(userId, projected, fresh.genres, fresh.languageRevision, fresh.StartupWatchlist, false, known, knownMalAccount, knownMal);
    }

    public async Task<object> RefreshStartupMalAsync(HttpRequest caller, int knownAccount, Dictionary<int,string>? known, CancellationToken cancel)
    {
        var (_, _, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        await _malArchive.RefreshForHomeAsync(userId, cancel).ConfigureAwait(false);
        var watchlist = await ReadWatchlistAsync(caller, cancel).ConfigureAwait(false);
        return new { mal = StartupMal(userId, knownAccount, known), watchlist };
    }

    public async Task<object> RefreshStartupCatalogAsync(HttpRequest caller, Dictionary<string,string> known, bool recheckCatalog, int knownMalAccount, Dictionary<int,string>? knownMal, CancellationToken cancel)
    {
        var (_, _, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var changedMal = await _malArchive.RefreshForHomeAsync(userId, cancel).ConfigureAwait(false);
        if (!recheckCatalog) {
            var localList = await ReadWatchlistAsync(caller, cancel).ConfigureAwait(false);
            return new { profile = Guid.Parse(userId).ToString("N"), unchanged = true, malChanged = changedMal, mal = StartupMal(userId, knownMalAccount, knownMal), watchlist = localList };
        }
        // A new permission check and a fresh projection. Never reuse persisted rows
        // to import MAL plans. The same fresh light projection serves both consumers.
        var fresh = await ReadForAuthenticatedUserAsync(caller, cancel, light:true, includeWatchlist:true, includeStartupPersonal:true).ConfigureAwait(false);
        if (fresh.StartupProfile != Guid.Parse(userId) || fresh.StartupRows is null) throw new UnauthorizedAccessException("Startup profile changed");
        var rows = fresh.StartupRows;
        var versions = StartupCatalogStore.Versions(rows);
        var changed = rows.Where(row => !known.TryGetValue(row.id, out var hash) || hash != versions[row.id]).ToArray();
        var removed = known.Keys.Where(id => !versions.ContainsKey(id)).ToArray();
        return new { profile = Guid.Parse(userId).ToString("N"), unchanged = false, malChanged = changedMal, count = rows.Length, changed, removed,
            versions = changed.ToDictionary(row => row.id, row => versions[row.id]), fresh.genres, fresh.languageRevision, watchlist = fresh.StartupWatchlist, mal = StartupMal(userId, knownMalAccount, knownMal) };
    }
}
