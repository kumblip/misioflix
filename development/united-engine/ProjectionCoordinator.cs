using Microsoft.Data.Sqlite;
using System.Text;
using System.Text.Json;

namespace MisioFlix.United.Development;

// Trusted producer contract: caller supplies newly verified source checkpoints
// and complete index edits for these exact computations. This is NOT a source
// verifier, security decision, or permission to expose the projection.
internal sealed record ProjectionObservation(CoreHeaderDraft Draft,FamilyRowPatch Rows,bool Complete,
    IReadOnlyList<Checkpoint> Checkpoints,IReadOnlyList<FingerprintEdit> Fingerprints,
    IReadOnlyList<DependencyEdit> Dependencies);
internal sealed record ProjectionCommit(CommitResult Status,HeaderWriteResult? Header=null);
internal sealed record ProjectionSeal(int Version,string Server,string Profile,string Revision,
    long Generation,long Cursor,long SharedGeneration,Checkpoint[] Checkpoints,Dictionary<Guid,int> PendingUnknowns);

internal sealed partial class EngineStore
{
    // Same physical table and checksum contract as the old store, but an
    // explicitly different evidence version. Legacy UnitedColdEvidence v1
    // must NOT treat this experimental v2 as a live recovered proof.
    internal const string ProjectionEvidenceDdl="CREATE TABLE IF NOT EXISTS profile_validation (server TEXT NOT NULL, profile TEXT NOT NULL, revision TEXT NOT NULL, evidence_json TEXT NOT NULL CHECK(json_valid(evidence_json)), evidence_hash TEXT NOT NULL, PRIMARY KEY(server,profile), FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE) WITHOUT ROWID";
    private const int ProjectionEvidenceLimit=8*1024*1024;
    private static string EvidenceHash(Scope scope,string revision,string json)
        =>ProjectionRowCodec.Hash(scope.S+"\n"+scope.P+"\n"+revision+"\n"+json);
    private static Checkpoint[] StoredCheckpoints(SqliteConnection db,SqliteTransaction tx,Scope scope)
    {
        var result=new List<Checkpoint>();
        using var c=Command(db,tx,"SELECT domain,fingerprint FROM united_source_checkpoint WHERE server=$s AND scope=$p ORDER BY domain",Args(scope));
        using var r=c.ExecuteReader();while(r.Read())result.Add(new((Domain)r.GetInt32(0),r.GetString(1)));
        return result.ToArray();
    }
    private static bool ValidCheckpointSet(IReadOnlyList<Checkpoint> cps)
        =>cps.Count==Enum.GetValues<Domain>().Length&&cps.Select(c=>c.Domain).ToHashSet().SetEquals(Enum.GetValues<Domain>())&&
          cps.All(c=>c.Fingerprint.Length==64&&c.Fingerprint.All(Uri.IsHexDigit));
    private static void ValidateUnknowns(SqliteConnection db,SqliteTransaction tx,Scope scope,
        JsonElement header,IReadOnlyDictionary<Guid,int> unknown)
    {
        if(unknown.Count>FullProjectionCodec.MaxRows||unknown.Any(x=>x.Key==Guid.Empty||x.Value<=0)||
           unknown.Values.Sum(x=>(long)x)!=PendingInt(CGet(header,"pendingMal"),"unknown"))
            throw new InvalidDataException("Pending unknown evidence mismatch");
        foreach(var root in unknown.Keys)
        {
            using var c=Command(db,tx,"SELECT 1 FROM profile_items WHERE server=$s AND profile=$p AND item=$id",Args(scope,("$id",root.ToString("N"))));
            if(c.ExecuteScalar() is null)throw new InvalidDataException("Unknown evidence references absent root");
        }
    }
    // Only the transaction coordinator may provide this bounded change set.
    // Full reconciliation never reuses ranks from a previous projection.
    private sealed record RankDelta(string Revision,JsonElement Previous,IReadOnlySet<string> Rows,IReadOnlySet<string> Views,bool UniverseChanged,IReadOnlySet<int> MalIds);
    private static RankDelta RankChanges(string revision,JsonElement previous,FamilyRowPatch rows,StoredViewPatch views,
        IReadOnlyList<int> changedMalIds)
    {
        // ApplyFamilyRows and ApplyCoreHeader verify the exact row/archive
        // delta in this transaction. Derive mapping changes from those
        // bounded row sets, never infer them from an event's label.
        var old=rows.PreviousRows.ToDictionary(x=>x.Id);
        var mal=changedMalIds.ToHashSet();
        foreach(var row in rows.Upserts)
        {
            int? before=old.TryGetValue(row.Id,out var prior)?MappedMalId(prior.Json):null;
            int? after=MappedMalId(row.Json);
            if(before==after)continue;
            if(before is int b)mal.Add(b);
            if(after is int a)mal.Add(a);
        }
        foreach(var id in rows.Removed)
            if(MappedMalId(old[id].Json) is int prior)mal.Add(prior);
        return new(revision,previous,rows.Upserts.Select(r=>r.Id.ToString("N")).Concat(rows.Removed.Select(id=>id.ToString("N"))).ToHashSet(StringComparer.Ordinal),
            views.ChangedKeys.ToHashSet(StringComparer.Ordinal),rows.Removed.Count!=0||
            rows.Upserts.Any(r=>!old.ContainsKey(r.Id)),mal);
    }
    private static void SealProjection(SqliteConnection db,SqliteTransaction tx,Batch batch,HeaderWriteResult header,
        Checkpoint[] checkpoints,Dictionary<Guid,int> unknown,RankDelta? rankDelta=null)
    {
        var scope=batch.Scope;var state=Read(db,tx,scope);
        if(!state.Prepared||state.Gap||state.Head!=state.Cursor||state.Cursor!=batch.Base.Head||
           state.SharedGeneration!=batch.Shared.Generation||!TemporalCovered(db,tx,scope,state)||
           !HasCheckpointCoverage(db,tx,scope,state)||
           !StoredCheckpoints(db,tx,scope).SequenceEqual(checkpoints))
            throw new InvalidDataException("Unsealed projection state");
        using var doc=JsonDocument.Parse(header.FullHeader);
        ValidateUnknowns(db,tx,scope,doc.RootElement,unknown);
        var seal=new ProjectionSeal(2,scope.S,scope.P,header.Revision,state.Generation,state.Cursor,state.SharedGeneration,checkpoints,unknown);
        var json=JsonSerializer.Serialize(seal);
        if(Encoding.UTF8.GetByteCount(json)>ProjectionEvidenceLimit)throw new InvalidDataException("Evidence limit");
        Run(db,tx,ProjectionEvidenceDdl);
        var hash=EvidenceHash(scope,header.Revision,json);
        Run(db,tx,"INSERT INTO profile_validation(server,profile,revision,evidence_json,evidence_hash) VALUES($s,$p,$r,$json,$hash) ON CONFLICT(server,profile) DO UPDATE SET revision=excluded.revision,evidence_json=excluded.evidence_json,evidence_hash=excluded.evidence_hash",
            Args(scope,("$r",header.Revision),("$json",json),("$hash",hash)));
        PutReadAnchor(db,tx,scope,state,header,hash);
        PutViewReadIndex(db,tx,scope,header,rankDelta);
        PutStartupRead(db,tx,scope,header,rankDelta);
    }

