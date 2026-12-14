using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;
using static MisioFlix.United.Development.ProjectionRowCodec;
namespace MisioFlix.United.Development;

// The producer must have captured every authoritative source under the
// current scope and policy. Completeness is an internal attestation, not an
// ACL, not a way to turn failed Jellyfin calls into an empty projection.
internal sealed record FullSourceObservation(Batch Batch,bool Complete,IReadOnlyList<Checkpoint> Checkpoints,
    IReadOnlyList<FingerprintEdit> Fingerprints,IReadOnlyList<DependencyEdit> Dependencies);
internal sealed record FullProfileObservation(FullSourceObservation Sources,JsonElement Header,
    IReadOnlyList<JsonElement> Rows,IReadOnlyDictionary<Guid,int> PendingUnknowns);

// A server reset must publish the shared generation and every selected
// private generation together. The host supplies the exact current user
// registry and fresh complete source observations; receipts are NOT such observations.
internal sealed record FullServerBatch(Batch Shared,IReadOnlyList<Batch> Profiles);
internal sealed record FullServerObservation(FullServerBatch Batch,FullSourceObservation Shared,
    IReadOnlyList<FullProfileObservation> Profiles);

internal sealed partial class EngineStore
{
    private static bool ValidFullSources(FullSourceObservation source)
        =>source.Complete&&source.Batch.Reconcile&&ValidCheckpointSet(source.Checkpoints)&&
            source.Fingerprints.All(f=>f.Fingerprint is not null)&&source.Dependencies.All(d=>!d.Remove);

    private static void ClearFullIndices(SqliteConnection db,SqliteTransaction tx,Scope scope)
    {
        Run(db,tx,EngineSql.ClearFingerprints,Args(scope));
        Run(db,tx,EngineSql.ClearDependencies,Args(scope));
        Run(db,tx,EngineSql.ClearCheckpoints,Args(scope));
    }
    private static Checkpoint[] FullCheckpoints(FullSourceObservation source)
        =>source.Checkpoints.Select(c=>c with {Fingerprint=c.Fingerprint.ToLowerInvariant()}).OrderBy(c=>c.Domain).ToArray();

    // The host may bind a cheap, synchronous observation-generation guard.
    // It must not read SQLite, perform I/O or acquire source-owner locks
    // while the writer transaction is held. This is not an ACL or a
    // substitute for authoritative domain coverage or the durable batch CAS.
    private sealed class FullObservationSupersededException : Exception { }
    private static void CheckFullObservation(Func<bool>? stillCurrent,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(stillCurrent is not null&&!stillCurrent())throw new FullObservationSupersededException();
    }

    // Shared reset deliberately has no replay receipt. Profiles behind this
    // reset must reconcile, not consume an imagined empty incremental delta.
    internal CommitResult ReconcileShared(FullSourceObservation source,CancellationToken cancel=default,Func<bool>? stillCurrent=null)
    {
        var batch=source.Batch;Validate(batch.Scope);cancel.ThrowIfCancellationRequested();
        if(!batch.Scope.IsShared||!ValidFullSources(source))return CommitResult.Ineligible;
        var prepared=new Prepared([new(DeltaKind.Reset,batch.Scope.Server)],FullCheckpoints(source),
            source.Fingerprints,source.Dependencies);
        try
        {
            CheckFullObservation(stillCurrent,cancel);
            return Commit(batch,prepared,(db,tx)=>{
                CheckFullObservation(stillCurrent,cancel);
                ClearFullIndices(db,tx,batch.Scope);
                CheckFullObservation(stillCurrent,cancel);
            },(db,tx)=>CheckFullObservation(stillCurrent,cancel));
        }
        catch(FullObservationSupersededException){return CommitResult.Superseded;}
    }

