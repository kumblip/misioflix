using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MisioFlix.Services;

/// <summary>
/// Independently persisted MAL archive. Scheduled pulls are read-only.
/// There is deliberately NO archive import endpoint.
/// Only the existing explicit /api/mal/update editor may change MAL.
/// </summary>
public sealed class MisioFlixMalArchiveService
{
    private static readonly TimeSpan DueInterval = TimeSpan.FromDays(7);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromHours(24);
    private readonly string _root;
    private readonly MisioFlixMalService _mal;
    private readonly ILogger<MisioFlixMalArchiveService> _logger;
    private readonly ConcurrentDictionary<string,Lazy<Task<bool>>> _running = new();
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

    private UnitedCatalogStore ArchiveDb=>UnitedCatalogStore.ForDataRoot(Path.GetDirectoryName(Path.GetDirectoryName(_root)!)!);
    private static string StateDomain(string user,int account)=>"mal-state:"+user+":"+account.ToString(CultureInfo.InvariantCulture);
    private ArchiveState? ReadState(string user)
    {
        var account=_mal.LinkedMalAccountId(user);if(account<=0)return null;
        var domain=StateDomain(user,account);var path=StatePath(user);
        ArchiveDb.ImportSource(domain,()=>{
            if(!File.Exists(path))return Array.Empty<UnitedCatalogStore.SourceRow>();
            var old=JsonSerializer.Deserialize<ArchiveState>(File.ReadAllText(path))??throw new IOException("Invalid MAL archive state");
            if(old.MalUserId!=account)throw new IOException("Invalid MAL archive state owner");
            return new[]{new UnitedCatalogStore.SourceRow(user,"state",JsonSerializer.Serialize(old))};
        });
        var row=ArchiveDb.ReadSourceRecord(domain,user,"state");return row is null?null:UnitedCatalogStore.ReadSourceValue<ArchiveState>(row);
    }
    private void SaveState(string user,ArchiveState state)
    {
        var domain=StateDomain(user,state.MalUserId);ArchiveDb.ImportSource(domain,()=>Array.Empty<UnitedCatalogStore.SourceRow>());
        ArchiveDb.WriteSource(domain,new[]{new UnitedCatalogStore.SourceRow(user,"state",JsonSerializer.Serialize(state))});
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
        var now = DateTimeOffset.UtcNow;
        var daily = Path.Combine(dir, "daily", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".json");
        var monthly = Path.Combine(dir, "monthly", now.ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".json");
        if(justRefreshed||!File.Exists(daily)||!File.Exists(monthly))
        {
            var archive=_mal.ReadLocalArchive(user,accountId??_mal.LinkedMalAccountId(user));if(archive is null)return;
            var bytes=SnapshotBytes(archive.Account,archive.Username,archive.Entries,archive.Complete,archive.AsOf,now,archive.FullReadStarted);
            if(justRefreshed||!File.Exists(daily))AtomicWriteAsync(daily,bytes,CancellationToken.None).GetAwaiter().GetResult();
            if(justRefreshed||!File.Exists(monthly))AtomicWriteAsync(monthly,bytes,CancellationToken.None).GetAwaiter().GetResult();
        }
        Prune(Path.Combine(dir, "daily"), DateTime.DaysInMonth(now.Year, now.Month));
        Prune(Path.Combine(dir, "monthly"), MisioFlixBackupService.MonthlyKeep);
    }

    private static string AccountKey(string user,int account)=>user+":"+account.ToString(CultureInfo.InvariantCulture);

    // Called only by the hosted scheduler. Navigation does not run the scheduler.
    // Daily/monthly backup retention is local; remote reads are seven days apart
    // after a successful full synchronization. A failed scheduled read is retried
    // no sooner than 24h while the server is running; manual refresh bypasses that.
    public void CheckDue(string userId)
    {
        var user=Normalize(userId);if(!_mal.Connected(user))return;
        var account=_mal.LinkedMalAccountId(user);var key=AccountKey(user,account);
        var now=DateTimeOffset.UtcNow;var old=ReadState(user);
        if(old is not null&&old.MalUserId==account&&now-old.LastSuccessUtc<DueInterval&&_mal.ReadLocalArchive(user,account)?.Complete==true)
        {
            // Backup retention is not a remote synchronization.
            if(!File.Exists(Path.Combine(FolderForAccount(user,account),"daily",now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+".json")))
                try{MaintainCopies(user,account);}catch(IOException){}
            return;
        }
        if(_attempts.TryGetValue(key,out var last)&&now-last<RetryInterval)return;
        _=ObserveScheduledAsync(user,account);
    }

