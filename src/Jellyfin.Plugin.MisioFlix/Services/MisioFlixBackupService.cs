using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Serialization;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.MisioFlix.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MisioFlix.Services;

// Full, local, administrator-only snapshots. Never copy a live SQLite database.
// A snapshot contains independent atomically-written JSON files and native ratings.
public sealed class MisioFlixBackupService : BackgroundService
{
    public const int MonthlyKeep = 6;
    public const int UpdateKeep = 20;
    private const int Schema = 1;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly XmlSerializer ConfigXml = new(typeof(PluginConfiguration));
    private static readonly string[] RootFiles = { "watch-history.json", "viewing-statistics.json", "watchlist.json", "home-preferences.json", "hidden-resume.json", "removed-resume.json", "language-flags-index.json" };
    private static readonly BaseItemKind[] MediaTypes = { BaseItemKind.Movie, BaseItemKind.Series, BaseItemKind.Season, BaseItemKind.Episode };
    private readonly string _dataRoot;
    private readonly string _folder;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IUserDataManager _data;
    private readonly ILogger<MisioFlixBackupService> _log;
    private string? _lastError;
    private string? _restoreResult;
    private readonly Dictionary<string,(long Length,DateTime Modified)> _verified = new(StringComparer.Ordinal);

    public record Manifest(int SchemaVersion, string Version, string? TargetVersion, string Kind, DateTimeOffset Created, Dictionary<string,string> Sha256);
    public record BackupInfo(string Name, long Bytes, string Version, string? TargetVersion, string Kind, DateTimeOffset Created, bool CanRestore);
    public record BackupStatus(string Version, int DailyKeep, int MonthlyKeep, int UpdateKeep, string? Error, string? RestoreResult, bool PendingRestore, BackupInfo[] Files);
    public record RatingRow(Guid User, Guid Item, double Rating);
    private sealed record Payload(Manifest Manifest, Dictionary<string,byte[]> Files, RatingRow[] Ratings, Guid[] Users, PluginConfiguration Config);
    private static string CurrentVersion => typeof(Plugin).Assembly.GetName().Version!.ToString();
    private string Pending => Path.Combine(_folder, "pending-restore.zip");
    public static int DailyKeep(DateTime date) => DateTime.DaysInMonth(date.Year, date.Month);

    public MisioFlixBackupService(IApplicationPaths paths, ILibraryManager library, IUserManager users, IUserDataManager data, ILogger<MisioFlixBackupService> log)
    {
        _dataRoot = Path.Combine(paths.DataPath, "misioflix");
        _folder = Path.Combine(_dataRoot, "backups", "full");
        _library = library; _users = users; _data = data; _log = log;
    }