    private static void InsertFullRows(SqliteConnection db,SqliteTransaction tx,Scope scope,
        FullProjectionCodec.Snapshot snapshot,CancellationToken cancel)
    {
        foreach(var entry in snapshot.Entries.Values)
        {
            cancel.ThrowIfCancellationRequested();var (common,personal)=SplitRow(entry.Json);
            var (state,links)=SplitRelations(personal);var sharedHash=Hash(common);
            if(JoinRow(common,RestoreRelations(state,links.OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Ordinal).ToList()))!=entry.Json||
                Hash(entry.Json)!=entry.Hash)throw new InvalidDataException("Full row codec mismatch");
            var args=Args(scope,("$id",entry.Id));
            Run(db,tx,"INSERT INTO shared_items(server,item,content_hash,json) VALUES($s,$id,$hash,$json) ON CONFLICT DO NOTHING",
                [..args,("$hash",sharedHash),("$json",common)]);
            using(var c=Command(db,tx,"SELECT json FROM shared_items WHERE server=$s AND item=$id AND content_hash=$hash",
                [..args,("$hash",sharedHash)]))
                if(c.ExecuteScalar() is not string saved||saved!=common)throw new InvalidDataException("Shared item corruption");
            Run(db,tx,"INSERT INTO profile_items(server,profile,item,row_hash,shared_hash,personal_json) VALUES($s,$p,$id,$row,$hash,$json)",
                [..args,("$row",entry.Hash),("$hash",sharedHash),("$json",state)]);
            foreach(var link in links)
            {
                cancel.ThrowIfCancellationRequested();
                Run(db,tx,"INSERT OR IGNORE INTO shared_relations(server,item,kind,target) VALUES($s,$id,$kind,$target)",
                    [..args,("$kind",link.Kind),("$target",link.Target)]);
                Run(db,tx,"INSERT INTO profile_relations(server,profile,item,kind,ordinal,target) VALUES($s,$p,$id,$kind,$ordinal,$target)",
                    [..args,("$kind",link.Kind),("$ordinal",link.Ordinal),("$target",link.Target)]);
            }
        }
    }

    internal ProjectionCommit ReconcileProfile(FullProfileObservation observed,Func<DateTimeOffset> clock,
        CancellationToken cancel=default,Func<bool>? stillCurrent=null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var source=observed.Sources;var batch=source.Batch;var scope=batch.Scope;Validate(scope);
        cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||!ValidFullSources(source))return new(CommitResult.Ineligible);
        try{CheckFullObservation(stillCurrent,cancel);}
        catch(FullObservationSupersededException){return new(CommitResult.Superseded);}
        // No stale producer should even start a full materialization.
        using(var db=Open())
        using(var tx=db.BeginTransaction(deferred:true))
        {
            if(!SameBatch(db,tx,batch))return new(CommitResult.Superseded);
            if(!batch.Shared.Prepared||batch.Shared.Gap||batch.Shared.Head!=batch.Shared.Cursor||
               !HasCheckpointCoverage(db,tx,scope.Shared,batch.Shared))return new(CommitResult.Ineligible);
        }
        var draft=PrepareFullProfile(observed,clock(),cancel);
        if(draft is null)return new(CommitResult.Ineligible);
        return PublishFullProfile(draft,batch,clock,cancel,stillCurrent,Commit);
    }

    private delegate CommitResult FullWriter(Batch batch,Prepared prepared,
        Action<SqliteConnection,SqliteTransaction> apply,Action<SqliteConnection,SqliteTransaction> finalize);
    private sealed record FullProfileDraft(FullProjectionCodec.Snapshot Snapshot,HeaderPartition Partition,
        Prepared Prepared,HeaderWriteResult Result,Dictionary<Guid,int> Unknown,DateTimeOffset At);

    // All materialization and source-independent validation stay outside
    // the SQLite writer transaction, including temporal boundary derivation.
    private static FullProfileDraft? PrepareFullProfile(FullProfileObservation observed,DateTimeOffset now,CancellationToken cancel)
    {
        var source=observed.Sources;var scope=source.Batch.Scope;
        FullProjectionCodec.Snapshot snapshot;
        HeaderPartition partition;DeadlineEdit[] deadlines;long? next;
        var unknown=observed.PendingUnknowns.ToDictionary(x=>x.Key,x=>x.Value);
        try
        {
            var rows=observed.Rows.ToArray();var header=observed.Header;
            var account=PendingInt(header,"malAccount");var connection=CGet(header,"malConnection");
            var connected=CGet(connection,"connected");var linked=CGet(connection,"malUserId");
            if(!HeaderScope(header,scope)||connected.ValueKind is not (JsonValueKind.True or JsonValueKind.False)||
               connected.GetBoolean()!=(account>0)||
               (account>0?linked.ValueKind!=JsonValueKind.Number||!linked.TryGetInt32(out int linkedId)||linkedId!=account:
                linked.ValueKind!=JsonValueKind.Null&&!(linked.ValueKind==JsonValueKind.Number&&linked.TryGetInt32(out int zero)&&zero==0))||
               CGet(header,"carouselRules").ValueKind!=JsonValueKind.Object||
               !new[]{"media","cards","collections","search","watch","history","finish","flags","mal","watchlist","resume","localWatchSummary"}
                  .All(CStrings(header,"coverage").Contains))
                throw new PlanCoverageException();
            CheckMalHeader(CGet(header,"mal"),account,cancel);
            snapshot=FullProjectionCodec.Prepare(scope,header,rows,now,cancel);
            using var final=JsonDocument.Parse(snapshot.HeaderJson);
            partition=PartitionHeader(final.RootElement);
            var byId=rows.ToDictionary(r=>RowId(r,"id"));
            string? RootType(Scope s,Guid id,bool current)=>s==scope&&byId.TryGetValue(id,out var row)?CText(row,"type"):null;
            PendingIdentity? Identity(Scope s,Guid id,bool current)
            {
                if(s!=scope||!byId.TryGetValue(id,out var row))return null;
                var type=CText(row,"type");return new(type=="Season"?RowId(row,"parent_series_id"):id,type);
            }
            CheckResume(CGet(header,"resume"),scope,true,RootType,cancel);
            var pending=CheckPending(scope,CGet(header,"pendingMal"),unknown,true,Identity,null,cancel);
            if(pending.Connected!=(account>0))throw new PlanCoverageException();
            // Derive exact per-root deadlines, including roots not currently
            // in a custom view. Same rules as full production materialization.
            var time=new Dictionary<Guid,long>();
            foreach(var def in CGet(CGet(header,"carouselRules"),"customCarousels").ValueKind==JsonValueKind.Array?
                CGet(CGet(header,"carouselRules"),"customCarousels").EnumerateArray().ToArray():Array.Empty<JsonElement>())
            {
                cancel.ThrowIfCancellationRequested();var key=CText(def,"key");
                if(!key.StartsWith("custom:",StringComparison.Ordinal)||!GuidN(key[7..])||!CTemporal(def))continue;
                foreach(var (id,row) in byId)
                {
                    cancel.ThrowIfCancellationRequested();
                    if(CText(row,"type") is not ("Movie" or "Series")||CText(row,"nativeType")=="Folder")continue;
                    if(CNextBoundary(def,row,now) is long due&&(!time.TryGetValue(id,out var old)||due<old))time[id]=due;
                }
            }
            deadlines=time.OrderBy(x=>x.Key).Select(x=>new DeadlineEdit(x.Key,x.Value)).ToArray();
            next=deadlines.Length==0?null:deadlines.Min(x=>x.DueMs);
            var headerDue=CGet(final.RootElement,"carouselNextCheck");
            if(next.HasValue?(headerDue.ValueKind!=JsonValueKind.Number||!headerDue.TryGetInt64(out long ms)||ms!=next.Value):
                headerDue.ValueKind!=JsonValueKind.Undefined)throw new PlanCoverageException();
            if(snapshot.CarouselViews is null)throw new PlanCoverageException();
        }
        catch(PlanCoverageException){cancel.ThrowIfCancellationRequested();return null;}
        catch(Exception ex) when(ex is InvalidDataException or JsonException or ArgumentException or InvalidOperationException)
        {cancel.ThrowIfCancellationRequested();return null;}

        var checkpoints=FullCheckpoints(source);
        var prepared=new Prepared([new(DeltaKind.Reset,scope.Profile)],checkpoints,source.Fingerprints,
            source.Dependencies,new(true,deadlines));
        var result=new HeaderWriteResult(snapshot.Revision,snapshot.HeaderJson,snapshot.Entries.Count,next,partition.Mal.Count);
        return new(snapshot,partition,prepared,result,unknown,now);
    }

    private static void CheckFullClock(FullProfileDraft draft,Func<DateTimeOffset> clock,
        CancellationToken cancel,Func<bool>? stillCurrent)
    {
        CheckFullObservation(stillCurrent,cancel);var at=clock();
        if(at<draft.At||(draft.Result.NextCheck is long due&&due<=at.ToUnixTimeMilliseconds()))
            throw new InvalidDataException("Full projection crossed temporal boundary");
    }
    private static ProjectionCommit PublishFullProfile(FullProfileDraft draft,Batch batch,Func<DateTimeOffset> clock,
        CancellationToken cancel,Func<bool>? stillCurrent,FullWriter write)
    {
        var scope=batch.Scope;var snapshot=draft.Snapshot;var partition=draft.Partition;
        var prepared=draft.Prepared;var result=draft.Result;var unknown=draft.Unknown;
        var checkpoints=prepared.Checkpoints.ToArray();
        void CheckClock()=>CheckFullClock(draft,clock,cancel,stillCurrent);
        CommitResult status;
        try
        {
        status=write(batch,prepared,(db,tx)=>{
            CheckClock();
            // Replace derived partitions of THIS scope only. Authoritative
            // source_records/source_migrations and other profiles are untouched.
            ClearFullIndices(db,tx,scope);
            foreach(var table in new[]{"profile_relations","profile_items","profile_carousel_views","profile_libraries","profile_mal_entries"})
                Run(db,tx,"DELETE FROM "+table+" WHERE server=$s AND profile=$p",Args(scope));
            Run(db,tx,"INSERT INTO profiles(server,profile,revision,header_json,row_count) VALUES($s,$p,$r,$h,$count) ON CONFLICT(server,profile) DO UPDATE SET revision=excluded.revision,header_json=excluded.header_json,row_count=excluded.row_count",
                Args(scope,("$r",result.Revision),("$h",partition.Core),("$count",result.Count)));
            foreach(var (id,library) in partition.Libraries)
            {
                cancel.ThrowIfCancellationRequested();var args=Args(scope,("$id",id),("$hash",library.Hash));
                Run(db,tx,"INSERT INTO shared_libraries(server,library,content_hash,json) VALUES($s,$id,$hash,$json) ON CONFLICT DO NOTHING",
                    [..args,("$json",library.Common)]);
                using(var c=Command(db,tx,"SELECT json FROM shared_libraries WHERE server=$s AND library=$id AND content_hash=$hash",args))
                    if(c.ExecuteScalar() is not string saved||saved!=library.Common)throw new InvalidDataException("Shared library corruption");
                Run(db,tx,"INSERT INTO profile_libraries(server,profile,library,ordinal,shared_hash,personal_json) VALUES($s,$p,$id,$ordinal,$hash,$json)",
                    [..args,("$ordinal",library.Ordinal),("$json",library.Personal)]);
            }
            InsertFullRows(db,tx,scope,snapshot,cancel);
            foreach(var (id,entry) in partition.Mal)
            {
                cancel.ThrowIfCancellationRequested();
                Run(db,tx,"INSERT INTO profile_mal_entries(server,profile,mal_id,entry_json,version_json) VALUES($s,$p,$id,$entry,$version)",
                    Args(scope,("$id",id),("$entry",entry.Entry),("$version",entry.Version)));
            }
            foreach(var (key,value) in snapshot.CarouselViews!)
            {
                cancel.ThrowIfCancellationRequested();
                Run(db,tx,"INSERT INTO profile_carousel_views(server,profile,view_key,members_json) VALUES($s,$p,$key,$json)",
                    Args(scope,("$key",key),("$json",value)));
            }
            if(RevisionFromHashes(db,tx,scope,result.FullHeader,result.Count,cancel)!=result.Revision)
                throw new InvalidDataException("Full revision mismatch");
        },(db,tx)=>{
            CheckClock();SealProjection(db,tx,batch,result,checkpoints,unknown);CheckClock();
        });
        }
        catch(FullObservationSupersededException){return new(CommitResult.Superseded);}
        return new(status,status==CommitResult.Committed?result:null);
    }


    // Bounded experimental coordinator. A full reset doesn't replay the
    // pending journal: every source must be observed again. Capture all
    // scope states in ONE read transaction even when the shared scope has a
    // gap (ordinary incremental Capture intentionally refuses that case).
    internal const int FullServerProfileLimit=64;
    internal const long FullServerBytesLimit=2*FullProjectionCodec.MaxSnapshotBytes;
    // The durable registry is a conservative lower bound on host coverage.
    // Never silently omit an active registered profile. Only an explicit
    // trusted native registry reconciliation may retire a historical identity.
    private static bool FullServerRegistryMatches(SqliteConnection db,SqliteTransaction tx,
        Guid server,IEnumerable<Guid> profiles,CancellationToken cancel)
    {
        var expected=profiles.Select(p=>p.ToString("N")).ToHashSet(StringComparer.Ordinal);
        using var c=Command(db,tx,"SELECT e.scope FROM united_engine_state e WHERE e.server=$s AND e.scope<>$p AND NOT EXISTS (SELECT 1 FROM united_retired_scope r WHERE r.server=e.server AND r.scope=e.scope)",Args(new Scope(server,Guid.Empty)));
        using var r=c.ExecuteReader();
        while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(!expected.Remove(r.GetString(0)))return false;
        }
        return expected.Count==0;
    }

    internal FullServerBatch? CaptureFullServer(Guid server,IReadOnlyCollection<Guid> profiles,
        CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        return CaptureFullServer(db,tx,server,profiles,cancel);
    }

    private static FullServerBatch? CaptureFullServer(SqliteConnection db,SqliteTransaction tx,Guid server,
        IReadOnlyCollection<Guid> profiles,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(server==Guid.Empty||profiles.Count is <1 or >FullServerProfileLimit||
           profiles.Any(p=>p==Guid.Empty)||profiles.Distinct().Count()!=profiles.Count)return null;
        var sharedScope=new Scope(server,Guid.Empty);
        // Unknown scopes are refused rather than registered by this reader.
        bool Registered(Scope scope)
        {
            using var c=Command(db,tx,"SELECT 1 FROM united_engine_state WHERE server=$s AND scope=$p",Args(scope));
            return c.ExecuteScalar() is not null;
        }
        if(!Registered(sharedScope)||!FullServerRegistryMatches(db,tx,server,profiles,cancel))return null;
        var shared=Read(db,tx,sharedScope);
        var batches=new List<Batch>();
        foreach(var profile in profiles.Order())
        {
            cancel.ThrowIfCancellationRequested();var scope=new Scope(server,profile);
            if(!Registered(scope))return null;
            batches.Add(new(scope,Read(db,tx,scope),shared,Array.Empty<JournalEntry>(),true));
        }
        return new(new(sharedScope,shared,shared,Array.Empty<JournalEntry>(),true),batches.AsReadOnly());
    }

    // Only a trusted host with authoritative domain coverage may call this
    // writer. No conversion from preparation receipts or staged maps exists.
    // The guard must also attest the unchanged user registry. All shared and
    // private checkpoints, rows, dependencies, deadlines and read anchors
    // become visible together, or none do. Ordinary single-scope APIs remain.
    internal CommitResult ReconcileFullServer(FullServerObservation observation,Func<DateTimeOffset> clock,
        Func<bool> stillCurrent,CancellationToken cancel=default)
        =>ReconcileFullServerCore(observation,clock,stillCurrent,cancel,null);

    // Host-facing staged path: a matching baseline is NOT source authority.
    // The independently produced observations and a durable gate permitting
    // publication are both required. Current preparation manifests deny it.
    internal CommitResult ReconcilePreparedServer(PreparedPublicationBaseline baseline,FullServerObservation observation,
        Func<DateTimeOffset> clock,Func<bool> stillCurrent,CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(clock);ArgumentNullException.ThrowIfNull(stillCurrent);
        cancel.ThrowIfCancellationRequested();
        if(baseline is null||observation is null||!ReferenceEquals(baseline.Batch,observation.Batch)||
           !ReceiptHash(baseline.ManifestFingerprint))return CommitResult.Ineligible;
        var server=baseline.Batch.Shared.Scope.Server;
        var profiles=baseline.Batch.Profiles.Select(x=>x.Scope.Profile).ToArray();
        return ReconcileFullServerCore(observation,clock,stillCurrent,cancel,(db,tx)=>
            CheckPreparedPublicationGate(baseline,InspectCheckpointPublication(db,tx,server,profiles,cancel)));
    }

    private CommitResult ReconcileFullServerCore(FullServerObservation observation,Func<DateTimeOffset> clock,
        Func<bool> stillCurrent,CancellationToken cancel,
        Func<SqliteConnection,SqliteTransaction,CommitResult?>? publicationPrecondition)
    {
        ArgumentNullException.ThrowIfNull(clock);ArgumentNullException.ThrowIfNull(stillCurrent);
        cancel.ThrowIfCancellationRequested();
        var captured=observation.Batch;var shared=captured.Shared;
        if(!shared.Scope.IsShared||shared.Scope.Server==Guid.Empty||shared.Base!=shared.Shared||
           !ReferenceEquals(observation.Shared.Batch,shared)||!ValidFullSources(observation.Shared)||
           captured.Profiles.Count is <1 or >FullServerProfileLimit||observation.Profiles.Count!=captured.Profiles.Count||
           captured.Profiles.Any(b=>b.Scope.IsShared||b.Scope.Server!=shared.Scope.Server||b.Shared!=shared.Base||!b.Reconcile)||
           captured.Profiles.Select(b=>b.Scope.Profile).Distinct().Count()!=captured.Profiles.Count)
            return CommitResult.Ineligible;
        var inputs=observation.Profiles.ToArray();
        if(inputs.Select(p=>p.Sources.Batch.Scope.Profile).Distinct().Count()!=inputs.Length||
           inputs.Any(p=>!ValidFullSources(p.Sources)||!captured.Profiles.Any(b=>ReferenceEquals(b,p.Sources.Batch))))
            return CommitResult.Ineligible;
        bool RegistryMatches(SqliteConnection db,SqliteTransaction tx)=>FullServerRegistryMatches(db,tx,shared.Scope.Server,
            captured.Profiles.Select(b=>b.Scope.Profile),cancel);
        bool Matches(SqliteConnection db,SqliteTransaction tx)=>RegistryMatches(db,tx)&&SameBatch(db,tx,shared)&&captured.Profiles.All(b=>SameBatch(db,tx,b));
        try
        {
            CheckFullObservation(stillCurrent,cancel);
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!Matches(db,tx))return CommitResult.Superseded;
                if(publicationPrecondition?.Invoke(db,tx) is CommitResult refused)return refused;
            }
            var at=clock();long bytes=0;
            var drafts=new List<(Batch Batch,FullProfileDraft Draft)>();
            foreach(var input in inputs.OrderBy(p=>p.Sources.Batch.Scope.Profile))
            {
                CheckFullObservation(stillCurrent,cancel);
                var draft=PrepareFullProfile(input,at,cancel);
                if(draft is null)return CommitResult.Ineligible;
                bytes=checked(bytes+draft.Snapshot.WireBytes);
                if(bytes>FullServerBytesLimit)return CommitResult.Ineligible;
                drafts.Add((input.Sources.Batch,draft));
            }
            CheckFullObservation(stillCurrent,cancel);
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:false))
            {
                if(!Matches(db,tx))return CommitResult.Superseded;
                if(publicationPrecondition?.Invoke(db,tx) is CommitResult refused)return refused;
                CheckFullObservation(stillCurrent,cancel);
                var prepared=new Prepared([new(DeltaKind.Reset,shared.Scope.Server)],FullCheckpoints(observation.Shared),
                    observation.Shared.Fingerprints,observation.Shared.Dependencies);
                CommitResult Write(Batch b,Prepared p,Action<SqliteConnection,SqliteTransaction> apply,Action<SqliteConnection,SqliteTransaction> finalize)
                    =>CommitTransaction(db,tx,b,p,apply,finalize,null,out _);
                var status=Write(shared,prepared,(d,t)=>{
                    CheckFullObservation(stillCurrent,cancel);ClearFullIndices(d,t,shared.Scope);
                },(d,t)=>CheckFullObservation(stillCurrent,cancel));
                if(status!=CommitResult.Committed)return status;
                var newShared=Read(db,tx,shared.Scope);
                foreach(var (batch,draft) in drafts)
                {
                    // Rebind ONLY the just-published shared generation. The
                    // original private base and all old shared bases were
                    // compared before any writes in this transaction.
                    var result=PublishFullProfile(draft,batch with {Shared=newShared},clock,cancel,stillCurrent,Write);
                    if(result.Status!=CommitResult.Committed)return result.Status;
                }
                // A deadline of an earlier profile may expire while writing
                // a later profile. Recheck ALL clocks before commit.
                foreach(var (_,draft) in drafts)CheckFullClock(draft,clock,cancel,stillCurrent);
                CheckFullObservation(stillCurrent,cancel);
                if(!RegistryMatches(db,tx))return CommitResult.Superseded;
                tx.Commit();return CommitResult.Committed;
            }
        }
        catch(FullObservationSupersededException){return CommitResult.Superseded;}
    }
}