    // F.4c.2d.1: bridge the real authorized full snapshot to the derived
    // writers, WITHOUT claiming any of the nine authoritative checkpoints.
    // Caller owns the existing DiskGate, scope gate and SQLite transaction.
    // No v2 evidence, read anchor, cursor advance or prepared state is made.
    internal static void StageUnsealedReadIndices(SqliteConnection db,SqliteTransaction tx,Scope scope,
        string revision,string fullHeader,int count,CancellationToken cancel)
    {
        Validate(scope);cancel.ThrowIfCancellationRequested();
        if(scope.IsShared)throw new ArgumentException("Expected private projection");
        Ensure(db,tx,scope);
        var state=Read(db,tx,scope);
        if(state.Prepared||!state.Gap)throw new InvalidOperationException("Staging requires unprepared private scope");
        using(var table=Command(db,tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='united_read_anchor'"))
            if(table.ExecuteScalar() is not null)
            {
                using var anchor=Command(db,tx,"SELECT 1 FROM united_read_anchor WHERE server=$s AND profile=$p",Args(scope));
                if(anchor.ExecuteScalar() is not null)throw new InvalidOperationException("Staging cannot replace a sealed projection");
            }
        using var doc=JsonDocument.Parse(fullHeader);
        var header=doc.RootElement;
        if(!HeaderScope(header,scope))throw new InvalidDataException("Staging scope mismatch");
        var partition=PartitionHeader(header);
        using(var c=Command(db,tx,"SELECT revision,header_json,row_count FROM profiles WHERE server=$s AND profile=$p",Args(scope)))
        using(var r=c.ExecuteReader())
            if(!r.Read()||r.GetString(0)!=revision||r.GetString(1)!=partition.Core||r.GetInt32(2)!=count)
                throw new InvalidDataException("Staged profile changed");
        if(RevisionFromHashes(db,tx,scope,fullHeader,count,cancel)!=revision)
            throw new InvalidDataException("Staged revision mismatch");
        var due=CGet(header,"carouselNextCheck");
        var result=new HeaderWriteResult(revision,fullHeader,count,due.ValueKind==JsonValueKind.Number?due.GetInt64():null,partition.Mal.Count);
        PutViewReadIndex(db,tx,scope,result);
        cancel.ThrowIfCancellationRequested();
        PutStartupRead(db,tx,scope,result);
        cancel.ThrowIfCancellationRequested();
        if(Read(db,tx,scope)!=state)throw new InvalidDataException("Staging changed source continuity");
    }

    // Only structural consistency of the committed evidence. A caller still
    // needs live authorization and source-continuity verification. Never use as
    // a wire response, never accept a v1 proof as a v2 seal.
    internal ProjectionSeal? ReadProjectionSeal(Scope scope)
    {
        Validate(scope);if(scope.IsShared)return null;
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        return ReadProjectionSeal(db,tx,scope,allowPending:false);
    }
    private static ProjectionSeal? ReadProjectionSeal(SqliteConnection db,SqliteTransaction tx,Scope scope,bool allowPending,bool allowSharedLag=false)
    {
        var state=Read(db,tx,scope);var shared=Read(db,tx,scope.Shared);
        if(!state.Prepared||state.Gap||(!allowPending&&state.Head!=state.Cursor)||!shared.Prepared||shared.Gap||shared.Head!=shared.Cursor||
           (!allowSharedLag&&state.SharedGeneration!=shared.Generation)||!TemporalCovered(db,tx,scope,state)||
           !HasCheckpointCoverage(db,tx,scope,state)||!HasCheckpointCoverage(db,tx,scope.Shared,shared))return null;
        using(var exists=Command(db,tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='profile_validation'"))
            if(exists.ExecuteScalar() is null)return null;
        string revision,json,hash,header;
        using(var c=Command(db,tx,"SELECT p.revision,p.header_json,v.evidence_json,v.evidence_hash FROM profiles p JOIN profile_validation v ON v.server=p.server AND v.profile=p.profile AND v.revision=p.revision WHERE p.server=$s AND p.profile=$p AND length(CAST(v.evidence_json AS BLOB))<=$limit",Args(scope,("$limit",ProjectionEvidenceLimit))))
        using(var r=c.ExecuteReader())
        {
            if(!r.Read())return null;
            revision=r.GetString(0);header=r.GetString(1);json=r.GetString(2);hash=r.GetString(3);
        }
        if(EvidenceHash(scope,revision,json)!=hash)return null;
        try
        {
            var seal=JsonSerializer.Deserialize<ProjectionSeal>(json);
            if(seal is null||seal.Version!=2||seal.Server!=scope.S||seal.Profile!=scope.P||seal.Revision!=revision||
               seal.Generation!=state.Generation||seal.Cursor!=state.Cursor||seal.SharedGeneration!=state.SharedGeneration||
               seal.Checkpoints is null||seal.PendingUnknowns is null||!ValidCheckpointSet(seal.Checkpoints)||
               !StoredCheckpoints(db,tx,scope).SequenceEqual(seal.Checkpoints))return null;
            using var doc=JsonDocument.Parse(header);ValidateUnknowns(db,tx,scope,doc.RootElement,seal.PendingUnknowns);
            return seal;
        }
        catch(Exception ex) when(ex is JsonException or InvalidDataException or PlanCoverageException or ArgumentException or NullReferenceException){return null;}
    }

    // Complete transaction coordinator for the bounded PRIVATE source path.
    // Time-only/mixed/shared/reconcile producers and live adapters remain
    // separate. No network calls, arbitrary write callbacks or published data.
    internal ProjectionCommit CommitProjection(ProjectionObservation observation,JsonElement previous,
        Func<DateTimeOffset> clock,CancellationToken cancel=default)
        => CommitProjectionCore(observation,previous,clock,false,cancel);
    private ProjectionCommit CommitProjectionCore(ProjectionObservation observation,JsonElement previous,
        Func<DateTimeOffset> clock,bool rebase,CancellationToken cancel,bool mixedTemporal=false)
    {
        ArgumentNullException.ThrowIfNull(clock);var draft=observation.Draft;var rows=observation.Rows;
        var batch=draft.Plan.Batch;var scope=batch.Scope;Validate(scope);cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||batch.Reconcile||draft.Plan.TemporalDue!=mixedTemporal||!observation.Complete||
           !ReferenceEquals(rows.Plan,draft.Plan)||!ValidCheckpointSet(observation.Checkpoints))
            return new(CommitResult.Ineligible);
        var checkpoints=observation.Checkpoints.Select(c=>c with {Fingerprint=c.Fingerprint.ToLowerInvariant()}).OrderBy(c=>c.Domain).ToArray();
        var unknown=draft.UnknownByRoot.ToDictionary(x=>x.Key,x=>x.Value);
        var fingerprints=observation.Fingerprints.ToArray();var dependencies=observation.Dependencies.ToArray();
        var now=clock();
        using var current=JsonDocument.Parse(draft.Json);
        var calculated=CalculateFamilyViews(rows,previous,current.RootElement,now,cancel,mixedTemporal);
        if(calculated.Status!=PlanStatus.Ready)return new(calculated.Status==PlanStatus.Superseded?CommitResult.Superseded:CommitResult.Ineligible);
        var membership=calculated.Patch!;
        long? expectedNext;
        using(var db=Open())
        using(var tx=db.BeginTransaction(deferred:true))
        {
            if(!SameBatch(db,tx,batch))return new(CommitResult.Superseded);
            if(!TemporalCovered(db,tx,scope,batch.Base))return new(CommitResult.Ineligible);
            expectedNext=NextHeaderDeadline(db,tx,scope,membership.Deadlines,now,cancel);
        }
        var previousDue=CGet(previous,"carouselNextCheck");
        long? oldNext=previousDue.ValueKind==JsonValueKind.Number&&previousDue.TryGetInt64(out long ms)?ms:null;
        bool headerMayChange=draft.Changed||membership.Edits.Count!=0||oldNext!=expectedNext||
            rows.Removed.Count!=0||rows.Upserts.Any(r=>!rows.PreviousRows.Any(o=>o.Id==r.Id));
        var deltas=rows.Delta.Concat(headerMayChange?[new Delta(DeltaKind.View,CarouselTimeAddress.View)]:Array.Empty<Delta>()).ToArray();
        if(deltas.Length>CalculationRowLimit)return new(CommitResult.Ineligible);
        var prepared=new Prepared(deltas,checkpoints,fingerprints,dependencies,new(false,membership.Deadlines));
        HeaderWriteResult? written=null;
        string? priorRevision=null;RankDelta? rankDelta=null;
        void CheckClock()
        {
            cancel.ThrowIfCancellationRequested();var latest=clock();
            if(latest<now||(!mixedTemporal&&oldNext is long old&&old<=latest.ToUnixTimeMilliseconds())||
                (expectedNext is long next&&next<=latest.ToUnixTimeMilliseconds()))
                throw new InvalidDataException("Temporal boundary crossed during commit");
        }
        var result=CommitCore(batch,prepared,(db,tx)=>{
            CheckClock();
            if(mixedTemporal)
            {
                if(!ValidSharedPlan(db,tx,draft.Plan,requireShared:rebase,allowTemporal:true))throw new InvalidDataException("Mixed journal changed");
                MixedFirst(db,tx,draft.Plan,previous,now,cancel);
            }
            if(rebase||mixedTemporal)
            {
                var oldSeal=ReadProjectionSeal(db,tx,scope,allowPending:batch.Entries.Count!=0,allowSharedLag:rebase);
                if(oldSeal is null)throw new InvalidDataException("Missing previous shared-generation seal");
            }
            var baseline=CaptureHeaderWriteBase(db,tx,draft,previous,cancel);
            priorRevision=baseline.Revision;
            var stored=ApplyStoredViews(db,tx,membership,CText(previous,"carouselIndexHash"),cancel);
            var count=ApplyFamilyRows(db,tx,rows,cancel);
            rankDelta=RankChanges(baseline.Revision,previous,rows,stored,draft.ChangedMalIds);
            written=ApplyCoreHeader(db,tx,baseline,draft,stored,count,membership,now,cancel,mixedTemporal);
            if(written.NextCheck!=expectedNext||(written.Revision!=priorRevision)!=(deltas.Length!=0))
                throw new InvalidDataException("Revision delta mismatch");
        },(db,tx)=>{
            if(written is null)throw new InvalidDataException("Missing header result");
            CheckClock();
            SealProjection(db,tx,batch,written,checkpoints,unknown,rankDelta);
            CheckClock();
        },rebase?draft.Plan:null);
        return new(result,result==CommitResult.Committed?written:null);
    }
}
