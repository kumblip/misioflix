using Microsoft.Data.Sqlite;

namespace MisioFlix.United.Development;

internal enum Domain { Metadata=1, NativeUser=2, History=3, Watchlist=4, Mal=5, Language=6, Carousel=7, Preferences=8, Access=9 }
internal enum EventKind { Upsert=1, Remove=2, Invalidate=3 }
internal enum GapReason { Initial=1, Restart=2, Overflow=3, Unknown=4, EventConflict=5, ProjectionReset=6 }
internal enum DeltaKind { Upsert=1, Remove=2, View=3, Reset=4 }
internal enum AppendResult { Added, Duplicate, Gap }
internal enum CommitResult { Committed, Superseded, Ineligible }
internal readonly record struct Scope(Guid Server, Guid Profile)
{
    internal bool IsShared => Profile==Guid.Empty;
    internal Scope Shared => new(Server, Guid.Empty);
    internal string S => Server.ToString("N");
    internal string P => Profile.ToString("N");
}
internal sealed record Change(Guid EventId, Domain Domain, EventKind Kind, Guid Root, Guid Source=default)
{
    // Existing own-source callers may use root as their source identity.
    internal Guid SourceId => Source==Guid.Empty?Root:Source;
}
internal sealed record JournalEntry(long Sequence, Change Change);
internal sealed record State(long Generation,long Serial,long Head,long Cursor,bool Gap,int GapReason,bool Prepared,long SharedGeneration);
internal sealed record Batch(Scope Scope,State Base,State Shared,IReadOnlyList<JournalEntry> Entries,bool Reconcile);
internal sealed record Delta(DeltaKind Kind,Guid Id);
internal sealed record Checkpoint(Domain Domain,string Fingerprint);
internal sealed record FingerprintEdit(Domain Domain,Guid Source,Guid Root,string? Fingerprint);
internal enum DependencyKind { Family=1, Source=2, Mal=3, View=4 }
internal sealed record DependencyEdit(DependencyKind Kind,Guid Source,Guid Dependent,bool Remove);
internal sealed record Prepared(IReadOnlyList<Delta> Delta,IReadOnlyList<Checkpoint> Checkpoints,
    IReadOnlyList<FingerprintEdit>? Fingerprints=null,IReadOnlyList<DependencyEdit>? Dependencies=null,TemporalUpdate? Temporal=null);

