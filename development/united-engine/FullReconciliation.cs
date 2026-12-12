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
        var now=clock();FullProjectionCodec.Snapshot snapshot;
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
        catch(PlanCoverageException){cancel.ThrowIfCancellationRequested();return new(CommitResult.Ineligible);}
        catch(Exception ex) when(ex is InvalidDataException or JsonException or ArgumentException or InvalidOperationException)
        {cancel.ThrowIfCancellationRequested();return new(CommitResult.Ineligible);}

        var checkpoints=FullCheckpoints(source);
        var prepared=new Prepared([new(DeltaKind.Reset,scope.Profile)],checkpoints,source.Fingerprints,
            source.Dependencies,new(true,deadlines));
        var result=new HeaderWriteResult(snapshot.Revision,snapshot.HeaderJson,snapshot.Entries.Count,next,partition.Mal.Count);
        void CheckClock()
        {
            CheckFullObservation(stillCurrent,cancel);var at=clock();
            if(at<now||(next is long due&&due<=at.ToUnixTimeMilliseconds()))
                throw new InvalidDataException("Full projection crossed temporal boundary");
        }
        CommitResult status;
        try
        {
        status=Commit(batch,prepared,(db,tx)=>{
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
}
