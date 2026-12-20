using System;
using System.Buffers;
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
    // Only shared technical rows carry the opaque native inventory revision.
    // Omit it from private/profile rows and their existing JSON fingerprints.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SharedNativeRevision { get; init; }
    internal static StartupCatalogRow From(CatalogItem row) => new(row.id, row.library_ids.ToArray(), row.anime,
        row.type, row.parent_series_id, row.genres.ToArray(), row.date_added, row.pl_audio,
        row.pl_subtitles, row.en_subtitles, row.other_audio, row.other_subtitles, row.mal_id, row.StartupPersonal);
    // A row is only eligible after the caller's current Items and Views checks.
    // Unknown/mixed membership or ambiguous classification uses the original
    // projection instead. Never treat a stored membership as an access grant.
    internal bool MatchesAuthorized(string type, string parent, IReadOnlySet<Guid> views, IReadOnlySet<Guid> animeViews)
    {
        if (personal is not null || type != this.type || library_ids.Length == 0) return false;
        var isAnimeView = false;
        foreach (var library in library_ids)
        {
            if (!Guid.TryParse(library, out var id) || !views.Contains(id)) return false;
            isAnimeView |= animeViews.Contains(id);
        }
        if (anime != isAnimeView) return false;
        return type != "Season" || !anime ||
            (Guid.TryParse(parent_series_id, out var storedParent) && storedParent != Guid.Empty &&
             Guid.TryParse(parent, out var actualParent) && storedParent == actualParent);
    }
    // Caller has already matched the fresh authenticated item, visible views
    // and current parent. Do not copy any old personal, MAL, genre or date data.
    internal CatalogItem ProjectAuthorized(string currentId, string currentType, string currentParent,
        List<string> currentGenres, int? currentMal, string currentDate, StartupPersonalState? currentPersonal) => new()
    {
        id = currentId, library_ids = library_ids.ToList(), anime = anime, type = currentType,
        parent_series_id = anime && currentType == "Season" ? currentParent : string.Empty,
        genres = currentGenres, mal_id = currentMal, date_added = currentDate, StartupPersonal = currentPersonal,
        pl_audio = pl_audio, pl_subtitles = pl_subtitles, en_subtitles = en_subtitles,
        other_audio = other_audio, other_subtitles = other_subtitles
    };
    internal string Fingerprint() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));
}
internal sealed class StartupCatalogStore
{
    private const int MaxRows = 30000, MaxFiles = 32;
    private const string SharedScope = "shared-home-v1";
    private const long MaxFileBytes = 8 * 1024 * 1024;
    private static readonly object Gate = new();
    private static long _generation;
    private readonly string _folder;
    internal StartupCatalogStore(string folder) { _folder = folder; }
    internal sealed record Snapshot(int Schema, string Scope, string Views, string LanguageRevision,
        DateTimeOffset Started, StartupCatalogRow[] Rows)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? SharedTopology { get; init; }
    }
    internal long Begin() { lock (Gate) return _generation; }
    internal bool CanWriteShared() => CatalogCacheLocation.CanWrite(_folder);
    internal string Folder => _folder;
    private string PathFor(string scope) => Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope))) + ".json");
    private Snapshot? ReadCore(string scope)
    {
        try
        {
            var file = new FileInfo(PathFor(scope));
            if (!file.Exists || file.Length > MaxFileBytes) return null;
            using var stream = file.OpenRead();
            var doc = JsonSerializer.Deserialize<Snapshot>(stream);
            if (doc?.Schema != 2 || doc.Scope != scope || doc.Rows is null || doc.Rows.Length > MaxRows) return null;
            // Validate and deduplicate in one pass, without a second GUID parse.
            var seen = new HashSet<Guid>(doc.Rows.Length);
            foreach (var row in doc.Rows)
            {
                if (row is null || !Guid.TryParse(row.id, out var id) || !seen.Add(id) ||
                    row.library_ids is null || row.genres is null || row.type is not ("Movie" or "Series" or "Season")) return null;
                foreach (var library in row.library_ids) if (!Guid.TryParse(library, out _)) return null;
                foreach (var genre in row.genres) if (genre is null) return null;
            }
            return doc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    internal Snapshot? Read(string scope) { lock (Gate) return ReadCore(scope); }
    // Shared snapshots use a separate directory and never contain personal state.
    // A snapshot is technical data only, not a permission grant.
    internal Snapshot? ReadShared(string stamp, string languageRevision)
    {
        lock (Gate)
        {
            var value = ReadCore(SharedScope);
            return value is not null && value.Views == stamp && value.LanguageRevision == languageRevision &&
                value.Rows.All(row => row.personal is null) ? value : null;
        }
    }
    internal bool SaveShared(long generation, string stamp, string languageRevision, DateTimeOffset started, StartupCatalogRow[] rows, Func<Action, bool>? publish = null, string? topology = null)
    {
        if (rows.Length > MaxRows || rows.Any(row => row is null || row.personal is not null)) return false;
        return Save(generation, new Snapshot(2, SharedScope, stamp, languageRevision, started, rows) { SharedTopology = topology }, publish);
    }
    // Compare the actual technical rows, not their reference equality or the
    // snapshot timestamp. A delta that changes nothing must not rewrite JSON.
    private static bool SameSharedRows(StartupCatalogRow[] older, StartupCatalogRow[] newer)
    {
        if (older.Length != newer.Length) return false;
        var previous = older.ToDictionary(row => Guid.Parse(row.id));
        foreach (var row in newer)
        {
            if (!Guid.TryParse(row.id, out var id) || !previous.Remove(id, out var old) ||
                !row.library_ids.SequenceEqual(old.library_ids, StringComparer.Ordinal) ||
                !row.genres.SequenceEqual(old.genres, StringComparer.Ordinal) ||
                (row with { library_ids = old.library_ids, genres = old.genres }) != old) return false;
        }
        return true;
    }
    internal bool Save(long generation, Snapshot snapshot, Func<Action, bool>? publish = null)
    {
        if (snapshot.Rows.Length > MaxRows || (snapshot.Scope == SharedScope && snapshot.Rows.Any(row => row.personal is not null))) return false;
        lock (Gate)
        {
            if (generation != _generation) return false;
            var old = ReadCore(snapshot.Scope);
            if (old is not null && old.Started > snapshot.Started) return false;
            if (snapshot.Scope == SharedScope && old is not null && old.Views == snapshot.Views &&
                old.LanguageRevision == snapshot.LanguageRevision && old.SharedTopology == snapshot.SharedTopology && SameSharedRows(old.Rows, snapshot.Rows))
                return publish is null || publish(() => { });
            var path = PathFor(snapshot.Scope); var tmp = path + ".tmp";
            try
            {
                if (!CatalogCacheLocation.CanWrite(_folder)) return false;
                Directory.CreateDirectory(_folder);
                if (OperatingSystem.IsLinux()) File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, snapshot);
                    if (stream.Length > MaxFileBytes) return false;
                }
                if (OperatingSystem.IsLinux()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                if (publish is null) File.Move(tmp, path, true);
                else if (!publish(() => File.Move(tmp, path, true))) return false;
                foreach (var file in new DirectoryInfo(_folder).GetFiles("*.json").OrderByDescending(x => x.LastWriteTimeUtc).Skip(MaxFiles)) file.Delete();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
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
    // Keep the exact existing JSON/SHA256 protocol, but reuse a request-local
    // writer and byte buffer rather than allocating serialized and hash arrays
    // for every row. No shared mutable state or retained personal data.
    internal static Dictionary<TKey,string> Versions<T,TKey>(IEnumerable<T> rows, Func<T,TKey> key,
        IEqualityComparer<TKey>? comparer = null) where TKey : notnull
    {
        var result = new Dictionary<TKey,string>(comparer);
        var buffer = new ArrayBufferWriter<byte>(1024);
        using var writer = new Utf8JsonWriter(buffer);
        Span<byte> digest = stackalloc byte[32];
        foreach (var row in rows)
        {
            buffer.Clear();
            writer.Reset(buffer);
            JsonSerializer.Serialize(writer, row);
            writer.Flush();
            SHA256.HashData(buffer.WrittenSpan, digest);
            result.Add(key(row), Convert.ToHexString(digest));
        }
        return result;
    }
    internal static Dictionary<string,string> Versions(IEnumerable<StartupCatalogRow> rows) =>
        Versions(rows, row => row.id, StringComparer.Ordinal);
}
