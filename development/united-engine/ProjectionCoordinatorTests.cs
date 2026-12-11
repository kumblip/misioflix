using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;
using static MisioFlix.United.Development.ProjectionRowCodec;
namespace MisioFlix.United.Development;

internal static class ProjectionCoordinatorTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"projection-coordinator.db");
        var store=new EngineStore(path,32);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());
        var root=Guid.Parse("00000000-0000-0000-0000-000000000030");var season=Guid.Parse("00000000-0000-0000-0000-000000000040");var added=Guid.Parse("00000000-0000-0000-0000-000000000010");var untouched=Guid.Parse("00000000-0000-0000-0000-000000000020");
        var lib=Guid.NewGuid();var secondLib=Guid.NewGuid();var episode=Guid.NewGuid();
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Coordinator: "+label);Console.WriteLine("PASS coordinator: "+label);}
        SqliteConnection OpenFixture(){var db=new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");db.Open();return db;}
        void Exec(SqliteConnection db,SqliteTransaction? tx,string sql,params (string,object)[] args)
        {
            using var c=db.CreateCommand();c.Transaction=tx;c.CommandText=sql;
            foreach(var (key,value) in args)c.Parameters.AddWithValue(key,value);
            c.ExecuteNonQuery();
        }
        void Sql(string sql){using var db=OpenFixture();Exec(db,null,sql);}

        string Read(Scope s,Guid id)
        {
            using var db=OpenFixture();using var c=db.CreateCommand();c.CommandText="SELECT p.personal_json,s.json,p.row_hash FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=$s AND p.profile=$p AND p.item=$id";
            c.Parameters.AddWithValue("$s",s.S);c.Parameters.AddWithValue("$p",s.P);c.Parameters.AddWithValue("$id",id.ToString("N"));
            string personal,common,hash;
            using(var r=c.ExecuteReader()){if(!r.Read())return "";personal=r.GetString(0);common=r.GetString(1);hash=r.GetString(2);}
            var links=new List<DatabaseRelation>();c.CommandText="SELECT kind,ordinal,target FROM profile_relations WHERE server=$s AND profile=$p AND item=$id ORDER BY kind,ordinal";
            using(var r=c.ExecuteReader())while(r.Read())links.Add(new(r.GetString(0),r.GetInt32(1),r.GetString(2)));
            var json=JoinRow(common,RestoreRelations(personal,links));if(Hash(json)!=hash)throw new Exception("read checksum");return json;
        }
        JsonElement Row(Guid id,string type,string title,int progress,Guid[] libraries)=>JsonSerializer.SerializeToElement(new{
            id=id.ToString("N"),type,title,parent_series_id=type=="Season"?root.ToString("N"):null,
            library_ids=libraries.Select(x=>x.ToString("N")).ToArray(),shelf_ids=libraries.Take(1).Select(x=>x.ToString("N")).ToArray(),
            collection_ids=Array.Empty<string>(),card=new{title,progress,anime=false},facts=new{title,watch_status="started",last_played=id==untouched?"2026-01-01T00:00:00Z":null},
            history=new{count=progress},cardVariants=new{anime=new{title,progress}},watch=new{anime=true,malId=id==untouched?2:1},extraField="private"});
        var oldRoot=Row(root,"Series","Old",10,[lib,secondLib]);
        var oldSeason=Row(season,"Season","Season",5,[lib]);
        var newRoot=Row(root,"Series","New",20,[secondLib,lib]);
        var newSeason=Row(added,"Season","Added",0,[lib]);
        var otherRow=Row(untouched,"Movie","Other",0,[lib]);
        // Seed exact existing schema, using the production partition format.
        void Seed(SqliteConnection db,SqliteTransaction tx,Scope s,JsonElement row)
        {
            var id=row.GetProperty("id").GetString()!;
            var (technical,personal)=SplitRow(row.GetRawText());var shared=Hash(technical);
            var (state,links)=SplitRelations(personal);
            var json=JoinRow(technical,RestoreRelations(state,links.OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Ordinal).ToList()));
            Exec(db,tx,"INSERT OR IGNORE INTO shared_items VALUES($s,$id,$h,$j)",("$s",s.S),("$id",id),("$h",shared),("$j",technical));
            Exec(db,tx,"INSERT INTO profile_items VALUES($s,$p,$id,$rh,$h,$j)",("$s",s.S),("$p",s.P),("$id",id),("$rh",Hash(json)),("$h",shared),("$j",state));
            foreach(var link in links)
            {
                Exec(db,tx,"INSERT OR IGNORE INTO shared_relations VALUES($s,$id,$k,$t)",("$s",s.S),("$id",id),("$k",link.Kind),("$t",link.Target));
                Exec(db,tx,"INSERT INTO profile_relations VALUES($s,$p,$id,$k,$o,$t)",("$s",s.S),("$p",s.P),("$id",id),("$k",link.Kind),("$o",link.Ordinal),("$t",link.Target));
            }
        }
        void Reconcile(Scope s,Action<SqliteConnection,SqliteTransaction>? seed=null,TemporalUpdate? temporal=null)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Check(store.Commit(batch,new Prepared([new(DeltaKind.Reset,root)],cps,Temporal:temporal),seed??((db,tx)=>{}))==CommitResult.Committed,"setup reconciliation");
        }
        var now=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        long Ms(int d)=>now.AddDays(d).ToUnixTimeMilliseconds();
        string Canon(JsonElement e)=>JoinRow("{}",JsonNode.Parse(e.GetRawText())!.AsObject());
        string CanonNode(JsonNode n)=>Canon(JsonSerializer.SerializeToElement(n));
        string statusOne="watching";
        int archiveProgress=3;
        JsonElement Archive(int progress)=>JsonSerializer.SerializeToElement(new{
            account=101,complete=true,full=true,asOf=now,count=2,
            entries=new Dictionary<string,object>{{"1",Entry(1,progress)},{"2",Entry(2,2)}},
            versions=new Dictionary<string,string>{{"1",Version(Entry(1,progress))},{"2",Version(Entry(2,2))}},
            removed=Array.Empty<int>()});
        object Entry(int id,int progress)=>new{mal_id=id,status=id==1?statusOne:"watching",score=7,episodes_watched=(int?)progress,times_rewatched=(int?)2,is_rewatching=(bool?)true};
        string Version(object x)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(x)));
        var excludedKey="custom:"+Guid.NewGuid().ToString("N");var timedKey="custom:"+Guid.NewGuid().ToString("N");
        var views=new Dictionary<string,string>{{"library:"+lib.ToString("N"),JsonSerializer.Serialize(new[]{root.ToString("N"),untouched.ToString("N")}.Order(StringComparer.Ordinal))},
            {"library:"+secondLib.ToString("N"),"[]"},{"library:collections","[]"}, {excludedKey,"[]"},{timedKey,"[]"}};
        string manifest=EngineStore.StoredViewManifest(views);
        JsonElement Resume()=>JsonSerializer.SerializeToElement(new{items=Array.Empty<object>(),hidden=Array.Empty<object>()});
        JsonElement Pending()=>JsonSerializer.SerializeToElement(new{connected=true,items=Array.Empty<object>(),count=0,unknown=0});
        JsonElement Header(Scope s)=>JsonSerializer.SerializeToElement(new{schemaVersion=1,server=s.S,profile=s.P,
            libraries=new[]{new{id=lib.ToString("N"),name="One",category="movies",count=2},new{id=secondLib.ToString("N"),name="Two",category="movies",count=0}},
            carouselRules=new{customCarousels=new object[]{new{key=excludedKey,status="completed",ranges=new{days=new[]{2,3}}},new{key=timedKey,status="started",ranges=new{days=new[]{4,5}}}}},carouselIndexHash=manifest,carouselNextCheck=Ms(1),
            malAccount=101,malConnection=new{connected=true,malUserId=101,username="fixture"},mal=Archive(1),
            resume=Resume(),pendingMal=Pending(),extraField=new{keep=true}});
        string Revision(string full,params JsonElement[] items)
        {
            var sb=new System.Text.StringBuilder(Hash(full)).Append('\n');
            foreach(var row in items.OrderBy(x=>x.GetProperty("id").GetString(),StringComparer.Ordinal))
                sb.Append(row.GetProperty("id").GetString()).Append(':').Append(Hash(Canon(row))).Append('\n');
            return Hash(sb.ToString());
        }
        string Scalar(Scope s,string sql)
        {
            using var db=OpenFixture();using var c=db.CreateCommand();c.CommandText=sql;
            c.Parameters.AddWithValue("$s",s.S);c.Parameters.AddWithValue("$p",s.P);
            return c.ExecuteScalar()?.ToString()??"";
        }
        string Rev(Scope s)=>Scalar(s,"SELECT revision FROM profiles WHERE server=$s AND profile=$p");
        string Core(Scope s)=>Scalar(s,"SELECT header_json FROM profiles WHERE server=$s AND profile=$p");
        string Mal(Scope s,int id)=>Scalar(s,"SELECT entry_json FROM profile_mal_entries WHERE server=$s AND profile=$p AND mal_id='"+id+"'");
        store.Initialize();Sql(ProductionRowFixture.DatabaseDdl);
        Sql("CREATE TABLE profile_validation(server TEXT NOT NULL,profile TEXT NOT NULL,revision TEXT NOT NULL,evidence_json TEXT NOT NULL,evidence_hash TEXT NOT NULL,PRIMARY KEY(server,profile)) WITHOUT ROWID");
        store.Register(a);store.Register(b);Reconcile(a.Shared);
        foreach(var s in new[]{a,b})Reconcile(s,(db,tx)=>{
            var header=Header(s);string revision=Revision(Canon(header),oldRoot,oldSeason,otherRow);
            var core=JsonNode.Parse(header.GetRawText())!.AsObject();
            var libraries=core["libraries"]!.AsArray();int ordinal=0;
            var libraryRows=new List<(string Id,int Ordinal,string Common,string Personal)>();
            foreach(var item in libraries)
            {
                var personal=item!.AsObject();string id=personal["id"]!.GetValue<string>();var common=new JsonObject();
                foreach(var field in new[]{"id","name","category"}){common[field]=personal[field]!.DeepClone();personal.Remove(field);}
                libraryRows.Add((id,ordinal++,CanonNode(common),CanonNode(personal)));
            }
            core["libraries"]=new JsonArray();
            core["mal"]!["entries"]=new JsonObject();core["mal"]!["versions"]=new JsonObject();
            Exec(db,tx,"INSERT INTO profiles VALUES($s,$p,$r,$h,3)",("$s",s.S),("$p",s.P),("$r",revision),("$h",CanonNode(core)));
            foreach(var row in libraryRows)
            {
                Exec(db,tx,"INSERT OR IGNORE INTO shared_libraries VALUES($s,$id,$h,$j)",("$s",s.S),("$id",row.Id),("$h",Hash(row.Common)),("$j",row.Common));
                Exec(db,tx,"INSERT INTO profile_libraries VALUES($s,$p,$id,$o,$h,$j)",("$s",s.S),("$p",s.P),("$id",row.Id),("$o",row.Ordinal),("$h",Hash(row.Common)),("$j",row.Personal));
            }
            var archive=header.GetProperty("mal");
            foreach(var entry in archive.GetProperty("entries").EnumerateObject())
                Exec(db,tx,"INSERT INTO profile_mal_entries VALUES($s,$p,$id,$e,$v)",("$s",s.S),("$p",s.P),("$id",entry.Name),
                    ("$e",Canon(entry.Value)),("$v",archive.GetProperty("versions").GetProperty(entry.Name).GetRawText()));
            Seed(db,tx,s,oldRoot);Seed(db,tx,s,oldSeason);Seed(db,tx,s,otherRow);
            foreach(var (key,value) in views)Exec(db,tx,"INSERT INTO profile_carousel_views VALUES($s,$p,$key,$json)",("$s",s.S),("$p",s.P),("$key",key),("$json",value));
            Exec(db,tx,"INSERT INTO profile_validation VALUES($s,$p,$r,'{}','fixture')",("$s",s.S),("$p",s.P),("$r",revision));
        },new(true,[new(root,Ms(1)),new(untouched,Ms(2))]));
        var before=Header(a);var oldRevision=Rev(a);var oldCore=Core(a);var oldMal=Mal(a,1);var otherMal=Mal(a,2);
        var b0=store.GetState(b);var bRev=Rev(b);
        Check(store.Append(a,new(Guid.NewGuid(),Domain.Mal,EventKind.Invalidate,root,MalSourceKey.Encode(101,1)))==AppendResult.Added,"source event");
        var batchA=store.Capture(a)!;var plan=store.PlanIncremental(batchA,(s,d,id,h,c)=>[root]).Plan!;
        var resume=store.CalculateResume(plan,before,new(a,true,Resume()),(s,id,c)=>null).Patch!;
        var pending=store.CalculatePending(plan,before,new Dictionary<Guid,int>(),new(a,101,true,[root],Pending(),new Dictionary<Guid,int>()),(s,id,c)=>null).Patch!;
        var composed=store.ComposeCoreHeader(plan,before,resume,pending,new(batchA,true,Archive(3)),(s,account,id,current,c)=>[root]);
        Check(composed.Status==HeaderStatus.Ready,"real core draft");
        var draft=composed.Draft!;
        var calc=store.CalculateFamilyRows(plan,(s,id,c)=>new(a,root,[oldRoot,oldSeason]),(s,id,c)=>new(a,root,[newRoot,newSeason]));
        Check(calc.Status==PlanStatus.Ready,"real row delta");
        var rows=calc.Patch!;
        using var draftDoc=JsonDocument.Parse(draft.Json);
        var calculated=store.CalculateFamilyViews(rows,before,draftDoc.RootElement,now);
        Check(calculated.Status==PlanStatus.Ready,"real view delta");
        var membership=calculated.Patch!;
        Check(membership.Deadlines.Count==1,"bounded membership");
        var observation=new ProjectionObservation(draft,rows,true,cps,[],[]);
        Check(store.CommitProjection(observation with {Complete=false},before,()=>now).Status==CommitResult.Ineligible&&store.GetState(a)==batchA.Base,"incomplete source attestation refused");
        Check(store.CommitProjection(observation with {Checkpoints=cps.Take(8).ToArray()},before,()=>now).Status==CommitResult.Ineligible,"missing domain refused");
        Check(store.CommitProjection(observation with {Rows=rows with {Plan=plan with {}}},before,()=>now).Status==CommitResult.Ineligible,"mixed plan refused");
        Check(store.ReadProjectionSeal(a) is null&&store.ReadProjectionSeal(b) is null,"legacy evidence is not an engine seal");
        Sql("CREATE TRIGGER forbid_other_mal BEFORE UPDATE ON profile_mal_entries WHEN OLD.profile='"+b.P+"' OR OLD.mal_id='2' BEGIN SELECT RAISE(ABORT,'unrelated archive'); END;");
        Sql("CREATE TRIGGER reject_seal BEFORE UPDATE ON profile_validation BEGIN SELECT RAISE(ABORT,'evidence fault'); END;");
        bool failed=false;try{store.CommitProjection(observation,before,()=>now);}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==batchA.Base&&Rev(a)==oldRevision&&Core(a)==oldCore&&Mal(a,1)==oldMal&&Read(a,added)==""&&
            Scalar(a,"SELECT revision FROM profile_validation WHERE server=$s AND profile=$p")==oldRevision,"evidence fault rolls back revision, rows, archive, journal and previous evidence");
        Sql("DROP TRIGGER reject_seal;");
        int ticks=0;
        failed=false;try{store.CommitProjection(observation,before,()=>++ticks>=3?now.AddDays(1):now);}catch(InvalidDataException){failed=true;}
        Check(failed&&store.GetState(a)==batchA.Base&&Rev(a)==oldRevision,"deadline crossing before seal rolls back");
        var result=store.CommitProjection(observation,before,()=>now);
        Check(result.Status==CommitResult.Committed&&result.Header is {MalWrites:1,Count:3},"coordinator committed exact components");
        var written=result.Header!;
        Check(written.NextCheck==Ms(2)&&written.Revision==Revision(written.FullHeader,newRoot,newSeason,otherRow)&&Rev(a)==written.Revision,"production revision and global deadline");
        Check(Mal(a,1)!=oldMal&&Mal(a,2)==otherMal&&Rev(b)==bRev&&Mal(b,1)==oldMal&&store.GetState(b)==b0,"other profile and entry unchanged");
        var seal=store.ReadProjectionSeal(a);
        Check(seal is {Version:2}&&seal.Revision==written.Revision&&seal.Cursor==batchA.Base.Head&&seal.Generation==batchA.Base.Generation+1&&seal.Checkpoints.Length==9,"new evidence binds committed state");
        Check(store.ReadProjectionSeal(b) is null,"no seal leaked to sibling");
        Check(store.CommitProjection(observation,before,()=>now).Status==CommitResult.Superseded,"stale coordinator rejected");
        var reopened=new EngineStore(path,32);reopened.Initialize();
        Check(reopened.ReadProjectionSeal(a)?.Revision==written.Revision,"seal survives reopening");
        // New event with identical projection: update checkpoints/cursor and
        // evidence, not the content generation or wire revision.
        Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,root,episode))==AppendResult.Added,"no-op signal");
        Check(store.ReadProjectionSeal(a) is null,"pending event invalidates clean seal read");
        var batch2=store.Capture(a)!;var plan2=store.PlanIncremental(batch2,(s,d,id,h,c)=>[root]).Plan!;
        using var priorDoc=JsonDocument.Parse(written.FullHeader);var prior=priorDoc.RootElement;
        var resume2=store.CalculateResume(plan2,prior,new(a,true,Resume()),(s,id,c)=>null).Patch!;
        var pending2=store.CalculatePending(plan2,prior,new Dictionary<Guid,int>(),new(a,101,true,[root],Pending(),new Dictionary<Guid,int>()),(s,id,c)=>null).Patch!;
        var draft2=store.ComposeCoreHeader(plan2,prior,resume2,pending2,new(batch2,true,Archive(3)),(s,account,id,current,c)=>[root]).Draft!;
        var rows2=store.CalculateFamilyRows(plan2,(s,id,c)=>new(a,root,[newRoot,newSeason]),(s,id,c)=>new(a,root,[newRoot,newSeason])).Patch!;
        var cps2=cps.Select(c=>c.Domain==Domain.NativeUser?c with {Fingerprint=new string('b',64)}:c).ToArray();
        // No-op must not even rewrite the derived rank tables.
        foreach(var table in new[]{"united_view_latest","united_view_history_rank","united_mal_frame_read","united_mal_frame_state"})
            foreach(var op in new[]{"INSERT","UPDATE","DELETE"})
                Sql("CREATE TRIGGER forbid_noop_"+table+"_"+op+" BEFORE "+op+" ON "+table+" BEGIN SELECT RAISE(ABORT,'no-op rank write'); END;");
        var result2=store.CommitProjection(new(draft2,rows2,true,cps2,[],[]),prior,()=>now);
        foreach(var table in new[]{"united_view_latest","united_view_history_rank","united_mal_frame_read","united_mal_frame_state"})
            foreach(var op in new[]{"INSERT","UPDATE","DELETE"})Sql("DROP TRIGGER forbid_noop_"+table+"_"+op);
        Check(result2.Status==CommitResult.Committed,"no-op preserves every rank without writes");
        Check(result2.Status==CommitResult.Committed&&result2.Header!.Revision==written.Revision&&store.GetState(a).Generation==batch2.Base.Generation&&store.GetState(a).Cursor==batch2.Base.Head,"no-op advances cursor but not content generation");
        Check(store.ReadProjectionSeal(a)?.Checkpoints.Single(c=>c.Domain==Domain.NativeUser).Fingerprint==new string('b',64),"fresh evidence on no-op");
        // A genuine MAL event changes one archive status and no media rows.
        // Then change only progress; status receipts must remain untouched.
        string MalStatusReceipt(int id)=>Scalar(a,"SELECT receipt FROM united_mal_frame_read WHERE server=$s AND profile=$p AND mal_id="+id);
        var original1=MalStatusReceipt(1);var original2=MalStatusReceipt(2);
        ProjectionCommit ArchiveChange(ProjectionCommit previousCommit)
        {
            Check(store.Append(a,new(Guid.NewGuid(),Domain.Mal,EventKind.Invalidate,root,MalSourceKey.Encode(101,1)))==AppendResult.Added,"targeted MAL event");
            var batch=store.Capture(a)!;var p=store.PlanIncremental(batch,(s,d,id,h,c)=>[root]).Plan!;
            using var doc=JsonDocument.Parse(previousCommit.Header!.FullHeader);var h=doc.RootElement;
            var res=store.CalculateResume(p,h,new(a,true,Resume()),(s,id,c)=>null).Patch!;
            var pen=store.CalculatePending(p,h,new Dictionary<Guid,int>(),new(a,101,true,[root],Pending(),new Dictionary<Guid,int>()),(s,id,c)=>null).Patch!;
            var d=store.ComposeCoreHeader(p,h,res,pen,new(batch,true,Archive(archiveProgress)),(s,account,id,current,c)=>[root]).Draft!;
            var patch=store.CalculateFamilyRows(p,(s,id,c)=>new(a,root,[newRoot,newSeason]),(s,id,c)=>new(a,root,[newRoot,newSeason])).Patch!;
            Check(d.ChangedMalIds.SequenceEqual([1])&&patch.Upserts.Count==0,"exact MAL delta without row changes");
            return store.CommitProjection(new(d,patch,true,cps2,[],[]),h,()=>now);
        }
        foreach(var op in new[]{"INSERT","UPDATE","DELETE"})
            Sql("CREATE TRIGGER forbid_other_status_"+op+" BEFORE "+op+" ON united_mal_frame_read WHEN "+
                (op=="INSERT"?"NEW":"OLD")+".mal_id=2 BEGIN SELECT RAISE(ABORT,'unrelated MAL status'); END;");
        statusOne="completed";
        result2=ArchiveChange(result2);
        Check(result2.Status==CommitResult.Committed&&MalStatusReceipt(1)!=original1&&MalStatusReceipt(2)==original2&&
            Scalar(a,"SELECT status FROM united_mal_frame_read WHERE server=$s AND profile=$p AND mal_id=1")=="completed",
            "one MAL status changes without touching other receipt");
        foreach(var op in new[]{"INSERT","UPDATE","DELETE"})Sql("DROP TRIGGER forbid_other_status_"+op);
        var changedReceipt=MalStatusReceipt(1);
        foreach(var op in new[]{"INSERT","UPDATE","DELETE"})
            Sql("CREATE TRIGGER forbid_progress_status_"+op+" BEFORE "+op+" ON united_mal_frame_read BEGIN SELECT RAISE(ABORT,'progress-only status write'); END;");
        archiveProgress=4;
        result2=ArchiveChange(result2);
        Check(result2.Status==CommitResult.Committed&&MalStatusReceipt(1)==changedReceipt&&MalStatusReceipt(2)==original2,
            "MAL progress-only change does not rewrite status receipts");
        foreach(var op in new[]{"INSERT","UPDATE","DELETE"})Sql("DROP TRIGGER forbid_progress_status_"+op);
        // Time-only path after a genuine sealed source update.
        string View(string key)=>Scalar(a,"SELECT members_json FROM profile_carousel_views WHERE server=$s AND profile=$p AND view_key='"+key+"'");
        var afterNoop=store.ReadProjectionSeal(a)!;
        string MalReceipt(int id)=>Scalar(a,"SELECT receipt FROM united_mal_frame_read WHERE server=$s AND profile=$p AND mal_id="+id);
        var receipt1=MalReceipt(1);var receipt2=MalReceipt(2);
        Check(receipt1.Length==64&&receipt2.Length==64,"two scoped MAL receipts exist");
        foreach(var op in new[]{"INSERT","UPDATE","DELETE"})
            Sql("CREATE TRIGGER forbid_timed_mal_frame_"+op+" BEFORE "+op+" ON united_mal_frame_read BEGIN SELECT RAISE(ABORT,'time MAL receipt write'); END;");
        var timedBase=store.GetState(a);
        Check(store.AppendCarouselDue(a,timedBase,Ms(2),now.AddDays(2))==IngressResult.Recorded,"time signal on sealed profile");
        var timeBatch=store.Capture(a)!;using var timeHeader=JsonDocument.Parse(result2.Header!.FullHeader);
        int reads=0;
        FamilyProjection? ReadDue(Scope s,Guid id,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();reads++;
            if(s!=a||id!=untouched)throw new Exception("Unexpected due family");
            return new(a,id,[otherRow]);
        }
        Sql("CREATE TRIGGER forbid_timed_rows BEFORE UPDATE ON profile_items BEGIN SELECT RAISE(ABORT,'time row update'); END;");
        Sql("CREATE TRIGGER forbid_timed_rows_delete BEFORE DELETE ON profile_items BEGIN SELECT RAISE(ABORT,'time row delete'); END;");
        Sql("CREATE TRIGGER forbid_timed_rows_insert BEFORE INSERT ON profile_items BEGIN SELECT RAISE(ABORT,'time row insert'); END;");
        Sql("CREATE TRIGGER forbid_timed_mal BEFORE UPDATE ON profile_mal_entries BEGIN SELECT RAISE(ABORT,'time archive update'); END;");
        var timeRevision=Rev(a);
        Sql("CREATE TRIGGER reject_time_seal BEFORE UPDATE ON profile_validation BEGIN SELECT RAISE(ABORT,'time evidence fault'); END;");
        failed=false;try{store.CommitTimedProjection(timeBatch,timeHeader.RootElement,ReadDue,()=>now.AddDays(2));}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==timeBatch.Base&&Rev(a)==timeRevision&&View(timedKey)=="[]","timed seal failure rolls back");
        Sql("DROP TRIGGER reject_time_seal;");
        failed=false;try{store.CommitTimedProjection(timeBatch,timeHeader.RootElement,(s,id,c)=>{
            var changed=JsonNode.Parse(otherRow.GetRawText())!.AsObject();changed["title"]="not committed";
            return new(a,id,[JsonSerializer.SerializeToElement(changed)]);
        },()=>now.AddDays(2));}catch(InvalidDataException){failed=true;}
        Check(failed&&store.GetState(a)==timeBatch.Base&&Rev(a)==timeRevision,"uncommitted family rejected");
        reads=0;
        // A time-only edit may rebind the revision, but may not delete or
        // regenerate an unrelated library rank or change its ordered IDs.
        var libraryKey="library:"+lib.ToString("N");
        string RankIds()=>Scalar(a,"SELECT ids FROM united_view_latest WHERE server=$s AND profile=$p AND view_key='"+libraryKey+"'");
        var oldRank=RankIds();Check(oldRank.Length>0,"fixture has reusable library rank");
        Sql("CREATE TRIGGER preserve_library_rank_delete BEFORE DELETE ON united_view_latest WHEN OLD.view_key='"+libraryKey+"' BEGIN SELECT RAISE(ABORT,'unaffected rank deleted'); END;");
        Sql("CREATE TRIGGER preserve_library_rank_insert BEFORE INSERT ON united_view_latest WHEN NEW.view_key='"+libraryKey+"' BEGIN SELECT RAISE(ABORT,'unaffected rank rebuilt'); END;");
        Sql("CREATE TRIGGER preserve_library_rank_ids BEFORE UPDATE OF ids ON united_view_latest WHEN OLD.view_key='"+libraryKey+"' BEGIN SELECT RAISE(ABORT,'unaffected rank reordered'); END;");
        var timed=store.CommitTimedProjection(timeBatch,timeHeader.RootElement,ReadDue,()=>now.AddDays(2));
        Check(RankIds()==oldRank&&Scalar(a,"SELECT revision FROM united_view_latest WHERE server=$s AND profile=$p AND view_key='"+libraryKey+"'")==timed.Header!.Revision,"time-only commit rebinds unchanged rank without recalculation");
        Sql("DROP TRIGGER preserve_library_rank_delete;");Sql("DROP TRIGGER preserve_library_rank_insert;");Sql("DROP TRIGGER preserve_library_rank_ids;");
        Check(timed.Status==CommitResult.Committed&&timed.Header!.NextCheck==Ms(4)&&timed.Header.Revision!=timeRevision&&View(timedKey)=="[]"&&reads==1,"deadline-only revision with one due family");
        var afterTime=store.ReadProjectionSeal(a)!;
        Check(afterTime.Checkpoints.Where(c=>c.Domain!=Domain.Carousel).SequenceEqual(afterNoop.Checkpoints.Where(c=>c.Domain!=Domain.Carousel))&&
            afterTime.Checkpoints.Single(c=>c.Domain==Domain.Carousel)!=afterNoop.Checkpoints.Single(c=>c.Domain==Domain.Carousel),"only derivative checkpoint changed");
        Check(store.CommitTimedProjection(timeBatch,timeHeader.RootElement,ReadDue,()=>now.AddDays(2)).Status==CommitResult.Superseded,"stale time commit refused");
        Check(store.AppendCarouselDue(a,store.GetState(a),Ms(4),now.AddDays(4))==IngressResult.Recorded,"next time signal");
        var timeBatch2=store.Capture(a)!;using var timeHeader2=JsonDocument.Parse(timed.Header!.FullHeader);
        ticks=0;
        failed=false;try{store.CommitTimedProjection(timeBatch2,timeHeader2.RootElement,ReadDue,()=>++ticks>=3?now.AddDays(6):now.AddDays(4));}catch(InvalidDataException){failed=true;}
        Check(failed&&store.GetState(a)==timeBatch2.Base&&Rev(a)==timed.Header.Revision&&View(timedKey)=="[]","next boundary during commit rolls back changed view");
        reads=0;
        var timed2=store.CommitTimedProjection(timeBatch2,timeHeader2.RootElement,ReadDue,()=>now.AddDays(4));
        Check(timed2.Status==CommitResult.Committed&&timed2.Header!.NextCheck==Ms(6)&&View(timedKey)!="[]"&&reads==1,"time membership enters and next deadline advances");
        Check(timed2.Header!.Revision==Revision(timed2.Header.FullHeader,newRoot,newSeason,otherRow)&&Mal(a,2)==otherMal&&Rev(b)==bRev&&store.GetState(b)==b0,"exact timed revision and isolation");
        Check(store.ReadProjectionSeal(a)?.Revision==timed2.Header.Revision,"timed seal binds new revision");
        Check(MalReceipt(1)==receipt1&&MalReceipt(2)==receipt2&&Scalar(a,"SELECT revision FROM united_mal_frame_state WHERE server=$s AND profile=$p")==timed2.Header!.Revision,
            "time-only revision advances MAL stamp without writing any status");
        foreach(var op in new[]{"INSERT","UPDATE","DELETE"})Sql("DROP TRIGGER forbid_timed_mal_frame_"+op);
        // Shared metadata backlog consumes only receipt roots, preserving the
        // old profile until the exact per-profile transaction succeeds.
        var rebaseBefore=store.GetState(a);var rebaseSeal=store.ReadProjectionSeal(a)!;
        using var sharedHeader=JsonDocument.Parse(timed2.Header.FullHeader);
        var sharedBefore=sharedHeader.RootElement;
        var sharedCps=rebaseSeal.Checkpoints.Select(c=>c.Domain==Domain.Metadata?c with {Fingerprint=new string('c',64)}:c).ToArray();
        void SharedSignal()
        {
            Check(store.Append(a.Shared,new(Guid.NewGuid(),Domain.Metadata,EventKind.Invalidate,root,episode))==AppendResult.Added,"shared source notification");
            Check(store.CommitSharedMetadata(store.Capture(a.Shared)!,(s,id,h,c)=>new([root],new string('c',64)),new string('c',64))==CommitResult.Committed,"shared source receipt");
        }
        SharedSignal();
        Check(store.GetState(a)==rebaseBefore&&store.ReadProjectionSeal(a) is null&&store.Capture(a) is null,"shared backlog blocks regular clean read");
        Check(store.PlanSharedRebase(b).Status==PlanStatus.Reconcile,"unsealed sibling cannot rebase");
        var renamed=JsonNode.Parse(newRoot.GetRawText())!.AsObject();
        renamed["title"]="Shared title update";
        renamed["date_added"]="2026-02-01";
        renamed["watch"]!["malId"]=3;
        renamed["card"]!["title"]="Shared title update";
        renamed["facts"]!["title"]="Shared title update";
        renamed["cardVariants"]!["anime"]!["title"]="Shared title update";
        var renamedRoot=JsonSerializer.SerializeToElement(renamed);
        ProjectionObservation RebaseObservation(JsonElement header,JsonElement oldRow,JsonElement[] currentRows)
        {
            var p=store.PlanSharedRebase(a);
            Check(p.Status==PlanStatus.Ready&&p.Plan!.Families.SequenceEqual([root]),"receipt plans only changed family");
            var p2=p.Plan!;
            var r=store.CalculateResume(p2,header,new(a,true,Resume()),(s,id,c)=>null).Patch!;
            var q=store.CalculatePending(p2,header,new Dictionary<Guid,int>(),new(a,101,true,[root],Pending(),new Dictionary<Guid,int>()),(s,id,c)=>null).Patch!;
            var d=store.ComposeCoreHeader(p2,header,r,q,new(p2.Batch,true,Archive(archiveProgress)),(s,account,id,current,c)=>[root]).Draft!;
            var diff=store.CalculateFamilyRows(p2,(s,id,c)=>{
                Check(s==a&&id==root,"old profile family only");return new(a,root,[oldRow,newSeason]);
            },(s,id,c)=>{
                Check(s==a&&id==root,"current profile family only");return new(a,root,currentRows);
            });
            Check(diff.Status==PlanStatus.Ready,"shared rebase row delta");
            return new(d,diff.Patch!,true,sharedCps,[],[]);
        }
        // Time-only triggers are intentionally removed before a metadata write.
        Sql("DROP TRIGGER forbid_timed_rows; DROP TRIGGER forbid_timed_rows_delete; DROP TRIGGER forbid_timed_rows_insert; DROP TRIGGER forbid_timed_mal;");
        var rb=RebaseObservation(sharedBefore,newRoot,[renamedRoot,newSeason]);
        Check(store.CommitProjection(rb,sharedBefore,()=>now.AddDays(4)).Status==CommitResult.Ineligible,"generic private commit cannot bypass shared generation");
        var incompletePlan=rb.Draft.Plan with {Families=[]};
        Check(store.CommitSharedRebase(rb with {Draft=rb.Draft with {Plan=incompletePlan},Rows=rb.Rows with {Plan=incompletePlan}},sharedBefore,()=>now.AddDays(4)).Status==CommitResult.Ineligible,"missing receipt root refused");
        SharedSignal();
        Check(store.CommitSharedRebase(rb,sharedBefore,()=>now.AddDays(4)).Status==CommitResult.Superseded,"new shared generation invalidates calculation");
        rb=RebaseObservation(sharedBefore,newRoot,[renamedRoot,newSeason]);
        Sql("CREATE TRIGGER reject_rebase_seal BEFORE UPDATE ON profile_validation BEGIN SELECT RAISE(ABORT,'rebase fault'); END;");
        failed=false;try{store.CommitSharedRebase(rb,sharedBefore,()=>now.AddDays(4));}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==rebaseBefore&&Rev(a)==timed2.Header.Revision&&Read(a,root)==Canon(newRoot),"shared rebase failure leaves old generation and rows");
        Sql("DROP TRIGGER reject_rebase_seal;");
        var changedLibraryKey="library:"+secondLib.ToString("N");
        string RankFor(string k)=>Scalar(a,"SELECT ids FROM united_view_latest WHERE server=$s AND profile=$p AND view_key='"+k+"'");
        Check(RankFor(changedLibraryKey)==root.ToString("N"),"fixture has affected rank without membership edit");
        var untouchedRank=RankFor(libraryKey);
        Sql("CREATE TABLE rank_rebuild_audit(view_key TEXT NOT NULL);");
        Sql("CREATE TRIGGER audit_rank_insert AFTER INSERT ON united_view_latest BEGIN INSERT INTO rank_rebuild_audit VALUES(NEW.view_key); END;");
        Sql("CREATE TRIGGER protect_other_rank BEFORE DELETE ON united_view_latest WHEN OLD.view_key='"+libraryKey+"' BEGIN SELECT RAISE(ABORT,'unrelated rank delete'); END;");
        Sql("CREATE TRIGGER protect_other_mal_frame BEFORE UPDATE ON united_mal_frame_read WHEN OLD.mal_id=2 BEGIN SELECT RAISE(ABORT,'unrelated MAL receipt'); END;");
        Sql("CREATE TRIGGER protect_other_mal_delete BEFORE DELETE ON united_mal_frame_read WHEN OLD.mal_id=2 BEGIN SELECT RAISE(ABORT,'unrelated MAL receipt'); END;");
        var rebased=store.CommitSharedRebase(rb,sharedBefore,()=>now.AddDays(4));
        Check(MalReceipt(1)==receipt1&&MalReceipt(2)==receipt2&&MalReceipt(3).Length==64&&
            Scalar(a,"SELECT status FROM united_mal_frame_read WHERE server=$s AND profile=$p AND mal_id=3")=="absent",
            "remapping adds exact absent receipt and retains shared old ID");
        Sql("DROP TRIGGER protect_other_mal_frame; DROP TRIGGER protect_other_mal_delete;");
        Check(Scalar(a,"SELECT COUNT(*) FROM rank_rebuild_audit WHERE view_key='"+changedLibraryKey+"'")=="1"&&
            Scalar(a,"SELECT COUNT(*) FROM rank_rebuild_audit WHERE view_key='"+libraryKey+"'")=="0"&&
            RankFor(libraryKey)==untouchedRank&&RankFor(changedLibraryKey)==root.ToString("N"),"changed row with stable membership rebuilds only affected rank");
        Sql("DROP TRIGGER protect_other_rank; DROP TRIGGER audit_rank_insert; DELETE FROM rank_rebuild_audit;");
        Check(rebased.Status==CommitResult.Committed&&rebased.Header!.Revision==Revision(rebased.Header.FullHeader,renamedRoot,newSeason,otherRow),"shared metadata update commits exact profile revision");
        Check(store.GetState(a).SharedGeneration==store.GetState(a.Shared).Generation&&store.ReadProjectionSeal(a)?.Revision==rebased.Header!.Revision,"seal and shared generation advanced atomically");
        Check(store.GetState(b)==b0&&Rev(b)==bRev&&Mal(a,2)==otherMal&&Read(a,untouched)==Canon(otherRow),"sibling and unaffected production preserved");
        Check(store.CommitSharedRebase(rb,sharedBefore,()=>now.AddDays(4)).Status==CommitResult.Superseded,"stale rebase cannot replay");
        // A shared invalidation without changed wire content advances only
        // shared generation and the new seal, not private content generation.
        SharedSignal();
        using var noopHeader=JsonDocument.Parse(rebased.Header!.FullHeader);
        var noChangeBase=store.GetState(a);
        rb=RebaseObservation(noopHeader.RootElement,renamedRoot,[renamedRoot,newSeason]);
        // A corrupt old receipt cannot be relabeled as valid, even on an
        // otherwise identical source observation. Repair just that view.
        Sql("UPDATE united_view_latest SET receipt='bad' WHERE server='"+a.S+"' AND profile='"+a.P+"' AND view_key='"+libraryKey+"'");
        Sql("CREATE TRIGGER audit_rank_insert AFTER INSERT ON united_view_latest BEGIN INSERT INTO rank_rebuild_audit VALUES(NEW.view_key); END;");
        var noChange=store.CommitSharedRebase(rb,noopHeader.RootElement,()=>now.AddDays(4));
        Check(Scalar(a,"SELECT COUNT(*) FROM rank_rebuild_audit WHERE view_key='"+libraryKey+"'")=="1"&&
            Scalar(a,"SELECT COUNT(*) FROM rank_rebuild_audit WHERE view_key='"+changedLibraryKey+"'")=="0"&&
            RankFor(libraryKey)==untouchedRank&&Scalar(a,"SELECT receipt FROM united_view_latest WHERE server=$s AND profile=$p AND view_key='"+libraryKey+"'")!="bad",
            "corrupt rank repaired without rebuilding another view");
        Sql("DROP TRIGGER audit_rank_insert; DROP TABLE rank_rebuild_audit;");
        Check(noChange.Status==CommitResult.Committed&&noChange.Header!.Revision==rebased.Header.Revision&&
            store.GetState(a).Generation==noChangeBase.Generation&&store.GetState(a).SharedGeneration==store.GetState(a.Shared).Generation,"unchanged content advances shared generation only");
        // Private playback and shared metadata must be consumed together.
        SharedSignal();
        Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,untouched))==AppendResult.Added,"mixed private signal");
        Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,root,episode))==AppendResult.Added,"overlapping private/shared family");
        Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,untouched))==AppendResult.Added,"repeated private signal");
        Check(store.Capture(a) is null&&store.PlanSharedRebase(a).Status==PlanStatus.Reconcile,"single path cannot consume half of mixed work");
        using var mixedHeader=JsonDocument.Parse(noChange.Header!.FullHeader);
        var mixedOld=mixedHeader.RootElement;
        var renamedAgain=JsonNode.Parse(renamedRoot.GetRawText())!.AsObject();
        renamedAgain["title"]="Mixed shared title";
        renamedAgain["card"]!["title"]="Mixed shared title";
        renamedAgain["facts"]!["title"]="Mixed shared title";
        renamedAgain["cardVariants"]!["anime"]!["title"]="Mixed shared title";
        var mixedRoot=JsonSerializer.SerializeToElement(renamedAgain);
        var progressed=JsonNode.Parse(otherRow.GetRawText())!.AsObject();
        progressed["history"]!["count"]=42;
        progressed["card"]!["progress"]=42;
        var mixedOther=JsonSerializer.SerializeToElement(progressed);
        ProjectionObservation MixedObservation()
        {
            int resolved=0;
            var p=store.PlanMixedShared(a,(s,d,id,h,c)=>{
                Check(s==a&&d==Domain.NativeUser,"scoped private resolver");
                resolved++;return id==episode?[root]:[untouched];
            });
            Check(p.Status==PlanStatus.Ready&&p.Plan!.Families.ToHashSet().SetEquals([root,untouched])&&
                p.Plan.Domains.SequenceEqual([Domain.Metadata,Domain.NativeUser])&&resolved==2,"mixed plan deduplicates shared and private roots and source events");
            var p2=p.Plan!;
            var r=store.CalculateResume(p2,mixedOld,new(a,true,Resume()),(s,id,c)=>null).Patch!;
            var q=store.CalculatePending(p2,mixedOld,new Dictionary<Guid,int>(),new(a,101,true,p2.Families,Pending(),new Dictionary<Guid,int>()),(s,id,c)=>null).Patch!;
            var d=store.ComposeCoreHeader(p2,mixedOld,r,q,new(p2.Batch,true,Archive(archiveProgress)),(s,account,id,current,c)=>[root]).Draft!;
            int reads=0;
            var diff=store.CalculateFamilyRows(p2,(s,id,c)=>{reads++;return new(a,id,id==root?[renamedRoot,newSeason]:[otherRow]);},
                (s,id,c)=>{reads++;return new(a,id,id==root?[mixedRoot,newSeason]:[mixedOther]);});
            Check(diff.Status==PlanStatus.Ready&&diff.Patch!.Upserts.Count==2&&reads==4,"each affected family read once per side");
            return new(d,diff.Patch!,true,sharedCps,[],[]);
        }
        var mixed=MixedObservation();
        var mixedBase=store.GetState(a);
        Check(store.CommitSharedRebase(mixed,mixedOld,()=>now.AddDays(4)).Status==CommitResult.Ineligible,"pure shared commit cannot consume mixed batch");
        var badPlan=mixed.Draft.Plan with {Families=[root]};
        Check(store.CommitMixedShared(mixed with {Draft=mixed.Draft with {Plan=badPlan},Rows=mixed.Rows with {Plan=badPlan}},mixedOld,()=>now.AddDays(4)).Status==CommitResult.Ineligible,"missing private root rejected");
        var fakeBatch=mixed.Draft.Plan.Batch with {Entries=mixed.Draft.Plan.Batch.Entries.Skip(1).ToArray()};
        var fakePlan=mixed.Draft.Plan with {Batch=fakeBatch};
        Check(store.CommitMixedShared(mixed with {Draft=mixed.Draft with {Plan=fakePlan},Rows=mixed.Rows with {Plan=fakePlan}},mixedOld,()=>now.AddDays(4)).Status==CommitResult.Ineligible,"truncated private journal rejected");
        Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,untouched))==AppendResult.Added,"private event during mixed calculation");
        Check(store.CommitMixedShared(mixed,mixedOld,()=>now.AddDays(4)).Status==CommitResult.Superseded,"new private event supersedes mixed work");
        mixed=MixedObservation();mixedBase=store.GetState(a);
        Sql("CREATE TRIGGER reject_mixed_seal BEFORE UPDATE ON profile_validation BEGIN SELECT RAISE(ABORT,'mixed fault'); END;");
        failed=false;try{store.CommitMixedShared(mixed,mixedOld,()=>now.AddDays(4));}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==mixedBase&&Rev(a)==noChange.Header.Revision&&Read(a,root)==Canon(renamedRoot)&&Read(a,untouched)==Canon(otherRow),"mixed rollback preserves both cursors and rows");
        Sql("DROP TRIGGER reject_mixed_seal;");
        var mixedDone=store.CommitMixedShared(mixed,mixedOld,()=>now.AddDays(4));
        Check(mixedDone.Status==CommitResult.Committed&&mixedDone.Header!.Revision==Revision(mixedDone.Header.FullHeader,mixedRoot,newSeason,mixedOther),"mixed exact revision");
        Check(store.GetState(a).Cursor==mixedBase.Head&&store.GetState(a).SharedGeneration==store.GetState(a.Shared).Generation&&
            store.ReadProjectionSeal(a)?.Revision==mixedDone.Header!.Revision&&store.GetState(b)==b0&&Rev(b)==bRev,"both streams and seal committed atomically, sibling unchanged");
        Check(store.CommitMixedShared(mixed,mixedOld,()=>now.AddDays(4)).Status==CommitResult.Superseded,"mixed batch cannot replay");
        renamedRoot=mixedRoot;otherRow=mixedOther;noChange=mixedDone;
        // Three streams, including a due root not present in the source plan.
        using var tripleHeader=JsonDocument.Parse(noChange.Header!.FullHeader);
        var tripleOld=tripleHeader.RootElement;
        Check(store.AppendCarouselDue(a,store.GetState(a),Ms(6),now.AddDays(6))==IngressResult.Recorded,"mixed explicit time signal");
        SharedSignal();
        Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,root,episode))==AppendResult.Added,"mixed private playback signal");
        var triplePlan=store.PlanMixedShared(a,(s,d,id,h,c)=>[root]);
        Check(triplePlan.Status==PlanStatus.Ready&&triplePlan.Plan!.TemporalDue&&triplePlan.Plan.Families.SequenceEqual([root]),"source plan excludes special time address");
        var expanded=store.ExpandTemporalPlan(triplePlan.Plan!,now.AddDays(6));
        Check(expanded.Status==PlanStatus.Ready&&expanded.Plan!.Families.ToHashSet().SetEquals([root,untouched])&&
            expanded.Plan.Domains.SequenceEqual([Domain.Metadata,Domain.NativeUser,Domain.Carousel]),"due root joins source families once");
        var nextRootNode=JsonNode.Parse(renamedRoot.GetRawText())!.AsObject();
        nextRootNode["history"]!["count"]=99;
        var nextRoot=JsonSerializer.SerializeToElement(nextRootNode);
        var nextOtherNode=JsonNode.Parse(otherRow.GetRawText())!.AsObject();
        nextOtherNode["facts"]!["last_played"]=now.AddDays(6).ToString("O");
        var nextOther=JsonSerializer.SerializeToElement(nextOtherNode);
        ProjectionObservation TimedMixedObservation(IncrementalPlan p,JsonElement header,JsonElement beforeRoot,
            JsonElement beforeOther,JsonElement currentRoot,JsonElement currentOther)
        {
            var r=store.CalculateResume(p,header,new(a,true,Resume()),(s,id,c)=>null).Patch!;
            var q=store.CalculatePending(p,header,new Dictionary<Guid,int>(),new(a,101,true,p.Families,Pending(),new Dictionary<Guid,int>()),(s,id,c)=>null).Patch!;
            var d=store.ComposeCoreHeader(p,header,r,q,new(p.Batch,true,Archive(archiveProgress)),(s,account,id,current,c)=>[root]).Draft!;
            int reads=0;
            var diff=store.CalculateFamilyRows(p,(s,id,c)=>{reads++;return new(a,id,id==root?[beforeRoot,newSeason]:[beforeOther]);},
                (s,id,c)=>{reads++;return new(a,id,id==root?[currentRoot,newSeason]:[currentOther]);});
            Check(diff.Status==PlanStatus.Ready&&reads==4,"mixed temporal reads each family once per side");
            return new(d,diff.Patch!,true,sharedCps,[],[]);
        }
        var triple=TimedMixedObservation(expanded.Plan!,tripleOld,renamedRoot,otherRow,nextRoot,nextOther);
        var tripleBase=store.GetState(a);var tripleRev=Rev(a);
        Check(store.CommitMixedShared(triple,tripleOld,()=>now.AddDays(6)).Status==CommitResult.Ineligible,"source-only path cannot consume time event");
        Sql("CREATE TRIGGER reject_triple_seal BEFORE UPDATE ON profile_validation BEGIN SELECT RAISE(ABORT,'triple fault'); END;");
        failed=false;try{store.CommitMixedTemporal(triple,tripleOld,()=>now.AddDays(6));}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==tripleBase&&Rev(a)==tripleRev&&View(timedKey)!="[]"&&Read(a,root)==Canon(renamedRoot),"all three streams rollback together");
        Sql("DROP TRIGGER reject_triple_seal;");
        ticks=0;
        failed=false;try{store.CommitMixedTemporal(triple,tripleOld,()=>++ticks>=3?now.AddDays(8):now.AddDays(6));}catch(InvalidDataException){failed=true;}
        Check(failed&&store.GetState(a)==tripleBase&&Rev(a)==tripleRev,"new deadline during mixed transaction rolls back");
        var tripleDone=store.CommitMixedTemporal(triple,tripleOld,()=>now.AddDays(6));
        Check(tripleDone.Status==CommitResult.Committed&&tripleDone.Header!.NextCheck==Ms(8)&&View(timedKey)=="[]"&&
            tripleDone.Header.Revision==Revision(tripleDone.Header.FullHeader,nextRoot,newSeason,nextOther),"time exit and source edits in one revision");
        Check(store.GetState(a).Cursor==tripleBase.Head&&store.GetState(a).SharedGeneration==store.GetState(a.Shared).Generation&&
            store.ReadProjectionSeal(a)?.Revision==tripleDone.Header!.Revision&&store.GetState(b)==b0&&Rev(b)==bRev,"three streams and seal committed atomically");
        // Source pending before scheduler: no synthetic event needed.
        Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,root,episode))==AppendResult.Added,"source before deadline");
        Check(store.AppendCarouselDue(a,store.GetState(a),Ms(8),now.AddDays(8))==IngressResult.Superseded,"scheduler cannot append to dirty profile");
        var privateBatch=store.Capture(a)!;var privatePlan=store.PlanIncremental(privateBatch,(s,d,id,h,c)=>[root]);
        var implicitPlan=store.ExpandTemporalPlan(privatePlan.Plan!,now.AddDays(8));
        Check(implicitPlan.Status==PlanStatus.Ready&&implicitPlan.Plan!.TemporalDue&&implicitPlan.Plan.Families.ToHashSet().SetEquals([root,untouched])&&
            implicitPlan.Plan.Batch.Entries.Count==1,"implicit due roots without synthetic journal event");
        using var implicitHeader=JsonDocument.Parse(tripleDone.Header!.FullHeader);
        var implicitObs=TimedMixedObservation(implicitPlan.Plan!,implicitHeader.RootElement,nextRoot,nextOther,nextRoot,nextOther);
        var implicitDone=store.CommitMixedTemporal(implicitObs,implicitHeader.RootElement,()=>now.AddDays(8));
        Check(implicitDone.Status==CommitResult.Committed&&implicitDone.Header!.NextCheck==Ms(10)&&implicitDone.Header.Revision!=tripleDone.Header.Revision&&
            View(timedKey)=="[]"&&store.GetState(a).Cursor==privateBatch.Base.Head,"deadline-only mixed revision advances without row delta");
        renamedRoot=nextRoot;otherRow=nextOther;noChange=implicitDone;
        // Confirmed invisible/absent family: no implicit delete based on
        // shared receipt alone. Explicit authorized producer result required.
        SharedSignal();
        using var removalHeader=JsonDocument.Parse(noChange.Header!.FullHeader);
        rb=RebaseObservation(removalHeader.RootElement,renamedRoot,[]);
        Check(store.CommitSharedRebase(rb with {Complete=false},removalHeader.RootElement,()=>now.AddDays(8)).Status==CommitResult.Ineligible&&Read(a,root)!="","incomplete authorization observation cannot remove family");
        var removedShared=store.CommitSharedRebase(rb,removalHeader.RootElement,()=>now.AddDays(8));
        Check(removedShared.Status==CommitResult.Committed&&Read(a,root)==""&&Read(a,added)==""&&Read(b,root)!=""&&Read(a,untouched)==Canon(otherRow),"explicit complete absence removes only scoped family");
        Check(MalReceipt(1)==""&&MalReceipt(3)==""&&MalReceipt(2)==receipt2,"last mapped production removal deletes only unused MAL receipts");
        Sql("UPDATE profile_validation SET evidence_hash='corrupted' WHERE profile='"+a.P+"'");
        Check(store.ReadProjectionSeal(a) is null,"corrupted evidence refused");
        Console.WriteLine("All C# projection coordinator tests passed.");
    }
}
