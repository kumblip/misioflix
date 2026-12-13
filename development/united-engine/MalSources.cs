using System.Globalization;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MisioFlix.United.Development;

// Journal identity is distinct from Jellyfin item IDs; scope supplies the profile.
// Reversible key for an account/entry pair, interpreted ONLY in Domain.Mal.
internal static class MalSourceKey
{
    internal static Guid Encode(int account,int entry)
    {
        if(account<=0||entry<=0)throw new ArgumentOutOfRangeException();
        return Guid.ParseExact("4d414c3100000000"+account.ToString("x8",CultureInfo.InvariantCulture)+entry.ToString("x8",CultureInfo.InvariantCulture),"N");
    }
    internal static bool TryDecode(Guid id,out int account,out int entry)
    {
        account=entry=0;
        var text=id.ToString("N");
        return text.StartsWith("4d414c3100000000",StringComparison.Ordinal)
            &&int.TryParse(text.AsSpan(16,8),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out account)&&account>0
            &&int.TryParse(text.AsSpan(24,8),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out entry)&&entry>0;
    }
}

// The link identity is deliberately separate from archive content and OAuth
// credentials. A missing file may mean disconnected; malformed contents do not.
internal sealed record MalLinkObservation(int Account,string? Username)
{
    internal static MalLinkObservation? ParseLinkedIdentity(string json)
    {
        try
        {
            using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||
               root.EnumerateObject().Count(p=>p.Name=="MalUserId")!=1||
               root.EnumerateObject().Count(p=>p.Name=="MalUsername")>1||
               !root.TryGetProperty("MalUserId",out var id)||id.ValueKind!=JsonValueKind.Number||
               !id.TryGetInt32(out int account)||account<=0)return null;
            string? username=null;
            if(root.TryGetProperty("MalUsername",out var name))
            {
                if(name.ValueKind==JsonValueKind.String)username=name.GetString();
                else if(name.ValueKind!=JsonValueKind.Null)return null;
            }
            return new(account,username);
        }
        catch(JsonException){return null;}
    }
    // Header identity is not a read of the live OAuth account file.
    internal static MalLinkObservation? FromHeader(JsonElement header)
    {
        if(header.ValueKind!=JsonValueKind.Object||
           !header.TryGetProperty("malAccount",out var account)||account.ValueKind!=JsonValueKind.Number||
           !account.TryGetInt32(out var id)||id<0||
           !header.TryGetProperty("malConnection",out var connection)||connection.ValueKind!=JsonValueKind.Object||
           !connection.TryGetProperty("username",out var name)||name.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
            return null;
        var link=new MalLinkObservation(id,name.ValueKind==JsonValueKind.Null?null:name.GetString());
        if(id==0&&link.Username is not null)return null;
        return link.MatchesHeader(header)?link:null;
    }
    internal bool MatchesHeader(JsonElement header)
    {
        if(header.ValueKind!=JsonValueKind.Object||!header.TryGetProperty("malAccount",out var account)||
           account.ValueKind!=JsonValueKind.Number||!account.TryGetInt32(out int id)||id!=Account||
           !header.TryGetProperty("malConnection",out var connection)||connection.ValueKind!=JsonValueKind.Object||
           !connection.TryGetProperty("connected",out var connected)||
           connected.ValueKind!=(Account>0?JsonValueKind.True:JsonValueKind.False)||
           !connection.TryGetProperty("malUserId",out var linked)||
           !connection.TryGetProperty("username",out var name))return false;
        return (Account>0?linked.ValueKind==JsonValueKind.Number&&linked.TryGetInt32(out int actual)&&actual==Account:
            linked.ValueKind==JsonValueKind.Null)&&
            (Username is null?name.ValueKind==JsonValueKind.Null:name.ValueKind==JsonValueKind.String&&name.GetString()==Username);
    }
}

// Read-only storage evidence, not a projection checkpoint, remote freshness
// proof or permission grant. No archive from a previously linked account is
// used when the caller has independently established the disconnected state.
internal sealed record MalArchiveObservation(Scope Scope,int Account,int Records,string Fingerprint,MalArchiveConsumed? Content=null);

