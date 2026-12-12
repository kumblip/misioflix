using Microsoft.Data.Sqlite;
using MisioFlix.United.Development;

// Standalone executable tests against actual C# storage and SQLite. No Jellyfin or live data.
var directory=Path.Combine(Path.GetTempPath(),"united-engine-test-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    var path=Path.Combine(directory,"test.db");
    var store=new EngineStore(path,3);
    using(var db=new SqliteConnection($"Data Source={path};Pooling=False"))
    {db.Open();using var c=db.CreateCommand();c.CommandText="PRAGMA user_version=1; CREATE TABLE source_records(id TEXT PRIMARY KEY, value TEXT); CREATE TABLE test_projection(scope TEXT PRIMARY KEY,value TEXT); INSERT INTO source_records VALUES('history','keep')";c.ExecuteNonQuery();}
    store.Initialize();store.Initialize();
    var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());var other=new Scope(Guid.NewGuid(),a.Profile);
    var root=Guid.NewGuid();var hash=new string('a',64);
    var all=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,hash)).ToArray();
    var cp=new[]{new Checkpoint(Domain.History,hash)};
    var reset=new Prepared([new(DeltaKind.Reset,root)],all);
    var change=new Prepared([new(DeltaKind.Upsert,root)],cp,[new(Domain.History,root,root,hash)],[new(DependencyKind.Family,root,root,false)]);
    var noop=new Prepared([],cp);
    void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);}
    long Scalar(string sql){using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
    void Write(SqliteConnection db,SqliteTransaction tx,string value){using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="INSERT INTO test_projection(scope,value) VALUES($p,$v) ON CONFLICT(scope) DO UPDATE SET value=excluded.value";c.Parameters.AddWithValue("$p",a.P);c.Parameters.AddWithValue("$v",value);c.ExecuteNonQuery();}
    void None(SqliteConnection db,SqliteTransaction tx){}
    Change Event()=>new(Guid.NewGuid(),Domain.History,EventKind.Upsert,root);
    store.Register(a);store.Register(b);store.Register(other);
    Check(Scalar("PRAGMA user_version")==1,"legacy schema version preserved");
    Check(store.Capture(a,true)==null,"unprepared shared scope blocks profile");
    Check(store.Commit(store.Capture(a.Shared,true)!,reset,None)==CommitResult.Committed,"shared initial commit");
    Check(store.Commit(store.Capture(a,true)!,reset,(db,tx)=>Write(db,tx,"initial"))==CommitResult.Committed,"profile initial commit");
    Check(store.Commit(store.Capture(b,true)!,reset,None)==CommitResult.Committed,"second profile initialization");
    Check(store.Capture(a)==null,"empty queue no work");
    var e=Event();Check(store.Append(a,e)==AppendResult.Added&&store.Append(a,e)==AppendResult.Duplicate,"deduplication");
    var batch=store.Capture(a)!;Check(batch.Entries.Count==1&&store.Capture(b)==null&&store.GetState(other).Head==0,"profile and server isolation");
    try{store.Commit(batch,change,(db,tx)=>{Write(db,tx,"bad");throw new IOException("simulated failure");});throw new Exception("missing rollback");}catch(IOException){}
    Check(store.GetState(a).Cursor==0&&Scalar("SELECT count(*) FROM test_projection WHERE value='bad'")==0&&Scalar("SELECT count(*) FROM united_source_fingerprint")==0,"transaction rollback");
    Check(store.Commit(batch,change,(db,tx)=>Write(db,tx,"updated"))==CommitResult.Committed,"atomic commit");
    var reopened=new EngineStore(path,3);reopened.Initialize();Check(reopened.GetState(a).Cursor==1&&reopened.GetState(a).Generation==2&&Scalar("SELECT count(*) FROM united_source_fingerprint")==1&&Scalar("SELECT count(*) FROM united_dependency")==1,"restart recovers state and indices");
    Check(store.Commit(batch,change,None)==CommitResult.Superseded,"replay stale batch rejected");
    store.Append(a,Event());batch=store.Capture(a)!;store.Append(a,Event());Check(store.Commit(batch,change,None)==CommitResult.Superseded,"concurrent event invalidates batch");
    batch=store.Capture(a)!;Check(store.Commit(batch,noop,None)==CommitResult.Committed&&store.GetState(a).Generation==2&&store.GetState(a).Cursor==3,"no-op advances cursor not revision");
    store.Append(a,Event());batch=store.Capture(a)!;store.Append(a.Shared,new(Guid.NewGuid(),Domain.Metadata,EventKind.Upsert,root));Check(store.Commit(batch,change,None)==CommitResult.Superseded,"shared event invalidates private batch");
    Check(store.Commit(store.Capture(a.Shared)!,new Prepared([new(DeltaKind.Upsert,root)],[new(Domain.Metadata,hash)]),None)==CommitResult.Committed,"shared update");
    Check(store.Capture(a)==null&&store.Capture(b)==null,"shared generation mismatch requires reconciliation");
    Check(store.Commit(store.Capture(a,true)!,new Prepared([],all),None)==CommitResult.Committed,"explicit reconciliation");
    for(int i=0;i<3;i++)store.Append(a,Event());Check(store.Append(a,Event())==AppendResult.Gap&&store.GetState(a).Gap&&store.Capture(a)==null,"overflow fails closed");
    batch=store.Capture(a,true)!;Check(store.Commit(batch,noop,None)==CommitResult.Ineligible,"incomplete reconciliation denied");
    Check(store.Commit(batch,new Prepared([],all),None)==CommitResult.Committed,"complete reconciliation clears gap");
    var conflict=Event();store.Append(a,conflict);Check(store.Append(a,conflict with {Root=Guid.NewGuid()})==AppendResult.Gap,"conflicting duplicate marks gap");
    store.InvalidateProjection(a);Check(!store.GetState(a).Prepared&&Scalar("SELECT count(*) FROM source_records WHERE value='keep'")==1,"projection invalidation preserves history");
    Check(store.Commit(store.Capture(a,true)!,new Prepared([],all),None)==CommitResult.Ineligible,"unprepared cannot publish no-op");
    Check(store.Commit(store.Capture(a,true)!,reset,None)==CommitResult.Committed,"reinitialize with new reset generation");
    var own=Event();
    void Own(SqliteConnection db,SqliteTransaction tx){using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="INSERT INTO source_records VALUES('own','keep') ON CONFLICT(id) DO NOTHING";c.ExecuteNonQuery();}
    try{store.Append(a,own,(db,tx)=>{Own(db,tx);throw new IOException("failed own source");});throw new Exception("missing rollback");}catch(IOException){}
    Check(Scalar("SELECT count(*) FROM source_records WHERE id='own'")==0&&store.GetState(a).Head==store.GetState(a).Cursor,"own source and event rollback together");
    Check(store.Append(a,own,Own)==AppendResult.Added&&Scalar("SELECT count(*) FROM source_records WHERE id='own'")==1,"own source and event commit together");
    Check(store.Append(a,own,(db,tx)=>throw new Exception("duplicate writer executed"))==AppendResult.Duplicate,"duplicate skips source writer");
    var failed=store.Capture(a)!;
    Check(store.Commit(failed,new Prepared([],[]),None)==CommitResult.Ineligible,"missing domain checkpoint denied");
    using(var db=new SqliteConnection($"Data Source={path};Pooling=False")){db.Open();using var c=db.CreateCommand();c.CommandText="CREATE TRIGGER reject_revision BEFORE INSERT ON united_revision_log BEGIN SELECT RAISE(ABORT,'test fault'); END;";c.ExecuteNonQuery();}
    try{store.Commit(failed,change,(db,tx)=>Write(db,tx,"bad"));throw new Exception("missing rollback");}catch(SqliteException){}
    Check(store.GetState(a)==failed.Base&&Scalar("SELECT count(*) FROM test_projection WHERE value='bad'")==0,"database failure after projection rolls back everything");
    using(var db=new SqliteConnection($"Data Source={path};Pooling=False")){db.Open();using var c=db.CreateCommand();c.CommandText="DROP TRIGGER reject_revision";c.ExecuteNonQuery();}
    Check(store.Commit(failed,noop,None)==CommitResult.Committed,"retry after database failure");
    store.MarkGap(a,GapReason.Restart);Check(store.Capture(a)==null,"restart gap requires verified reconciliation");
    // A restart must invalidate all already registered scopes of one server, atomically.
    var restart=new Scope(Guid.NewGuid(),Guid.NewGuid());var sibling=new Scope(restart.Server,Guid.NewGuid());
    store.Register(restart);store.Register(sibling);
    Check(store.Commit(store.Capture(restart.Shared,true)!,reset,None)==CommitResult.Committed,"restart test shared setup");
    Check(store.Commit(store.Capture(restart,true)!,reset,None)==CommitResult.Committed,"restart test profile setup");
    Check(store.Commit(store.Capture(sibling,true)!,reset,None)==CommitResult.Committed,"restart test sibling setup");
    store.Append(restart,Event());var beforeRestart=store.Capture(restart)!;var outside=store.GetState(other);
    Check(store.MarkServerRestart(restart.Server)==3,"restart marks shared and both profiles");
    Check(store.GetState(restart).Gap&&store.GetState(sibling).Gap&&store.GetState(restart.Shared).Gap&&store.GetState(other)==outside,"restart isolation and continuity barrier");
    Check(store.Commit(beforeRestart,change,None)==CommitResult.Superseded&&store.Capture(restart,true)==null,"restart invalidates captured batch and blocks private reconciliation");
    Check(store.Commit(store.Capture(restart.Shared,true)!,new Prepared([],all),None)==CommitResult.Committed,"shared reconciled after restart");
    Check(store.Commit(store.Capture(restart,true)!,new Prepared([],all),None)==CommitResult.Committed,"profile reconciled after restart");
    Check(store.GetState(sibling).Gap,"other profile not falsely reconciled");
    void Damage(Scope scope, bool badHash=false)
    {
        using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var c=db.CreateCommand();
        c.CommandText=badHash?"UPDATE united_source_checkpoint SET fingerprint='bad' WHERE server=$s AND scope=$p AND domain=3":"DELETE FROM united_source_checkpoint WHERE server=$s AND scope=$p AND domain=3";
        c.Parameters.AddWithValue("$s",scope.S);c.Parameters.AddWithValue("$p",scope.P);c.ExecuteNonQuery();
    }
    Damage(restart);
    Check(store.Capture(restart)==null&&store.GetState(restart).Gap,"missing checkpoint detected even without pending event");
    Check(store.Commit(store.Capture(restart,true)!,new Prepared([],all),None)==CommitResult.Committed,"reconciliation repairs missing checkpoint");
    store.Append(restart,Event());var afterCapture=store.Capture(restart)!;Damage(restart,true);
    Check(store.Commit(afterCapture,change,(db,tx)=>throw new Exception("invalid checkpoint allowed writer"))==CommitResult.Ineligible&&store.GetState(restart).Gap,"commit rechecks checkpoint coverage before writer");
    Damage(restart.Shared);
    Check(store.Capture(restart,true)==null&&store.GetState(restart.Shared).Gap,"missing shared checkpoint blocks private reconciliation");
    using(var db=new SqliteConnection($"Data Source={path};Pooling=False")){db.Open();using var c=db.CreateCommand();c.CommandText="DROP TABLE united_dependency";c.ExecuteNonQuery();}
    try{store.Initialize();throw new Exception("partial schema accepted");}catch(InvalidOperationException){}
    Check(Scalar("SELECT count(*) FROM sqlite_master WHERE name='united_dependency'")==0,"damaged schema not silently recreated");
    EventIngressTests.Run(directory);
    OwnedSourceTests.Run(directory);
    NativeListingObservationTests.Run();
    NativeFamilyObservationTests.Run();
    NativeResumeObservationTests.Run();
    ExternalCatalogObservationTests.Run(directory);
    PreparationSourceReceiptTests.Run(directory);
    SharedFamilyInventoryTests.Run();
    PrivateDependencyInventoryTests.Run();
    SharedExternalInventoryTests.Run();
    NfoWatcherCoverageTests.Run(directory);
    MalSourceTests.Run(directory);
    MalFullTests.Run(directory);
    NfoSourceTests.Run(directory);
    ExternalSignalTests.Run(directory);
    IncrementalPlanTests.Run(directory);
    FamilyCalculationTests.Run(directory);
    FamilyViewTests.Run(directory);
    TemporalIndexTests.Run(directory);
    TimedViewTests.Run(directory);
    ResumeCalculationTests.Run(directory);
    PendingCalculationTests.Run(directory);
    HeaderCompositionTests.Run(directory);
    ProjectionRowWriterTests.Run(directory);
    StoredViewWriterTests.Run(directory);
    ProjectionHeaderWriterTests.Run(directory);
    ProjectionCoordinatorTests.Run(directory);
    SharedMetadataTests.Run(directory);
    FullReconciliationTests.Run(directory);
    ProjectionSliceTests.Run(directory);
    ProjectionViewTests.Run(directory);
    ProjectionStartupTests.Run(directory);
    StartupAccessInputTests.Run();
    WireEncodingTests.Run();
    // F.4a: test the same canonicalization and row/byte bounds as production.
    foreach(var scaleSize in new[]{30_000,60_000})
    {
        var scaleScope=new Scope(Guid.NewGuid(),Guid.NewGuid());var scaleLib=Guid.NewGuid().ToString("N");
        var scaleHeader=System.Text.Json.JsonSerializer.SerializeToElement(new{schemaVersion=1,server=scaleScope.S,profile=scaleScope.P,malAccount=(int?)null,languageRevision="1",coverage=new[]{"media"},libraries=new[]{new{id=scaleLib,name="Scale",category="movies"}}});
        var scaleRows=Enumerable.Range(1,scaleSize).Select(i=>System.Text.Json.JsonSerializer.SerializeToElement(new{id=i.ToString("x32"),type="Movie",title="Scale "+i,library_ids=new[]{scaleLib},shelf_ids=new[]{scaleLib},card=new{title="Scale "+i,description=new string('x',480)}})).ToArray();
        var scaleClock=System.Diagnostics.Stopwatch.StartNew();
        var scaleSnapshot=FullProjectionCodec.Prepare(scaleScope,scaleHeader,scaleRows,DateTimeOffset.UtcNow,CancellationToken.None);
        Check(scaleSnapshot.Entries.Count==scaleSize,"F.4a canonical projection "+scaleSize);
        Console.WriteLine("MF_SCALE_CSHARP "+System.Text.Json.JsonSerializer.Serialize(new{rows=scaleSize,seconds=scaleClock.Elapsed.TotalSeconds,wireBytes=scaleSnapshot.WireBytes}));
        if(scaleSize==60_000)
        {
            try{FullProjectionCodec.Prepare(scaleScope,scaleHeader,scaleRows.Append(scaleRows[0]).ToArray(),DateTimeOffset.UtcNow,CancellationToken.None);throw new Exception("row budget accepted");}
            catch(InvalidDataException ex) when(ex.Message=="United row limit exceeded"){}
        }
    }
    Console.WriteLine("All C# engine tests passed.");
}
finally{Directory.Delete(directory,true);}
