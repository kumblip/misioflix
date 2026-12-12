using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.WebUtilities;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.MisioFlix.Services;

/// <summary>
/// A single MAL API application, independent OAuth sessions and token/cache storage per Jellyfin user.
/// Credentials are never sent to MisioFlix clients, and no process-wide "current MAL user" exists.
/// </summary>
public sealed class MisioFlixMalService
{
    private const string AuthorizeUrl = "https://myanimelist.net/v1/oauth2/authorize";
    private const string TokenUrl = "https://myanimelist.net/v1/oauth2/token";
    private const string ApiUrl = "https://api.myanimelist.net/v2/";
    private readonly HttpClient _client;
    private readonly string _folder;

    private static readonly ConcurrentDictionary<string, AuthPending> Pending = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> TokenLocks = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ListLocks = new();
    // Only account linking needs a global check for duplicate MAL identities.
    // Regular list reads/writes and token refreshes for different Jellyfin users run concurrently.
    private static readonly SemaphoreSlim AccountLinkGate = new(1, 1);
    private sealed record AuthPending(string UserId, string Verifier, DateTimeOffset Expires, string Redirect);
    private sealed record TokenRecord(string AccessToken, string RefreshToken, DateTimeOffset Expires,
        int MalUserId = 0, string MalUsername = "");
    private sealed record MalIdentity(int Id, string Username);
    internal sealed record LocalArchive(int Account, bool Complete, Dictionary<int,JsonElement> Entries,
        DateTimeOffset AsOf, string Username, DateTimeOffset FullReadStarted,DateTimeOffset BaseAsOf);
    private sealed record LocalCache(long Length,string Version, LocalArchive Snapshot);
    private static readonly ConcurrentDictionary<string,LocalCache> LocalArchives = new();
    private static readonly object LocalArchiveGate = new();
    public sealed record MalConnection(bool Connected, int? MalUserId, string? Username);

    public MisioFlixMalService(HttpClient client, IApplicationPaths app)
    {
        _client = client;
        _folder = Path.Combine(app.DataPath, "misioflix", "mal");
    }

    private static string UserId(string id) => Guid.TryParse(id, out var guid)
        ? guid.ToString("N") : throw new UnauthorizedAccessException("Nieprawidłowy użytkownik Jellyfin");
    private string TokenPath(string userId) => Path.Combine(_folder, UserId(userId) + ".json");
    private static SemaphoreSlim TokenLock(string user) => TokenLocks.GetOrAdd(user, _ => new SemaphoreSlim(1, 1));
    private static SemaphoreSlim ListLock(string user) => ListLocks.GetOrAdd(user, _ => new SemaphoreSlim(1, 1));
    private string LocalArchivePath(string user,int account) => Path.Combine(_folder,"archive",UserId(user),account.ToString(CultureInfo.InvariantCulture),"current.json");
    internal void InvalidateLocalArchive(string user,int account)
    {
        lock(LocalArchiveGate) LocalArchives.TryRemove(LocalArchivePath(user,account),out _);
    }
    // The durable archive, not a TTL-based API cache. The exact profile and MAL
    // account are part of the key; never interpret an incomplete list as empty.
    private UnitedCatalogStore ArchiveDb=>UnitedCatalogStore.ForDataRoot(Path.GetDirectoryName(_folder)!);
    private static string ArchiveDomain(string user,int account)=>"mal-archive:"+user+":"+account.ToString(CultureInfo.InvariantCulture);
    private sealed record ArchiveMeta(int Account,bool Complete,DateTimeOffset AsOf,string Username,DateTimeOffset FullReadStarted,DateTimeOffset BaseAsOf,string Revision);
    private static UnitedCatalogStore.SourceRow ArchiveRow(string user,string key,object value)=>new(user,key,JsonSerializer.Serialize(value));
    private static ArchiveMeta Meta(LocalArchive snapshot)=>new(snapshot.Account,snapshot.Complete,snapshot.AsOf,snapshot.Username,snapshot.FullReadStarted,snapshot.BaseAsOf,Guid.NewGuid().ToString("N"));
    private static IEnumerable<UnitedCatalogStore.SourceRow> ArchiveRows(string user,LocalArchive snapshot)=>snapshot.Entries.Select(x=>ArchiveRow(user,x.Key.ToString(CultureInfo.InvariantCulture),x.Value)).Append(ArchiveRow(user,"meta",Meta(snapshot)));
    private string EnsureArchiveMigrated(string user,int account)
    {
        var domain=ArchiveDomain(user,account);
        ArchiveDb.ImportSource(domain,()=>{
            var old=ReadLegacyArchive(user,account);
            if(old is null&&File.Exists(LocalArchivePath(user,account)))throw new IOException("Invalid legacy MAL archive; retained for recovery");
            return old is null?Array.Empty<UnitedCatalogStore.SourceRow>():ArchiveRows(user,old);
        });return domain;
    }
    internal int[] ArchivedAccounts(string userId)
    {
        var user=UserId(userId);var folder=Path.Combine(_folder,"archive",user);var prefix="mal-archive:"+user+":";
        var legacy=Directory.Exists(folder)?Directory.EnumerateDirectories(folder).Select(x=>Path.GetFileName(x)):Array.Empty<string>();
        return legacy.Concat(ArchiveDb.SourceDomains(prefix).Select(x=>x[prefix.Length..])).Select(x=>int.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out var id)?id:0).Where(x=>x>0).Distinct().OrderBy(x=>x).ToArray();
    }
    internal string? ArchiveRevision(string userId,int account)
    {
        var user=UserId(userId);if(account<=0)return null;var domain=EnsureArchiveMigrated(user,account);
        return ArchiveDb.ReadSourceRecord(domain,user,"meta") is { } row?UnitedCatalogStore.ReadSourceValue<ArchiveMeta>(row).Revision:"absent";
    }
