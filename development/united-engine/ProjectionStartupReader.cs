using Microsoft.Data.Sqlite;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MisioFlix.United.Development;

// This is a partial startup response, NEVER a complete United header.
// Do not insert it into the full-catalog cache as a complete projection.
internal sealed record ProjectionStartup(Scope Scope,string Revision,int MalAccount,string MetadataJson,
    IReadOnlyList<ReadProjectionRow> ResumeRows,bool ReconciliationPending,bool ResumeDeferred=false);
// Trusted host must verify current session/policy, every library, rule,
// private account, every resume entry (including native episode identity,
// parent and playback rights), and every ACL-sensitive reference in rows.
// Must also guard publication; this is not a production authorizer.
internal sealed record StartupAuthorization(Scope Scope,
    Func<ProjectionStartup,CancellationToken,Task<bool>> VerifyAsync,Func<bool> StillCurrent,bool MetadataOnly=false);

internal sealed partial class EngineStore
{
    internal const int StartupResumeLimit=16;
    internal const int StartupMetadataLimit=256*1024;
    internal const string StartupReadDdl="""
CREATE TABLE IF NOT EXISTS united_startup_read(
 server TEXT NOT NULL, profile TEXT NOT NULL, revision TEXT NOT NULL,
 payload TEXT NOT NULL CHECK(json_valid(payload)), payload_hash TEXT NOT NULL,
 PRIMARY KEY(server,profile), FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
""";
    private static string StartupHash(Scope scope,string revision,string payload)=>
        ProjectionRowCodec.Hash(scope.S+"\n"+scope.P+"\n"+revision+"\n"+payload);

    // A compact receipt for each mapped MAL identity, including a proven
    // absence. No archive entry/score/history is copied. The full header
    // was validated by the seal; receipts are an optional accelerator.
    private const string MalFrameDdl="""
CREATE TABLE IF NOT EXISTS united_mal_frame_read(
 server TEXT NOT NULL, profile TEXT NOT NULL, mal_id INTEGER NOT NULL, revision TEXT NOT NULL,
 account INTEGER NOT NULL, status TEXT NOT NULL, receipt TEXT NOT NULL,
 PRIMARY KEY(server,profile,mal_id), FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
""";
    private static bool KnownMalStatus(string s)=>s is "completed" or "watching" or "on_hold" or "dropped" or "plan_to_watch" or "absent";
    private static string MalFrameHash(Scope scope,string revision,int account,int id,string status)
        =>ProjectionRowCodec.Hash(scope.S+"\n"+scope.P+"\n"+revision+"\n"+account+"\n"+id+"\n"+status);
    private static void PutMalFrameReceipts(SqliteConnection db,SqliteTransaction tx,Scope scope,HeaderWriteResult header,JsonElement full)
    {
        Run(db,tx,MalFrameDdl);
        Run(db,tx,"DELETE FROM united_mal_frame_read WHERE server=$s AND profile=$p",Args(scope));
        var archive=CGet(full,"mal");var entries=CGet(archive,"entries");var account=PendingInt(full,"malAccount");
        if(account<=0||!CTrue(archive,"complete")||!CTrue(archive,"full")||PendingInt(archive,"account")!=account||
            entries.ValueKind!=JsonValueKind.Object)return;
        var mapped=new List<int>();
        using(var c=Command(db,tx,"SELECT DISTINCT json_extract(personal_json,'$.watch.malId') FROM profile_items WHERE server=$s AND profile=$p AND json_type(personal_json,'$.watch.anime')='true' AND json_type(personal_json,'$.watch.malId')='integer' AND json_extract(personal_json,'$.watch.malId') BETWEEN 1 AND 2147483647",Args(scope)))
        using(var r=c.ExecuteReader())while(r.Read())mapped.Add(r.GetInt32(0));
        foreach(int id in mapped)
        {
            string key=id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string status;
            if(!entries.TryGetProperty(key,out var entry))status="absent";
            else
            {
                if(PendingInt(entry,"mal_id")!=id)continue;
                status=CText(entry,"status");if(status=="absent")continue;
            }
            if(!KnownMalStatus(status))continue;
            Run(db,tx,"INSERT INTO united_mal_frame_read(server,profile,mal_id,revision,account,status,receipt) VALUES($s,$p,$id,$r,$a,$status,$hash)",
                Args(scope,("$id",id),("$r",header.Revision),("$a",account),("$status",status),("$hash",MalFrameHash(scope,header.Revision,account,id,status))));
        }
    }
    // Only IDs derived from the exact selected rows, never arbitrary MAL IDs
    // supplied by the caller. Local history takes precedence.
    internal static HashSet<int>? MalFrameIds(IReadOnlyList<ReadProjectionRow> rows)
    {
        var ids=new HashSet<int>();
        foreach(var row in rows)
        {
            using var doc=JsonDocument.Parse(row.Json);var watch=CGet(doc.RootElement,"watch");
            if(!CTrue(watch,"anime")||CText(watch,"localState") is "unwatched" or "started" or "watched")continue;
            var id=CGet(watch,"malId");
            if(id.ValueKind!=JsonValueKind.Number||!id.TryGetInt32(out int n)||n<=0)return null;
            ids.Add(n);
        }
        return ids;
    }
    private static IReadOnlyDictionary<int,string>? ReadMalFrames(SqliteConnection db,SqliteTransaction tx,Scope scope,SliceStamp stamp,IReadOnlyList<ReadProjectionRow> rows)
    {
        var ids=MalFrameIds(rows);if(ids is null)return null;
        var result=new SortedDictionary<int,string>();
        foreach(var id in ids)
        {
            if(stamp.Anchor.MalAccount<=0)return null;
            using var c=Command(db,tx,"SELECT status,receipt FROM united_mal_frame_read WHERE server=$s AND profile=$p AND mal_id=$id AND revision=$r AND account=$a",
                Args(scope,("$id",id),("$r",stamp.Anchor.Revision),("$a",stamp.Anchor.MalAccount)));
            using var r=c.ExecuteReader();
            if(!r.Read())return null;
            var status=r.GetString(0);
            if(!KnownMalStatus(status)||r.GetString(1)!=MalFrameHash(scope,stamp.Anchor.Revision,stamp.Anchor.MalAccount,id,status))return null;
            result.Add(id,status);
        }
        return new System.Collections.ObjectModel.ReadOnlyDictionary<int,string>(result);
    }
    private static bool MalFramesCurrent(SqliteConnection db,SqliteTransaction tx,Scope scope,SliceStamp stamp,
        IReadOnlyList<ReadProjectionRow> rows,IReadOnlyDictionary<int,string>? expected)
        =>expected is not null&&ReadMalFrames(db,tx,scope,stamp,rows) is { } current&&
            expected.Count==current.Count&&expected.All(x=>current.TryGetValue(x.Key,out var value)&&value==x.Value);