    private async Task ObserveScheduledAsync(string user,int account)
    {
        try{await StartRefresh(user,account,false).ConfigureAwait(false);}
        catch(Exception ex){_logger.LogWarning("MisioFlix MAL archive refresh failed ({ErrorType})",ex.GetType().Name);}
    }

    // Forced requests from a button or an OAuth callback share a pending pull for
    // the same identity. A browser cancellation does not start a duplicate pull.
    private Task<bool> StartRefresh(string user,int account,bool force)
    {
        var key=AccountKey(user,account);
        return _running.GetOrAdd(key,_=>new Lazy<Task<bool>>(()=>RefreshFlightAsync(user,account,key,force),LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }
    public Task<bool> RefreshNowAsync(string userId,CancellationToken cancel)
    {
        var user=Normalize(userId);if(!_mal.Connected(user))throw new InvalidOperationException("MAL nie jest połączony");
        return StartRefresh(user,_mal.LinkedMalAccountId(user),true).WaitAsync(cancel);
    }
    // Compatibility callers from the old Home startup protocol only read local data.
    public Task<bool> RefreshForHomeAsync(string userId,CancellationToken cancel)
    {
        Normalize(userId);cancel.ThrowIfCancellationRequested();return Task.FromResult(false);
    }

    private async Task<bool> RefreshFlightAsync(string user,int requestedAccount,string key,bool force)
    {
        try
        {
            var gate=FileGate(user);await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if(!_mal.Connected(user)||_mal.LinkedMalAccountId(user)!=requestedAccount)throw new UnauthorizedAccessException("Zmieniono konto MAL");
                var old=ReadState(user);
                if(!force&&old is not null&&old.MalUserId==requestedAccount&&DateTimeOffset.UtcNow-old.LastSuccessUtc<DueInterval&&_mal.ReadLocalArchive(user,requestedAccount)?.Complete==true)return false;
                _attempts[key]=DateTimeOffset.UtcNow;
                return await RefreshAsync(user,CancellationToken.None).ConfigureAwait(false);
            }
            finally{gate.Release();}
        }
        catch(Exception ex)
        {
            _errors[key]=ex is UnauthorizedAccessException?"Konto MAL wymaga ponownego połączenia":"Nie udało się odświeżyć MAL — zachowano poprzednią kopię";
            throw;
        }
        finally{_running.TryRemove(key,out _);}
    }

    // FileGate is held across the GET and publication, so a full pull cannot
    // overwrite a newer manual edit. Only this path performs paginated GETs.
    private async Task<bool> RefreshAsync(string user,CancellationToken cancel)
    {
        var connection=await _mal.GetConnectionAsync(user,cancel,refreshProfile:false).ConfigureAwait(false);
        if(!connection.Connected||connection.MalUserId is not >0)throw new UnauthorizedAccessException("MAL nie jest połączony");
        var readStarted=DateTimeOffset.UtcNow;
        var downloaded=await _mal.FetchFullArchiveAsync(user,cancel).ConfigureAwait(false);
        if(downloaded.MalUserId != connection.MalUserId || _mal.LinkedMalAccountId(user)!=downloaded.MalUserId)
            throw new InvalidOperationException("Zmieniono konto MAL podczas backupu; zachowano starą kopię");
        var now=DateTimeOffset.UtcNow;var account=downloaded.MalUserId;
        var previous=_mal.ReadLocalArchive(user,account);
        var changed=previous is null||!previous.Complete||previous.Username!=downloaded.Username||previous.Entries.Count!=downloaded.Entries.Count||
            downloaded.Entries.Any(x=>!previous.Entries.TryGetValue(x.Key,out var row)||!JsonElement.DeepEquals(row,x.Value));
        if(changed)
        {
            _mal.WriteLocalArchive(user,new MisioFlixMalService.LocalArchive(account,true,downloaded.Entries,readStarted,downloaded.Username,readStarted,readStarted));
            UnitedSourceClock.NotifyProfile(Guid.Parse(user));
        }
        // No-change full pulls advance the scheduler, not the catalogue revision.
        var state=new ArchiveState(now,downloaded.Entries.Count,account,downloaded.Username);SaveState(user,state);
        MaintainCopies(user,account,justRefreshed:true);_errors.TryRemove(AccountKey(user,account),out _);
        return changed;
    }
    private static byte[] SnapshotBytes(int account,string username,Dictionary<int,JsonElement> entries,bool complete,DateTimeOffset asOf,DateTimeOffset now,DateTimeOffset? fullReadStarted=null)
        =>JsonSerializer.SerializeToUtf8Bytes(new{schemaVersion=1,source="MyAnimeList",readOnly=true,complete,
            exportedAtUtc=now.ToString("O",CultureInfo.InvariantCulture),readStartedAtUtc=asOf.ToString("O",CultureInfo.InvariantCulture),fullReadStartedAtUtc=(fullReadStarted??asOf).ToString("O",CultureInfo.InvariantCulture),
            account=new{malUserId=account,username},itemCount=entries.Count,entries},new JsonSerializerOptions{WriteIndented=true});

    // The only write to MAL is the explicitly authorized editor. It updates the
    // corresponding local entry using the PATCH response, never pulls the list.
    public async Task<(MalEntry Entry,bool LocalSaved,bool NeedsPlanObservation)> UpdateItemAsync(string userId,int malId,MalUpdate edit,int expectedAccount,CancellationToken cancel)
    {
        var user=Normalize(userId);var account=expectedAccount;if(account<=0||_mal.LinkedMalAccountId(user)!=account)throw new UnauthorizedAccessException("Zmieniono konto MAL");
        var gate=FileGate(user);await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var localSaved=false;var needsPlanObservation=false;
            var entry=await _mal.UpdateAsync(user,malId,edit,account,async response=>{
                var confirmed=MisioFlixMalService.ReadEntry(malId,response);
                try{
                    var previous=_mal.ReadLocalArchive(user,account);
                    var rows=previous is null?new Dictionary<int,JsonElement>():new Dictionary<int,JsonElement>(previous.Entries);
                    var row=rows.TryGetValue(malId,out var stored)?JsonNode.Parse(stored.GetRawText())!.AsObject():new JsonObject{["node"]=new JsonObject{["id"]=malId}};
                    var status=row["list_status"]?.AsObject()??new JsonObject();
                    if(row["list_status"] is null)row["list_status"]=status;
                    var wasPlan=status["status"]?.GetValue<string>()=="plan_to_watch";
                    var priorPlanDate=wasPlan?LocalPlanDate(JsonSerializer.SerializeToElement(row)):null;
                    // Do not attribute an old non-plan timestamp to a new plan
                    // if MAL omits updated_at in its PATCH response.
                    if(!wasPlan&&edit.Status=="plan_to_watch"&&!response.TryGetProperty("updated_at",out _))status.Remove("updated_at");
                    // A missing explicitly edited counter is unknown, not a
                    // fabricated zero or the stale value from the old archive.
                    foreach(var (name,edited) in new[]{("status",edit.Status is not null),("score",edit.Score.HasValue),("num_episodes_watched",edit.EpisodesWatched.HasValue),("num_times_rewatched",edit.TimesRewatched.HasValue)})
                        if(edited&&!response.TryGetProperty(name,out _))status.Remove(name);
                    foreach(var property in response.EnumerateObject())status[property.Name]=JsonNode.Parse(property.Value.GetRawText());
                    // Preserve the original plan date when only score/progress was
                    // edited. A confirmed new plan without updated_at has a local
                    // observation time, NOT a fabricated remote timestamp.
                    var now=DateTimeOffset.UtcNow;
                    var isPlan=status["status"]?.GetValue<string>()=="plan_to_watch";
                    if(isPlan)
                    {
                        var observed=priorPlanDate??LocalPlanDate(JsonSerializer.SerializeToElement(row))??now;
                        row["misioflix_plan_observed_at"]=observed.ToString("O",CultureInfo.InvariantCulture);
                    }
                    else row.Remove("misioflix_plan_observed_at");
                    var updated=JsonSerializer.SerializeToElement(row);
                    // Do not fabricate MAL metadata for a newly added title.
                    if(!updated.GetProperty("list_status").TryGetProperty("status",out var stateValue)||stateValue.ValueKind!=JsonValueKind.String)
                        throw new JsonException("Brak potwierdzonego statusu MAL");
                    confirmed=MisioFlixMalService.ReadEntry(malId,updated.GetProperty("list_status"));
                    // The plan observation is persisted in the same archive transaction.
                    // No second watchlist write or unknown-scope clock invalidation.
                    needsPlanObservation=false;
                    if(previous is not null&&rows.TryGetValue(malId,out var before)&&JsonElement.DeepEquals(before,updated)&&row.ContainsKey("misioflix_confirmed_at")){localSaved=true;return confirmed;}
                    row["misioflix_confirmed_at"]=now.ToString("O",CultureInfo.InvariantCulture);
                    updated=JsonSerializer.SerializeToElement(row);
                    rows[malId]=updated;
                    var connection=await _mal.ReadLocalConnectionAsync(user,CancellationToken.None).ConfigureAwait(false);
                    _mal.WriteLocalArchive(user,new MisioFlixMalService.LocalArchive(account,previous?.Complete==true,rows,now,connection.Username??previous?.Username??"",previous?.FullReadStarted??DateTimeOffset.MinValue,previous?.BaseAsOf??now),malId);
                    localSaved=true;UnitedSourceClock.NotifyProfile(Guid.Parse(user));
                    // A partial edit does NOT reset the seven-day full-pull clock.
                    var state=ReadState(user);
                    if(state is not null&&state.MalUserId==account&&state.Count!=rows.Count)SaveState(user,state with{Count=rows.Count});
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException){
                    _logger.LogWarning("MAL edit committed; local persistence failed ({ErrorType})",ex.GetType().Name);
                }
                return confirmed;
            },cancel).ConfigureAwait(false);
            return (entry,localSaved,needsPlanObservation);
        }
        finally{gate.Release();}
    }