#if UNITED_ENGINE_DEVELOPMENT
    // Unlike the legacy LinkedMalAccountId convenience method, distinguish a
    // missing token file from unreadable/corrupt or not-yet-identified data.
    // Read only the public link identity; do not hash or retain credentials.
    internal global::MisioFlix.United.Development.MalLinkObservation? ReadUnitedMalLinkForObservation(string userId)
    {
        try{return global::MisioFlix.United.Development.MalLinkObservation.ParseLinkedIdentity(File.ReadAllText(TokenPath(userId)));}
        catch(FileNotFoundException){return new(0,null);}
        catch(DirectoryNotFoundException){return new(0,null);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return null;}
    }
    // Verify the exact selected status receipts against the CURRENT local
    // account archive. No HTTP, cache hydration, migration or full read.
    // The returned guard compares metadata at wire publication: all
    // authoritative archive writes replace its revision in the same tx.
    internal Func<bool>? VerifyUnitedMalFrames(string userId,int account,IReadOnlyDictionary<int,string> expected)
    {
        if(expected.Count==0)return ()=>LinkedMalAccountId(userId)==account;
        if(account<=0||expected.Count>128||expected.Keys.Any(id=>id<=0)||LinkedMalAccountId(userId)!=account)return null;
        var user=UserId(userId);var domain=ArchiveDomain(user,account);
        var keys=expected.Keys.Select(id=>id.ToString(CultureInfo.InvariantCulture)).Append("meta").ToArray();
        var rows=ArchiveDb.ReadSourceRecordsBounded(domain,user,keys);
        if(rows is null||rows["meta"] is not { } raw)return null;
        var meta=JsonSerializer.Deserialize<ArchiveMeta>(raw);
        if(meta is null||meta.Account!=account||!meta.Complete||!Guid.TryParseExact(meta.Revision,"N",out var revision)||revision==Guid.Empty)return null;
        foreach(var (id,status) in expected)
        {
            var json=rows[id.ToString(CultureInfo.InvariantCulture)];
            if(json is null){if(status!="absent")return null;continue;}
            using var doc=JsonDocument.Parse(json);var entry=doc.RootElement;
            if(entry.ValueKind!=JsonValueKind.Object||!entry.TryGetProperty("node",out var node)||node.ValueKind!=JsonValueKind.Object||
               !node.TryGetProperty("id",out var nodeId)||nodeId.ValueKind!=JsonValueKind.Number||!nodeId.TryGetInt32(out var actual)||actual!=id||
               !entry.TryGetProperty("list_status",out var list)||list.ValueKind!=JsonValueKind.Object||
               !list.TryGetProperty("status",out var state)||state.ValueKind!=JsonValueKind.String||
               state.GetString()!=status||status=="absent")return null;
        }
        bool Current()
        {
            try{return LinkedMalAccountId(userId)==account&&ArchiveDb.ReadSourceRecordsBounded(domain,user,new[]{"meta"}) is { } latest&&
                latest["meta"]==raw&&LinkedMalAccountId(userId)==account;}
            catch(Exception ex) when(ex is IOException or InvalidOperationException or JsonException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException){return false;}
        }
        return Current()?Current:null;
    }