// Exact content of the LocalArchive snapshot consumed by ReadWatchStatuses,
// independently computed from the durable SQLite input. Revision is in the
// existing storage receipt; this digest binds the actual cached snapshot.
internal sealed record MalArchiveConsumed(Guid Profile,int Account,int Records,string Fingerprint);
internal sealed class MalArchiveContentHasher : IDisposable
{
    private readonly IncrementalHash _hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly Guid _profile;private readonly int _account;private int _records;
    internal MalArchiveContentHasher(Guid profile,int account,bool complete,DateTimeOffset asOf,string username,
        DateTimeOffset fullReadStarted,DateTimeOffset baseAsOf)
    {
        _profile=profile;_account=account;
        Field("mf-consumed-mal-v1");Field(profile.ToString("N"));Field(account.ToString(CultureInfo.InvariantCulture));
        Field(complete?"1":"0");Field(asOf.ToString("O",CultureInfo.InvariantCulture));Field(username);
        Field(fullReadStarted.ToString("O",CultureInfo.InvariantCulture));Field(baseAsOf.ToString("O",CultureInfo.InvariantCulture));
    }
    private void Field(string value)
    {
        var bytes=Encoding.UTF8.GetBytes(value);
        Span<byte> size=stackalloc byte[4];BinaryPrimitives.WriteInt32LittleEndian(size,bytes.Length);
        _hash.AppendData(size);_hash.AppendData(bytes);
    }
    internal void Entry(string key,string json){Field(key);Field(json);_records=checked(_records+1);}
    internal MalArchiveConsumed Finish()=>new(_profile,_account,_records,Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant());
    public void Dispose()=>_hash.Dispose();
}

internal sealed partial class EngineStore
{
    internal static MalArchiveObservation? ObserveMalArchive(SqliteConnection db,SqliteTransaction tx,
        Scope scope,int account,CancellationToken cancel=default)
    {
        Validate(scope);cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||account<0)return null;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Field(string value)
        {
            var bytes=Encoding.UTF8.GetBytes(value);
            Span<byte> size=stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(size,bytes.Length);
            hash.AppendData(size);hash.AppendData(bytes);
        }
        Field("mf-mal-archive-v1");Field(scope.S);Field(scope.P);Field(account.ToString(CultureInfo.InvariantCulture));
        MalArchiveObservation Result(int count)=>new(scope,account,count,Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
        if(account==0)return Result(0);
        var domain="mal-archive:"+scope.P+":"+account.ToString(CultureInfo.InvariantCulture);
        using(var marker=Command(db,tx,"SELECT 1 FROM source_migrations WHERE domain=$d",("$d",domain)))
            if(marker.ExecuteScalar() is null)return null;
        var raw=ReadArchiveRow(db,tx,domain,scope.P,"meta");
        if(raw is null)return null;
        try
        {
            var meta=ParseMeta(raw,account);
            if(!meta.Complete||meta.FullReadStarted==DateTimeOffset.MinValue||meta.FullReadStarted>meta.BaseAsOf)return null;
            using var consumed=new MalArchiveContentHasher(scope.Profile,account,meta.Complete,meta.AsOf,meta.Username,meta.FullReadStarted,meta.BaseAsOf);
            Field("meta");Field(raw);int count=0;
            using(var cmd=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain=$d AND owner=$p AND record_key<>'meta' ORDER BY record_key COLLATE BINARY",("$d",domain),("$p",scope.P)))
            using(var r=cmd.ExecuteReader())while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();
                var key=r.GetString(0);var json=r.GetString(1);
                if(!int.TryParse(key,NumberStyles.None,CultureInfo.InvariantCulture,out int id)||id<=0||
                   key!=id.ToString(CultureInfo.InvariantCulture))return null;
                ValidateMalEntry(json,id);Field(key);Field(json);consumed.Entry(key,json);count=checked(count+1);
            }
            cancel.ThrowIfCancellationRequested();return Result(count) with {Content=consumed.Finish()};
        }
        catch(Exception ex) when(ex is JsonException or ArgumentException or InvalidOperationException or
            KeyNotFoundException or FormatException or OverflowException){return null;}
    }

