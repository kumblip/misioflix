using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MisioFlix.Services;

/// <summary>
/// Read-only, independently persisted MAL archive. This service never calls an
/// MAL write endpoint, and there is deliberately NO archive import endpoint.
/// Only the existing explicit /api/mal/update editor may change MAL.
/// </summary>
public sealed class MisioFlixMalArchiveService
{
    private static readonly TimeSpan DueInterval = TimeSpan.FromHours(72);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(15);
    private readonly string _root;
    private readonly MisioFlixMalService _mal;
    private readonly ILogger<MisioFlixMalArchiveService> _logger;
    private readonly ConcurrentDictionary<string, byte> _running = new();
    private readonly ConcurrentDictionary<string, byte> _rerun = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _attempts = new();
    private readonly ConcurrentDictionary<string, string> _errors = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileGates = new();

    private sealed record ArchiveState(DateTimeOffset LastSuccessUtc, int Count, int MalUserId, string MalUsername);
    public sealed record ArchiveFile(string Kind, string Key, string Filename);
    public sealed record ArchiveInfo(bool Connected, string? LastSuccessUtc, int Items,
        int DailyCopies, int MonthlyCopies, string? LastError, ArchiveFile[] Files);

    public MisioFlixMalArchiveService(IApplicationPaths paths, MisioFlixMalService mal,
        ILogger<MisioFlixMalArchiveService> logger)
    {
        _root = Path.Combine(paths.DataPath, "misioflix", "mal", "archive");
        _mal = mal;
        _logger = logger;
    }

    private static string Normalize(string value) => Guid.TryParse(value, out var id)
        ? id.ToString("N") : throw new UnauthorizedAccessException("Nieprawidłowy użytkownik Jellyfin");
    // A newly connected MAL identity never sees the previous account's archive.
    private string Folder(string user) => FolderForAccount(user, _mal.LinkedMalAccountId(user));
    private string FolderForAccount(string user, int malAccountId) => Path.Combine(_root, Normalize(user),
        malAccountId.ToString(CultureInfo.InvariantCulture));
    private string Current(string user) => Path.Combine(Folder(user), "current.json");
    private string StatePath(string user) => Path.Combine(Folder(user), "state.json");
    private static SemaphoreSlim FileGate(string user) => FileGates.GetOrAdd(user, _ => new SemaphoreSlim(1, 1));

    private static void EnsurePrivateDirectory(string folder)
    {
        Directory.CreateDirectory(folder);
        if (OperatingSystem.IsLinux())
            new DirectoryInfo(folder).UnixFileMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    }