#endif
    internal LocalArchive? ReadLocalArchive(string userId,int account)
    {
        var user=UserId(userId);if(account<=0)return null;var path=LocalArchivePath(user,account);
        lock(LocalArchiveGate)
        {
            var domain=EnsureArchiveMigrated(user,account);
            var metaRow=ArchiveDb.ReadSourceRecord(domain,user,"meta");if(metaRow is null)return null;
            var meta=UnitedCatalogStore.ReadSourceValue<ArchiveMeta>(metaRow);if(meta.Account!=account)throw new IOException("Invalid MAL archive owner");
            if(LocalArchives.TryGetValue(path,out var hit)&&hit.Version==meta.Revision)return hit.Snapshot;
            // Single read transaction/snapshot includes both entries and metadata.
            var records=ArchiveDb.ReadSource(domain,user);meta=UnitedCatalogStore.ReadSourceValue<ArchiveMeta>(records.Single(x=>x.Key=="meta"));
            var entries=records.Where(x=>x.Key!="meta").ToDictionary(x=>int.Parse(x.Key,CultureInfo.InvariantCulture),UnitedCatalogStore.ReadSourceValue<JsonElement>);
            var snapshot=new LocalArchive(account,meta.Complete,entries,meta.AsOf,meta.Username,meta.FullReadStarted,meta.BaseAsOf);
            var bytes=records.Sum(x=>2L*x.Json.Length);while(LocalArchives.Count>=16||LocalArchives.Values.Sum(x=>x.Length)+bytes>32L*1024*1024){var key=LocalArchives.Keys.FirstOrDefault();if(key is null)break;LocalArchives.TryRemove(key,out _);}
            if(bytes<=32L*1024*1024)LocalArchives[path]=new(bytes,meta.Revision,snapshot);return snapshot;
        }
    }
    internal void WriteLocalArchive(string userId,LocalArchive snapshot,int? changedId=null)
    {
        var user=UserId(userId);var account=snapshot.Account;if(account<=0)throw new ArgumentException("Invalid MAL account");
        lock(LocalArchiveGate)
        {
            var domain=EnsureArchiveMigrated(user,account);
            var previousMeta=ArchiveDb.ReadSourceRecord(domain,user,"meta");
#if UNITED_ENGINE_DEVELOPMENT
            // The archive lock serializes writers, and SQLite additionally
            // compares the observed revision in the atomic ingress transaction.
            var expected=previousMeta is null?"absent":UnitedCatalogStore.ReadSourceValue<ArchiveMeta>(previousMeta).Revision;
            if(changedId is not null&&previousMeta is null&&snapshot.Entries.Count!=1)
                throw new IOException("Invalid initial partial MAL archive");
            var entries=changedId is int changed
                ?new Dictionary<int,string>{{changed,JsonSerializer.Serialize(snapshot.Entries[changed])}}
                :snapshot.Entries.ToDictionary(x=>x.Key,x=>JsonSerializer.Serialize(x.Value));
            if(!ArchiveDb.TryWriteMalSource(Guid.Parse(user),account,expected,JsonSerializer.Serialize(Meta(snapshot)),entries,changedId))
#endif
            {
                if(changedId is int id&&previousMeta is not null)
                    ArchiveDb.WriteSource(domain,new[]{ArchiveRow(user,id.ToString(CultureInfo.InvariantCulture),snapshot.Entries[id]),ArchiveRow(user,"meta",Meta(snapshot))});
                else ArchiveDb.WriteSource(domain,ArchiveRows(user,snapshot),replaceOwner:user);
            }
            LocalArchives.TryRemove(LocalArchivePath(user,account),out _);
        }
    }
    private LocalArchive? ReadLegacyArchive(string userId,int account)
    {
        var user=UserId(userId);if(account<=0)return null;
        var path=LocalArchivePath(user,account);
        lock(LocalArchiveGate)
        {
            try
            {
                var f=new FileInfo(path);if(!f.Exists)return null;
                var folder=Path.GetDirectoryName(path)!;var version=MalArchiveEntryDisk.Version(folder);if(version is null)return null;
                if(LocalArchives.TryGetValue(path,out var hit)&&hit.Version==version.Value.Version)return hit.Snapshot;
                using var doc=JsonDocument.Parse(File.ReadAllText(path));var root=doc.RootElement;
                if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("account",out var identity)||identity.ValueKind!=JsonValueKind.Object||
                    !identity.TryGetProperty("malUserId",out var mid)||mid.ValueKind!=JsonValueKind.Number||!mid.TryGetInt32(out var actual)||actual!=account||
                    !root.TryGetProperty("entries",out var items)||items.ValueKind!=JsonValueKind.Object||
                    !root.TryGetProperty("itemCount",out var count)||count.ValueKind!=JsonValueKind.Number||!count.TryGetInt32(out var total)||total<0)return null;
                var rows=new Dictionary<int,JsonElement>();
                foreach(var entry in items.EnumerateObject()){
                    if(!int.TryParse(entry.Name,NumberStyles.None,CultureInfo.InvariantCulture,out var id)||id<=0||
                       entry.Value.ValueKind!=JsonValueKind.Object||!entry.Value.TryGetProperty("list_status",out var status)||status.ValueKind!=JsonValueKind.Object||
                       !status.TryGetProperty("status",out var state)||state.ValueKind!=JsonValueKind.String||
                       !entry.Value.TryGetProperty("node",out var anime)||anime.ValueKind!=JsonValueKind.Object||!anime.TryGetProperty("id",out var nodeId)||nodeId.ValueKind!=JsonValueKind.Number||!nodeId.TryGetInt32(out var parsedId)||parsedId!=id||!rows.TryAdd(id,entry.Value.Clone()))return null;
                }
                if(rows.Count!=total)return null;
                var complete=!root.TryGetProperty("complete",out var full)||full.ValueKind==JsonValueKind.True;
                var asOf=root.TryGetProperty("readStartedAtUtc",out var read)&&read.ValueKind==JsonValueKind.String&&DateTimeOffset.TryParse(read.GetString(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var stamp)?stamp:DateTimeOffset.MinValue;
                var name=identity.TryGetProperty("username",out var username)&&username.ValueKind==JsonValueKind.String?username.GetString()??"":"";
                // Older archives have only readStartedAtUtc. A manual entry edit
                // must not advance the authoritative full-list observation floor.
                var fullRead=root.TryGetProperty("fullReadStartedAtUtc",out var floor)&&floor.ValueKind==JsonValueKind.String&&DateTimeOffset.TryParse(floor.GetString(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var fullStamp)?fullStamp:asOf;
                if(fullRead>asOf)return null;
                var baseAsOf=asOf;
                if(!MalArchiveEntryDisk.TryRead(folder,account,baseAsOf,rows,ref asOf)||MalArchiveEntryDisk.Version(folder)!=version)return null;
                var snapshot=new LocalArchive(account,complete,rows,asOf,name,fullRead,baseAsOf);
                // Bound the optional RAM index; the durable file is never evicted.
                while(LocalArchives.Count>=16||LocalArchives.Values.Sum(x=>x.Length)+version.Value.Bytes>32L*1024*1024){var key=LocalArchives.Keys.FirstOrDefault();if(key is null)break;LocalArchives.TryRemove(key,out _);}
                if(version.Value.Bytes<=32L*1024*1024)LocalArchives[path]=new(version.Value.Bytes,version.Value.Version,snapshot);
                return snapshot;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){return null;}
        }
    }
    private LocalArchive? ReadLinkedArchive(string userId)
    {
        var user=UserId(userId);var account=LinkedMalAccountId(user);var archive=ReadLocalArchive(user,account);
        return LinkedMalAccountId(user)==account?archive:null;
    }
    private static string RandomUrlSafe(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static (string clientId, string secret, string redirect) Settings()
    {
        var c = Plugin.Instance?.Configuration ?? throw new InvalidOperationException("Brak konfiguracji MisioFlix");
        var clientId = (c.MalClientId ?? "").Trim();
        var redirect = (c.MalRedirectUri ?? "").Trim();
        var valid = Uri.TryCreate(redirect, UriKind.Absolute, out var url)
            && url is not null
            && string.IsNullOrWhiteSpace(url.UserInfo)
            && string.IsNullOrEmpty(url.Query) && string.IsNullOrEmpty(url.Fragment)
            && ((url.IsLoopback && (url.Scheme == "http" || url.Scheme == "https"))
                || (url.AbsolutePath.EndsWith("/MisioFlix/api/mal/callback", StringComparison.OrdinalIgnoreCase)
                    && (url.Scheme == "https" || (url.Scheme == "http" && url.Host.IndexOf('.') < 0))));
        if (string.IsNullOrWhiteSpace(clientId) || !valid)
            throw new InvalidOperationException("Ustaw Client ID i callback MAL: http://localhost:8765/callback (tryb ręczny) albo adres działającego serwera MisioFlix.");
        return (clientId, c.MalClientSecret ?? "", redirect);
    }

    private static bool ManualRedirect(string redirect) => new Uri(redirect).IsLoopback;

    private static string Query(IDictionary<string, string> values) => string.Join("&", values.Select(kv =>
        Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));

    public (string url, string message, bool manual) Start(string userId)
    {
        var (id, _, redirect) = Settings();
        foreach (var kv in Pending.Where(kv => kv.Value.Expires < DateTimeOffset.UtcNow).ToArray())
            Pending.TryRemove(kv.Key, out _);
        if (Pending.Count > 1000) throw new InvalidOperationException("Zbyt wiele prób łączenia MAL. Spróbuj ponownie.");
        var state = RandomUrlSafe(32);
        // MAL officially supports PKCE plain; S256 is not supported by this provider.
        var verifier = RandomUrlSafe(48);
        Pending[state] = new AuthPending(UserId(userId), verifier, DateTimeOffset.UtcNow.AddMinutes(10), redirect);
        var parameters = new Dictionary<string, string> {
            ["response_type"] = "code", ["client_id"] = id, ["redirect_uri"] = redirect,
            ["code_challenge"] = verifier, ["code_challenge_method"] = "plain", ["state"] = state
        };
        var manual = ManualRedirect(redirect);
        return (AuthorizeUrl + "?" + Query(parameters),
            manual ? "Po autoryzacji skopiuj cały adres z paska przeglądarki (nawet jeśli localhost nie odpowiada) i wklej go w MisioFlix. Ważność próby: 10 minut."
                   : "Po udzieleniu dostępu wróć do MisioFlix i wybierz Odśwież MAL.",
            manual);
    }

    // Existing HTTPS callback remains supported for users who already configured a domain.
    public Task<string> FinishAsync(string code, string state, CancellationToken cancel)
        => FinishCoreAsync(code, state, expectedUser: null, manual: false, cancel);

    /// <summary>
    /// Accept the full localhost redirect URL after OAuth consent. This is an authenticated
    /// POST body, never a URL query to the MisioFlix server or a browser-stored access token.
    /// </summary>
    public async Task FinishManualAsync(string userId, string pastedUrl, CancellationToken cancel)
    {
        var user = UserId(userId);
        if (string.IsNullOrWhiteSpace(pastedUrl) || pastedUrl.Length > 8192
            || !Uri.TryCreate(pastedUrl.Trim(), UriKind.Absolute, out var pasted))
            throw new ArgumentException("Wklej pełny adres localhost z parametrami code i state.");
        var (_, _, redirect) = Settings();
        if (!ManualRedirect(redirect)
            || !string.Equals(pasted.GetLeftPart(UriPartial.Path),
                new Uri(redirect).GetLeftPart(UriPartial.Path), StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(pasted.Fragment)
            || !string.IsNullOrWhiteSpace(pasted.UserInfo))
            throw new ArgumentException("Adres nie odpowiada callbackowi localhost skonfigurowanemu dla MAL.");
        var query = QueryHelpers.ParseQuery(pasted.Query);
        if (!query.TryGetValue("code", out var codes) || codes.Count != 1
            || !query.TryGetValue("state", out var states) || states.Count != 1)
            throw new ArgumentException("W adresie brak jednorazowego kodu MAL lub parametru state.");
        await FinishCoreAsync(codes.ToString(), states.ToString(), user, manual: true, cancel)
            .ConfigureAwait(false);
    }

    private async Task<string> FinishCoreAsync(string code, string state, string? expectedUser, bool manual,
        CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state)
            || !Pending.TryGetValue(state, out var pending) || pending.Expires < DateTimeOffset.UtcNow
            || (expectedUser is not null && pending.UserId != expectedUser)
            || ManualRedirect(pending.Redirect) != manual)
            throw new InvalidOperationException("Sesja logowania MAL jest nieprawidłowa lub wygasła. Rozpocznij nowe połączenie.");
        var (_, _, currentRedirect) = Settings();
        if (!string.Equals(currentRedirect, pending.Redirect, StringComparison.Ordinal))
            throw new InvalidOperationException("Callback MAL zmienił się w trakcie logowania. Rozpocznij ponownie.");
        // One-time state consumption. The verifier never leaves the NAS.
        if (!Pending.TryRemove(state, out pending))
            throw new InvalidOperationException("Ten kod MAL został już wykorzystany.");
        var (id, secret, redirect) = Settings();
        var fields = new Dictionary<string, string> {
            ["client_id"] = id, ["grant_type"] = "authorization_code", ["code"] = code,
            ["redirect_uri"] = redirect, ["code_verifier"] = pending.Verifier
        };
        if (!string.IsNullOrWhiteSpace(secret)) fields["client_secret"] = secret;
        var token = await ExchangeAsync(fields, cancel).ConfigureAwait(false);
        var identity = await IdentifyAsync(token.AccessToken, cancel).ConfigureAwait(false);
        if (identity.Id <= 0 || string.IsNullOrWhiteSpace(identity.Username))
            throw new InvalidOperationException("Nie można potwierdzić tożsamości połączonego konta MAL.");

        await AccountLinkGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // Important: two OAuth callbacks arriving at the same time cannot claim the same MAL ID.
            await EnsureAccountNotLinkedElsewhereAsync(pending.UserId, identity.Id, cancel).ConfigureAwait(false);
            var listGate = ListLock(pending.UserId);
            await listGate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                var gate = TokenLock(pending.UserId);
                await gate.WaitAsync(cancel).ConfigureAwait(false);
                try
                {
#if UNITED_ENGINE_DEVELOPMENT
                    MisioFlixUnitedChanges.MalAccountChanged(Guid.Parse(pending.UserId));
#endif
                    await WriteTokenAsync(pending.UserId, token with {
                        MalUserId = identity.Id, MalUsername = identity.Username
                    }, cancel).ConfigureAwait(false);
                }
                finally { gate.Release(); }
#if UNITED_ENGINE_DEVELOPMENT
                MisioFlixUnitedChanges.MalAccountChanged(Guid.Parse(pending.UserId));
#endif
                InvalidateLocalArchive(pending.UserId,identity.Id);UnitedSourceClock.NotifyProfile(Guid.Parse(pending.UserId),"mal-link");
            }
            finally { listGate.Release(); }
        }
        finally { AccountLinkGate.Release(); }
        return pending.UserId;
    }

    private async Task EnsureAccountNotLinkedElsewhereAsync(string user, int malId, CancellationToken cancel)
    {
        if (!Directory.Exists(_folder)) return;
        foreach (var path in Directory.EnumerateFiles(_folder, "*.json"))
        {
            var otherUser = Path.GetFileNameWithoutExtension(path);
            if (string.Equals(otherUser, user, StringComparison.Ordinal)) continue;
            if (!Guid.TryParseExact(otherUser, "N", out _)) continue;
            var token = await ReadTokenAsync(otherUser, cancel).ConfigureAwait(false);
            if (token is null) continue;
            if (token.MalUserId <= 0)
            {
                // Do not query another user's MAL while linking this profile.
                // The hosted archive scheduler can migrate the old identity.
                throw new InvalidOperationException("Istnieje starsze niezweryfikowane połączenie MAL. Najpierw odśwież lub połącz ponownie to konto.");
            }
            else if (token.MalUserId == malId)
                throw new InvalidOperationException("To konto MAL jest już przypisane do innego użytkownika Jellyfin.");
        }
    }

    private async Task<TokenRecord> ExchangeAsync(Dictionary<string, string> values, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl);
        request.Content = new FormUrlEncodedContent(values);
        using var response = await _client.SendAsync(request, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancel).ConfigureAwait(false);
        var root = doc.RootElement;
        var access = root.GetProperty("access_token").GetString() ?? throw new InvalidOperationException("Brak tokenu MAL");
        var refresh = root.GetProperty("refresh_token").GetString() ?? throw new InvalidOperationException("Brak tokenu odświeżania MAL");
        var lifetime = root.GetProperty("expires_in").GetInt32();
        if (lifetime <= 0) throw new InvalidOperationException("Token MAL bez terminu ważności");
        return new TokenRecord(access, refresh, DateTimeOffset.UtcNow.AddSeconds(lifetime));
    }

    private async Task WriteTokenAsync(string userId, TokenRecord token, CancellationToken cancel)
    {
        Directory.CreateDirectory(_folder);
        if (OperatingSystem.IsLinux())
            (new DirectoryInfo(_folder)).UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var filename = TokenPath(userId);
        var temp = filename + "." + RandomUrlSafe(6) + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(token), cancel).ConfigureAwait(false);
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, filename, true); // atomic replacement, no partial credentials on crash
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private async Task<TokenRecord?> ReadTokenAsync(string userId, CancellationToken cancel)
    {
        var path = TokenPath(userId);
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<TokenRecord>(await File.ReadAllTextAsync(path, cancel).ConfigureAwait(false));
    }

    internal string? UnitedCacheStamp(string userId)
    {
        try
        {
            var user=UserId(userId);var path=TokenPath(user);
            if(!File.Exists(path))return "disconnected";
            using var doc=JsonDocument.Parse(File.ReadAllText(path));
            // Renewal of credentials is not a change of catalogue data.
            var root=doc.RootElement;
            return JsonSerializer.Serialize(new{linked=root.TryGetProperty("MalUserId",out var id)?id.GetInt32():0,
                username=root.TryGetProperty("MalUsername",out var name)?name.GetString():null});
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){return null;}
    }
    public bool Connected(string userId) => File.Exists(TokenPath(userId));
    // Public MAL profile ID only, never an OAuth credential. Used to keep archives
    // separate even if a Jellyfin account is re-linked to another MAL identity.
    public int LinkedMalAccountId(string userId)
    {
        try
        {
            var path = TokenPath(userId);
            if (!File.Exists(path)) return 0;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("MalUserId", out var id) &&
                id.TryGetInt32(out var value) && value > 0 ? value : 0;
        }
        catch (IOException) { return 0; }
        catch (JsonException) { return 0; }
    }


    // File names in the top-level MAL folder are Jellyfin user GUIDs, not archive files.
    public IEnumerable<string> LinkedUsers() => !Directory.Exists(_folder) ? Array.Empty<string>() :
        Directory.EnumerateFiles(_folder, "*.json").Select(Path.GetFileNameWithoutExtension)
            .Where(name => !string.IsNullOrWhiteSpace(name) && Guid.TryParseExact(name, "N", out _))
            .Select(name => name!);


    public async Task<MalConnection> GetConnectionAsync(string userId, CancellationToken cancel, bool refreshProfile = false)
    {
        var user = UserId(userId);
        var token = await ReadTokenAsync(user, cancel).ConfigureAwait(false);
        if (token is null) return new MalConnection(false, null, null);
        if (!refreshProfile && token.MalUserId > 0 && !string.IsNullOrWhiteSpace(token.MalUsername))
            return new MalConnection(true, token.MalUserId, token.MalUsername);
        var access = await AccessAsync(user, cancel).ConfigureAwait(false);
        if (access is null) return new MalConnection(false, null, null);
        var identity = await IdentifyAsync(access, cancel).ConfigureAwait(false);
        var gate = TokenLock(user);
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // Re-read to preserve new refresh tokens written by a simultaneous request.
            var latest = await ReadTokenAsync(user, cancel).ConfigureAwait(false);
            if (latest is null) return new MalConnection(false, null, null);
            // Another OAuth callback may have connected a DIFFERENT account while /users/@me was in flight.
            if (latest.AccessToken != access && latest.MalUserId > 0)
                return new MalConnection(true, latest.MalUserId, latest.MalUsername);
#if UNITED_ENGINE_DEVELOPMENT
            if(latest.MalUserId!=identity.Id)MisioFlixUnitedChanges.MalAccountChanged(Guid.Parse(user));
#endif
            await WriteTokenAsync(user, latest with { MalUserId = identity.Id, MalUsername = identity.Username }, cancel)
                .ConfigureAwait(false);
#if UNITED_ENGINE_DEVELOPMENT
            if(latest.MalUserId!=identity.Id)MisioFlixUnitedChanges.MalAccountChanged(Guid.Parse(user));
#endif
        }
        finally { gate.Release(); }
        return new MalConnection(true, identity.Id, identity.Username);
    }

    public async Task DisconnectAsync(string userId, CancellationToken cancel)
    {
        var user = UserId(userId);
        var listGate = ListLock(user);
        await listGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var gate = TokenLock(user);
            await gate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                var path = TokenPath(user);
                if (File.Exists(path)) {
#if UNITED_ENGINE_DEVELOPMENT
                    MisioFlixUnitedChanges.MalAccountChanged(Guid.Parse(user));
#endif
                    File.Delete(path);
#if UNITED_ENGINE_DEVELOPMENT
                    MisioFlixUnitedChanges.MalAccountChanged(Guid.Parse(user));
#endif
                    UnitedSourceClock.NotifyProfile(Guid.Parse(user),"mal-unlink");}
                // Files are retained as backups, never used as a linked account after disconnect.
            }
            finally { gate.Release(); }
        }
        finally { listGate.Release(); }
    }

    private async Task<string?> AccessAsync(string userId, CancellationToken cancel)
    {
        var user = UserId(userId);
        var gate = TokenLock(user);
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var token = await ReadTokenAsync(user, cancel).ConfigureAwait(false);
            if (token is null) return null;
            if (token.Expires > DateTimeOffset.UtcNow.AddSeconds(60)) return token.AccessToken;
            var (id, secret, _) = Settings();
            var fields = new Dictionary<string, string> {
                ["client_id"] = id, ["grant_type"] = "refresh_token", ["refresh_token"] = token.RefreshToken
            };
            if (!string.IsNullOrWhiteSpace(secret)) fields["client_secret"] = secret;
            var renewed = await ExchangeAsync(fields, cancel).ConfigureAwait(false);
            await WriteTokenAsync(user, renewed with {
                MalUserId = token.MalUserId, MalUsername = token.MalUsername
            }, cancel).ConfigureAwait(false);
            return renewed.AccessToken;
        }
        finally { gate.Release(); }
    }

    public sealed record BackgroundRefreshResult(int Linked, int Renewed, int Failed);

    /// <summary>
    /// Runs even when no Jellyfin user is online. Refreshes expiring credentials (including
    /// the rotating refresh token) a week early; one failed account cannot block another.
    /// Each account has its own lock, shared with interactive reads, writes, and relinks.
    /// </summary>
    public async Task<BackgroundRefreshResult> RefreshInactiveAccountsAsync(CancellationToken cancel)
    {
        if (!Directory.Exists(_folder)) return new BackgroundRefreshResult(0, 0, 0);
        if (string.IsNullOrWhiteSpace(Plugin.Instance?.Configuration.MalClientId))
            return new BackgroundRefreshResult(0, 0, 0);
        var linked = 0;
        var renewed = 0;
        var failed = 0;
        foreach (var path in Directory.EnumerateFiles(_folder, "*.json").ToArray())
        {
            cancel.ThrowIfCancellationRequested();
            var user = Path.GetFileNameWithoutExtension(path);
            if (!Guid.TryParseExact(user, "N", out _)) continue;
            linked++;
            try
            {
                var gate = TokenLock(user);
                await gate.WaitAsync(cancel).ConfigureAwait(false);
                try
                {
                    var token = await ReadTokenAsync(user, cancel).ConfigureAwait(false);
                    if (token is null || token.Expires > DateTimeOffset.UtcNow.AddDays(7)) continue;
                    var (id, secret, _) = Settings();
                    var fields = new Dictionary<string, string> {
                        ["client_id"] = id,
                        ["grant_type"] = "refresh_token",
                        ["refresh_token"] = token.RefreshToken
                    };
                    if (!string.IsNullOrWhiteSpace(secret)) fields["client_secret"] = secret;
                    var next = await ExchangeAsync(fields, cancel).ConfigureAwait(false);
                    // Token files are atomically replaced before proceeding to the next user.
                    await WriteTokenAsync(user, next with {
                        MalUserId = token.MalUserId, MalUsername = token.MalUsername
                    }, cancel).ConfigureAwait(false);
                    renewed++;
                }
                finally { gate.Release(); }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception e) when (e is HttpRequestException or IOException
                 or JsonException or InvalidOperationException or UnauthorizedAccessException)
            {
                failed++; // Do not log access tokens, refresh tokens, redirect URLs or secrets.
            }
        }
        return new BackgroundRefreshResult(linked, renewed, failed);
    }

    private async Task<MalIdentity> IdentifyAsync(string accessToken, CancellationToken cancel)
    {
        using var doc = await SendJsonAsync(HttpMethod.Get, "users/@me", accessToken, null, cancel)
            .ConfigureAwait(false);
        var root = doc.RootElement;
        var id = root.GetProperty("id").GetInt32();
        var name = root.GetProperty("name").GetString() ?? "";
        return new MalIdentity(id, name);
    }

    private async Task<JsonDocument> SendJsonAsync(HttpMethod method, string path, string token,
        Dictionary<string, string>? values, CancellationToken cancel)
    {
        // All outgoing requests use the fixed official MAL domain, never a URL supplied by the browser.
        using var request = new HttpRequestMessage(method, new Uri(new Uri(ApiUrl), path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (values is not null) request.Content = new FormUrlEncodedContent(values);
        using var response = await _client.SendAsync(request, cancel).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw new UnauthorizedAccessException("MAL odmówił dostępu. Połącz swoje konto ponownie.");
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancel).ConfigureAwait(false);
    }

    // No network calls from local frame polling. Only already fetched, user-scoped MAL data.
    public MisioFlixWatchHistoryService.MalProgress? CachedWatchProgress(string userId,int malId)
    {
        var archive=ReadLinkedArchive(userId);
        if(archive is null)return null;
        if(!archive.Entries.TryGetValue(malId,out var row))return archive.Complete?new(0,null,false,"not_in_list"):null;
        var entry=ReadEntry(malId,row.GetProperty("list_status"));
        int? count=entry.times_rewatched is int n && n>=0 ? n+((n>0||entry.status=="completed"||entry.is_rewatching==true)?1:0) : entry.status=="completed"?1:null;
        return new(count??(entry.is_rewatching==true?1:0),entry.episodes_watched,entry.is_rewatching==true,entry.status);
    }
    public int? CachedPersonalScore(string userId,int malId)
    {
        var archive=ReadLinkedArchive(userId);
        if(archive is null)return null;
        if(!archive.Entries.TryGetValue(malId,out var row))return archive.Complete?0:null;
        var state=row.GetProperty("list_status");
        return state.TryGetProperty("score",out var score)&&score.ValueKind==JsonValueKind.Number&&score.TryGetInt32(out var points)&&points is >=0 and <=10?points:null;
    }
    public async Task<MalConnection> ReadLocalConnectionAsync(string userId, CancellationToken cancel)
    {
        var token = await ReadTokenAsync(UserId(userId), cancel).ConfigureAwait(false);
        return token is null ? new MalConnection(false, null, null) : new MalConnection(true, token.MalUserId > 0 ? token.MalUserId : null, token.MalUsername);
    }

    public Task<Dictionary<int, MalEntry>> ReadAllAsync(string userId, bool refresh, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        // Historical refresh query parameters do not authorize a remote read.
        var archive=ReadLinkedArchive(userId);
        return Task.FromResult(archive?.Entries.ToDictionary(x=>x.Key,x=>ReadEntry(x.Key,x.Value.GetProperty("list_status")))??new Dictionary<int,MalEntry>());
    }
    public bool LocalArchiveComplete(string userId)=>ReadLinkedArchive(userId)?.Complete==true;

    public sealed record MalArchivePull(int MalUserId, string Username,
        Dictionary<int, JsonElement> Entries);

    public async Task<MalArchivePull> FetchFullArchiveAsync(string userId, CancellationToken cancel)
    {
        var user = UserId(userId);
        var gate = ListLock(user);
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var access = await AccessAsync(user, cancel).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Konto MAL nie jest połączone");
            var identity=await ReadTokenAsync(user,cancel).ConfigureAwait(false);
            if(identity is null||identity.MalUserId<=0)throw new InvalidOperationException("Brak potwierdzonego konta MAL");
            var entries = new Dictionary<int, JsonElement>();
            const int batch = 1000;
            // Request explicit nested MAL list fields so scores, rewatch counters,
            // progress, dates, notes, and tags survive in the downloaded archive.
            // Do not invent 0 values for properties the MAL API omits.
            var fields = Uri.EscapeDataString(
                "list_status{status,score,num_episodes_watched,num_times_rewatched,is_rewatching,start_date,finish_date,priority,rewatch_value,tags,comments,updated_at},num_episodes,media_type,start_date");
            // No status filter: include planned, watching, completed, on_hold and dropped.
            // nsfw=true prevents the API's optional content filtering from hiding entries.
            for (var offset = 0; offset < 200000; offset += batch)
            {
                using var page = await SendJsonAsync(HttpMethod.Get,
                    $"users/@me/animelist?fields={fields}&nsfw=true&limit={batch}&offset={offset}",
                    access, null, cancel).ConfigureAwait(false);
                var root = page.RootElement;
                if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    throw new JsonException("Nieprawidłowa strona listy MAL");
                foreach (var item in data.EnumerateArray())
                {
                    if (!item.TryGetProperty("node", out var node) ||
                        !node.TryGetProperty("id", out var element) || !element.TryGetInt32(out var id) || id <= 0 ||
                        !item.TryGetProperty("list_status", out var state) || state.ValueKind != JsonValueKind.Object ||
                        !state.TryGetProperty("status",out var status)||status.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(status.GetString()))
                        throw new JsonException("Niekompletny wpis listy MAL: przerwano backup");
                    if (!entries.TryAdd(id, item.Clone()))
                        throw new JsonException("Powtórzony identyfikator MAL na stronach listy");
                }
                var hasNext = root.TryGetProperty("paging", out var paging) &&
                    paging.ValueKind == JsonValueKind.Object &&
                    paging.TryGetProperty("next", out var next) &&
                    next.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(next.GetString());
                if (!hasNext) return new MalArchivePull(identity.MalUserId, identity.MalUsername, entries);
                if (data.GetArrayLength() == 0)
                    throw new JsonException("MAL wskazuje kolejną stronę, ale zwrócił pustą stronę");
                await Task.Delay(1200, cancel).ConfigureAwait(false);
            }
            throw new InvalidOperationException("Lista MAL przekroczyła limit stron; kopia nie została zastąpiona");
        }
        finally { gate.Release(); }
    }

    // Details, even explicit local refresh, never contact MAL. A missing
    // record in an incomplete archive is unknown, not an unwatched anime.
    public Task<MalEntry?> ReadItemAsync(string userId, int malId, bool refresh, CancellationToken cancel)
        => Task.FromResult(ReadLocalItem(userId, malId, cancel).Entry);

    internal (MalEntry? Entry, int? TotalEpisodes) ReadLocalItem(string userId, int malId, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(malId<=0)throw new ArgumentOutOfRangeException(nameof(malId));
        var archive=ReadLinkedArchive(userId);
        if(archive is not null&&archive.Entries.TryGetValue(malId,out var row))
            return (ReadEntry(malId,row.GetProperty("list_status")),LocalTotalEpisodes(row));
        if(archive?.Complete!=true)throw new InvalidOperationException("Lokalna lista MAL nie jest jeszcze gotowa. Użyj Odśwież MAL w bibliotece.");
        return (null,null);
    }
    private static int? LocalTotalEpisodes(JsonElement row)
        => row.TryGetProperty("node",out var node)&&node.ValueKind==JsonValueKind.Object&&
            node.TryGetProperty("num_episodes",out var total)&&total.ValueKind==JsonValueKind.Number&&total.TryGetInt32(out var count)&&count>0?count:null;
    public int? CachedTotalEpisodes(string userId,int malId)
    {
        var archive=ReadLinkedArchive(userId);
        return archive is not null&&archive.Entries.TryGetValue(malId,out var row)?LocalTotalEpisodes(row):null;
    }
    // Diagnostics are local too; there is no hidden exception to the 7-day rule.
    public Task<object> DiagnoseItemAsync(string userId,int malId,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();var archive=ReadLinkedArchive(userId);
        MalEntry? item=archive is not null&&archive.Entries.TryGetValue(malId,out var row)?ReadEntry(malId,row.GetProperty("list_status")):null;
        return Task.FromResult<object>(new{malId,generatedUtc=DateTimeOffset.UtcNow.ToString("O"),
            itemCache=new{present=item is not null,valid=archive is not null,watchedEpisodes=item?.episodes_watched,timesRewatched=item?.times_rewatched},
            probes=Array.Empty<object>(),note="Wyłącznie lokalna baza MAL; bez połączenia z MyAnimeList."});
    }

    internal async Task<MalEntry> UpdateAsync(string userId, int malId, MalUpdate value, int expectedAccount,
        Func<JsonElement,Task<MalEntry>> persist, CancellationToken cancel)
    {
        if (malId <= 0) throw new ArgumentOutOfRangeException(nameof(malId));
        if (value.Score.HasValue && (value.Score < 0 || value.Score > 10))
            throw new ArgumentOutOfRangeException(nameof(value.Score));
        if (value.TimesRewatched.HasValue && (value.TimesRewatched < 0 || value.TimesRewatched > 10000))
            throw new ArgumentOutOfRangeException(nameof(value.TimesRewatched));
        if (value.EpisodesWatched.HasValue && (value.EpisodesWatched < 0 || value.EpisodesWatched > 10000))
            throw new ArgumentOutOfRangeException(nameof(value.EpisodesWatched));
        var allowed = new[] { "watching", "completed", "on_hold", "dropped", "plan_to_watch" };
        if (value.Status is not null && !allowed.Contains(value.Status, StringComparer.Ordinal))
            throw new ArgumentException("Nieznany status MAL");
        var fields = new Dictionary<string, string>();
        if (value.Score.HasValue) fields["score"] = value.Score.Value.ToString(CultureInfo.InvariantCulture);
        if (value.Status is not null) fields["status"] = value.Status;
        if (value.TimesRewatched.HasValue)
            fields["num_times_rewatched"] = value.TimesRewatched.Value.ToString(CultureInfo.InvariantCulture);
        if (value.EpisodesWatched.HasValue)
            fields["num_watched_episodes"] = value.EpisodesWatched.Value.ToString(CultureInfo.InvariantCulture);
        if (fields.Count == 0) throw new ArgumentException("Brak zmian do zapisania");
        var user = UserId(userId);
        // Writes, disconnect and relink are ordered for this one user only.
        var gate = ListLock(user);
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if(expectedAccount<=0||LinkedMalAccountId(user)!=expectedAccount)throw new UnauthorizedAccessException("Zmieniono konto MAL");
            var token = await AccessAsync(user, cancel).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Połącz własne konto MAL przed zapisem");
            using var doc = await SendJsonAsync(HttpMethod.Patch,
                $"anime/{malId}/my_list_status", token, fields, cancel).ConfigureAwait(false);
            // The one explicit PATCH is already committed. Persist its response
            // locally before releasing the account lock. No follow-up GET.
            return await persist(doc.RootElement.Clone()).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    internal static MalEntry ReadEntry(int id, JsonElement e)
    {
        static int Int(JsonElement x, string key) => x.TryGetProperty(key, out var v) && v.ValueKind==JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
        static int? OptionalCount(JsonElement x, string key) =>
            x.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number &&
            v.TryGetInt32(out var n) && n >= 0 ? n : null;
        static string Str(JsonElement x, string key) => x.TryGetProperty(key, out var v) && v.ValueKind==JsonValueKind.String ? v.GetString() ?? "" : "";
        return new MalEntry(id, Str(e, "status"), Int(e, "score"),
            OptionalCount(e, "num_episodes_watched"), OptionalCount(e, "num_times_rewatched"),
            e.TryGetProperty("is_rewatching",out var rw)&&rw.ValueKind is JsonValueKind.True or JsonValueKind.False ? rw.GetBoolean():null);
    }
}

public sealed record MalEntry(int mal_id, string status, int score, int? episodes_watched, int? times_rewatched, bool? is_rewatching=null);
public sealed record MalUpdate(string? Status, int? Score, int? EpisodesWatched, int? TimesRewatched);