/// <summary>Experimental durable coordination only; no Jellyfin callbacks, authorization or reader.</summary>
internal sealed partial class EngineStore
{
    internal const int PublicationIndexLimit=100_000;
    internal const int SharedFullPublicationIndexLimit=250_000;
    internal static int IndexLimit(Batch batch)=>batch.Reconcile&&batch.Scope.IsShared?SharedFullPublicationIndexLimit:PublicationIndexLimit;
    private readonly string _connectionString;
    private readonly int _pendingLimit;
    internal EngineStore(string databasePath,int pendingLimit=4096)
    {
        if(pendingLimit<1 || pendingLimit>100_000) throw new ArgumentOutOfRangeException(nameof(pendingLimit));
        _pendingLimit=pendingLimit;
        _connectionString=new SqliteConnectionStringBuilder { DataSource=Path.GetFullPath(databasePath), Mode=SqliteOpenMode.ReadWriteCreate, Pooling=false, ForeignKeys=true, DefaultTimeout=10 }.ToString();
    }
    private SqliteConnection Open()
    {
        var db=new SqliteConnection(_connectionString);
        try { db.Open(); using var cmd=db.CreateCommand(); cmd.CommandText="PRAGMA synchronous=FULL";cmd.ExecuteNonQuery();return db; }
        catch {db.Dispose();throw;}
    }
    private static SqliteCommand Command(SqliteConnection db,SqliteTransaction? tx,string sql,params (string Name,object Value)[] parameters)
    {
        var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText=sql;
        foreach(var (name,value) in parameters)cmd.Parameters.AddWithValue(name,value);
        return cmd;
    }
    private static int Run(SqliteConnection db,SqliteTransaction tx,string sql,params (string,object)[] parameters)
    {using var cmd=Command(db,tx,sql,parameters);return cmd.ExecuteNonQuery();}
    // Reuse the same prepared commands in the same writer transaction.
    // No intermediate commits, schema changes or changed conflict semantics.
    private static void WriteSourceIndices(SqliteConnection db,SqliteTransaction tx,Scope scope,
        FingerprintEdit[] fingerprints,DependencyEdit[] dependencies)
    {
        SqliteCommand? putFingerprint=null,deleteFingerprint=null,putDependency=null,deleteDependency=null;
        try
        {
            foreach(var f in fingerprints)
            {
                if(f.Fingerprint is null)
                {
                    deleteFingerprint??=Command(db,tx,EngineSql.DeleteFingerprint,Args(scope,("$domain",0),("$id","")));
                    deleteFingerprint.Parameters["$domain"].Value=(int)f.Domain;
                    deleteFingerprint.Parameters["$id"].Value=f.Source.ToString("N");
                    deleteFingerprint.ExecuteNonQuery();
                }
                else
                {
                    putFingerprint??=Command(db,tx,EngineSql.PutFingerprint,Args(scope,("$domain",0),("$id",""),("$root",""),("$hash","")));
                    putFingerprint.Parameters["$domain"].Value=(int)f.Domain;
                    putFingerprint.Parameters["$id"].Value=f.Source.ToString("N");
                    putFingerprint.Parameters["$root"].Value=f.Root.ToString("N");
                    putFingerprint.Parameters["$hash"].Value=f.Fingerprint.ToLowerInvariant();
                    putFingerprint.ExecuteNonQuery();
                }
            }
            foreach(var d in dependencies)
            {
                var cmd=d.Remove
                    ?(deleteDependency??=Command(db,tx,EngineSql.DeleteDependency,Args(scope,("$kind",0),("$id",""),("$target",""))))
                    :(putDependency??=Command(db,tx,EngineSql.PutDependency,Args(scope,("$kind",0),("$id",""),("$target",""))));
                cmd.Parameters["$kind"].Value=(int)d.Kind;
                cmd.Parameters["$id"].Value=d.Source.ToString("N");
                cmd.Parameters["$target"].Value=d.Dependent.ToString("N");
                cmd.ExecuteNonQuery();
            }
        }
        finally
        {
            putFingerprint?.Dispose();deleteFingerprint?.Dispose();putDependency?.Dispose();deleteDependency?.Dispose();
        }
    }
    private static void Validate(Scope scope) {if(scope.Server==Guid.Empty)throw new ArgumentException("Empty server");}
    private static (string,object)[] Args(Scope scope,params (string,object)[] rest)=>[("$s",scope.S),("$p",scope.P),..rest];
    internal void Initialize()
    {
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);
        // An existing version marker with missing tables is damage, not an empty database.
        // Never silently recreate a lost journal/checkpoint table and call it current.
        const string names="'united_engine_schema','united_engine_state','united_change_log','united_source_checkpoint','united_source_fingerprint','united_dependency','united_revision_log','united_temporal_coverage','united_temporal_due','united_shared_receipt'";
        using var count=Command(db,tx,"SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ("+names+")");
        long tables=Convert.ToInt64(count.ExecuteScalar());
        if(tables!=0)
        {
            if(tables!=10)throw new InvalidOperationException("Incomplete engine schema; restore or repair explicitly");
            using var check=Command(db,tx,"SELECT version FROM united_engine_schema WHERE id=1");
            if(Convert.ToInt64(check.ExecuteScalar())!=4)throw new InvalidOperationException("Unknown engine schema");
        }
        Run(db,tx,EngineSql.Schema);tx.Commit(); // PRAGMA user_version deliberately untouched
    }
    private static void Ensure(SqliteConnection db,SqliteTransaction tx,Scope scope)
    {
        Run(db,tx,EngineSql.Ensure,Args(scope.Shared));
        if(!scope.IsShared)
        {
            Run(db,tx,EngineSql.Ensure,Args(scope));
            // A new event or explicit registration for a retired identity is
            // conservative evidence it may be active again. Never reuse its seal.
            if(Run(db,tx,"DELETE FROM united_retired_scope WHERE server=$s AND scope=$p",Args(scope))!=0)
                Run(db,tx,EngineSql.Invalidate,Args(scope));
        }
    }
    private static bool RetiredScope(SqliteConnection db,SqliteTransaction tx,Scope scope)
    {
        if(scope.IsShared)return false;
        using var c=Command(db,tx,"SELECT 1 FROM united_retired_scope WHERE server=$s AND scope=$p",Args(scope));
        return c.ExecuteScalar() is not null;
    }

    // Only the trusted host may supply the entire current native user set.
    // Preserve identity, serial, history and v1 projection: retiring a scope
    // invalidates its v2 state but is not a request to delete user data.
    internal bool SynchronizeFullServerRegistry(Guid server,IReadOnlyCollection<Guid> profiles,
        Func<bool> stillCurrent,CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(stillCurrent);
        cancel.ThrowIfCancellationRequested();
        var active=profiles.ToHashSet();
        if(server==Guid.Empty||active.Count is <1 or >4096||active.Count!=profiles.Count||active.Contains(Guid.Empty)||!stillCurrent())return false;
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);
        if(!stillCurrent())return false;
        var shared=new Scope(server,Guid.Empty);
        var known=new List<Guid>();
        using(var c=Command(db,tx,"SELECT scope FROM united_engine_state WHERE server=$s AND scope<>$p",Args(shared)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(known.Count>=16384||!Guid.TryParseExact(r.GetString(0),"N",out var id)||id==Guid.Empty)return false;
            known.Add(id);
        }
        foreach(var id in active)
        {
            cancel.ThrowIfCancellationRequested();
            Ensure(db,tx,new(server,id));
        }
        foreach(var id in known.Where(id=>!active.Contains(id)))
        {
            cancel.ThrowIfCancellationRequested();
            var scope=new Scope(server,id);
            if(Run(db,tx,"INSERT INTO united_retired_scope(server,scope) VALUES($s,$p) ON CONFLICT DO NOTHING",Args(scope))==0)continue;
            Run(db,tx,EngineSql.Invalidate,Args(scope));
            foreach(var sql in new[]{EngineSql.ClearCheckpoints,EngineSql.ClearFingerprints,EngineSql.ClearDependencies})
                Run(db,tx,sql,Args(scope));
            ClearTemporalCoverage(db,tx,scope);
            Run(db,tx,"DELETE FROM united_temporal_due WHERE server=$s AND scope=$p",Args(scope));
        }
        cancel.ThrowIfCancellationRequested();
        if(!stillCurrent()||!FullServerRegistryMatches(db,tx,server,active,cancel))return false;
        tx.Commit();return true;
    }
    private static State Read(SqliteConnection db,SqliteTransaction tx,Scope scope)
    {
        using var cmd=Command(db,tx,EngineSql.State,Args(scope));using var r=cmd.ExecuteReader();
        if(!r.Read())throw new InvalidOperationException("Unknown scope; register first");
        return new(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4)!=0,r.GetInt32(5),r.GetInt64(6)!=0,r.GetInt64(7));
    }
    internal void Register(Scope scope)
    {Validate(scope);using var db=Open();using var tx=db.BeginTransaction(deferred:false);Ensure(db,tx,scope);tx.Commit();}
    internal State GetState(Scope scope)
    {Validate(scope);using var db=Open();using var tx=db.BeginTransaction(deferred:true);return Read(db,tx,scope);}
    private static void MarkGap(SqliteConnection db,SqliteTransaction tx,Scope scope,GapReason reason)
    {Run(db,tx,EngineSql.Gap,Args(scope,("$reason",(int)reason)));}
    internal void MarkGap(Scope scope,GapReason reason)
    {
        Validate(scope);if(!Enum.IsDefined(reason))throw new ArgumentException("Invalid reason");
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);Ensure(db,tx,scope);MarkGap(db,tx,scope,reason);tx.Commit();
    }
    // Called at adapter startup BEFORE any readers or processing are enabled. All profiles
    // and shared state lose continuity atomically. New profiles already start with a gap.
    // If this operation fails, the host must remain unavailable; do not swallow the exception.
    internal int MarkServerRestart(Guid server)
    {
        var scope=new Scope(server,Guid.Empty);Validate(scope);
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);Ensure(db,tx,scope);
        var affected=Run(db,tx,EngineSql.RestartServer,("$s",scope.S));tx.Commit();return affected;
    }
    // Unknown scope/source coverage can affect private data even if shared content is unchanged.
    // Invalidate all known scopes atomically rather than only the shared generation.
    internal int MarkServerGap(Guid server,GapReason reason)
    {
        var scope=new Scope(server,Guid.Empty);Validate(scope);
        if(!Enum.IsDefined(reason))throw new ArgumentException("Invalid reason");
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);Ensure(db,tx,scope);
        int affected=Run(db,tx,EngineSql.ServerGap,("$s",scope.S),("$reason",(int)reason));tx.Commit();return affected;
    }
    private static bool HasCheckpointCoverage(SqliteConnection db,SqliteTransaction tx,Scope scope,State state)
    {
        using var cmd=Command(db,tx,EngineSql.CheckpointCoverage,Args(scope,("$cursor",state.Cursor)));
        return Convert.ToInt64(cmd.ExecuteScalar())==Enum.GetValues<Domain>().Length;
    }
    // Capture is a read transaction. After closing it, mark damage only if the observed
    // serial is still current; a concurrent successful reconciliation must not be invalidated.
    private void MarkObservedGap(Scope scope,State observed,GapReason reason)
    {
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);
        Run(db,tx,EngineSql.GapIfSerial,Args(scope,("$serial",observed.Serial),("$reason",(int)reason)));tx.Commit();
    }
    // Own-source writer must use the supplied transaction; no external effects. On overflow the
    // source mutation is retained atomically with the durable gap, not silently discarded.
    internal AppendResult Append(Scope scope,Change change,Action<SqliteConnection,SqliteTransaction>? writeOwnSource=null)
    {
        Validate(scope);if(change.EventId==Guid.Empty||change.Root==Guid.Empty||!Enum.IsDefined(change.Domain)||!Enum.IsDefined(change.Kind))throw new ArgumentException("Invalid event; use MarkGap for unknown coverage");
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);Ensure(db,tx,scope);
        bool duplicate=false,conflict=false;
        using(var cmd=Command(db,tx,EngineSql.Existing,Args(scope,("$id",change.EventId.ToString("N")))))
        using(var r=cmd.ExecuteReader())if(r.Read())
        {duplicate=r.GetInt32(0)==(int)change.Domain&&r.GetInt32(1)==(int)change.Kind&&r.GetString(2)==change.Root.ToString("N")&&r.GetString(3)==change.SourceId.ToString("N");conflict=!duplicate;}
        if(duplicate){tx.Commit();return AppendResult.Duplicate;}
        var state=Read(db,tx,scope);
        if(conflict||state.Head-state.Cursor>=_pendingLimit)
        {
            if(!conflict)writeOwnSource?.Invoke(db,tx);
            var reason=conflict?GapReason.EventConflict:GapReason.Overflow;
            // Lost shared notifications may affect all profiles, even if a later shared
            // reconciliation finds no difference in the shared projection.
            if(scope.IsShared)Run(db,tx,EngineSql.ServerGap,("$s",scope.S),("$reason",(int)reason));
            else MarkGap(db,tx,scope,reason);
            tx.Commit();return AppendResult.Gap;
        }
        writeOwnSource?.Invoke(db,tx);
        Run(db,tx,EngineSql.Append,Args(scope,("$seq",checked(state.Head+1)),("$id",change.EventId.ToString("N")),("$domain",(int)change.Domain),("$kind",(int)change.Kind),("$root",change.Root.ToString("N")),("$source",change.SourceId.ToString("N"))));
        Run(db,tx,EngineSql.AdvanceHead,Args(scope));tx.Commit();return AppendResult.Added;
    }
    // Mark an existing projection invalid without touching source_records or the old projection.
    // Deletion of materialized rows, if needed, belongs in the trusted producer transaction.
    internal void InvalidateProjection(Scope scope)
    {
        Validate(scope);using var db=Open();using var tx=db.BeginTransaction(deferred:false);Ensure(db,tx,scope);
        Run(db,tx,EngineSql.Invalidate,Args(scope));
        foreach(var sql in new[]{EngineSql.ClearCheckpoints,EngineSql.ClearFingerprints,EngineSql.ClearDependencies})Run(db,tx,sql,Args(scope));
        ClearTemporalCoverage(db,tx,scope);
        Run(db,tx,"DELETE FROM united_temporal_due WHERE server=$s AND scope=$p",Args(scope));
        tx.Commit();
    }
    // Capture all pending events, bounded by the queue limit. Heavy calculation happens outside transaction.
    // Reconcile is an explicit producer request; its source completeness is not proven by this store.
    internal Batch? Capture(Scope scope,bool reconcile=false)
    {
        Validate(scope);using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        if(RetiredScope(db,tx,scope))return null;
        var state=Read(db,tx,scope);var shared=scope.IsShared?state:Read(db,tx,scope.Shared);
        if(!scope.IsShared && (!shared.Prepared||shared.Gap||shared.Head!=shared.Cursor))return null;
        if(!scope.IsShared && !HasCheckpointCoverage(db,tx,scope.Shared,shared))
        {tx.Commit();MarkObservedGap(scope.Shared,shared,GapReason.Unknown);return null;}
        if(!reconcile && (!state.Prepared||state.Gap||(!scope.IsShared&&state.SharedGeneration!=shared.Generation)))return null;
        if(!reconcile && !HasCheckpointCoverage(db,tx,scope,state))
        {tx.Commit();MarkObservedGap(scope,state,GapReason.Unknown);return null;}
        if(!reconcile && state.Head==state.Cursor)return null;
        if(state.Head-state.Cursor>_pendingLimit&&!reconcile)
        {tx.Commit();MarkObservedGap(scope,state,GapReason.Overflow);return null;}
        var entries=new List<JournalEntry>();
        using(var cmd=Command(db,tx,EngineSql.Pending,Args(scope,("$cursor",state.Cursor),("$limit",_pendingLimit))))
        using(var r=cmd.ExecuteReader())while(r.Read())entries.Add(new(r.GetInt64(0),new(Guid.ParseExact(r.GetString(1),"N"),(Domain)r.GetInt32(2),(EventKind)r.GetInt32(3),Guid.ParseExact(r.GetString(4),"N"),Guid.ParseExact(r.GetString(5),"N"))));
        if(entries.Count!=state.Head-state.Cursor || entries.Where((e,i)=>e.Sequence!=state.Cursor+i+1).Any())
        {if(!reconcile){tx.Commit();MarkObservedGap(scope,state,GapReason.Unknown);return null;}}
        return new(scope,state,shared,entries.AsReadOnly(),reconcile);
    }
    // Trusted internal producer callback: SQLite writes ONLY, on this transaction; no commit/rollback,
    // network, MAL writes or side effects. Integration must bind a typed projection writer in gate C.
    // Completeness and delta equality are producer obligations, not an authorization grant.
    internal CommitResult Commit(Batch batch,Prepared prepared,Action<SqliteConnection,SqliteTransaction> apply,Action<SqliteConnection,SqliteTransaction>? finalize=null)
        => CommitCore(batch,prepared,apply,finalize,null);
    private CommitResult CommitCore(Batch batch,Prepared prepared,Action<SqliteConnection,SqliteTransaction> apply,
        Action<SqliteConnection,SqliteTransaction>? finalize,IncrementalPlan? sharedPlan)
    {
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);
        var status=CommitTransaction(db,tx,batch,prepared,apply,finalize,sharedPlan,out var persist);
        if(persist)tx.Commit();
        return status;
    }
    // A caller owning a larger atomic reconciliation can use the same
    // writer without an intermediate SQLite commit. On any non-Committed
    // result that caller must roll back the ENTIRE transaction.
    private CommitResult CommitTransaction(SqliteConnection db,SqliteTransaction tx,Batch batch,Prepared prepared,
        Action<SqliteConnection,SqliteTransaction> apply,Action<SqliteConnection,SqliteTransaction>? finalize,
        IncrementalPlan? sharedPlan,out bool persist)
    {
        persist=false;
        Validate(batch.Scope);ArgumentNullException.ThrowIfNull(apply);
        var deltas=prepared.Delta.ToArray();var checkpoints=prepared.Checkpoints.ToArray();
        var fingerprints=prepared.Fingerprints?.ToArray()??[];var dependencies=prepared.Dependencies?.ToArray()??[];
        var temporal=prepared.Temporal is { } t?new TemporalUpdate(t.Complete,t.Edits.ToArray()):null;
        if(temporal is not null&&(batch.Scope.IsShared||temporal.Complete!=batch.Reconcile||temporal.Edits.Count>(temporal.Complete?100_000:PlanFamilyLimit)||temporal.Edits.Any(e=>e.Root==Guid.Empty||e.DueMs is long ms&&(ms< -62135596800000L||ms>253402300799999L))||temporal.Edits.Select(e=>e.Root).Distinct().Count()!=temporal.Edits.Count))throw new ArgumentException("Invalid temporal update");
        static bool Hash(string h)=>h.Length==64&&h.All(Uri.IsHexDigit);
        if(deltas.Length>4096||deltas.Any(d=>!Enum.IsDefined(d.Kind)||d.Id==Guid.Empty)||deltas.Distinct().Count()!=deltas.Length||
           checkpoints.Any(c=>!Enum.IsDefined(c.Domain)||!Hash(c.Fingerprint))||checkpoints.Select(c=>c.Domain).Distinct().Count()!=checkpoints.Length||
           fingerprints.Length>IndexLimit(batch)||fingerprints.Any(f=>!Enum.IsDefined(f.Domain)||f.Source==Guid.Empty||f.Root==Guid.Empty||(f.Fingerprint!=null&&!Hash(f.Fingerprint)))||fingerprints.Select(f=>(f.Domain,f.Source)).Distinct().Count()!=fingerprints.Length||
           dependencies.Length>IndexLimit(batch)||dependencies.Any(d=>!Enum.IsDefined(d.Kind)||d.Source==Guid.Empty||d.Dependent==Guid.Empty)||dependencies.Select(d=>(d.Kind,d.Source,d.Dependent)).Distinct().Count()!=dependencies.Length||
           (deltas.Any(d=>d.Kind==DeltaKind.Reset)&&(!batch.Reconcile||deltas.Length!=1)))
            throw new ArgumentException("Invalid prepared metadata");
        if(RetiredScope(db,tx,batch.Scope))return CommitResult.Ineligible;
        var current=Read(db,tx,batch.Scope);var shared=batch.Scope.IsShared?current:Read(db,tx,batch.Scope.Shared);
        if(current!=batch.Base||shared!=batch.Shared)return CommitResult.Superseded;
        if(!batch.Scope.IsShared&&(!shared.Prepared||shared.Gap||shared.Head!=shared.Cursor))return CommitResult.Ineligible;
        if(!batch.Scope.IsShared&&!HasCheckpointCoverage(db,tx,batch.Scope.Shared,shared))
        {MarkGap(db,tx,batch.Scope.Shared,GapReason.Unknown);persist=true;return CommitResult.Ineligible;}
        bool rebase=sharedPlan is not null;
        if(rebase)
        {
            if(!ReferenceEquals(sharedPlan!.Batch,batch)||batch.Scope.IsShared||batch.Reconcile||
               current.SharedGeneration>=shared.Generation||
               !ValidSharedPlan(db,tx,sharedPlan,allowTemporal:sharedPlan.TemporalDue))return CommitResult.Ineligible;
        }
        if(!batch.Reconcile&&(!current.Prepared||current.Gap||(!rebase&&(current.Head==current.Cursor||(!batch.Scope.IsShared&&current.SharedGeneration!=shared.Generation)))))return CommitResult.Ineligible;
        if(!batch.Reconcile&&!HasCheckpointCoverage(db,tx,batch.Scope,current))
        {MarkGap(db,tx,batch.Scope,GapReason.Unknown);persist=true;return CommitResult.Ineligible;}
        // Reconciliation requires a new checkpoint for every domain, not a relabelled old proof.
        if(batch.Reconcile && checkpoints.Length!=Enum.GetValues<Domain>().Length)return CommitResult.Ineligible;
        if(!batch.Reconcile)
        {
            using var cmd=Command(db,tx,"SELECT DISTINCT domain FROM united_change_log WHERE server=$s AND scope=$p AND sequence>$cursor",Args(batch.Scope,("$cursor",current.Cursor)));
            using var r=cmd.ExecuteReader();while(r.Read())if(!checkpoints.Any(c=>(int)c.Domain==r.GetInt32(0)))return CommitResult.Ineligible;
        }
        if(!current.Prepared&&(deltas.Length!=1||deltas[0].Kind!=DeltaKind.Reset))return CommitResult.Ineligible;
        if(fingerprints.Any(f=>!checkpoints.Any(c=>c.Domain==f.Domain)))return CommitResult.Ineligible;
        if(temporal is not null&&!temporal.Complete&&!TemporalCovered(db,tx,batch.Scope,current))return CommitResult.Ineligible;
        long generation=deltas.Length==0?current.Generation:checked(current.Generation+1);
        apply(db,tx);
        ApplyTemporal(db,tx,batch,temporal,generation);
        WriteSourceIndices(db,tx,batch.Scope,fingerprints,dependencies);
        foreach(var cp in checkpoints)Run(db,tx,EngineSql.Checkpoint,Args(batch.Scope,("$domain",(int)cp.Domain),("$seq",current.Head),("$hash",cp.Fingerprint.ToLowerInvariant())));
        for(int i=0;i<deltas.Length;i++)Run(db,tx,EngineSql.Revision,Args(batch.Scope,("$generation",generation),("$ordinal",i),("$kind",(int)deltas[i].Kind),("$id",deltas[i].Id.ToString("N"))));
        if(Run(db,tx,EngineSql.CommitState,Args(batch.Scope,("$generation",generation),("$cursor",current.Head),("$shared",batch.Scope.IsShared?0L:shared.Generation),("$serial",current.Serial),("$base",current.Generation),("$head",current.Head)))!=1)throw new InvalidOperationException("State compare-and-swap failed");
        // Retain a bounded replay window. Never remove unacknowledged entries.
        Run(db,tx,EngineSql.PruneEvents,Args(batch.Scope,("$cut",Math.Max(0,current.Head-1024))));
        Run(db,tx,EngineSql.PruneRevisions,Args(batch.Scope,("$cut",Math.Max(0,generation-256))));
        if(batch.Scope.IsShared)
        {
            Run(db,tx,"DELETE FROM united_shared_receipt WHERE server=$s AND scope=$p AND generation<=$cut",
                Args(batch.Scope,("$cut",Math.Max(0,generation-256))));
            // A generic shared commit with no revision can change source
            // mappings without a replayable transition. Fail closed for all
            // private scopes rather than preserve a false same-generation seal.
            if(deltas.Length==0)
                Run(db,tx,"UPDATE united_engine_state SET gap=1,gap_reason=$reason,serial=serial+1 WHERE server=$s AND scope<>$p",
                    Args(batch.Scope,("$reason",(int)GapReason.Unknown)));
        }
        finalize?.Invoke(db,tx);
        persist=true;return CommitResult.Committed;
    }
}