    internal enum MalResult { Unchanged, Recorded, Gap, Superseded }
    private sealed record ArchiveMeta(int Account,bool Complete,DateTimeOffset AsOf,string Username,
        DateTimeOffset FullReadStarted,DateTimeOffset BaseAsOf,string Revision);
    private static ArchiveMeta ParseMeta(string json,int account)
    {
        using var document=JsonDocument.Parse(json);
        var r=document.RootElement;
        var m=new ArchiveMeta(r.GetProperty("Account").GetInt32(),r.GetProperty("Complete").GetBoolean(),
            r.GetProperty("AsOf").GetDateTimeOffset(),r.GetProperty("Username").GetString()??throw new ArgumentException("Missing username"),
            r.GetProperty("FullReadStarted").GetDateTimeOffset(),r.GetProperty("BaseAsOf").GetDateTimeOffset(),
            r.GetProperty("Revision").GetString()??"");
        if(m.Account!=account||!Guid.TryParseExact(m.Revision,"N",out var revision)||revision==Guid.Empty||
           m.FullReadStarted>m.AsOf||m.BaseAsOf>m.AsOf)
            throw new ArgumentException("Invalid archive metadata");
        return m;
    }
    private static void ValidateMalEntry(string json,int entry)
    {
        using var d=JsonDocument.Parse(json);
        if(d.RootElement.GetProperty("node").GetProperty("id").GetInt32()!=entry||
           string.IsNullOrWhiteSpace(d.RootElement.GetProperty("list_status").GetProperty("status").GetString()))
            throw new ArgumentException("Invalid MAL entry");
    }
    private static string? ReadArchiveRow(SqliteConnection db,SqliteTransaction tx,string domain,string owner,string key)
    {
        using var c=Command(db,tx,"SELECT json FROM source_records WHERE domain=$d AND owner=$p AND record_key=$k",("$d",domain),("$p",owner),("$k",key));
        return c.ExecuteScalar() as string;
    }
    private static void PutArchiveRow(SqliteConnection db,SqliteTransaction tx,string domain,string owner,string key,string json)
        =>Run(db,tx,"INSERT INTO source_records(domain,owner,record_key,json) VALUES($d,$p,$k,$json) ON CONFLICT(domain,owner,record_key) DO UPDATE SET json=excluded.json WHERE json<>excluded.json",
            ("$d",domain),("$p",owner),("$k",key),("$json",json));