    public ArchiveInfo GetInfo(string userId)
    {
        var user = Normalize(userId);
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
            _errors.TryGetValue(AccountKey(user,_mal.LinkedMalAccountId(user)), out var error) ? error : null, files.ToArray());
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
        public DateTimeOffset SnapshotAsOfUtc { get; init; } = DateTimeOffset.MinValue;
        public Dictionary<int,DateTimeOffset> EntryConfirmedAt { get; init; } = new();
        // Release date (node), not the user's viewing start_date (list_status).
        public Dictionary<int,string> PremiereDates { get; init; } = new();
#if UNITED_ENGINE_DEVELOPMENT
        internal global::MisioFlix.United.Development.MalArchiveConsumed? ConsumedArchive {get;init;}
#endif
    }

    internal string? UnitedArchiveStamp(string userId)
    {
        try
        {
            var user=Normalize(userId);var linked=_mal.LinkedMalAccountId(user);
            var accounts=linked>0?new[]{linked}:_mal.ArchivedAccounts(user);if(accounts.Length>32)return null;
            return JsonSerializer.Serialize(new{linked,files=accounts.Select(account=>new{account,stamp=_mal.ArchiveRevision(user,account)})});
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or Microsoft.Data.Sqlite.SqliteException){return null;}
    }

    private static DateTimeOffset? LocalDate(JsonElement row,string key)
        =>row.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String&&DateTimeOffset.TryParse(value.GetString(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var at)?at:null;
    private static DateTimeOffset? LocalPlanDate(JsonElement row)
        =>LocalDate(row,"misioflix_plan_observed_at")??(row.TryGetProperty("list_status",out var status)&&status.ValueKind==JsonValueKind.Object?LocalDate(status,"updated_at"):null);

    public ArchivedWatchStatuses? ReadWatchStatuses(string userId, bool watchlistOnly = false
#if UNITED_ENGINE_DEVELOPMENT
        ,bool observeUnitedSource=false
#endif
        )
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
            if (_mal.Connected(user)) return null;
            var ids = _mal.ArchivedAccounts(user);
            if (ids.Length != 1) return null; // no ambiguous historical accounts
            accountId = ids[0];
        }
        try
        {
            var snapshot=_mal.ReadLocalArchive(user,accountId);if(snapshot is null)return null;
            var entries=snapshot.Entries;var expected=entries.Count;var readStarted=snapshot.FullReadStarted;
            var statuses = new Dictionary<int, string>();
            var scores = new Dictionary<int,int>();
            var rewatchesRaw = new Dictionary<int,int>();
            var completions = new Dictionary<int,MisioFlixWatchHistoryService.MalProgress>();
            var viewingDates = new Dictionary<int,DateTimeOffset>();
            var planDates = new Dictionary<int,DateTimeOffset>();
            var premiereDates = new Dictionary<int,string>();
            var confirmedDates = new Dictionary<int,DateTimeOffset>();
            foreach (var node in entries)
            {
                var id=node.Key;
                if (node.Value.ValueKind != JsonValueKind.Object ||
                    !node.Value.TryGetProperty("list_status", out var info) ||
                    info.ValueKind != JsonValueKind.Object ||
                    !info.TryGetProperty("status", out var value) ||
                    value.ValueKind != JsonValueKind.String) continue;
                statuses[id] = value.GetString() ?? "";
                if(statuses[id]=="plan_to_watch"&&LocalPlanDate(node.Value) is DateTimeOffset plannedAt)planDates[id]=plannedAt;
                if(LocalDate(node.Value,"misioflix_confirmed_at") is DateTimeOffset confirmedAt)confirmedDates[id]=confirmedAt;
                if (watchlistOnly) continue;
                if(info.TryGetProperty("score",out var score)&&score.ValueKind==JsonValueKind.Number&&score.TryGetInt32(out var points)&&points is >=0 and <=10)scores[id]=points;
                if (node.Value.TryGetProperty("node", out var animeNode) && animeNode.ValueKind == JsonValueKind.Object &&
                    animeNode.TryGetProperty("start_date", out var premiere) && premiere.ValueKind == JsonValueKind.String &&
                    premiere.GetString() is { } premiereText)
                    premiereDates[id] = premiereText;
                var rewatching=info.TryGetProperty("is_rewatching",out var rw) && rw.ValueKind==JsonValueKind.True;
                int? episodes=info.TryGetProperty("num_episodes_watched",out var eps)&&eps.ValueKind==JsonValueKind.Number&&eps.TryGetInt32(out var ep)&&ep>=0?ep:null;
                if (info.TryGetProperty("num_times_rewatched",out var rawRewatches) && rawRewatches.ValueKind == JsonValueKind.Number && rawRewatches.TryGetInt32(out var rawCount) && rawCount >= 0) rewatchesRaw[id]=rawCount;
                int? count=info.TryGetProperty("num_times_rewatched",out var rewatches)&&rewatches.ValueKind==JsonValueKind.Number&&rewatches.TryGetInt32(out var n)&&n>=0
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
            return new ArchivedWatchStatuses(accountId, snapshot.Username,
                snapshot.AsOf.ToString("O", CultureInfo.InvariantCulture), statuses, completions) { Complete=snapshot.Complete&&statuses.Count==expected, Scores=scores, RewatchCounts=rewatchesRaw, ViewingDates=viewingDates, PremiereDates=premiereDates, PlanDates=planDates,ReadStartedAtUtc=readStarted,SnapshotAsOfUtc=snapshot.AsOf,EntryConfirmedAt=confirmedDates
#if UNITED_ENGINE_DEVELOPMENT
                ,ConsumedArchive=observeUnitedSource?ConsumedArchive():null
#endif
            };
#if UNITED_ENGINE_DEVELOPMENT
            global::MisioFlix.United.Development.MalArchiveConsumed ConsumedArchive()
            {
                using var digest=new global::MisioFlix.United.Development.MalArchiveContentHasher(Guid.Parse(user),snapshot.Account,
                    snapshot.Complete,snapshot.AsOf,snapshot.Username,snapshot.FullReadStarted,snapshot.BaseAsOf);
                foreach(var pair in entries.OrderBy(x=>x.Key.ToString(CultureInfo.InvariantCulture),StringComparer.Ordinal))
                    digest.Entry(pair.Key.ToString(CultureInfo.InvariantCulture),pair.Value.GetRawText());
                return digest.Finish();
            }
#endif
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
        if(kind=="current")
        {
            cancel.ThrowIfCancellationRequested();var archive=_mal.ReadLocalArchive(user,_mal.LinkedMalAccountId(user));if(archive is null)return null;
            return (SnapshotBytes(archive.Account,archive.Username,archive.Entries,archive.Complete,archive.AsOf,DateTimeOffset.UtcNow,archive.FullReadStarted),"misioflix-mal-"+kind+"-"+key+".json");
        }
        var path = Path.Combine(Folder(user), kind, key + ".json");
        if (!File.Exists(path)) return null;
        return (await File.ReadAllBytesAsync(path, cancel).ConfigureAwait(false),
            "misioflix-mal-" + kind + "-" + key + ".json");
    }
}
