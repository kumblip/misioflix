using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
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
        return rows.Select(row => row.personal is { } personal && Guid.TryParse(row.id,out var id) && summaries.TryGetValue(id,out var summary)
            ? row with { personal = personal with { localState = summary.State, completedCount = summary.Count, round = summary.Round,
                hasLocalActivity = summary.HasLocalActivity, malPending = summary.MalPending, malStatus = summary.MalStatus } }
            : row).ToArray();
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
        var versions = entries.ToDictionary(x => x.Key, x => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(x.Value))));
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
        Dictionary<Guid,DateTimeOffset>? watchlist, bool snapshot, Dictionary<string,string>? known, int knownMalAccount, Dictionary<int,string>? knownMal)
    {
        var profile = Guid.Parse(userId).ToString("N");
        var versions = StartupCatalogStore.Versions(rows);
        var mal = StartupMal(userId, knownMalAccount, knownMal);
        if (known is null) return new { profile, items = rows, genres, languageRevision, watchlist, versions, snapshot, mal };
        var changed = rows.Where(row => !known.TryGetValue(row.id, out var hash) || hash != versions[row.id]).ToArray();
        var removed = known.Keys.Where(id => !versions.ContainsKey(id)).ToArray();
        return new { profile, unchanged = changed.Length == 0 && removed.Length == 0, count = rows.Length, changed, removed,
            versions = changed.ToDictionary(row => row.id, row => versions[row.id]), genres, languageRevision, watchlist, snapshot, mal };
    }

    public async Task<object> ReadStartupCatalogAsync(HttpRequest caller, CancellationToken cancel,
        Dictionary<string,string>? known = null, int knownMalAccount = 0, Dictionary<int,string>? knownMal = null)
    {
        var (origin, auth, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        var stored = _startupCatalog.Read(StartupScope(origin, userId));
        if (stored is not null)
        {
            var allowed = await GetHomeLibrariesAsync(origin, auth, userId, cancel).ConfigureAwait(false);
            var revision = _languageIndex.Revision;
            if (stored.Views == StartupViews(allowed) && stored.LanguageRevision == revision)
            {
                // Fresh user-scoped traversal, no metadata/NFO/membership reconstruction.
                // IDs and types alone are not persisted permission decisions.
                // The same fresh traversal also verifies personal native state;
                // never return a saved score/progress if the current read lacks it.
                var storedById = stored.Rows.ToDictionary(row => Guid.Parse(row.id));
                var profile = Guid.Parse(userId);
                var authorized = new Dictionary<Guid,(string Type,string Parent,StartupPersonalState? Personal)>();
                var start = 0;
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    using var doc = await GetJsonAsync(origin, $"Items?UserId={Uri.EscapeDataString(userId)}&Recursive=true&IncludeItemTypes=Movie,Series,Season&Fields=ParentId,RecursiveItemCount&EnableUserData=true&EnableImages=false&EnableTotalRecordCount=false&SortBy=SortName&SortOrder=Ascending&StartIndex={start}&Limit=400", auth, cancel).ConfigureAwait(false);
                    var items = Get(doc.RootElement, "Items");
                    if (items.ValueKind != JsonValueKind.Array) throw new HttpRequestException("Invalid authorized catalog");
                    var count = items.GetArrayLength(); if (count == 0) break;
                    var before = authorized.Count;
                    foreach (var item in items.EnumerateArray())
                    {
                        if (!Guid.TryParse(Text(Get(item, "Id")), out var id) || authorized.ContainsKey(id)) continue;
                        var type = Text(Get(item, "Type"));
                        StartupPersonalState? personal = null;
                        if (storedById.TryGetValue(id, out var saved) && type == saved.type)
                            personal = ReadStartupNative(item, saved.anime);
                        authorized.Add(id, (type, NormalizeCatalogGuid(Get(item,"SeriesId"),Get(item,"ParentId")), personal));
                    }
                    if (before == authorized.Count) throw new HttpRequestException("Authorized catalog pagination did not advance");
                    start = checked(start + count);
                }
                var allowedViews = allowed.Select(x => Guid.Parse(x.id)).ToHashSet();
                var rows = stored.Rows.Where(row => authorized.TryGetValue(Guid.Parse(row.id), out var item) && item.Type == row.type &&
                    row.library_ids.All(id => Guid.TryParse(id, out var view) && allowedViews.Contains(view)) &&
                    (row.type != "Season" || (Guid.TryParse(row.parent_series_id, out var parent) && Guid.TryParse(item.Parent, out var currentParent) && parent == currentParent && authorized.ContainsKey(parent)))).Select(row => row with { personal = authorized[Guid.Parse(row.id)].Personal }).ToArray();
                if (revision == _languageIndex.Revision && stored.Views == StartupViews(allowed))
                {
                    rows = AttachStartupHistory(profile,rows);
                    var roots = authorized.Where(x => x.Value.Type is "Movie" or "Series").Select(x => x.Key).ToHashSet();
                    var watchlist = _history.ReadWatchlist(Guid.Parse(userId)).Where(x => roots.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
                    return StartupCatalogPacket(userId, rows, StartupGenres(rows), revision, watchlist, true, known, knownMalAccount, knownMal);
                }
            }
        }
        // Genuine cold start: retain 265's one shared heavy traversal, no MAL HTTP.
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
