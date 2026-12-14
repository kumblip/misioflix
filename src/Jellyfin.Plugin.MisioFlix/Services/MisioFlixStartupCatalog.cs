using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // The existing durable, account-keyed archive is the MAL startup store.
    // Do not call MAL here and do not classify missing entries from a partial archive.
    private object StartupMal(string userId, int knownAccount = 0, Dictionary<int,string>? known = null, UnitedCapture? united = null)
    {
        var account = _mal.LinkedMalAccountId(userId);
        var archive = account > 0 ? (united is null ? _malArchive.ReadWatchStatuses(userId) : united.Archive(_malArchive,userId)) : null;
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
        return new { account, complete = true, full, asOf = archive.SnapshotAsOfUtc==DateTimeOffset.MinValue?archive.ReadStartedAtUtc:archive.SnapshotAsOfUtc, count = entries.Count, entries = changed,
            versions = changed.Keys.ToDictionary(x => x, x => versions[x]), removed };
    }

    public async Task<object> ReadStartupMalAsync(HttpRequest caller, CancellationToken cancel)
    {
        var (_, _, userId) = await AuthenticatedUserAsync(caller, cancel).ConfigureAwait(false);
        return StartupMal(userId);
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


}