    // One bounded, derived startup metadata fragment per profile. No media,
    // MAL entries, full resume lists, pending report, hidden rows or view IDs.
    // The full header and authoritative sources remain the source of truth.
    private static void PutStartupRead(SqliteConnection db,SqliteTransaction tx,Scope scope,HeaderWriteResult header)
    {
        using var doc=JsonDocument.Parse(header.FullHeader);
        var source=doc.RootElement;
        PutMalFrameReceipts(db,tx,scope,header,source);
        var small=new JsonObject();
        foreach(var field in new[]{"schemaVersion","server","profile","malAccount","languageRevision","malConnection",
            "libraries","legacyLibraries","carouselRules"})
            if(source.TryGetProperty(field,out var value))
                small[field]=JsonNode.Parse(value.GetRawText());
        // carouselRules is only the server accelerator's canonical context;
        // its genreOrder is SORTED, not the user's saved rail order.
        var resume=CGet(CGet(source,"resume"),"items");
        if(resume.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("Missing committed resume");
        var entries=new JsonArray();
        foreach(var item in resume.EnumerateArray().Take(StartupResumeLimit))
            entries.Add(JsonNode.Parse(item.GetRawText()));
        small["resumeItems"]=entries;
        small["resumeHasMore"]=resume.GetArrayLength()>StartupResumeLimit;
        string payload=HeaderCanonical(small);
        Run(db,tx,StartupReadDdl);
        if(Encoding.UTF8.GetByteCount(payload)>StartupMetadataLimit)
        {
            // Optional fast path unavailable; never truncate libraries or
            // rules, never retain a fragment from an older revision.
            Run(db,tx,"DELETE FROM united_startup_read WHERE server=$s AND profile=$p",Args(scope));
            return;
        }
        Run(db,tx,"INSERT INTO united_startup_read(server,profile,revision,payload,payload_hash) VALUES($s,$p,$r,$json,$hash) ON CONFLICT(server,profile) DO UPDATE SET revision=excluded.revision,payload=excluded.payload,payload_hash=excluded.payload_hash WHERE revision<>excluded.revision OR payload<>excluded.payload OR payload_hash<>excluded.payload_hash",
            Args(scope,("$r",header.Revision),("$json",payload),("$hash",StartupHash(scope,header.Revision,payload))));
    }

    private static (string Payload,string Hash)? ReadStartupPayload(SqliteConnection db,SqliteTransaction tx,Scope scope,string revision)
    {
        using var c=Command(db,tx,"SELECT payload,payload_hash FROM united_startup_read WHERE server=$s AND profile=$p AND revision=$r AND length(CAST(payload AS BLOB))<=$max",
            Args(scope,("$r",revision),("$max",StartupMetadataLimit)));
        using var r=c.ExecuteReader();
        if(!r.Read())return null;
        var payload=r.GetString(0);var hash=r.GetString(1);
        return StartupHash(scope,revision,payload)==hash?(payload,hash):null;
    }

    internal async Task<ProjectionStartup?> ReadAuthorizedStartupAsync(StartupAuthorization authorization,
        string? expectedRevision,Func<DateTimeOffset> clock,CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(authorization);ArgumentNullException.ThrowIfNull(clock);
        cancel.ThrowIfCancellationRequested();var scope=authorization.Scope;Validate(scope);
        if(scope.IsShared)return null;
        try
        {
            if(!authorization.StillCurrent())return null;
            var at=clock();SliceStamp stamp;string payloadHash;ProjectionStartup candidate;
            using(var db=OpenSliceRead())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                var captured=ReadSliceStamp(db,tx,scope);
                if(captured is null||expectedRevision is not null&&expectedRevision!=captured.Anchor.Revision)return null;
                stamp=captured;
                var stored=ReadStartupPayload(db,tx,scope,stamp.Anchor.Revision);
                if(stored is null)return null;
                var (payload,hash)=stored.Value;payloadHash=hash;
                using var doc=JsonDocument.Parse(payload);
                var data=doc.RootElement;
                if(!HeaderScope(data,scope)||PendingInt(data,"malAccount")!=stamp.Anchor.MalAccount||
                    CGet(data,"libraries").ValueKind!=JsonValueKind.Array||
                    CGet(data,"carouselRules").ValueKind!=JsonValueKind.Object||
                    CGet(data,"resumeHasMore").ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return null;
                if(authorization.MetadataOnly)
                {
                    // Do not load any cached resume row or expose its count,
                    // identity, or existence. Explicitly defer that rail.
                    var safe=JsonNode.Parse(payload)!.AsObject();
                    safe.Remove("resumeItems");safe.Remove("resumeHasMore");
                    candidate=new(scope,stamp.Anchor.Revision,stamp.Anchor.MalAccount,HeaderCanonical(safe),
                        Array.Empty<ReadProjectionRow>(),SlicePending(stamp,at),true);
                }
                else
                {
                var entries=CGet(data,"resumeItems");
                if(entries.ValueKind!=JsonValueKind.Array||entries.GetArrayLength()>StartupResumeLimit)return null;
                var ids=entries.EnumerateArray().Select(e=>ResumeId(e,"catalog_id")).ToArray();
                if(ids.Distinct().Count()!=ids.Length)return null;
                var rows=ReadSliceRows(db,tx,scope,ids,cancel);
                if(rows is null)return null;
                // Validate root type / native identity / progress using the
                // same resume DTO checks. Native episode access is still
                // an obligation of the live authorizer.
                var kinds=new Dictionary<Guid,string>();
                foreach(var row in rows)
                {
                    using var media=JsonDocument.Parse(row.Json);
                    kinds.Add(row.Id,CText(media.RootElement,"type"));
                }
                var resume=JsonSerializer.SerializeToElement(new{items=entries,hidden=Array.Empty<object>()});
                CheckResume(resume,scope,true,(s,id,current)=>s==scope?kinds.GetValueOrDefault(id):null,cancel);
                if(Encoding.UTF8.GetByteCount(payload)+rows.Sum(r=>(long)Encoding.UTF8.GetByteCount(r.Json)+256)>SliceBytesLimit)
                    return null;
                candidate=new(scope,stamp.Anchor.Revision,stamp.Anchor.MalAccount,payload,rows,SlicePending(stamp,at));
                }
            }
            if(!await authorization.VerifyAsync(candidate,cancel).ConfigureAwait(false))return null;
            cancel.ThrowIfCancellationRequested();
            using(var db=OpenSliceRead())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(ReadSliceStamp(db,tx,scope)!=stamp)return null;
                // Recheck the small fragment, not the full header or archive.
                if(ReadStartupPayload(db,tx,scope,stamp.Anchor.Revision)?.Hash!=payloadHash)return null;
                if(!authorization.MetadataOnly&&!AccessClosureCurrent(db,tx,scope,candidate.ResumeRows,cancel))return null;
            }
            var latest=clock();if(latest<at||!authorization.StillCurrent())return null;
            cancel.ThrowIfCancellationRequested();
            return candidate with {ReconciliationPending=SlicePending(stamp,latest)};
        }
        catch(Exception ex) when(ex is SqliteException or IOException or UnauthorizedAccessException or
            System.Net.Http.HttpRequestException or JsonException or InvalidDataException or ArgumentException or
            InvalidOperationException or PlanCoverageException)
        {cancel.ThrowIfCancellationRequested();return null;}
    }

    // Mirrors home.js orderedBy: stable order of unmatched rails, last
    // occurrence wins for duplicate preference keys. Use ONLY actual
    // authenticated HomePreferences order (GenreOrder ?? Pins), not
    // carouselRules.genreOrder. The input candidates must already be
    // authorized. This orders rails, not media recommendations.
    internal static string[] OrderStartupRails(IReadOnlyList<string> authorizedKeys,IReadOnlyList<string> savedOrder)
    {
        if(authorizedKeys.Count>StoredViewLimit||savedOrder.Count>StoredViewLimit)
            throw new ArgumentException("Rail capacity");
        var ranks=new Dictionary<string,int>(StringComparer.Ordinal);
        for(int i=0;i<savedOrder.Count;i++)ranks[savedOrder[i]]=i;
        return authorizedKeys.OrderBy(key=>ranks.GetValueOrDefault(key,int.MaxValue)).ToArray();
    }
}
