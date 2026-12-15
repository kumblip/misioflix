using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Jellyfin.Plugin.MisioFlix.Services;

// A private, derived per-profile projection, never an authorization cache.
// Personal values are captured from this user's authenticated Jellyfin rows and
// canonical local history. They must never enter TechnicalNfoIndex or shared DTOs.
// MAL entries remain in the existing account-bound archive, joined by mal_id.
public sealed record StartupPersonalState(bool nativeKnown, double? rating, string nativeStatus,
    int? nativePlayCount, long? positionTicks, string lastPlayed, bool? favorite,
    string? localState, int? completedCount, int? round, bool? hasLocalActivity,
    bool? malPending, string? malStatus);

// Every reader must intersect this projection with a fresh authenticated Items query.
public sealed record StartupCatalogRow(string id, string[] library_ids, bool anime, string type,
    string parent_series_id, string[] genres, string date_added, bool? pl_audio,
    bool? pl_subtitles, bool? en_subtitles, bool? other_audio, bool? other_subtitles, int? mal_id, StartupPersonalState? personal = null)
{
    internal static StartupCatalogRow From(CatalogItem row) => new(row.id, row.library_ids.ToArray(), row.anime,
        row.type, row.parent_series_id, row.genres.ToArray(), row.date_added, row.pl_audio,
        row.pl_subtitles, row.en_subtitles, row.other_audio, row.other_subtitles, row.mal_id, row.StartupPersonal);
    internal string Fingerprint() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));
}
internal sealed class StartupCatalogStore
{
    private const int MaxRows = 30000, MaxFiles = 32;
    private const long MaxFileBytes = 8 * 1024 * 1024;
    private static readonly object Gate = new();
    private static long _generation;
    private readonly string _folder;
    internal StartupCatalogStore(string folder) { _folder = folder; }
    internal sealed record Snapshot(int Schema, string Scope, string Views, string LanguageRevision,
        DateTimeOffset Started, StartupCatalogRow[] Rows);
    internal long Begin() { lock (Gate) return _generation; }
    private string PathFor(string scope) => Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope))) + ".json");
    private Snapshot? ReadCore(string scope)
    {
        try
        {
            var file = new FileInfo(PathFor(scope));
            if (!file.Exists || file.Length > MaxFileBytes) return null;
            using var stream = file.OpenRead();
            var doc = JsonSerializer.Deserialize<Snapshot>(stream);
            if (doc?.Schema != 2 || doc.Scope != scope || doc.Rows is null || doc.Rows.Length > MaxRows ||
                doc.Rows.Any(row => row is null || !Guid.TryParse(row.id, out _) || row.library_ids is null || row.genres is null ||
                    row.library_ids.Any(id => !Guid.TryParse(id, out _)) || row.genres.Any(g => g is null) ||
                    row.type is not ("Movie" or "Series" or "Season")) ||
                doc.Rows.Select(row => Guid.Parse(row.id)).Distinct().Count() != doc.Rows.Length) return null;
            return doc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    internal Snapshot? Read(string scope) { lock (Gate) return ReadCore(scope); }
    internal void Save(long generation, Snapshot snapshot)
    {
        if (snapshot.Rows.Length > MaxRows) return;
        lock (Gate)
        {
            if (generation != _generation) return;
            var old = ReadCore(snapshot.Scope);
            if (old is not null && old.Started > snapshot.Started) return;
            var path = PathFor(snapshot.Scope); var tmp = path + ".tmp";
            try
            {
                if (!CatalogCacheLocation.CanWrite(_folder)) return;
                Directory.CreateDirectory(_folder);
                if (OperatingSystem.IsLinux()) File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, snapshot);
                    if (stream.Length > MaxFileBytes) return;
                }
                if (OperatingSystem.IsLinux()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Move(tmp, path, true);
                foreach (var file in new DirectoryInfo(_folder).GetFiles("*.json").OrderByDescending(x => x.LastWriteTimeUtc).Skip(MaxFiles)) file.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally { try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        }
    }
    internal void Clear()
    {
        lock (Gate)
        {
            _generation++;
            if (!Directory.Exists(_folder)) return;
            foreach (var file in Directory.EnumerateFiles(_folder, "*.json")) File.Delete(file);
        }
    }
    internal static Dictionary<string,string> Versions(IEnumerable<StartupCatalogRow> rows) => rows.ToDictionary(row => row.id, row => row.Fingerprint(), StringComparer.Ordinal);
}
