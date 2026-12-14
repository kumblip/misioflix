using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
namespace MisioFlix.United.Development;
internal static class FullReconciliationTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"full-reconciliation.db");
        var store=new EngineStore(path,32);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());
        var root=Guid.NewGuid();var season=Guid.NewGuid();var movie=Guid.NewGuid();var box=Guid.NewGuid();var lib=Guid.NewGuid();var collectionLib=Guid.NewGuid();var source=Guid.NewGuid();
        var key="custom:"+Guid.NewGuid().ToString("N");var emptyKey="custom:"+Guid.NewGuid().ToString("N");
        var now=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        long Ms(int d)=>now.AddDays(d).ToUnixTimeMilliseconds();
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Full reconciliation: "+label);Console.WriteLine("PASS full reconciliation: "+label);}
        void Sql(string sql)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");db.Open();
            using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();
        }
        string Scalar(string sql)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");db.Open();
            using var c=db.CreateCommand();c.CommandText=sql;return c.ExecuteScalar()?.ToString()??"";
        }
        string ScopeWhere(Scope s)=>"server='"+s.S+"' AND profile='"+s.P+"'";
        string IndexWhere(Scope s)=>"server='"+s.S+"' AND scope='"+s.P+"'";
        string Rev(Scope s)=>Scalar("SELECT revision FROM profiles WHERE "+ScopeWhere(s));
        string Count(Scope s)=>Scalar("SELECT row_count FROM profiles WHERE "+ScopeWhere(s));
        string View(Scope s,string k)=>Scalar("SELECT members_json FROM profile_carousel_views WHERE "+ScopeWhere(s)+" AND view_key='"+k+"'");
        string Mal(Scope s)=>Scalar("SELECT entry_json FROM profile_mal_entries WHERE "+ScopeWhere(s)+" AND mal_id='101'");
        string Due(Scope s)=>Scalar("SELECT min(due_ms) FROM united_temporal_due WHERE "+IndexWhere(s));
        JsonElement Row(Guid id,string type,string title,Guid library,Guid[] boxes,Guid[] members)=>JsonSerializer.SerializeToElement(new{
            id=id.ToString("N"),type,title,parent_series_id=type=="Season"?root.ToString("N"):null,
            library_ids=new[]{library.ToString("N")},shelf_ids=new[]{library.ToString("N")},
            collection_ids=boxes.Select(x=>x.ToString("N")).ToArray(),member_ids=type=="BoxSet"?members.Select(x=>x.ToString("N")).ToArray():null,
            facts=new{watch_status="started",last_played=id==movie?"2026-01-01T00:00:00Z":null},card=new{title,progress=0}});
        // Non-collections must not have a member_ids field at all.
        JsonElement Media(Guid id,string type,string title,Guid[] boxes)
        {
            var n=JsonNode.Parse(Row(id,type,title,lib,boxes,[]).GetRawText())!.AsObject();n.Remove("member_ids");
            return JsonSerializer.SerializeToElement(n);
        }
        var movieRow=Media(movie,"Movie","Movie",[box]);var rootRow=Media(root,"Series","Series",[]);var seasonRow=Media(season,"Season","Season",[]);
        var boxRow=Row(box,"BoxSet","Collection",collectionLib,[],[movie]);
        JsonElement[] rows=[movieRow,rootRow,seasonRow,boxRow];
        object Entry(int progress)=>new{mal_id=101,status="watching",score=7,episodes_watched=(int?)progress,times_rewatched=(int?)0,is_rewatching=(bool?)false};
        object Archive(int progress)
        {
            var entry=Entry(progress);
            return new{account=1001,complete=true,full=true,asOf=now,count=1,entries=new Dictionary<string,object>{{"101",entry}},
                versions=new Dictionary<string,string>{{"101",Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entry)))}},removed=Array.Empty<int>()};
        }
        JsonElement Header(Scope s,int progress=1)=>JsonSerializer.SerializeToElement(new{schemaVersion=1,server=s.S,profile=s.P,
            languageRevision="fixture",coverage=new[]{"media","cards","collections","search","watch","history","finish","flags","mal","watchlist","resume","localWatchSummary"},
            libraries=new[]{new{id=lib.ToString("N"),name="Media",category="movies"},new{id=collectionLib.ToString("N"),name="Collections",category="collections"}},
            legacyLibraries=Array.Empty<string>(),
            carouselRules=new{customCarousels=new object[]{new{key,status="started",ranges=new{days=new[]{2,3}}},new{key=emptyKey,status="completed"}}},
            malAccount=1001,malConnection=new{connected=true,malUserId=1001,username="fixture"},mal=Archive(progress),
            resume=new{items=Array.Empty<object>(),hidden=Array.Empty<object>()},
            pendingMal=new{items=Array.Empty<object>(),count=0,unknown=1,connected=true}});
        FullSourceObservation CaptureFull(Scope s,bool complete=true)=>new(store.Capture(s,true)!,complete,cps,
            [new(Domain.Metadata,source,root,new string('b',64))],[new(DependencyKind.Family,source,root,false)]);
        FullProfileObservation Observe(Scope s,JsonElement[] data,int progress=1,bool complete=true)=>new(CaptureFull(s,complete),Header(s,progress),data,new Dictionary<Guid,int>{{movie,1}});
        store.Initialize();Sql(ProductionRowFixture.DatabaseDdl);
        Sql("CREATE TABLE source_migrations(domain TEXT PRIMARY KEY) WITHOUT ROWID; CREATE TABLE source_records(domain TEXT NOT NULL, owner TEXT NOT NULL, record_key TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY(domain,owner,record_key)) WITHOUT ROWID;");
        Sql("INSERT INTO source_migrations VALUES('watch-history'); INSERT INTO source_records VALUES('watch-history','"+a.P+"','"+movie.ToString("N")+"','{\"progress\":42}');");
        store.Register(a);store.Register(b);
        Check(store.ReconcileShared(CaptureFull(a.Shared,false))==CommitResult.Ineligible,"incomplete shared observation refused");
        var sharedBefore=store.GetState(a.Shared);var sharedObservation=CaptureFull(a.Shared);
        Check(store.ReconcileShared(sharedObservation,stillCurrent:()=>false)==CommitResult.Superseded&&store.GetState(a.Shared)==sharedBefore,"stale shared observation refused before write");
        int sharedGuardCalls=0;
        Check(store.ReconcileShared(sharedObservation,stillCurrent:()=>++sharedGuardCalls<4)==CommitResult.Superseded&&
            store.GetState(a.Shared)==sharedBefore&&Scalar("SELECT count(*) FROM united_source_checkpoint WHERE "+IndexWhere(a.Shared))=="0"&&
            Scalar("SELECT count(*) FROM united_source_fingerprint WHERE "+IndexWhere(a.Shared))=="0","late shared observation loss rolls back checkpoints and fingerprints");
        Check(store.ReconcileShared(sharedObservation,stillCurrent:()=>true)==CommitResult.Committed,"initial shared reset");
        var initial=Observe(a,rows);
        Check(store.ReconcileProfile(initial with {Sources=initial.Sources with {Complete=false}},()=>now).Status==CommitResult.Ineligible&&Rev(a)=="","incomplete initial observation cannot publish");
        Check(store.ReconcileProfile(initial with {Rows=[seasonRow]},()=>now).Status==CommitResult.Ineligible&&Rev(a)=="","orphan season refused");
        Check(store.ReconcileProfile(initial with {Rows=[movieRow]},()=>now).Status==CommitResult.Ineligible&&Rev(a)=="","dangling collection refused");
        Check(store.ReconcileProfile(initial with {Header=Header(b)},()=>now).Status==CommitResult.Ineligible&&Rev(a)=="","wrong scope refused");
        var credential=JsonNode.Parse(movieRow.GetRawText())!.AsObject();credential["token"]="fixture";
        Check(store.ReconcileProfile(initial with {Rows=[JsonSerializer.SerializeToElement(credential),rootRow,seasonRow,boxRow]},()=>now).Status==CommitResult.Ineligible&&Rev(a)=="","credential field refused");
        var privateBefore=store.GetState(a);
        Check(store.ReconcileProfile(initial,()=>now,stillCurrent:()=>false).Status==CommitResult.Superseded&&
            store.GetState(a)==privateBefore&&Rev(a)=="","stale profile observation refused before write");
        int profileGuardCalls=0;
        var guarded=store.ReconcileProfile(initial,()=>now,stillCurrent:()=>++profileGuardCalls<4);
        Check(guarded.Status==CommitResult.Superseded&&guarded.Header is null&&store.GetState(a)==privateBefore&&Rev(a)==""&&
            store.ReadProjectionSeal(a) is null&&Scalar("SELECT count(*) FROM united_source_checkpoint WHERE "+IndexWhere(a))=="0"&&
            Scalar("SELECT count(*) FROM profile_items WHERE "+ScopeWhere(a))=="0","late profile observation loss rolls back rows, seal and checkpoints");
        var result=store.ReconcileProfile(initial,()=>now,stillCurrent:()=>true);
        Check(result.Status==CommitResult.Committed&&result.Header!.Count==4&&result.Header.NextCheck==Ms(2)&&Rev(a)==result.Header.Revision,"initial complete projection and deadline");
        Check(View(a,"library:collections")!=""&&View(a,"library:collections")!="[]"&&View(a,"library:"+collectionLib.ToString("N"))!="[]"&&View(a,emptyKey)=="[]"&&View(a,key)=="[]","collections and explicit empty views");
        Check(Due(a)==Ms(2).ToString()&&store.ReadProjectionSeal(a)?.PendingUnknowns[movie]==1,"complete temporal index and pending map");
        Check(store.ReconcileProfile(Observe(b,rows),()=>now).Status==CommitResult.Committed,"sibling initial reconciliation");
        var bRev=Rev(b);var bState=store.GetState(b);var oldRev=Rev(a);var oldMal=Mal(a);
        Check(Scalar("SELECT count(*) FROM shared_items WHERE server='"+a.S+"'")=="4","metadata deduplicated across profiles");
        store.MarkGap(a,GapReason.Restart);var oldState=store.GetState(a);
        Check(store.ReadProjectionSeal(a) is null,"gap makes old seal unusable");
        var freshMovie=Media(movie,"Movie","Renamed movie",[]);
        var replacement=Observe(a,[freshMovie],2);
        // Replace the index with a fresh empty set. Source history remains.
        replacement=replacement with {Sources=replacement.Sources with {Fingerprints=[],Dependencies=[]}};
        Sql("CREATE TRIGGER reject_full_seal BEFORE UPDATE ON profile_validation BEGIN SELECT RAISE(ABORT,'full seal fault'); END;");
        bool failed=false;try{store.ReconcileProfile(replacement,()=>now.AddDays(2));}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==oldState&&Rev(a)==oldRev&&Count(a)=="4"&&Mal(a)==oldMal&&Due(a)==Ms(2).ToString()&&
            Scalar("SELECT count(*) FROM united_source_fingerprint WHERE "+IndexWhere(a))=="1","failure rolls back entire old projection and indices");
        Sql("DROP TRIGGER reject_full_seal;");
        int calls=0;failed=false;
        try{store.ReconcileProfile(replacement,()=>++calls>=3?now.AddDays(4):now.AddDays(2));}catch(InvalidDataException){failed=true;}
        Check(failed&&store.GetState(a)==oldState&&Rev(a)==oldRev,"clock crossing rolls back reset");
        Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,movie))==AppendResult.Added,"new event during full source capture");
        Check(store.ReconcileProfile(replacement,()=>now.AddDays(2)).Status==CommitResult.Superseded&&Rev(a)==oldRev,"stale full capture refused");
        replacement=replacement with {Sources=CaptureFull(a) with {Fingerprints=[],Dependencies=[]}};
        var beforeGuardedRepair=store.GetState(a);profileGuardCalls=0;
        var cancelledRepair=store.ReconcileProfile(replacement,()=>now.AddDays(2),stillCurrent:()=>++profileGuardCalls<4);
        Check(cancelledRepair.Status==CommitResult.Superseded&&cancelledRepair.Header is null&&store.GetState(a)==beforeGuardedRepair&&
            Rev(a)==oldRev&&Mal(a)==oldMal&&Due(a)==Ms(2).ToString()&&Rev(b)==bRev&&store.GetState(b)==bState,
            "late guard loss during replacement preserves old projection and sibling");
        var repaired=store.ReconcileProfile(replacement,()=>now.AddDays(2));
        Check(repaired.Status==CommitResult.Committed&&repaired.Header!.Count==1&&Count(a)=="1"&&repaired.Header.NextCheck==Ms(4)&&View(a,key)!="[]"&&View(a,"library:collections")=="[]","full replacement recalculates membership and drops absent rows");
        Check(store.ReadProjectionSeal(a)?.Revision==repaired.Header!.Revision&&store.GetState(a).Cursor==replacement.Sources.Batch.Base.Head&&
            !store.GetState(a).Gap,"seal and acknowledged reset committed together");
        Check(Scalar("SELECT count(*) FROM united_source_fingerprint WHERE "+IndexWhere(a))=="0"&&
            Scalar("SELECT count(*) FROM united_dependency WHERE "+IndexWhere(a))=="0","old fingerprints and dependencies removed");
        Check(Mal(a)!=oldMal&&Mal(b)==oldMal&&Rev(b)==bRev&&store.GetState(b)==bState&&Count(b)=="4","MAL and other profile isolation");
        Check(Scalar("SELECT json FROM source_records WHERE owner='"+a.P+"'")=="{\"progress\":42}"&&Scalar("SELECT count(*) FROM source_migrations")=="1","authoritative history and migration marker preserved");
        Check(Scalar("SELECT count(*) FROM shared_items WHERE server='"+a.S+"'")=="5","sibling retains previous shared variants");
        var reopened=new EngineStore(path,32);reopened.Initialize();
        Check(reopened.ReadProjectionSeal(a)?.Revision==repaired.Header.Revision&&reopened.ReadProjectionSeal(b)?.Revision==bRev,"durable seals after reopening");
        var beforeReset=store.GetState(a);
        store.MarkGap(a.Shared,GapReason.Restart);
        Check(store.ReconcileShared(CaptureFull(a.Shared) with {Fingerprints=[],Dependencies=[]})==CommitResult.Committed,"shared full reset replaces source index");
        Check(store.GetState(a)==beforeReset&&store.ReadSharedChanges(a).Status==PlanStatus.Reconcile&&store.ReadProjectionSeal(a) is null,"shared reset cannot be replayed as empty delta");
        // A separate server starts with a shared gap and two unprepared
        // profiles. The host capture must not require shared publication first.
        var serverA=new Scope(Guid.NewGuid(),Guid.NewGuid());var serverB=new Scope(serverA.Server,Guid.NewGuid());
        store.Register(serverA);store.Register(serverB);
        FullServerObservation CaptureServer()
        {
            var batch=store.CaptureFullServer(serverA.Server,[serverA.Profile,serverB.Profile])!;
            FullSourceObservation Source(Batch capturedScope)=>new(capturedScope,true,cps,
                [new(Domain.Metadata,source,root,new string('b',64))],[new(DependencyKind.Family,source,root,false)]);
            return new(batch,Source(batch.Shared),batch.Profiles.Select(capturedScope=>new FullProfileObservation(Source(capturedScope),Header(capturedScope.Scope),rows,new Dictionary<Guid,int>{{movie,1}})).ToArray());
        }
        long CheckpointCount()=>long.Parse(Scalar("SELECT count(*) FROM united_source_checkpoint WHERE server='"+serverA.S+"'"));
        var captured=CaptureServer();var cBefore=store.GetState(serverA);var dBefore=store.GetState(serverB);var globalBefore=store.GetState(serverA.Shared);
        var indexLimit=EngineStore.PublicationIndexLimit;
        var tooManyFingerprints=Enumerable.Range(1,EngineStore.SharedFullPublicationIndexLimit+1)
            .Select(i=>new FingerprintEdit(Domain.Metadata,new Guid(i,0,0,new byte[8]),root,new string('a',64))).ToArray();
        var tooManyDependencies=tooManyFingerprints.Select(f=>new DependencyEdit(DependencyKind.Family,f.Source,root,false)).ToArray();
        int oversizedClockCalls=0,oversizedGuardCalls=0;
        DateTimeOffset OversizedClock(){oversizedClockCalls++;return now;}
        bool OversizedGuard(){oversizedGuardCalls++;return true;}
        Check(store.ReconcileFullServer(captured with{Shared=captured.Shared with{Fingerprints=tooManyFingerprints}},
            OversizedClock,OversizedGuard)==CommitResult.Ineligible&&oversizedClockCalls==0&&oversizedGuardCalls==0&&CheckpointCount()==0,
            "oversized shared fingerprints refused before observation guard, clock or materialization");
        var tooLargeProfile=captured.Profiles[1] with{Sources=captured.Profiles[1].Sources with{Dependencies=tooManyDependencies[..(indexLimit+1)]}};
        Check(store.ReconcileFullServer(captured with{Profiles=[captured.Profiles[0],tooLargeProfile]},
            OversizedClock,OversizedGuard)==CommitResult.Ineligible&&oversizedClockCalls==0&&oversizedGuardCalls==0&&CheckpointCount()==0,
            "oversized private dependencies refuse entire server before drafting");
        Check(store.ReconcileShared(captured.Shared with{Dependencies=tooManyDependencies},stillCurrent:OversizedGuard)==CommitResult.Ineligible&&oversizedGuardCalls==0&&
            store.ReconcileProfile(tooLargeProfile,OversizedClock,stillCurrent:OversizedGuard).Status==CommitResult.Ineligible&&
            oversizedClockCalls==0&&oversizedGuardCalls==0,"single-scope full reconciliation also refuses oversized inputs early");
        var baseline=new PreparedPublicationBaseline(new string('a',64),captured.Batch);
        var deniedGate=new CheckpointPublicationGate("blocked",true,false,2,baseline.ManifestFingerprint,EngineStore.UnprovenPublicationDomains.ToArray());
        Check(EngineStore.CheckPreparedPublicationGate(baseline,deniedGate)==CommitResult.Ineligible&&
            EngineStore.CheckPreparedPublicationGate(baseline,deniedGate with{PublicationAllowed=true})==CommitResult.Ineligible,
            "current staging cannot authorize publication even with a fabricated allow bit");
        Check(EngineStore.CheckPreparedPublicationGate(baseline,deniedGate with{Fingerprint=new string('b',64)})==CommitResult.Superseded&&
            EngineStore.CheckPreparedPublicationGate(baseline,deniedGate with{Profiles=1})==CommitResult.Superseded,
            "publication baseline binds exact manifest and profile count");
        Check(store.CapturePreparedPublication(serverA.Server,[serverA.Profile,serverB.Profile]).Baseline is null,
            "no publication baseline without a durable verified manifest");
        int preparedClockCalls=0;
        Check(store.ReconcilePreparedServer(baseline,captured,()=>{preparedClockCalls++;return now;},()=>true)==CommitResult.Superseded&&
            preparedClockCalls==0&&CheckpointCount()==0&&store.GetState(serverA.Shared)==globalBefore,
            "staged writer refuses missing manifest before drafting or writing");
        Check(store.ReconcilePreparedServer(baseline,CaptureServer(),()=>now,()=>true)==CommitResult.Ineligible&&CheckpointCount()==0,
            "staged writer refuses substituted batch");
        Check(captured.Batch.Shared.Base.Gap&&captured.Batch.Profiles.Count==2&&store.Capture(serverA,true) is null,
            "server capture includes all private states behind shared gap");
        Check(store.CaptureFullServer(serverA.Server,[serverA.Profile,serverA.Profile]) is null&&store.CaptureFullServer(serverA.Server,[Guid.NewGuid()]) is null,
            "server capture refuses duplicate or unknown profiles");
        Check(store.ReconcileFullServer(captured with {Profiles=[captured.Profiles[0]]},()=>now,()=>true)==CommitResult.Ineligible&&CheckpointCount()==0,
            "missing profile refuses entire server publication");
        Check(store.CaptureFullServer(serverA.Server,[serverA.Profile]) is null,
            "server capture refuses omitted registered profile");
        var partialBatch=captured.Batch with {Profiles=[captured.Batch.Profiles[0]]};
        Check(store.ReconcileFullServer(new FullServerObservation(partialBatch,captured.Shared,[captured.Profiles[0]]),()=>now,()=>true)==CommitResult.Superseded&&CheckpointCount()==0,
            "writer refuses internally consistent but incomplete registry");
        var incomplete=captured.Profiles[1] with {Sources=captured.Profiles[1].Sources with {Complete=false}};
        Check(store.ReconcileFullServer(captured with {Profiles=[captured.Profiles[0],incomplete]},()=>now,()=>true)==CommitResult.Ineligible&&CheckpointCount()==0,
            "incomplete second profile refuses shared checkpoint");
        var wrongDomain=captured.Shared with {Checkpoints=cps[..^1]};
        Check(store.ReconcileFullServer(captured with {Shared=wrongDomain},()=>now,()=>true)==CommitResult.Ineligible&&CheckpointCount()==0,
            "missing authoritative domain refuses entire server");
        store.MarkGap(serverB,GapReason.Unknown);
        Check(store.ReconcileFullServer(captured,()=>now,()=>true)==CommitResult.Superseded&&CheckpointCount()==0,
            "stale private state refuses shared checkpoint");
        captured=CaptureServer();dBefore=store.GetState(serverB);
        Sql("CREATE TRIGGER reject_server_second BEFORE INSERT ON profile_validation WHEN NEW.server='"+serverA.S+"' AND NEW.profile='"+captured.Batch.Profiles[1].Scope.P+"' BEGIN SELECT RAISE(ABORT,'server seal fault'); END;");
        failed=false;try{store.ReconcileFullServer(captured,()=>now,()=>true);}catch(SqliteException){failed=true;}
        Check(failed&&CheckpointCount()==0&&store.GetState(serverA)==cBefore&&store.GetState(serverB)==dBefore&&store.GetState(serverA.Shared)==globalBefore&&Rev(serverA)==""&&Rev(serverB)=="",
            "second profile seal fault rolls back shared and first profile");
        Sql("DROP TRIGGER reject_server_second;");
        // Fail specifically in the second private writer, after shared and
        // first private writes, without inspecting SQLite under the guard.
        // Clock reads identify completed phases, without relying on the
        // number of observation-guard calls in the shared writer.
        int phaseClockReads=0;
        var lost=store.ReconcileFullServer(captured,()=>{phaseClockReads++;return now;},()=>phaseClockReads<4);
        Check(lost==CommitResult.Superseded&&phaseClockReads==4&&CheckpointCount()==0&&Rev(serverA)==""&&Rev(serverB)==""&&store.GetState(serverA.Shared)==globalBefore,
            "observation loss rolls back entire server publication");
        phaseClockReads=0;
        Check(store.ReconcileFullServer(captured,()=>{phaseClockReads++;return now;},()=>phaseClockReads<9)==CommitResult.Superseded&&
            phaseClockReads==9&&CheckpointCount()==0&&Rev(serverA)==""&&Rev(serverB)==""&&store.GetState(serverA.Shared)==globalBefore,
            "final observation loss after both seals rolls back all writes");
        int atomicClockCalls=0;failed=false;
        try{store.ReconcileFullServer(captured,()=>++atomicClockCalls>=8?now.AddDays(3):now,()=>true);}
        catch(InvalidDataException){failed=true;}
        Check(failed&&CheckpointCount()==0&&Rev(serverA)==""&&Rev(serverB)==""&&store.GetState(serverA.Shared)==globalBefore,
            "earlier profile temporal boundary rechecked before server commit");
        Check(store.ReconcileFullServer(captured,()=>now,()=>true)==CommitResult.Committed&&CheckpointCount()==27&&
            store.ReadProjectionSeal(serverA) is not null&&store.ReadProjectionSeal(serverB) is not null&&
            store.GetState(serverA).SharedGeneration==store.GetState(serverA.Shared).Generation&&store.GetState(serverB).SharedGeneration==store.GetState(serverA.Shared).Generation,
            "shared and two private scopes publish twenty-seven checkpoints atomically");
        Check(store.ReconcileFullServer(captured,()=>now,()=>true)==CommitResult.Superseded&&CheckpointCount()==27,
            "consumed server batch cannot be replayed");
        // A failed full server replacement must preserve an already
        // readable generation, not merely leave an initially empty DB empty.
        var existing=CaptureServer();
        var existingShared=store.GetState(serverA.Shared);
        var existingA=store.GetState(serverA);var existingB=store.GetState(serverB);
        var existingARev=Rev(serverA);var existingBRev=Rev(serverB);
        var existingAMal=Mal(serverA);var existingBMal=Mal(serverB);
        var existingADue=Due(serverA);var existingBDue=Due(serverB);
        string IndexSnapshot(string table,string columns)
            =>Scalar("SELECT group_concat(value,';') FROM (SELECT "+columns+" AS value FROM "+table+
                " WHERE server='"+serverA.S+"' ORDER BY value)");
        var previousCheckpoints=IndexSnapshot("united_source_checkpoint","scope||':'||domain||':'||fingerprint");
        var previousFingerprints=IndexSnapshot("united_source_fingerprint","scope||':'||domain||':'||fingerprint");
        var previousDeps=IndexSnapshot("united_dependency","scope||':'||kind||':'||source_id||':'||dependent_id");
        FullSourceObservation ChangedSource(FullSourceObservation s)=>s with{
            Checkpoints=s.Checkpoints.Select(c=>c with{Fingerprint=new string('c',64)}).ToArray(),
            Fingerprints=[new(Domain.Metadata,source,root,new string('d',64))],
            Dependencies=[new(DependencyKind.Family,source,movie,false)]};
        var replacing=existing with{
            Shared=ChangedSource(existing.Shared),
            Profiles=existing.Profiles.Select(p=>p with{
                Sources=ChangedSource(p.Sources),Header=Header(p.Sources.Batch.Scope,2),
                Rows=[Media(movie,"Movie","New server title",[box]),rootRow,seasonRow,boxRow]}).ToArray()};
        bool PreviousGenerationIntact()=>store.GetState(serverA.Shared)==existingShared&&
            store.GetState(serverA)==existingA&&store.GetState(serverB)==existingB&&
            store.ReadProjectionSeal(serverA)?.Revision==existingARev&&store.ReadProjectionSeal(serverB)?.Revision==existingBRev&&
            Rev(serverA)==existingARev&&Rev(serverB)==existingBRev&&Count(serverA)=="4"&&Count(serverB)=="4"&&
            Mal(serverA)==existingAMal&&Mal(serverB)==existingBMal&&Due(serverA)==existingADue&&Due(serverB)==existingBDue&&
            CheckpointCount()==27&&previousCheckpoints==IndexSnapshot("united_source_checkpoint","scope||':'||domain||':'||fingerprint")&&
            previousFingerprints==IndexSnapshot("united_source_fingerprint","scope||':'||domain||':'||fingerprint")&&
            previousDeps==IndexSnapshot("united_dependency","scope||':'||kind||':'||source_id||':'||dependent_id");
        Check(store.ReconcileFullServer(replacing with{Shared=replacing.Shared with{Dependencies=tooManyDependencies}},
            OversizedClock,OversizedGuard)==CommitResult.Ineligible&&oversizedClockCalls==0&&oversizedGuardCalls==0&&PreviousGenerationIntact(),
            "oversized replacement preserves previous complete generation and indices");
        phaseClockReads=0;
        Check(store.ReconcileFullServer(replacing,()=>{phaseClockReads++;return now;},()=>phaseClockReads<9)==CommitResult.Superseded&&
            phaseClockReads==9&&PreviousGenerationIntact(),"late observation loss preserves previously published server generation");
        using(var stop=new CancellationTokenSource())
        {
            phaseClockReads=0;bool cancelled=false;
            try{store.ReconcileFullServer(replacing,()=>{if(++phaseClockReads==4)stop.Cancel();return now;},()=>true,stop.Token);}
            catch(OperationCanceledException){cancelled=true;}
            Check(cancelled&&PreviousGenerationIntact(),"cancellation during replacement preserves previously published server generation");
        }
        // A successful SQL statement is not proof of correct durable
        // material. Mutate the earlier/shared write from a late trigger
        // without changing counts or the recorded revision.
        Sql("CREATE TRIGGER corrupt_full_checkpoint AFTER INSERT ON profile_validation WHEN NEW.server='"+serverA.S+
            "' AND NEW.profile='"+replacing.Batch.Profiles[1].Scope.P+"' BEGIN UPDATE united_source_checkpoint SET fingerprint='"+new string('e',64)+
            "' WHERE server=NEW.server AND scope='"+serverA.Shared.P+"' AND domain=1; END;");
        failed=false;try{store.ReconcileFullServer(replacing,()=>now,()=>true);}catch(InvalidDataException){failed=true;}
        Sql("DROP TRIGGER corrupt_full_checkpoint");
        Check(failed&&PreviousGenerationIntact(),"late same-count checkpoint substitution rolls back all scopes");
        Sql("CREATE TRIGGER corrupt_full_row AFTER INSERT ON profile_validation WHEN NEW.server='"+serverA.S+
            "' AND NEW.profile='"+replacing.Batch.Profiles[1].Scope.P+"' BEGIN UPDATE profile_items SET personal_json=json_set(personal_json,'$.card.progress',99) WHERE server=NEW.server AND profile='"+
            replacing.Batch.Profiles[0].Scope.P+"' AND item='"+movie.ToString("N")+"'; END;");
        failed=false;try{store.ReconcileFullServer(replacing,()=>now,()=>true);}catch(InvalidDataException){failed=true;}
        Sql("DROP TRIGGER corrupt_full_row");
        Check(failed&&PreviousGenerationIntact(),"late personal payload substitution with unchanged row hash rolls back all scopes");
        Sql("CREATE TRIGGER corrupt_full_dependency AFTER INSERT ON profile_validation WHEN NEW.server='"+serverA.S+
            "' AND NEW.profile='"+replacing.Batch.Profiles[1].Scope.P+"' BEGIN UPDATE united_dependency SET dependent_id='"+root.ToString("N")+
            "' WHERE server=NEW.server AND scope='"+serverA.Shared.P+"'; END;");
        failed=false;try{store.ReconcileFullServer(replacing,()=>now,()=>true);}catch(InvalidDataException){failed=true;}
        Sql("DROP TRIGGER corrupt_full_dependency");
        Check(failed&&PreviousGenerationIntact(),"late dependency substitution with unchanged count rolls back all scopes");
        // Source arrays are mutable at the host boundary. Freeze before
        // executing its clock or guard, not at each individual scope write.
        var mutableShared=replacing.Shared.Fingerprints.ToArray();
        var frozenReplacing=replacing with{Shared=replacing.Shared with{Fingerprints=mutableShared}};
        int freezeClockCalls=0;
        Check(store.ReconcileFullServer(frozenReplacing,()=>{if(++freezeClockCalls==1)
            mutableShared[0]=mutableShared[0] with{Fingerprint=new string('f',64)};return now;},()=>true)==CommitResult.Committed&&
            Scalar("SELECT fingerprint FROM united_source_fingerprint WHERE "+IndexWhere(serverA.Shared))==new string('d',64),
            "writer uses frozen observation despite later mutable producer array change");
        // Re-capture for the ordinary replacement test after the successful
        // frozen publication. The old batch must never be replayed.
        Check(store.ReconcileFullServer(replacing,()=>now,()=>true)==CommitResult.Superseded,
            "frozen writer publication consumes original batch");
        replacing=replacing with{Batch=CaptureServer().Batch};
        var freshBatch=replacing.Batch;
        replacing=replacing with{Shared=replacing.Shared with{Batch=freshBatch.Shared},
            Profiles=replacing.Profiles.Select(p=>p with{Sources=p.Sources with{Batch=freshBatch.Profiles.Single(b=>b.Scope==p.Sources.Batch.Scope)}}).ToArray()};
        Check(store.ReconcileFullServer(replacing,()=>now,()=>true)==CommitResult.Committed&&
            CheckpointCount()==27&&Rev(serverA)!=existingARev&&Rev(serverB)!=existingBRev&&
            store.ReadProjectionSeal(serverA)?.Revision==Rev(serverA)&&store.ReadProjectionSeal(serverB)?.Revision==Rev(serverB)&&
            previousCheckpoints!=IndexSnapshot("united_source_checkpoint","scope||':'||domain||':'||fingerprint")&&
            previousFingerprints!=IndexSnapshot("united_source_fingerprint","scope||':'||domain||':'||fingerprint")&&
            previousDeps!=IndexSnapshot("united_dependency","scope||':'||kind||':'||source_id||':'||dependent_id"),
            "retry publishes both replacement generations and source indices atomically");
        var beforeNewRegistration=CaptureServer();
        var addedProfile=new Scope(serverA.Server,Guid.NewGuid());
        store.Register(addedProfile);
        Check(store.ReconcileFullServer(beforeNewRegistration,()=>now,()=>true)==CommitResult.Superseded&&CheckpointCount()==27&&
            store.ReadProjectionSeal(serverA) is not null&&store.ReadProjectionSeal(serverB) is not null,
            "new registration after capture refuses reset without replacing existing seals");
        Check(store.CaptureFullServer(serverA.Server,[serverA.Profile,serverB.Profile,addedProfile.Profile])?.Profiles.Count==3,
            "fresh capture includes newly registered profile");
        var priorRegistry=store.CaptureFullServer(serverA.Server,[serverA.Profile,serverB.Profile,addedProfile.Profile])!;
        var oldBState=store.GetState(serverB);var oldBRevision=Rev(serverB);
        int registryChecks=0;
        Check(!store.SynchronizeFullServerRegistry(serverA.Server,[serverA.Profile,addedProfile.Profile],()=>++registryChecks<3)&&
            store.GetState(serverB)==oldBState&&store.ReadProjectionSeal(serverB) is not null,
            "late native registry guard loss rolls back retirement");
        Check(store.SynchronizeFullServerRegistry(serverA.Server,[serverA.Profile,addedProfile.Profile],()=>true)&&
            store.GetState(serverB) is {Prepared:false,Gap:true}&&store.ReadProjectionSeal(serverB) is null&&Rev(serverB)==oldBRevision&&
            CheckpointCount()==18&&store.ReadProjectionSeal(serverA) is not null,
            "retirement invalidates only removed profile v2 state and preserves its data");
        Check(store.CaptureFullServer(serverA.Server,[serverA.Profile,addedProfile.Profile])?.Profiles.Count==2&&
            store.CaptureFullServer(serverA.Server,[serverA.Profile,serverB.Profile,addedProfile.Profile]) is null&&
            store.Capture(serverB,true) is null,"retired profile excluded from active registry and single scope capture");
        var retiredState=store.GetState(serverB);
        store.Register(serverB);
        Check(store.GetState(serverB).Serial>retiredState.Serial&&store.GetState(serverB).Gap&&
            store.CaptureFullServer(serverA.Server,[serverA.Profile,addedProfile.Profile]) is null&&
            store.CaptureFullServer(serverA.Server,[serverA.Profile,serverB.Profile,addedProfile.Profile])?.Profiles.Count==3,
            "registration reactivates identity without resurrecting its seal");
        Check(store.ReadProjectionSeal(serverB) is null&&store.GetState(serverB)!=priorRegistry.Profiles.Single(p=>p.Scope==serverB).Base,
            "retirement and reactivation cannot replay earlier private base");
        // A separate synthetic server: actual full writer, two profiles,
        // two durable index sizes, and late failure after the shared write.
        // Measure the writer only, not client loading or native traversal.
        var largeA=new Scope(Guid.NewGuid(),Guid.NewGuid());var largeB=new Scope(largeA.Server,Guid.NewGuid());
        store.Register(largeA);store.Register(largeB);
        FullServerObservation Large(int count,string hash)
        {
            var batch=store.CaptureFullServer(largeA.Server,[largeA.Profile,largeB.Profile])!;
            var fp=Enumerable.Range(1,count).Select(i=>new FingerprintEdit(Domain.Metadata,new Guid(i,0,0,new byte[8]),root,hash)).ToArray();
            var deps=fp.Select(f=>new DependencyEdit(DependencyKind.Family,f.Source,root,false)).ToArray();
            FullSourceObservation Private(Batch b)=>new(b,true,cps,[],[]);
            return new(batch,new(batch.Shared,true,cps,fp,deps),batch.Profiles.Select(b=>
                new FullProfileObservation(Private(b),Header(b.Scope),rows,new Dictionary<Guid,int>{{movie,1}})).ToArray());
        }
        string largeWhere=IndexWhere(largeA.Shared);
        string LargeCount(string table)=>Scalar("SELECT count(*) FROM "+table+" WHERE "+largeWhere);
        string LargeHash()=>Scalar("SELECT min(fingerprint)||':'||max(fingerprint) FROM united_source_fingerprint WHERE "+largeWhere);
        void BenchLarge(int count,string hash)
        {
            var observation=Large(count,hash);
            var allocated=GC.GetTotalAllocatedBytes(true);var watch=System.Diagnostics.Stopwatch.StartNew();
            var status=store.ReconcileFullServer(observation,()=>now,()=>true);
            watch.Stop();var allocatedBytes=GC.GetTotalAllocatedBytes(true)-allocated;
            Check(status==CommitResult.Committed&&LargeCount("united_source_fingerprint")==count.ToString()&&
                LargeCount("united_dependency")==count.ToString()&&LargeHash()==hash+":"+hash&&
                store.ReadProjectionSeal(largeA) is not null&&store.ReadProjectionSeal(largeB) is not null,
                "large shared index commits with both profile seals: "+count);
            Console.WriteLine("MF_FULL_INDEX_BENCH "+JsonSerializer.Serialize(new{records=count,profiles=2,
                seconds=watch.Elapsed.TotalSeconds,managedAllocatedBytes=allocatedBytes}));
        }
        BenchLarge(indexLimit,new string('d',64));
        BenchLarge(EngineStore.SharedFullPublicationIndexLimit,new string('e',64));
        var largeState=store.GetState(largeA.Shared);var largeStateA=store.GetState(largeA);var largeStateB=store.GetState(largeB);
        var largeRevA=Rev(largeA);var largeRevB=Rev(largeB);
        var largeReplacement=Large(EngineStore.SharedFullPublicationIndexLimit,new string('f',64));
        Sql("CREATE TRIGGER reject_large_second BEFORE INSERT ON profile_validation WHEN NEW.server='"+largeA.S+
            "' AND NEW.profile='"+largeReplacement.Batch.Profiles[1].Scope.P+"' BEGIN SELECT RAISE(ABORT,'large seal fault'); END;");
        failed=false;try{store.ReconcileFullServer(largeReplacement,()=>now,()=>true);}catch(SqliteException){failed=true;}
        Sql("DROP TRIGGER reject_large_second;");
        Check(failed&&store.GetState(largeA.Shared)==largeState&&store.GetState(largeA)==largeStateA&&store.GetState(largeB)==largeStateB&&
            Rev(largeA)==largeRevA&&Rev(largeB)==largeRevB&&store.ReadProjectionSeal(largeA) is not null&&store.ReadProjectionSeal(largeB) is not null&&
            LargeCount("united_source_fingerprint")==EngineStore.SharedFullPublicationIndexLimit.ToString()&&
            LargeCount("united_dependency")==EngineStore.SharedFullPublicationIndexLimit.ToString()&&LargeHash()==new string('e',64)+":"+new string('e',64),
            "large replacement rolls back all indices and both profile seals after late SQL fault");
        Console.WriteLine("All C# full reconciliation tests passed.");
    }
}