    private static void PrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
    private static void PrivateFile(string path)
    {
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private const string UnitedDatabaseEntry="data/united-database-v1/misioflix-united.db";
    private static bool LegacySource(string name)=>name is "data/watch-history.json" or "data/viewing-statistics.json" or "data/watchlist.json" or "data/home-preferences.json"||name.StartsWith("data/mal/archive/",StringComparison.Ordinal);
    private static bool ValidDataName(string name)
    {
        if (!name.StartsWith("data/", StringComparison.Ordinal) || name.Contains('\\')) return false;
        var parts = name[5..].Split('/');
        if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.Contains(':'))) return false;
        if (parts.Length == 1) return RootFiles.Contains(parts[0], StringComparer.Ordinal);
        if (parts.Length == 2 && parts[0] == "collections") return parts[1] == "nfo-collections-state.json";
        if (parts.Length == 2 && parts[0] == "mal") return parts[1].EndsWith(".json", StringComparison.Ordinal) && Guid.TryParse(parts[1][..^5], out _);
        // Current MAL archive and metadata; do not recursively include historical backup archives.
        return parts.Length == 5 && parts[0] == "mal" && parts[1] == "archive" && Guid.TryParse(parts[2], out _) && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out _) && (parts[4] is "current.json" or "state.json"||MalArchiveEntryDisk.ValidName(parts[4]));
    }
    private IEnumerable<string> DataNames()
    {
        if (!Directory.Exists(_dataRoot)) yield break;
        // Skip symlinks and backup subtrees. Root paths are owned by the Jellyfin process.
        foreach (var f in RootFiles)
            if (File.Exists(Path.Combine(_dataRoot, f))) yield return "data/" + f;
        foreach (var sub in new[] { "collections", "mal" })
        {
            var dir = Path.Combine(_dataRoot, sub);
            if (!Directory.Exists(dir) || IsLink(dir)) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (var file in Directory.EnumerateFiles(dir, "*.json", options))
            {
                var name = "data/" + sub + "/" + Path.GetFileName(file);
                if (ValidDataName(name)) yield return name;
            }
            if (sub != "mal") continue;
            var archive = Path.Combine(dir, "archive");
            if (!Directory.Exists(archive) || IsLink(archive)) continue;
            foreach (var user in Directory.EnumerateDirectories(archive, "*", options))
                foreach (var account in Directory.EnumerateDirectories(user, "*", options))
                    foreach (var file in Directory.EnumerateFiles(account, "*.json", options))
                    {
                        var name = "data/" + Path.GetRelativePath(_dataRoot, file).Replace('\\','/');
                        if (ValidDataName(name)) yield return name;
                    }
        }
    }
    private string DataPath(string name)
    {
        if (!ValidDataName(name)) throw new InvalidDataException("Niedozwolona ścieżka w kopii.");
        var path = _dataRoot;
        foreach (var part in name[5..].Split('/'))
        {
            path = Path.Combine(path, part);
            if ((File.Exists(path) || Directory.Exists(path)) && IsLink(path)) throw new IOException("Kopia nie obsługuje dowiązań symbolicznych w danych.");
        }
        return path;
    }
    private static byte[] ReadStable(string path)
    {
        // MisioFlix writers replace completed files atomically. ShareDelete keeps
        // that replacement possible while the old complete file is being read.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream(); stream.CopyTo(memory); return memory.ToArray();
    }
    private RatingRow[] ReadRatings(CancellationToken cancel)
    {
        var ratings = new List<RatingRow>();
        var items = _library.GetItemList(new InternalItemsQuery { Recursive = true, IncludeItemTypes = MediaTypes, EnableTotalRecordCount = false });
        foreach (var user in _users.GetUsers())
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var batch in items.Chunk(256))
            {
                cancel.ThrowIfCancellationRequested();
                foreach (var pair in _data.GetUserDataBatch(batch, user))
                    if (pair.Value.Rating is double score && double.IsFinite(score) && score > 0 && score <= 10)
                        ratings.Add(new(user.Id, pair.Key, score));
            }
        }
        return ratings.DistinctBy(r => (r.User,r.Item)).ToArray();
    }
    private Dictionary<string,byte[]> Capture(CancellationToken cancel)
    {
        var files = new Dictionary<string,byte[]>(StringComparer.Ordinal);
        foreach (var name in DataNames())
        {
            cancel.ThrowIfCancellationRequested();
            var bytes = ReadStable(DataPath(name));
            using var doc = JsonDocument.Parse(bytes); // Never rotate on invalid JSON.
            files.Add(name, bytes);
        }
        var database=UnitedCatalogStore.ForDataRoot(_dataRoot).CaptureDatabase();if(database is not null)files.Add(UnitedDatabaseEntry,database);
        using var xml = new MemoryStream();
        ConfigXml.Serialize(xml, Plugin.Instance?.Configuration ?? throw new InvalidOperationException("Brak konfiguracji MisioFlix."));
        files.Add("configuration.xml", xml.ToArray());
        files.Add("users.json", JsonSerializer.SerializeToUtf8Bytes(_users.GetUsers().Select(u => u.Id).Distinct().ToArray(), Json));
        files.Add("ratings.json", JsonSerializer.SerializeToUtf8Bytes(ReadRatings(cancel), Json));
        return files;
    }
    private static void Add(ZipArchive zip, string name, byte[] bytes)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open(); stream.Write(bytes);
    }
    private static byte[] EntryBytes(ZipArchiveEntry entry)
    {
        using var stream = entry.Open(); using var memory = new MemoryStream(); stream.CopyTo(memory); return memory.ToArray();
    }
    private static Manifest ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry("manifest.json") ?? throw new InvalidDataException("Brak manifestu.");
        var manifest = JsonSerializer.Deserialize<Manifest>(EntryBytes(entry)) ?? throw new InvalidDataException("Błędny manifest.");
        if (manifest.SchemaVersion != Schema || !Version.TryParse(manifest.Version, out _) || manifest.Sha256 is null) throw new InvalidDataException("Nieobsługiwany format kopii.");
        return manifest;
    }
    private static Payload Verify(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var manifest = ReadManifest(zip);
        var files = new Dictionary<string,byte[]>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName == "manifest.json") continue;
            var name = entry.FullName;
            if (name != "configuration.xml" && name != "ratings.json" && name != "users.json" && name != UnitedDatabaseEntry && !ValidDataName(name)) throw new InvalidDataException("Niedozwolony plik w kopii.");
            var bytes = EntryBytes(entry);
            if (!manifest.Sha256.TryGetValue(name, out var hash) || !string.Equals(hash, Sha(bytes), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Nieprawidłowa suma kontrolna kopii.");
            if (ValidDataName(name)) { using var doc = JsonDocument.Parse(bytes); }
            if(name==UnitedDatabaseEntry&&(bytes.Length<100||!bytes.AsSpan(0,16).SequenceEqual("SQLite format 3\0"u8)))throw new InvalidDataException("Invalid United database backup");
            files.Add(name, bytes);
        }
        if (files.Count != manifest.Sha256.Count || zip.Entries.Count != files.Count + 1 || !files.ContainsKey("configuration.xml") || !files.ContainsKey("ratings.json") || !files.ContainsKey("users.json")) throw new InvalidDataException("Niekompletna kopia.");
        using var configStream = new MemoryStream(files["configuration.xml"]);
        var config = ConfigXml.Deserialize(configStream) as PluginConfiguration ?? throw new InvalidDataException("Nieprawidłowa konfiguracja.");
        var ratings = JsonSerializer.Deserialize<RatingRow[]>(files["ratings.json"]) ?? throw new InvalidDataException("Brak ocen.");
        if (ratings.Any(r => r.User == Guid.Empty || r.Item == Guid.Empty || !double.IsFinite(r.Rating) || r.Rating <= 0 || r.Rating > 10) || ratings.DistinctBy(r => (r.User,r.Item)).Count() != ratings.Length) throw new InvalidDataException("Nieprawidłowe oceny.");
        var users = JsonSerializer.Deserialize<Guid[]>(files["users.json"]) ?? throw new InvalidDataException("Brak listy użytkowników.");
        if (users.Contains(Guid.Empty) || users.Distinct().Count() != users.Length || ratings.Any(r => !users.Contains(r.User))) throw new InvalidDataException("Niespójna lista użytkowników.");
        return new(manifest, files, ratings, users, config);
    }
    private BackupInfo Write(string name, string kind, string? target, Dictionary<string,byte[]> files)
    {
        PrivateDirectory(_folder);
        var path = Path.Combine(_folder, name);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var manifest = new Manifest(Schema, CurrentVersion, target, kind, DateTimeOffset.UtcNow, files.ToDictionary(p => p.Key, p => Sha(p.Value), StringComparer.Ordinal));
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                PrivateFile(tmp);
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen:true))
                {
                    foreach (var pair in files) Add(zip, pair.Key, pair.Value);
                    Add(zip, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
                }
                stream.Flush(true);
            }
            Verify(tmp);
            File.Move(tmp, path, true); // publish only after validation
            var published = new FileInfo(path); _verified[name] = (published.Length,published.LastWriteTimeUtc);
            return Info(path, manifest);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    private static BackupInfo Info(string path, Manifest manifest) => new(Path.GetFileName(path), new FileInfo(path).Length, manifest.Version, manifest.TargetVersion, manifest.Kind, manifest.Created, manifest.Version == CurrentVersion);
    private BackupInfo[] List()
    {
        if (!Directory.Exists(_folder)) return Array.Empty<BackupInfo>();
        var results = new List<BackupInfo>();
        foreach (var path in Directory.EnumerateFiles(_folder, "*.zip"))
        {
            if (path == Pending || IsLink(path)) continue;
            try { using var zip = ZipFile.OpenRead(path); results.Add(Info(path, ReadManifest(zip))); }
            catch (Exception ex) { _log.LogWarning("MisioFlix backup cannot be listed: {Name}, {Type}", Path.GetFileName(path), ex.GetType().Name); }
        }
        return results.OrderByDescending(x => x.Created).ToArray();
    }
    private void Rotate(DateTime today)
    {
        var all = List();
        var dailyCutoff = today.Date.AddDays(1 - DailyKeep(today));
        var monthCutoff = new DateTime(today.Year, today.Month, 1).AddMonths(1 - MonthlyKeep);
        // Filenames carry local calendar dates; use those rather than UTC midnight.
        foreach (var item in all)
        {
            var expired = item.Kind == "daily" && item.Name.Length >= 16 && DateTime.TryParseExact(item.Name.Substring(6,10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day < dailyCutoff;
            expired |= item.Kind == "monthly" && item.Name.Length >= 15 && DateTime.TryParseExact(item.Name.Substring(8,7) + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) && month < monthCutoff;
            if (expired) { File.Delete(Path.Combine(_folder, item.Name)); _verified.Remove(item.Name); }
        }
        foreach (var old in all.Where(x => x.Kind == "pre-update").OrderByDescending(x => x.Created).Skip(UpdateKeep)) File.Delete(Path.Combine(_folder, old.Name));
    }
    private bool IsVerified(string name)
    {
        var path = Path.Combine(_folder,name);
        try
        {
            var info = new FileInfo(path); var stamp = (info.Length,info.LastWriteTimeUtc);
            if (_verified.TryGetValue(name,out var known) && known == stamp) return true;
            Verify(path); _verified[name] = stamp; return true;
        }
        catch { _verified.Remove(name); return false; }
    }
    internal void Scheduled(DateTime today, CancellationToken cancel)
    {
        var dayPrefix = "daily-" + today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "-v";
        var monthPrefix = "monthly-" + today.ToString("yyyy-MM", CultureInfo.InvariantCulture) + "-v";
        var all = List();
        var dayDue = !all.Any(x => x.Kind == "daily" && x.Name.StartsWith(dayPrefix, StringComparison.Ordinal) && IsVerified(x.Name));
        var monthDue = !all.Any(x => x.Kind == "monthly" && x.Name.StartsWith(monthPrefix, StringComparison.Ordinal) && IsVerified(x.Name));
        if (!dayDue && !monthDue) return;
        var files = Capture(cancel);
        if (dayDue) Write(dayPrefix + CurrentVersion + ".zip", "daily", null, files);
        if (monthDue) Write(monthPrefix + CurrentVersion + ".zip", "monthly", null, files);
        Rotate(today); // never remove old snapshots before a new one has been verified
    }
    public async Task<BackupStatus> StatusAsync(CancellationToken cancel)
    {
        await _gate.WaitAsync(cancel);
        try { return new(CurrentVersion, DailyKeep(DateTime.Now), MonthlyKeep, UpdateKeep, _lastError, _restoreResult, File.Exists(Pending), List()); }
        finally { _gate.Release(); }
    }
    private volatile bool _unitedMigrationBackupReady;
    public async Task EnsureUnitedMigrationBackupAsync(CancellationToken cancel)
    {
        if(_unitedMigrationBackupReady)return;
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if(_unitedMigrationBackupReady)return;
            if(File.Exists(Pending))throw new InvalidOperationException("Oczekuje przywrócenie kopii.");
            const string name="united-przed-migracja.zip";
            if(File.Exists(Path.Combine(_folder,name)))
            {
                // Never overwrite the original rollback point, even when damaged.
                if(!IsVerified(name))throw new IOException("Nieprawidłowa kopia migracyjna United.");
            }
            else await Task.Run(()=>Write(name,"united-migration",null,Capture(cancel)),cancel).ConfigureAwait(false);
            _unitedMigrationBackupReady=true;
        }
        finally{_gate.Release();}
    }
    public async Task<BackupInfo> CreateAsync(string? target, CancellationToken cancel)
    {
        await _gate.WaitAsync(cancel);
        try
        {
            if (File.Exists(Pending)) throw new InvalidOperationException("Oczekuje przywrócenie kopii. Najpierw uruchom ponownie Jellyfin.");
            string name, kind;
            if (target is not null)
            {
                if (!Version.TryParse(target, out var version)) throw new ArgumentException("Nieprawidłowa wersja docelowa.");
                version = new Version(version.Major,version.Minor,Math.Max(0,version.Build),Math.Max(0,version.Revision));
                if (version <= Version.Parse(CurrentVersion)) throw new ArgumentException("Nieprawidłowa wersja docelowa.");
                target = version.ToString(4);
                name = "przed-" + CurrentVersion + "-do-" + target + ".zip"; kind = "pre-update";
            }
            else { name = "manual-v" + CurrentVersion + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8] + ".zip"; kind = "manual"; }
            var result = await Task.Run(() => Write(name, kind, target, Capture(cancel)), cancel);
            Rotate(DateTime.Now); _lastError = null; return result;
        }
        catch (Exception ex) { _lastError = ex.GetType().Name; throw; }
        finally { _gate.Release(); }
    }
    private string ListedPath(string name)
    {
        if (name != Path.GetFileName(name) || !List().Any(x => x.Name == name)) throw new FileNotFoundException("Nie znaleziono kopii.");
        return Path.Combine(_folder,name);
    }
    public async Task<Stream> OpenAsync(string name, CancellationToken cancel)
    {
        await _gate.WaitAsync(cancel);
        try { var path = ListedPath(name); Verify(path); return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        finally { _gate.Release(); }
    }
    public async Task StageRestoreAsync(string name, CancellationToken cancel)
    {
        await _gate.WaitAsync(cancel);
        try
        {
            var path = ListedPath(name);
            var payload = Verify(path);
            if (payload.Manifest.Version != CurrentVersion) throw new InvalidOperationException("Kopia wymaga MisioFlix " + payload.Manifest.Version + ". Najpierw zainstaluj tę wersję.");
            if(!payload.Files.ContainsKey(UnitedDatabaseEntry)&&File.Exists(Path.Combine(_dataRoot,"united-database-v1",UnitedCatalogStore.DatabaseName)))throw new InvalidOperationException("Ta kopia pochodzi sprzed United Database. Przywracaj ją dopiero po powrocie do starej wersji lub na osobnym środowisku.");
            if (File.Exists(Pending)) throw new InvalidOperationException("Przywrócenie jest już zaplanowane.");
            PrivateDirectory(_folder);
            var tmp = Pending + ".tmp";
            try { File.Copy(path,tmp,true); PrivateFile(tmp); Verify(tmp); File.Move(tmp,Pending,true); }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        finally { _gate.Release(); }
    }
    public async Task CancelRestoreAsync(CancellationToken cancel)
    {
        await _gate.WaitAsync(cancel);
        try { if (File.Exists(Pending)) File.Delete(Pending); }
        finally { _gate.Release(); }
    }
    private static void AtomicWrite(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".restore-" + Guid.NewGuid().ToString("N") + ".tmp";
        try { using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { PrivateFile(tmp); stream.Write(bytes); stream.Flush(true); } File.Move(tmp,path,true); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    private int Apply(Payload payload, RatingRow[] current, CancellationToken cancel)
    {
        var sourceStore=UnitedCatalogStore.ForDataRoot(_dataRoot);
        if(payload.Files.TryGetValue(UnitedDatabaseEntry,out var database))sourceStore.RestoreDatabase(database);
        else if(File.Exists(Path.Combine(_dataRoot,"united-database-v1",UnitedCatalogStore.DatabaseName)))throw new InvalidOperationException("Cannot restore pre-United data into an active United database");
        var desired = payload.Ratings.ToDictionary(r => (r.User,r.Item), r => r.Rating);
        var before = current.ToDictionary(r => (r.User,r.Item), r => r.Rating);
        var missing = 0;
        // Restore only score, never the native play count, favorites or dates.
        foreach (var key in before.Keys.Union(desired.Keys).Where(k => payload.Users.Contains(k.User)))
        {
            cancel.ThrowIfCancellationRequested();
            var score = desired.GetValueOrDefault(key,0);
            if (before.GetValueOrDefault(key,0) == score) continue;
            var user = _users.GetUserById(key.User); var item = _library.GetItemById(key.Item);
            if (user is null || item is null) { missing++; continue; }
            _data.SaveUserData(user,item,new UpdateUserItemDataDto { Rating = score },UserDataSaveReason.UpdateUserRating);
        }
        // Only active plugin data, not backup archives. Remove active files absent
        // in the selected snapshot; the verified safety snapshot holds them.
        var existing = DataNames().ToArray();
        foreach (var pair in payload.Files.Where(p => ValidDataName(p.Key)&&(!payload.Files.ContainsKey(UnitedDatabaseEntry)||!LegacySource(p.Key)))) AtomicWrite(DataPath(pair.Key),pair.Value);
        foreach (var name in existing.Where(n => !payload.Files.ContainsKey(n)&&(!payload.Files.ContainsKey(UnitedDatabaseEntry)||!LegacySource(n)))) File.Delete(DataPath(name));
        (Plugin.Instance ?? throw new InvalidOperationException("Brak wtyczki.")).UpdateConfiguration(payload.Config);
        return missing;
    }
    // Registered first: restore before watch history/MAL services attach and load caches.
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (File.Exists(Pending))
        {
            Payload? target = null, rollback = null;
            try
            {
                target = Verify(Pending);
                if (target.Manifest.Version != CurrentVersion) throw new InvalidOperationException("Niezgodna wersja kopii.");
                var before = Capture(cancellationToken);
                if(target.Files.ContainsKey(UnitedDatabaseEntry)!=before.ContainsKey(UnitedDatabaseEntry))throw new InvalidOperationException("Restore requires matching United storage generation");
                var safetyName = "safety-v" + CurrentVersion + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff",CultureInfo.InvariantCulture) + ".zip";
                var safe = Write(safetyName,"manual",null,before);
                rollback = Verify(Path.Combine(_folder,safe.Name));
            }
            catch (Exception ex)
            {
                _log.LogError(ex,"MisioFlix restore rejected before applying any changes");
                File.Move(Pending,Pending+".rejected",true);
                _restoreResult = "Nie przywrócono kopii: niezgodna wersja, błędna kopia lub brak kopii zabezpieczającej.";
            }
            if (target is not null && rollback is not null)
            {
                try
                {
                    var missing = Apply(target, rollback.Ratings, cancellationToken);
                    File.Delete(Pending);
                    _restoreResult = "Przywrócono kopię. Brakujące konta lub pozycje: " + missing;
                }
                catch (Exception ex)
                {
                    _log.LogError(ex,"MisioFlix restore failed; reverting to safety backup");
                    // If rollback itself fails, do not start a partially restored history service.
                    Apply(rollback,ReadRatings(CancellationToken.None),CancellationToken.None);
                    File.Move(Pending,Pending+".rejected",true);
                    _restoreResult = "Przywracanie nieudane; odtworzono kopię zabezpieczającą.";
                }
            }
        }
        var store=UnitedCatalogStore.ForDataRoot(_dataRoot);
        store.EnsureReleaseBackupAsync(CurrentVersion,cancellationToken).GetAwaiter().GetResult();
        return base.StartAsync(cancellationToken);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Do not block NAS startup on a catalog read for the first scheduled copy.
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _gate.WaitAsync(stoppingToken);
                try { if (!File.Exists(Pending)) { Scheduled(DateTime.Now,stoppingToken); _lastError = null; } }
                finally { _gate.Release(); }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _lastError = ex.GetType().Name; _log.LogWarning(ex,"MisioFlix scheduled backup failed"); }
            await Task.Delay(TimeSpan.FromMinutes(15),stoppingToken);
        }
    }
}
