using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Jellyfin.Plugin.MisioFlix.Services;

// Rebuildable technical metadata only. No library memberships, user IDs, tokens,
// watch statuses or permission decisions. A current authorized item's path is
// required by the caller; a positive hit must match the current file metadata.
internal sealed class TechnicalNfoIndex
{
    internal sealed record Entry(long Length, DateTime ModifiedUtc, DateTime CreatedUtc,
        string OriginalTitle, string DisplayTitle, string Year, string[] Genres, int? MalId);
    private sealed record Document(int Schema, Dictionary<string, Entry> Entries);
    private const int MaxEntries = 8192;
    private const long MaxFileBytes = 8 * 1024 * 1024, MaxBytes = 4 * 1024 * 1024, MaxEntryBytes = 32 * 1024;
    private static readonly object Gate = new();
    private static string? _file;
    private static Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private static bool _dirty;
    private static long _generation, _bytes;
    private readonly string _path;
    internal TechnicalNfoIndex(string path) { _path = path; }
    private static string Key(Guid item, string file) => item.ToString("N") + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        OperatingSystem.IsWindows() ? file.ToUpperInvariant() : file)));
    // Conservative serialized size bound; large NFO text is never duplicated here.
    private static long Estimate(Entry entry) => 512L + 6L * ((long)entry.OriginalTitle.Length + entry.DisplayTitle.Length + entry.Year.Length +
        entry.Genres.Sum(x => (long)x.Length + 8));
    private static void Remove(string key)
    {
        if (_entries.Remove(key, out var old)) _bytes -= Estimate(old);
    }
    private void Load()
    {
        if (_file == _path) return;
        _file = _path; _entries = new(StringComparer.Ordinal); _dirty = false; _bytes = 0; _generation++;
        try
        {
            var info = new FileInfo(_path);
            if (!info.Exists || info.Length > MaxFileBytes) return;
            using var input = File.OpenRead(_path);
            var doc = JsonSerializer.Deserialize<Document>(input);
            if (doc?.Schema != 1 || doc.Entries is null || doc.Entries.Count > MaxEntries) return;
            foreach (var (key, value) in doc.Entries)
                if (key.Length == 97 && key[32] == ':' && Guid.TryParseExact(key[..32], "N", out _) && value is not null && value.Length is >= 0 and <= 3_000_000 &&
                    value.OriginalTitle is not null && value.DisplayTitle is not null && value.Year is not null &&
                    value.Genres is not null && value.Genres.All(x => x is not null) && (value.MalId is null or > 0))
                {
                    var size = Estimate(value);
                    if (size > MaxEntryBytes || _bytes + size > MaxBytes) continue;
                    _entries[key] = value; _bytes += size;
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }
    internal long Begin() { lock (Gate) { Load(); return _generation; } }
    internal bool TryRead(long generation, Guid item, string file, FileInfo current, out Entry? entry)
    {
        lock (Gate)
        {
            Load(); entry = null;
            if (generation != _generation || !current.Exists || !_entries.TryGetValue(Key(item, file), out var saved)) return false;
            if (saved.Length != current.Length || saved.ModifiedUtc != current.LastWriteTimeUtc || saved.CreatedUtc != current.CreationTimeUtc) return false;
            entry = saved; return true;
        }
    }
    internal void Remember(long generation, Guid item, string file, long length, DateTime modified, DateTime created, Func<Entry> makeEntry)
    {
        lock (Gate)
        {
            Load(); if (generation != _generation) return;
            var key = Key(item, file);
            if (_entries.TryGetValue(key, out var saved) && saved.Length == length && saved.ModifiedUtc == modified && saved.CreatedUtc == created) return;
            var entry = makeEntry(); var size = Estimate(entry);
            if (size > MaxEntryBytes) return;
            Remove(key);
            while (_entries.Count >= MaxEntries || _bytes + size > MaxBytes) Remove(_entries.Keys.First());
            _entries[key] = entry; _bytes += size; _dirty = true;
        }
    }
    internal void Flush(long generation)
    {
        lock (Gate)
        {
            Load(); if (generation != _generation || !_dirty) return;
            var temp = _path + ".tmp";
            try
            {
                if (!CatalogCacheLocation.CanWrite(Path.GetDirectoryName(_path)!)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, new Document(1, _entries));
                    if (stream.Length > MaxFileBytes) return;
                }
                File.Move(temp, _path, true); _dirty = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally { try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        }
    }
    internal void DropMemory()
    {
        lock (Gate) { _file = null; _entries.Clear(); _dirty = false; _bytes = 0; _generation++; }
    }
    internal void Clear()
    {
        lock (Gate)
        {
            Load(); _entries.Clear(); _dirty = false; _bytes = 0; _generation++;
            // Fail the explicit cold-start reset if deletion is not possible.
            try { File.Delete(_path); File.Delete(_path + ".tmp"); } catch (DirectoryNotFoundException) { }
        }
    }
}
