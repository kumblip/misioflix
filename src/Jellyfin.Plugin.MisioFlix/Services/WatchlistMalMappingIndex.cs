using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.MisioFlix.Services;

/// <summary>Exact projection cache for root-to-MAL mapping, ONLY after the
/// current authenticated catalog and NFO reads have completed. Never used to
/// authorize a request. Callers must treat returned maps as read-only.</summary>
internal static class WatchlistMalMappingIndex
{
    private sealed record Row(string Id, string Type, string Parent, int? MalId, bool Anime);
    private sealed record Entry(Row[] Rows, Dictionary<Guid, HashSet<int>> Map, DateTimeOffset At);
    private static readonly object Gate = new();
    private static readonly Dictionary<Guid, Entry> Entries = new();
    internal static void Clear() { lock (Gate) Entries.Clear(); }
    private const int MaxUsers = 4, MaxLinks = 8192;
    // Equivalent to dedicated mapping: authorized anime roots, even without
    // MAL IDs, then mapped seasons of those roots. Never retain the light DTOs.
    internal static List<CatalogItem> ProjectFreshLightCatalog(IReadOnlyList<CatalogItem> current, IReadOnlySet<Guid>? reconciliationRoots)
    {
        var roots = new HashSet<Guid>();
        var result = new List<CatalogItem>();
        foreach (var row in current)
        {
            if (!row.anime || row.type is not ("Movie" or "Series") || !Guid.TryParse(row.id, out var id) ||
                (reconciliationRoots is not null && !reconciliationRoots.Contains(id))) continue;
            roots.Add(id);
            result.Add(row);
        }
        foreach (var row in current)
            if (row.anime && row.type == "Season" && row.mal_id.HasValue &&
                Guid.TryParse(row.parent_series_id, out var parent) && roots.Contains(parent)) result.Add(row);
        return result;
    }
    // Preselection only, not a permission grant. Every accepted root/season
    // must still pass the original fresh membership and classification checks.
    internal static HashSet<Guid> SelectRelevantRoots(IEnumerable<(Guid Id, string Type, string Parent, int? MalId)> rows,
        IReadOnlySet<int> plans, IReadOnlySet<Guid> existing)
    {
        var wanted = new HashSet<Guid>(existing);
        foreach (var row in rows)
            if (row.MalId is int mid && plans.Contains(mid))
            {
                if (row.Type is "Movie" or "Series") wanted.Add(row.Id);
                else if (row.Type == "Season" && Guid.TryParse(row.Parent, out var parent)) wanted.Add(parent);
            }
        wanted.Remove(Guid.Empty);
        return wanted;
    }

    private static Row Project(CatalogItem item) => new(item.id, item.type, item.parent_series_id, item.mal_id, item.anime);
    private static void Expire(DateTimeOffset now)
    {
        foreach (var key in Entries.Where(x => now - x.Value.At > TimeSpan.FromMinutes(2)).Select(x => x.Key).ToArray()) Entries.Remove(key);
    }
    internal static bool TryRead(Guid user, IReadOnlyList<CatalogItem> current, out Dictionary<Guid, HashSet<int>>? map)
    {
        map = null;
        if (current.Count > MaxLinks) return false;
        lock (Gate)
        {
            Expire(DateTimeOffset.UtcNow);
            if (!Entries.TryGetValue(user, out var previous) || previous.Rows.Length != current.Count) return false;
            for (var i = 0; i < current.Count; i++)
            {
                var row = previous.Rows[i]; var item = current[i];
                if (row.Id != item.id || row.Type != item.type || row.Parent != item.parent_series_id || row.MalId != item.mal_id || row.Anime != item.anime) return false;
            }
            map = previous.Map;
            return true;
        }
    }
    // A delta is accepted only against a complete, freshly authorized projection.
    // Rebuild changed roots (including old and new parents of moved seasons),
    // not every root. Never reuse an entry after failed/partial traversal.
    internal static bool TryUpdate(Guid user, IReadOnlyList<CatalogItem> current, out Dictionary<Guid, HashSet<int>>? map)
    {
        map = null;
        if (current.Count > MaxLinks) return false;
        lock (Gate)
        {
            Expire(DateTimeOffset.UtcNow);
            if (!Entries.TryGetValue(user, out var previous)) return false;
            var old = new Dictionary<Guid, Row>();
            foreach (var row in previous.Rows)
                if (!Guid.TryParse(row.Id, out var id) || !old.TryAdd(id, row)) return false;
            var fresh = new Dictionary<Guid, Row>();
            var changed = new HashSet<Guid>();
            static Guid Root(Row row) => Guid.TryParse(row.Type == "Season" ? row.Parent : row.Id, out var root) ? root : Guid.Empty;
            foreach (var item in current)
            {
                var row = Project(item);
                if (!Guid.TryParse(row.Id, out var id) || !fresh.TryAdd(id, row)) return false;
                if (!old.Remove(id, out var prior)) changed.Add(Root(row));
                else if (prior != row) { changed.Add(Root(prior)); changed.Add(Root(row)); }
            }
            foreach (var row in old.Values) changed.Add(Root(row));
            changed.Remove(Guid.Empty);
            if (changed.Count > 128) return false;
            var roots = fresh.Values.Where(row => row.Anime && row.Type is ("Movie" or "Series"))
                .Select(Root).ToHashSet();
            var updated = new Dictionary<Guid, HashSet<int>>(previous.Map);
            foreach (var root in changed) updated.Remove(root);
            foreach (var row in fresh.Values)
            {
                if (!row.Anime || row.MalId is not int mid || row.Type is not ("Movie" or "Series" or "Season")) continue;
                var root = Root(row);
                if (!changed.Contains(root) || !roots.Contains(root)) continue;
                if (!updated.TryGetValue(root, out var ids)) updated[root] = ids = new();
                ids.Add(mid);
            }
            map = updated;
            return true;
        }
    }
    internal static void Store(Guid user, IReadOnlyList<CatalogItem> current, Dictionary<Guid, HashSet<int>> map)
    {
        if (current.Count > MaxLinks || map.Values.Sum(x => (long)x.Count) > MaxLinks) return;
        var rows = current.Select(Project).ToArray();
        lock (Gate)
        {
            var now = DateTimeOffset.UtcNow; Expire(now);
            Entries[user] = new Entry(rows, map, now);
            while (Entries.Count > MaxUsers) Entries.Remove(Entries.OrderBy(x => x.Value.At).First().Key);
        }
    }
}
