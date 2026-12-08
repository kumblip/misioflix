using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.MisioFlix.Services;

/// <summary>
/// A bounded server-side index of compact row fingerprints. It is not an
/// authorization or catalogue cache: each lookup requires the freshly read,
/// authorized row, including NFO, language and personalized sort fields.
/// </summary>
internal static class OwnCatalogFingerprintCache
{
    private const int MaxEntries = 8192;
    private const long MaxBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private static readonly object Gate = new();
    private sealed record Entry((string Scope, string Id) Key, CatalogItem Row, string Hash, long Bytes, DateTimeOffset At);
    private static readonly Dictionary<(string Scope, string Id), LinkedListNode<Entry>> Index = new();
    private static readonly LinkedList<Entry> Lru = new();
    private static long _bytes;

    internal static void Clear() { lock (Gate) { Index.Clear(); Lru.Clear(); _bytes = 0; } }

    // Must match every field serialized by OwnCatalogSync, including order of arrays.
    private static bool Same(CatalogItem a, CatalogItem b) =>
        a.id == b.id && a.type == b.type && a.anime == b.anime && a.title == b.title &&
        a.search_titles.SequenceEqual(b.search_titles, StringComparer.Ordinal) && a.year == b.year &&
        a.genres.SequenceEqual(b.genres, StringComparer.Ordinal) && a.date_added == b.date_added &&
        a.last_played == b.last_played && a.pl_audio == b.pl_audio && a.pl_subtitles == b.pl_subtitles &&
        a.en_subtitles == b.en_subtitles && a.other_audio == b.other_audio && a.other_subtitles == b.other_subtitles;

    private static long Estimate(string scope, CatalogItem row) => 1024L + 2L *
        (scope.Length + row.id.Length + row.type.Length + row.title.Length + row.year.Length +
         row.date_added.Length + row.last_played.Length + row.search_titles.Sum(x => (long)x.Length + 24) +
         row.genres.Sum(x => (long)x.Length + 24));

    private static void Remove(LinkedListNode<Entry> node)
    {
        Index.Remove(node.Value.Key);
        Lru.Remove(node);
        _bytes -= node.Value.Bytes;
    }

    private static bool SearchTitlesMatch(List<string> saved, string? original, string? alternate)
    {
        var hasOriginal = !string.IsNullOrWhiteSpace(original);
        var hasAlternate = !string.IsNullOrWhiteSpace(alternate) &&
            (!hasOriginal || !string.Equals(original, alternate, StringComparison.OrdinalIgnoreCase));
        return saved.Count == (hasOriginal ? 1 : 0) + (hasAlternate ? 1 : 0) &&
            (!hasOriginal || saved[0] == original) && (!hasAlternate || saved[hasOriginal ? 1 : 0] == alternate);
    }

    // Only use after freshly authorizing the current item and checking its NFO,
    // user sort fields and language index. No new retained cache allocation.
    public static CatalogItem? FindRow(string scope, string id, string type, bool anime, string title,
        string? original, string? alternate, string year, List<string> genres, string added, string played,
        bool? audio, bool? pl, bool? en, bool? otherAudio, bool? otherSubtitles)
    {
        lock (Gate)
        {
            if (!Index.TryGetValue((scope, id), out var cached) ||
                DateTimeOffset.UtcNow - cached.Value.At >= Lifetime) return null;
            var row = cached.Value.Row;
            return row.id == id && row.type == type && row.anime == anime && row.title == title &&
                SearchTitlesMatch(row.search_titles, original, alternate) && row.year == year &&
                row.genres.SequenceEqual(genres, StringComparer.Ordinal) && row.date_added == added &&
                row.last_played == played && row.pl_audio == audio && row.pl_subtitles == pl &&
                row.en_subtitles == en && row.other_audio == otherAudio && row.other_subtitles == otherSubtitles
                ? row : null;
        }
    }

    // Fast unchanged response only when ALL rows were freshly authorized and
    // FindRow verified every wire field. No hash or anonymous DTO construction.
    internal static bool TryVerifyKnown(string? scope, IReadOnlyList<CatalogItem> rows, IReadOnlyDictionary<string, string>? known)
    {
        if (string.IsNullOrEmpty(scope) || known is null || rows.Count == 0 || known.Count != rows.Count) return false;
        lock (Gate)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var row in rows)
                if (!known.TryGetValue(row.id, out var hash) || !Index.TryGetValue((scope, row.id), out var node) ||
                    now - node.Value.At >= Lifetime || !ReferenceEquals(node.Value.Row, row) || node.Value.Hash != hash) return false;
            foreach (var row in rows)
            {
                var node = Index[(scope, row.id)]; node.Value = node.Value with { At = now };
                Lru.Remove(node); Lru.AddLast(node);
            }
            return true;
        }
    }

    public static string Get(string? authenticatedScope, CatalogItem current, Func<string> calculate)
    {
        if (string.IsNullOrEmpty(authenticatedScope)) return calculate();
        var key = (authenticatedScope, current.id);
        lock (Gate)
        {
            var now = DateTimeOffset.UtcNow;
            while (Lru.First is { } first && now - first.Value.At >= Lifetime) Remove(first);
            if (Index.TryGetValue(key, out var cached))
            {
                if (ReferenceEquals(cached.Value.Row, current) || Same(cached.Value.Row, current))
                {
                    var hash = cached.Value.Hash;
                    // Do not change the stored row; it is a compact, request-owned snapshot.
                    cached.Value = cached.Value with { At = now };
                    Lru.Remove(cached); Lru.AddLast(cached);
                    return hash;
                }
                Remove(cached);
            }
        }
        var result = calculate();
        var bytes = Estimate(authenticatedScope, current);
        if (bytes > MaxBytes) return result;
        lock (Gate)
        {
            if (Index.TryGetValue(key, out var existing)) Remove(existing);
            while (Lru.First is { } first && (Index.Count >= MaxEntries || _bytes + bytes > MaxBytes)) Remove(first);
            Index.Add(key, Lru.AddLast(new Entry(key, current, result, bytes, DateTimeOffset.UtcNow)));
            _bytes += bytes;
        }
        return result;
    }
}