    private static async Task AtomicWriteAsync(string path, byte[] bytes, CancellationToken ct)
    {
        EnsurePrivateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tmp, path, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    private ArchiveState? ReadState(string user)
    {
        var path = StatePath(user);
        if (!File.Exists(path) || !File.Exists(Current(user))) return null;
        try { return JsonSerializer.Deserialize<ArchiveState>(File.ReadAllText(path)); }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
    }

    private static void CopyOnce(string source, string path)
    {
        if (File.Exists(path)) return;
        EnsurePrivateDirectory(Path.GetDirectoryName(path)!);
        try { File.Copy(source, path, overwrite: false); }
        catch (IOException) when (File.Exists(path)) { /* another request saved the same day */ }
    }

    private static void ReplaceDailySnapshot(string source, string path)
    {
        // A full successful refresh supersedes an earlier same-day copy of old data.
        // Update atomically; older daily/monthly versions are never overwritten.
        EnsurePrivateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(source, temp, overwrite: false);
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void Prune(string path, int retain)
    {
        if (!Directory.Exists(path)) return;
        foreach (var entry in Directory.EnumerateFiles(path, "*.json")
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(retain))
            File.Delete(entry);
    }

    private void MaintainCopies(string user, int? accountId = null, bool justRefreshed = false)
    {
        var dir = accountId.HasValue ? FolderForAccount(user, accountId.Value) : Folder(user);
        var source = Path.Combine(dir, "current.json");
        if (!File.Exists(source)) return;
        var now = DateTimeOffset.UtcNow;
        var daily = Path.Combine(dir, "daily", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".json");
        var monthly = Path.Combine(dir, "monthly", now.ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".json");
        if (justRefreshed)
        {
            ReplaceDailySnapshot(source, daily);
            ReplaceDailySnapshot(source, monthly);
        }
        else
        {
            CopyOnce(source, daily);
            CopyOnce(source, monthly);
        }
        Prune(Path.Combine(dir, "daily"), DateTime.DaysInMonth(now.Year, now.Month));
        Prune(Path.Combine(dir, "monthly"), MisioFlixBackupService.MonthlyKeep);
    }

    /// <summary>Schedule a nonblocking refresh on first activity or when 72 hours passed.
    /// Only one sync per user; errors never delete the previous snapshot.</summary>
    public void CheckDue(string userId, bool force = false, TimeSpan? maxAge = null)
    {
        var user = Normalize(userId);
        if (!_mal.Connected(user)) return;
        var now = DateTimeOffset.UtcNow;
        // Make the daily copy even while MAL is temporarily unavailable.
        try { MaintainCopies(user); }
        catch (IOException) { /* retry on next activation */ }
        if (!force)
        {
            var old = ReadState(user);
            if (old is not null && now - old.LastSuccessUtc < (maxAge ?? DueInterval))
                return;
            if (_attempts.TryGetValue(user, out var last) && now - last < RetryInterval) return;
        }
        if (!_running.TryAdd(user, 0))
        {
            // A manual MAL edit committed during a full GET must be backed up AGAIN.
            if (force) _rerun[user] = 0;
            return;
        }
        _attempts[user] = now;
        _ = Task.Run(async () =>
        {
            try
            {
                do
                {
                    try { await RefreshAsync(user, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception ex)
                    {
                        _errors[user] = ex switch
                        {
                            UnauthorizedAccessException => "Konto MAL wymaga ponownego połączenia",
                            HttpRequestException => "MAL niedostępny — pozostawiono poprzednią kopię",
                            _ => "Nie udało się wykonać pełnego backupu MAL"
                        };
                        _logger.LogWarning("MisioFlix MAL archive refresh failed ({ErrorType})", ex.GetType().Name);
                    }
                }
                while (_rerun.TryRemove(user, out _));
            }
            finally
            {
                _running.TryRemove(user, out _);
                // Close the tiny completion race: a manual edit could have queued
                // another refresh after the loop ended but before we removed _running.
                if (_rerun.TryRemove(user, out _)) CheckDue(user, force:true);
            }
        });
    }

    // Called after the initial Home paint. Join the existing archive scheduler;
    // never start a second MAL read on every tab/route change. Old complete data
    // is retained on errors. Manual edits still use the existing forced rerun.
    public async Task<bool> RefreshForHomeAsync(string userId, CancellationToken cancel)
    {
        var user = Normalize(userId);
        var account = _mal.LinkedMalAccountId(user);
        if (!_mal.Connected(user)) return false;
        var before = ReadState(user);
        if (before is not null && DateTimeOffset.UtcNow - before.LastSuccessUtc < RetryInterval && !_running.ContainsKey(user)) return false;
        var old = ReadWatchStatuses(user);
        CheckDue(user, maxAge: RetryInterval);
        var until = DateTimeOffset.UtcNow.AddSeconds(35);
        while (_running.ContainsKey(user) && DateTimeOffset.UtcNow < until)
            await Task.Delay(250, cancel).ConfigureAwait(false);
        if (_running.ContainsKey(user) || _mal.LinkedMalAccountId(user) != account) return false;
        var after = ReadState(user);
        if (after is null || after.LastSuccessUtc == before?.LastSuccessUtc) return false;
        var fresh = ReadWatchStatuses(user);
        if (fresh is null) return false;
        // Ignore export timestamps; these alone must not trigger a catalog refresh.
        static string Signature(ArchivedWatchStatuses row) => JsonSerializer.Serialize(new {
            Entries = row.Entries.OrderBy(x => x.Key), Scores = row.Scores.OrderBy(x => x.Key),
            Progress = row.Progress.OrderBy(x => x.Key), Rewatches = row.RewatchCounts.OrderBy(x => x.Key), Plans = row.PlanDates.OrderBy(x => x.Key),
            Premiere = row.PremiereDates.OrderBy(x => x.Key), Dates = row.ViewingDates.OrderBy(x => x.Key) });
        return old is null || Signature(old) != Signature(fresh);
    }

    public async Task RefreshAsync(string userId, CancellationToken cancel)
    {
        var user = Normalize(userId);
        if (!_mal.Connected(user)) return;
        // Migrate older token records to a confirmed MAL identity if necessary.
        var connection = await _mal.GetConnectionAsync(user, cancel, refreshProfile:false)
            .ConfigureAwait(false);
        if (!connection.Connected || connection.MalUserId is not > 0) return;
        // Complete pagination must finish BEFORE the current archive is replaced.
        var readStarted = DateTimeOffset.UtcNow;
        var downloaded = await _mal.FetchFullArchiveAsync(user, cancel).ConfigureAwait(false);
        if (downloaded.MalUserId != connection.MalUserId ||
            _mal.LinkedMalAccountId(user) != downloaded.MalUserId)
            throw new InvalidOperationException("Zmieniono konto MAL podczas backupu; zachowano starą kopię");
        var now = DateTimeOffset.UtcNow;
        var snapshot = new
        {
            schemaVersion = 1,
            source = "MyAnimeList",
            readOnly = true,
            exportedAtUtc = now.ToString("O", CultureInfo.InvariantCulture),
            readStartedAtUtc = readStarted.ToString("O", CultureInfo.InvariantCulture),
            account = new { malUserId = downloaded.MalUserId, username = downloaded.Username },
            itemCount = downloaded.Entries.Count,
            entries = downloaded.Entries
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, new JsonSerializerOptions { WriteIndented = true });
        var gate = FileGate(user);
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // Capture the MAL identity in the target path; even if the Jellyfin user
            // relinks mid-write, the old account's files cannot enter the new folder.
            var target = FolderForAccount(user, downloaded.MalUserId);
            await AtomicWriteAsync(Path.Combine(target, "current.json"), bytes, cancel).ConfigureAwait(false);
            var state = new ArchiveState(now, downloaded.Entries.Count, downloaded.MalUserId, downloaded.Username);
            await AtomicWriteAsync(Path.Combine(target, "state.json"),
                JsonSerializer.SerializeToUtf8Bytes(state), cancel).ConfigureAwait(false);
            MaintainCopies(user, downloaded.MalUserId, justRefreshed:true);
            _errors.TryRemove(user, out _);
        }
        finally { gate.Release(); }
    }

    public ArchiveInfo GetInfo(string userId)
    {
        var user = Normalize(userId);
        CheckDue(user);
        var dir = Folder(user);
        var state = ReadState(user);
        var files = new List<ArchiveFile>();
        if (state is not null) files.Add(new ArchiveFile("current", "current", "Bieżąca kopia MAL"));
        foreach (var kind in new[] { "daily", "monthly" })
        {
            var folder = Path.Combine(dir, kind);
            if (!Directory.Exists(folder)) continue;
            foreach (var path in Directory.EnumerateFiles(folder, "*.json")
                .OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
            {
                var key = Path.GetFileNameWithoutExtension(path);
                if (ValidKey(kind, key)) files.Add(new ArchiveFile(kind, key,
                    (kind == "daily" ? "Dzienna " : "Miesięczna ") + key));
            }
        }
        return new ArchiveInfo(_mal.Connected(user),
            state?.LastSuccessUtc.ToString("O", CultureInfo.InvariantCulture), state?.Count ?? 0,
            files.Count(f => f.Kind == "daily"), files.Count(f => f.Kind == "monthly"),
            _errors.TryGetValue(user, out var error) ? error : null, files.ToArray());
    }

    // A search-only, read-only view of current.json. Never read another Jellyfin
    // user folder; a disconnected user may use a backup only if exactly ONE
    // historical MAL account exists. If relinked, prefer the linked account ID.
    // No archive endpoint here writes anything to MyAnimeList or Jellyfin.
    public sealed record ArchivedWatchStatuses(int MalUserId, string? Username,
        string? ExportedAtUtc, Dictionary<int, string> Entries, Dictionary<int,MisioFlixWatchHistoryService.MalProgress> Progress)
    {
        public bool Complete { get; init; }
        public Dictionary<int,int> Scores { get; init; } = new();
        public Dictionary<int,int> RewatchCounts { get; init; } = new();
        public Dictionary<int,DateTimeOffset> ViewingDates { get; init; } = new();
        public Dictionary<int,DateTimeOffset> PlanDates { get; init; } = new();
        public DateTimeOffset ReadStartedAtUtc { get; init; } = DateTimeOffset.MinValue;
        // Release date (node), not the user's viewing start_date (list_status).
        public Dictionary<int,string> PremiereDates { get; init; } = new();
    }

    public ArchivedWatchStatuses? ReadWatchStatuses(string userId, bool watchlistOnly = false)
    {
        var user = Normalize(userId);
        var linkedId = _mal.LinkedMalAccountId(user);
        var folder = Path.Combine(_root, user);
        int accountId;
        if (linkedId > 0)
        {
            accountId = linkedId;
        }
        else
        {
            if (!Directory.Exists(folder)) return null;
            var ids = Directory.EnumerateDirectories(folder)
                .Select(Path.GetFileName)
                .Select(name => int.TryParse(name, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var id) && id > 0 ? id : 0)
                .Where(id => id > 0).Distinct().ToArray();
            if (ids.Length != 1) return null; // no ambiguous historical accounts
            accountId = ids[0];
        }
        var accountFolder = FolderForAccount(user, accountId);
        var stateFile = Path.Combine(accountFolder, "state.json");
        var currentFile = Path.Combine(accountFolder, "current.json");
        if (!File.Exists(stateFile) || !File.Exists(currentFile)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<ArchiveState>(File.ReadAllText(stateFile));
            if (state is null || state.MalUserId != accountId) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(currentFile));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("account", out var account) ||
                account.ValueKind != JsonValueKind.Object ||
                !account.TryGetProperty("malUserId", out var malId) ||
                malId.ValueKind != JsonValueKind.Number ||
                !malId.TryGetInt32(out var savedId) || savedId != accountId ||
                !root.TryGetProperty("entries", out var entries) ||
                entries.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("itemCount", out var total) ||
                total.ValueKind != JsonValueKind.Number ||
                !total.TryGetInt32(out var expected) ||
                expected != entries.EnumerateObject().Count())
                return null; // only a complete archive can classify missing IDs
            var readStarted = root.TryGetProperty("readStartedAtUtc",out var started) && started.ValueKind==JsonValueKind.String &&
                DateTimeOffset.TryParse(started.GetString(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var stamp)
                ? stamp : DateTimeOffset.MinValue;
            var statuses = new Dictionary<int, string>();
            var scores = new Dictionary<int,int>();
            var rewatchesRaw = new Dictionary<int,int>();
            var completions = new Dictionary<int,MisioFlixWatchHistoryService.MalProgress>();
            var viewingDates = new Dictionary<int,DateTimeOffset>();
            var planDates = new Dictionary<int,DateTimeOffset>();
            var premiereDates = new Dictionary<int,string>();
            foreach (var node in entries.EnumerateObject())
            {
                if (!int.TryParse(node.Name, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var id) || id <= 0) continue;
                if (node.Value.ValueKind != JsonValueKind.Object ||
                    !node.Value.TryGetProperty("list_status", out var info) ||
                    info.ValueKind != JsonValueKind.Object ||
                    !info.TryGetProperty("status", out var value) ||
                    value.ValueKind != JsonValueKind.String) continue;
                statuses[id] = value.GetString() ?? "";
                if(statuses[id]=="plan_to_watch" && info.TryGetProperty("updated_at",out var updated) &&
                    updated.ValueKind==JsonValueKind.String && DateTimeOffset.TryParse(updated.GetString(),CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal,out var plannedAt))planDates[id]=plannedAt;
                if (watchlistOnly) continue;
                if(info.TryGetProperty("score",out var score)&&score.ValueKind==JsonValueKind.Number&&score.TryGetInt32(out var points)&&points is >=0 and <=10)scores[id]=points;
                if (node.Value.TryGetProperty("node", out var animeNode) && animeNode.ValueKind == JsonValueKind.Object &&
                    animeNode.TryGetProperty("start_date", out var premiere) && premiere.ValueKind == JsonValueKind.String &&
                    premiere.GetString() is { } premiereText)
                    premiereDates[id] = premiereText;
                var rewatching=info.TryGetProperty("is_rewatching",out var rw) && rw.ValueKind==JsonValueKind.True;
                int? episodes=info.TryGetProperty("num_episodes_watched",out var eps)&&eps.TryGetInt32(out var ep)&&ep>=0?ep:null;
                if (info.TryGetProperty("num_times_rewatched",out var rawRewatches) && rawRewatches.ValueKind == JsonValueKind.Number && rawRewatches.TryGetInt32(out var rawCount) && rawCount >= 0) rewatchesRaw[id]=rawCount;
                int? count=info.TryGetProperty("num_times_rewatched",out var rewatches)&&rewatches.TryGetInt32(out var n)&&n>=0
                    ?n+((n>0||statuses[id]=="completed"||rewatching)?1:0):statuses[id]=="completed"?1:null;
                completions[id]=new(count??(rewatching?1:0),episodes,rewatching,statuses[id]);
                foreach(var field in new[]{"start_date","finish_date"})
                    if(info.TryGetProperty(field,out var date) && date.ValueKind==JsonValueKind.String &&
                        DateTimeOffset.TryParseExact(date.GetString(),"yyyy-MM-dd",CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal,out var viewed) &&
                        (!viewingDates.TryGetValue(id,out var previous)||viewed>previous))viewingDates[id]=viewed;
            }
            // A link change while we read invalidates the result; never leak
            // the archive of the old MAL identity to a newly linked account.
            var currentLinked = _mal.LinkedMalAccountId(user);
            if (currentLinked != linkedId) return null;
            return new ArchivedWatchStatuses(accountId, state.MalUsername,
                state.LastSuccessUtc.ToString("O", CultureInfo.InvariantCulture), statuses, completions) { Complete=statuses.Count==expected, Scores=scores, RewatchCounts=rewatchesRaw, ViewingDates=viewingDates, PremiereDates=premiereDates, PlanDates=planDates,ReadStartedAtUtc=readStarted };
        }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool ValidKey(string kind, string key) => kind switch
    {
        "current" => key == "current",
        "daily" => DateTime.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _),
        "monthly" => DateTime.TryParseExact(key, "yyyy-MM", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _),
        _ => false
    };

    public async Task<(byte[] Content, string Name)?> DownloadAsync(string userId, string kind,
        string key, CancellationToken cancel)
    {
        var user = Normalize(userId);
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(key) || !ValidKey(kind, key))
            return null;
        var path = kind == "current" ? Current(user) : Path.Combine(Folder(user), kind, key + ".json");
        if (!File.Exists(path)) return null;
        return (await File.ReadAllBytesAsync(path, cancel).ConfigureAwait(false),
            "misioflix-mal-" + kind + "-" + key + ".json");
    }
}
