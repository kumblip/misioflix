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
    private const int MaxUsers = 4, MaxLinks = 8192;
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