    // Partial archive update only. Caller must hold the existing account/list guards,
    // pass the observed local revision, and attest complete old+new family dependencies.
    // No HTTP, no OAuth tokens, no remote MAL write, and no archive replacement here.
    internal MalResult WriteMalEntry(Scope scope,int account,int entry,string expectedRevision,
        string entryJson,string metaJson,IReadOnlyCollection<Guid>? completeRoots)
    {
        Validate(scope);
        if(scope.IsShared||account<=0||entry<=0||
           (expectedRevision!="absent"&&(!Guid.TryParseExact(expectedRevision,"N",out var expected)||expected==Guid.Empty)))
            throw new ArgumentException("Invalid MAL write scope");
        var source=MalSourceKey.Encode(account,entry);
        ValidateMalEntry(entryJson,entry);var meta=ParseMeta(metaJson,account);
        var roots=completeRoots is {Count:>0 and <=4096}?completeRoots.Distinct().ToArray():[];
        if(roots.Any(x=>x==Guid.Empty))roots=[];
        var domain="mal-archive:"+scope.P+":"+account.ToString(CultureInfo.InvariantCulture);
        var key=entry.ToString(CultureInfo.InvariantCulture);
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);Ensure(db,tx,scope);
        using(var check=Command(db,tx,"SELECT 1 FROM source_migrations WHERE domain=$d",("$d",domain)))
            if(check.ExecuteScalar() is null)throw new InvalidOperationException("MAL archive migration not completed");
        string? oldJson=ReadArchiveRow(db,tx,domain,scope.P,"meta");
        if(oldJson is null)
        {
            // A confirmed first manual edit may create one INCOMPLETE archive.
            // Never replace a complete archive or invent a full observation.
            if(expectedRevision!="absent")return MalResult.Superseded;
            if(meta.Complete||meta.FullReadStarted!=DateTimeOffset.MinValue||meta.BaseAsOf!=meta.AsOf)
                throw new ArgumentException("Invalid first partial MAL archive");
            using(var existing=Command(db,tx,"SELECT 1 FROM source_records WHERE domain=$d AND owner=$p LIMIT 1",("$d",domain),("$p",scope.P)))
                if(existing.ExecuteScalar() is not null)throw new InvalidOperationException("MAL archive missing metadata");
            PutArchiveRow(db,tx,domain,scope.P,key,entryJson);
            PutArchiveRow(db,tx,domain,scope.P,"meta",metaJson);
            MarkGap(db,tx,scope,GapReason.Unknown);
            tx.Commit();return MalResult.Gap;
        }
        var old=ParseMeta(oldJson,account);
        if(!string.Equals(old.Revision,expectedRevision,StringComparison.Ordinal))return MalResult.Superseded;
        var oldEntry=ReadArchiveRow(db,tx,domain,scope.P,key);
        if(oldJson==metaJson&&oldEntry==entryJson){tx.Commit();return MalResult.Unchanged;}
        // A partial edit must not advance the authoritative full-list observation floor,
        // rewrite completeness, or reuse the same cache revision for different content.
        if(old.Complete!=meta.Complete||old.FullReadStarted!=meta.FullReadStarted||old.BaseAsOf!=meta.BaseAsOf||
           meta.AsOf<old.AsOf||string.Equals(old.Revision,meta.Revision,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Partial MAL update cannot replace archive metadata");
        // Header identity changes require profile-wide reconciliation, not merely root edits.
        if(!string.Equals(old.Username,meta.Username,StringComparison.Ordinal))roots=[];
        PutArchiveRow(db,tx,domain,scope.P,key,entryJson);
        PutArchiveRow(db,tx,domain,scope.P,"meta",metaJson);
        var state=Read(db,tx,scope);
        if(roots.Length==0||roots.Length>_pendingLimit-(state.Head-state.Cursor))
        {
            MarkGap(db,tx,scope,roots.Length==0?GapReason.Unknown:GapReason.Overflow);
            tx.Commit();return MalResult.Gap;
        }
        long seq=state.Head;
        foreach(var root in roots)
        {
            Run(db,tx,EngineSql.Append,Args(scope,("$seq",checked(++seq)),("$id",Guid.NewGuid().ToString("N")),
                ("$domain",(int)Domain.Mal),("$kind",(int)EventKind.Invalidate),("$root",root.ToString("N")),("$source",source.ToString("N"))));
            Run(db,tx,EngineSql.AdvanceHead,Args(scope));
        }
        tx.Commit();return MalResult.Recorded;
    }
}
internal sealed partial class EventIngress
{
    internal IngressResult SaveMalEntry(Guid profile,int account,int entry,string expectedRevision,
        string entryJson,string metaJson,IReadOnlyCollection<Guid>? completeRoots=null)
    {
        if(profile==Guid.Empty)throw new ArgumentException("MAL requires profile");
        return Run(()=>
        {
            switch(store.WriteMalEntry(new Scope(server,profile),account,entry,expectedRevision,entryJson,metaJson,completeRoots))
            {
                case EngineStore.MalResult.Unchanged:return IngressResult.Unchanged;
                case EngineStore.MalResult.Recorded:_recorded++;return IngressResult.Recorded;
                case EngineStore.MalResult.Gap:_gaps++;return IngressResult.Gap;
                case EngineStore.MalResult.Superseded:return IngressResult.Superseded;
                default:throw new InvalidOperationException("Unknown MAL result");
            }
        });
    }
}
