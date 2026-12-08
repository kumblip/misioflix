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
                if (Same(cached.Value.Row, current))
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
