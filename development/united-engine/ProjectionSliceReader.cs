using Microsoft.Data.Sqlite;
using System.Text;
using System.Text.Json;

namespace MisioFlix.United.Development;

internal sealed record ReadProjectionRow(Guid Id,string Json);
internal sealed record ProjectionSlice(Scope Scope,string Revision,int MalAccount,
    IReadOnlyList<ReadProjectionRow> Rows,bool ReconciliationPending)
{
    internal IReadOnlyDictionary<int,string>? MalFrames {get;init;}
    // Internal authorization input only; cleared before returning to host.
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? AccessContext {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyList<ReadProjectionRow>? AccessRows {get;init;}
}

// INTERNAL contract. Scope and callbacks MUST be constructed by a trusted
// authenticated-request adapter, not from client-supplied profile IDs.
// VerifyAsync must check current session, enabled policy, exact requested
// rows and ALL ACL-sensitive data/references (native type, parent, libraries,
// collections/badges, next item, private account and derived fields).
// An ID-only/global-library lookup is NOT sufficient. Restricted policy
// needs full equivalent checks or must refuse. StillCurrent must guard the
// same request, access ticket, account and configuration through publication.
// A receipt is not a permission grant; the host must also guard wire publish.
internal sealed record SliceAuthorization(Scope Scope,
    Func<ProjectionSlice,CancellationToken,Task<bool>> VerifyAsync,Func<bool> StillCurrent,bool RequireAccessContext=false,bool RequireAccessRelations=false,bool IncludeMalFrames=false);

internal sealed partial class EngineStore
{
    internal const int SliceRowLimit=128;
    internal const int SliceBytesLimit=4*1024*1024;
    // One small metadata row per prepared profile. Written only by the seal
    // transaction; no media, report, policy or credentials duplicated.
    internal const string ReadAnchorDdl="""
CREATE TABLE IF NOT EXISTS united_read_anchor(
 server TEXT NOT NULL, profile TEXT NOT NULL, revision TEXT NOT NULL,
 generation INTEGER NOT NULL, cursor INTEGER NOT NULL, shared_generation INTEGER NOT NULL,
 row_count INTEGER NOT NULL, mal_account INTEGER NOT NULL, next_check INTEGER,
 evidence_hash TEXT NOT NULL, anchor_hash TEXT NOT NULL,
 PRIMARY KEY(server,profile),
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
""";
    private sealed record ReadAnchor(string Revision,long Generation,long Cursor,long SharedGeneration,int Count,
        int MalAccount,long? NextCheck,string EvidenceHash);
    private sealed record SliceStamp(State Private,State Shared,ReadAnchor Anchor,bool PreviewOnly=false);
    private static string ReadAnchorHash(Scope scope,ReadAnchor anchor)=>
        ProjectionRowCodec.Hash(scope.S+"\n"+scope.P+"\n"+JsonSerializer.Serialize(anchor));

    private static void PutReadAnchor(SqliteConnection db,SqliteTransaction tx,Scope scope,State state,
        HeaderWriteResult header,string evidenceHash)
    {
        using var doc=JsonDocument.Parse(header.FullHeader);
        var account=PendingInt(doc.RootElement,"malAccount");
        var anchor=new ReadAnchor(header.Revision,state.Generation,state.Cursor,state.SharedGeneration,
            header.Count,account,header.NextCheck,evidenceHash);
        Run(db,tx,ReadAnchorDdl);
        Run(db,tx,"INSERT INTO united_read_anchor(server,profile,revision,generation,cursor,shared_generation,row_count,mal_account,next_check,evidence_hash,anchor_hash) VALUES($s,$p,$r,$g,$c,$shared,$n,$account,$due,$ev,$hash) ON CONFLICT(server,profile) DO UPDATE SET revision=excluded.revision,generation=excluded.generation,cursor=excluded.cursor,shared_generation=excluded.shared_generation,row_count=excluded.row_count,mal_account=excluded.mal_account,next_check=excluded.next_check,evidence_hash=excluded.evidence_hash,anchor_hash=excluded.anchor_hash",
            Args(scope,("$r",anchor.Revision),("$g",anchor.Generation),("$c",anchor.Cursor),("$shared",anchor.SharedGeneration),
                ("$n",anchor.Count),("$account",anchor.MalAccount),("$due",(object?)anchor.NextCheck??DBNull.Value),
                ("$ev",evidenceHash),("$hash",ReadAnchorHash(scope,anchor))));
    }

    private SqliteConnection OpenSliceRead()
    {
        // Never creates a database, reserves a write transaction or invokes
        // a projection/source writer. Short busy timeout, no schema mutation.
        var db=new SqliteConnection(new SqliteConnectionStringBuilder(_connectionString){
            Mode=SqliteOpenMode.ReadOnly,DefaultTimeout=1}.ToString());
        try{db.Open();return db;}catch{db.Dispose();throw;}
    }
    private static SliceStamp? ReadSliceStamp(SqliteConnection db,SqliteTransaction tx,Scope scope)
    {
        var state=Read(db,tx,scope);var shared=Read(db,tx,scope.Shared);
        // Known pending work may be read as STALE only after live access
        // verification. Unknown continuity/gaps are refused in D.1.
        if(!state.Prepared||state.Gap||!shared.Prepared||shared.Gap||state.SharedGeneration>shared.Generation||
            state.Cursor>state.Head||shared.Cursor>shared.Head)return null;
        using var c=Command(db,tx,"SELECT a.revision,a.generation,a.cursor,a.shared_generation,a.row_count,a.mal_account,a.next_check,a.evidence_hash,a.anchor_hash FROM united_read_anchor a JOIN profiles p ON p.server=a.server AND p.profile=a.profile AND p.revision=a.revision AND p.row_count=a.row_count JOIN profile_validation v ON v.server=a.server AND v.profile=a.profile AND v.revision=a.revision AND v.evidence_hash=a.evidence_hash WHERE a.server=$s AND a.profile=$p",Args(scope));
        using var r=c.ExecuteReader();if(!r.Read())return null;
        var anchor=new ReadAnchor(r.GetString(0),r.GetInt64(1),r.GetInt64(2),r.GetInt64(3),r.GetInt32(4),
            r.GetInt32(5),r.IsDBNull(6)?null:r.GetInt64(6),r.GetString(7));
        if(anchor.Revision.Length!=64||anchor.Revision.Any(x=>x is not (>= '0' and <= '9' or >= 'a' and <= 'f'))||
           anchor.EvidenceHash.Length!=64||anchor.EvidenceHash.Any(x=>x is not (>= '0' and <= '9' or >= 'a' and <= 'f'))||
           anchor.Count<0||anchor.Count>FullProjectionCodec.MaxRows||anchor.MalAccount<0||
           anchor.NextCheck is long ms&&(ms< -62135596800000L||ms>253402300799999L)||
           anchor.Generation!=state.Generation||anchor.Cursor!=state.Cursor||anchor.SharedGeneration!=state.SharedGeneration||
           ReadAnchorHash(scope,anchor)!=r.GetString(8))return null;
        return new(state,shared,anchor);
    }
    // A prepared v1 snapshot can support a bounded, live-authorized preview
    // without proving journal continuity. This descriptor is read-only and
    // never written as an anchor, seal, checkpoint or prepared state.
    private static SliceStamp? ReadPreviewStamp(SqliteConnection db,SqliteTransaction tx,Scope scope)
    {
        if(scope.IsShared||RetiredScope(db,tx,scope))return null;
        var state=Read(db,tx,scope);var shared=Read(db,tx,scope.Shared);
        // A gap here is the absence of an authoritative freshness claim.
        // Initial preparation can legitimately retain Unknown after earlier
        // notifications; this is not an ACL denial. The actual host must
        // still refuse a faulted ingress and authorize every returned row.
        // Never downgrade an already published generation to this path.
        static bool Staged(State s)=>!s.Prepared&&s.Generation==0&&s.Cursor==0&&s.Gap;
        if(!Staged(state)||!Staged(shared))return null;
        using(var table=Command(db,tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='united_read_anchor'"))
            if(table.ExecuteScalar() is not null)
            {
                using var anchor=Command(db,tx,"SELECT 1 FROM united_read_anchor WHERE server=$s AND profile=$p",Args(scope));
                if(anchor.ExecuteScalar() is not null)return null;
            }
        using var c=Command(db,tx,"SELECT revision,row_count,json_extract(header_json,'$.malAccount') FROM profiles WHERE server=$s AND profile=$p",Args(scope));
        using var r=c.ExecuteReader();
        if(!r.Read()||r.IsDBNull(2))return null;
        var revision=r.GetString(0);int count=r.GetInt32(1),account=r.GetInt32(2);
        if(!IsViewHash(revision)||count<0||count>FullProjectionCodec.MaxRows||account<0)return null;
        return new(state,shared,new(revision,state.Generation,state.Cursor,state.SharedGeneration,count,account,null,""),true);
    }
    private static SliceStamp? ReadVisibleStamp(SqliteConnection db,SqliteTransaction tx,Scope scope,bool allowPreview)
        =>ReadSliceStamp(db,tx,scope)??(allowPreview?ReadPreviewStamp(db,tx,scope):null);

    private static bool SlicePending(SliceStamp stamp,DateTimeOffset now)
        =>stamp.PreviewOnly||stamp.Private.Head!=stamp.Private.Cursor||stamp.Shared.Head!=stamp.Shared.Cursor||
          stamp.Private.SharedGeneration!=stamp.Shared.Generation||
          stamp.Anchor.NextCheck is long ms&&ms<=now.ToUnixTimeMilliseconds();

    private static IReadOnlyList<ReadProjectionRow>? ReadSliceRows(SqliteConnection db,SqliteTransaction tx,Scope scope,
        Guid[] ids,CancellationToken cancel)
    {
        var rows=new List<ReadProjectionRow>(ids.Length);long bytes=0;
        foreach(var id in ids)
        {
            cancel.ThrowIfCancellationRequested();
            // Bound raw partitions before allocating their contents.
            using(var c=Command(db,tx,"SELECT 1 FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=$s AND p.profile=$p AND p.item=$id AND length(CAST(p.personal_json AS BLOB))+length(CAST(s.json AS BLOB))<=$limit",
                Args(scope,("$id",id.ToString("N")),("$limit",2*1024*1024))))
                if(c.ExecuteScalar() is null)return null;
            var row=ReadStoredRow(db,tx,scope,id);
            if(row is null)return null;
            using var doc=JsonDocument.Parse(row.Value.Json);
            if(RowId(doc.RootElement,"id")!=id||
               CText(doc.RootElement,"type") is not ("Movie" or "Series" or "Season" or "BoxSet")||
               CanonicalFamilyRow(doc.RootElement)!=row.Value.Json)return null;
            bytes+=Encoding.UTF8.GetByteCount(row.Value.Json)+256L;
            if(bytes>SliceBytesLimit)return null;
            rows.Add(new(id,row.Value.Json));
        }
        return rows.AsReadOnly();
    }

    // Follow only outgoing stored relations of requested records; no reverse
    // scans, no whole-library enumeration. One bounded read transaction and
    // one unique row per ID, including cycles between a box and its members.
    internal const int AccessClosureLimit=128;
    private static IReadOnlyList<ReadProjectionRow>? ReadAccessClosure(SqliteConnection db,SqliteTransaction tx,Scope scope,
        IReadOnlyList<ReadProjectionRow> requested,CancellationToken cancel)
    {
        var all=requested.ToList();var known=all.Select(r=>r.Id).ToHashSet();
        long bytes=all.Sum(r=>(long)Encoding.UTF8.GetByteCount(r.Json)+256);
        for(int i=0;i<all.Count;i++)
        {
            cancel.ThrowIfCancellationRequested();
            using var doc=JsonDocument.Parse(all[i].Json);var r=doc.RootElement;
            var refs=StartupAccessInput.RelationIds(r);if(refs is null)return null;
            foreach(var id in refs)
            {
                if(!known.Add(id))continue;
                if(known.Count>AccessClosureLimit)return null;
                var loaded=ReadSliceRows(db,tx,scope,[id],cancel);
                if(loaded is null||loaded.Count!=1)return null;
                var row=loaded[0];bytes+=Encoding.UTF8.GetByteCount(row.Json)+256L;
                if(bytes>SliceBytesLimit)return null;
                all.Add(row);
            }
        }
        return all.AsReadOnly();
    }
    private static bool AccessClosureCurrent(SqliteConnection db,SqliteTransaction tx,Scope scope,
        IReadOnlyList<ReadProjectionRow>? expected,CancellationToken cancel)
    {
        if(expected is null)return false;
        // Recheck only captured rows; never follow new edges after live auth.
        var actual=ReadSliceRows(db,tx,scope,expected.Select(r=>r.Id).ToArray(),cancel);
        return actual is not null&&actual.SequenceEqual(expected);
    }

    // Explicit ordered IDs only. All-or-nothing. Null is indistinguishable
    // between missing/denied/invalid/corrupt/stale request. Never return an
    // unverified subset or profile metadata on failure.
    internal async Task<ProjectionSlice?> ReadAuthorizedSliceAsync(SliceAuthorization authorization,
        IReadOnlyList<Guid> requested,string? expectedRevision,Func<DateTimeOffset> clock,
        CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(authorization);ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(requested);cancel.ThrowIfCancellationRequested();
        var scope=authorization.Scope;Validate(scope);
        if(scope.IsShared||requested.Count is 0 or >SliceRowLimit)return null;
        var ids=requested.ToArray();
        if(ids.Length is 0 or >SliceRowLimit||ids.Contains(Guid.Empty)||ids.Distinct().Count()!=ids.Length)return null;
        try
        {
            if(!authorization.StillCurrent())return null;
            SliceStamp stamp;ProjectionSlice candidate;string? contextHash=null;
            var at=clock();
            using(var db=OpenSliceRead())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                var captured=ReadSliceStamp(db,tx,scope);
                if(captured is null||expectedRevision is not null&&expectedRevision!=captured.Anchor.Revision)return null;
                stamp=captured;
                var rows=ReadSliceRows(db,tx,scope,ids,cancel);if(rows is null)return null;
                candidate=new(scope,stamp.Anchor.Revision,stamp.Anchor.MalAccount,rows,SlicePending(stamp,at));
                if(authorization.IncludeMalFrames)
                {
                    if(SlicePending(stamp,at)||ReadMalFrames(db,tx,scope,stamp,rows) is not { } frames)return null;
                    candidate=candidate with {MalFrames=frames};
                }
                if(authorization.RequireAccessContext)
                {
                    var context=ReadStartupPayload(db,tx,scope,stamp.Anchor.Revision);
                    if(context is null)return null;
                    contextHash=context.Value.Hash;
                    candidate=candidate with {AccessContext=context.Value.Payload};
                }
                if(authorization.RequireAccessRelations)
                {
                    var closure=ReadAccessClosure(db,tx,scope,rows,cancel);
                    if(closure is null)return null;
                    candidate=candidate with {AccessRows=closure};
                }
            }
            // No SQLite transaction, lock, network/source reconciliation or
            // writer is held across asynchronous authorization.
            if(!await authorization.VerifyAsync(candidate,cancel).ConfigureAwait(false))return null;
            cancel.ThrowIfCancellationRequested();
            using(var db=OpenSliceRead())
            using(var tx=db.BeginTransaction(deferred:true))
                if(ReadSliceStamp(db,tx,scope)!=stamp||authorization.RequireAccessContext&&
                    ReadStartupPayload(db,tx,scope,stamp.Anchor.Revision)?.Hash!=contextHash||
                    authorization.RequireAccessRelations&&!AccessClosureCurrent(db,tx,scope,candidate.AccessRows,cancel)||
                    authorization.IncludeMalFrames&&(!MalFramesCurrent(db,tx,scope,stamp,candidate.Rows,candidate.MalFrames)||
                        !AccessClosureCurrent(db,tx,scope,candidate.Rows,cancel)))return null;
            var latest=clock();
            if(latest<at||!authorization.StillCurrent()||authorization.IncludeMalFrames&&SlicePending(stamp,latest))return null;
            cancel.ThrowIfCancellationRequested();
            return candidate with {AccessContext=null,AccessRows=null,ReconciliationPending=SlicePending(stamp,latest)};
        }
        catch(Exception ex) when(ex is SqliteException or IOException or UnauthorizedAccessException or
            System.Net.Http.HttpRequestException or JsonException or InvalidDataException or ArgumentException or
            InvalidOperationException or PlanCoverageException)
        {cancel.ThrowIfCancellationRequested();return null;}
    }
}
