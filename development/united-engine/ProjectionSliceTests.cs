using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
namespace MisioFlix.United.Development;
internal static class ProjectionSliceTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"projection-slice.db");
        var store=new EngineStore(path,32);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());
        var root=Guid.NewGuid();var season=Guid.NewGuid();var movie=Guid.NewGuid();var box=Guid.NewGuid();var lib=Guid.NewGuid();var collectionLib=Guid.NewGuid();var source=Guid.NewGuid();
        var key="custom:"+Guid.NewGuid().ToString("N");var emptyKey="custom:"+Guid.NewGuid().ToString("N");
        var now=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Slice read: "+label);Console.WriteLine("PASS slice read: "+label);}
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
        string Rev(Scope s)=>Scalar("SELECT revision FROM profiles WHERE "+ScopeWhere(s));
        string Count(Scope s)=>Scalar("SELECT row_count FROM profiles WHERE "+ScopeWhere(s));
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
        JsonElement Watch(JsonElement row,int id,string? local=null)
        {
            var n=JsonNode.Parse(row.GetRawText())!.AsObject();
            n["watch"]=JsonSerializer.SerializeToNode(new{anime=true,malId=id,localState=local,resuming=false});
            return JsonSerializer.SerializeToElement(n);
        }
        var movieRow=Watch(Media(movie,"Movie","Movie",[box]),101);var rootRow=Watch(Media(root,"Series","Series",[]),202);var seasonRow=Watch(Media(season,"Season","Season",[]),303,"started");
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
        store.Register(a);store.Register(b);
        Check(store.ReconcileShared(CaptureFull(a.Shared))==CommitResult.Committed,"shared setup");
        var extra=Enumerable.Range(0,1000).Select(i=>Media(Guid.NewGuid(),"Movie","Unrelated "+i,[])).ToArray();
        var all=rows.Concat(extra).ToArray();
        var built=store.ReconcileProfile(Observe(a,all),()=>now);
        Check(built.Status==CommitResult.Committed&&Count(a)=="1004","prepared 1004 rows");
        var foreignId=Guid.NewGuid();var foreign=Media(foreignId,"Movie","Only other profile",[]);
        Check(store.ReconcileProfile(Observe(b,rows.Append(foreign).ToArray()),()=>now).Status==CommitResult.Committed,"sibling setup");
        var aState=store.GetState(a);var bState=store.GetState(b);var revision=Rev(a);
        int checks=0;int guards=0;
        var auth=new SliceAuthorization(a,(candidate,ct)=>{
            ct.ThrowIfCancellationRequested();checks++;
            // Synthetic authorizer: real adapter must verify every native
            // reference and permission using the current authenticated user.
            Check(candidate.Scope==a&&candidate.MalAccount==1001,"authorizer receives exact scope and account");
            return Task.FromResult(true);
        },()=>{guards++;return true;});
        ProjectionSlice? Read(SliceAuthorization session,Guid[] ids,string? expected=null,DateTimeOffset? at=null,CancellationToken cancel=default)
            =>store.ReadAuthorizedSliceAsync(session,ids,expected,()=>at??now,cancel).GetAwaiter().GetResult();
        var result=Read(auth,[season,movie],revision);
        Check(result is not null&&result.Revision==revision&&result.Rows.Select(r=>r.Id).SequenceEqual([season,movie])&&!result.ReconciliationPending&&checks==1&&guards==2,"ordered bounded batch, one live authorization, two guards");
        Check(result!.Rows[1].Json==FullProjectionCodec.Prepare(a,Header(a),rows,now,default).Entries[movie.ToString("N")].Json,"exact canonical row with relations");
        Check(store.GetState(a)==aState&&store.GetState(b)==bState,"read does not acknowledge, rebuild or mutate");
        var malAuth=auth with {IncludeMalFrames=true};
        Check(Read(malAuth,[movie,root,season],revision) is {MalFrames: {Count:2}} selected&&
            selected.MalFrames[101]=="watching"&&selected.MalFrames[202]=="absent","bounded MAL status and complete archive absence, local state wins");
        Check(Read(auth,[movie],revision) is {MalFrames:null},"ordinary slice omits MAL receipts");
        Check(Read(malAuth with {VerifyAsync=(p,c)=>Task.FromResult(false)},[movie],revision) is null,"MAL receipt requires live authorization");
        Check(Read(malAuth,[movie],new string('b',64)) is null,"MAL frame revision pinned");
        string malReceipt=Scalar("SELECT receipt FROM united_mal_frame_read WHERE "+ScopeWhere(a)+" AND mal_id=101");
        Check(Read(malAuth with {VerifyAsync=(p,c)=>{Sql("UPDATE united_mal_frame_read SET receipt='bad' WHERE "+ScopeWhere(a)+" AND mal_id=101");return Task.FromResult(true);}},[movie],revision) is null,
            "MAL receipt mutation during authorization refused");
        Check(Read(malAuth,[movie],revision) is null&&Read(malAuth,[root],revision) is {MalFrames:{Count:1}},"corrupt receipt is isolated");
        Sql("UPDATE united_mal_frame_read SET receipt='"+malReceipt+"' WHERE "+ScopeWhere(a)+" AND mal_id=101");
        Check(Read(malAuth,[movie],revision) is {MalFrames:{Count:1}}&&store.GetState(a)==aState&&store.GetState(b)==bState,"receipt reads do not write");
        string stateHash=Scalar("SELECT stamp_hash FROM united_mal_frame_state WHERE "+ScopeWhere(a));
        Sql("UPDATE united_mal_frame_state SET stamp_hash='bad' WHERE "+ScopeWhere(a));
        Check(Read(malAuth,[movie],revision) is null&&Read(auth,[movie],revision) is not null,"invalid MAL state stamp denies only MAL path");
        Sql("UPDATE united_mal_frame_state SET stamp_hash='"+stateHash+"' WHERE "+ScopeWhere(a));
        var entry=Scalar("SELECT entry_json FROM profile_mal_entries WHERE "+ScopeWhere(a)+" AND mal_id='101'");
        Sql("UPDATE profile_mal_entries SET entry_json=json_set(entry_json,'$.status','completed') WHERE "+ScopeWhere(a)+" AND mal_id='101'");
        Check(Read(malAuth,[movie],revision) is null&&Read(malAuth,[root],revision) is {MalFrames:{Count:1}},"stale status receipt cannot contradict current projected archive");
        Sql("UPDATE profile_mal_entries SET entry_json='"+entry.Replace("'","''")+"' WHERE "+ScopeWhere(a)+" AND mal_id='101'");
        Sql("INSERT INTO profile_mal_entries(server,profile,mal_id,entry_json,version_json) SELECT server,profile,'202',json_set(entry_json,'$.mal_id',202),version_json FROM profile_mal_entries WHERE "+ScopeWhere(a)+" AND mal_id='101'");
        Check(Read(malAuth,[root],revision) is null&&Read(malAuth,[movie],revision) is {MalFrames:{Count:1}},"stale absence receipt cannot hide new archive entry");
        Sql("DELETE FROM profile_mal_entries WHERE "+ScopeWhere(a)+" AND mal_id='202'");
        var originalContextHash=Scalar("SELECT payload_hash FROM united_startup_read WHERE "+ScopeWhere(a));
        var scopedAuth=auth with {RequireAccessContext=true,VerifyAsync=(p,c)=>Task.FromResult(p.AccessContext is not null&&p.AccessContext.Contains("carouselRules"))};
        Check(Read(scopedAuth,[root],revision) is {AccessContext:null},"private bounded context verified and stripped");
        Check(Read(scopedAuth with {VerifyAsync=(p,c)=>{
            Sql("UPDATE united_startup_read SET payload_hash='bad' WHERE "+ScopeWhere(a));
            return Task.FromResult(true);
        }},[root]) is null,"context change during slice authorization refused");
        Check(Read(scopedAuth,[root]) is null,"corrupted context refused");
        Sql("UPDATE united_startup_read SET payload_hash='"+originalContextHash+"' WHERE "+ScopeWhere(a));
        Check(Read(scopedAuth,[root]) is not null,"restore slice context without changing revision");
        var relationAuth=auth with {RequireAccessRelations=true,VerifyAsync=(p,c)=>Task.FromResult(
            p.AccessRows is not null&&p.AccessRows.Select(r=>r.Id).ToHashSet().SetEquals([movie,box,season,root]))};
        var related=Read(relationAuth,[movie,season],revision);
        Check(related is {AccessRows:null}&&related.Rows.Select(r=>r.Id).SequenceEqual([movie,season]),"closure deduplicated and dependencies stripped");
        Check(Read(relationAuth with {VerifyAsync=(p,c)=>{
            Sql("UPDATE profile_items SET row_hash='bad' WHERE "+ScopeWhere(a)+" AND item='"+box.ToString("N")+"'");
            return Task.FromResult(true);
        }},[movie,season]) is null,"dependency corruption during authorization refused");
        Check(Read(relationAuth,[movie,season]) is null,"missing valid dependency fails closed");
        Check(store.ReconcileProfile(Observe(a,all),()=>now).Status==CommitResult.Committed,"repair dependency after fault");
        var count=checks;
        Check(Read(auth,[foreignId]) is null&&Read(auth,[movie,foreignId]) is null&&checks==count,"foreign and mixed missing IDs never return partial data");
        Check(Read(auth,[movie,movie]) is null&&Read(auth,[]) is null&&Read(auth,extra.Take(129).Select(x=>Guid.Parse(x.GetProperty("id").GetString()!)).ToArray()) is null,"request bounds enforced");
        Check(Read(auth,[movie],new string('b',64)) is null&&checks==count,"wrong expected revision refused");
        Check(Read(auth with {StillCurrent=()=>false},[movie]) is null&&checks==count,"revoked session rejected before data read");
        Check(Read(auth with {VerifyAsync=(s,c)=>Task.FromResult(false)},[movie,season]) is null,"denial returns no rows or metadata");
        Check(Read(auth with {VerifyAsync=(s,c)=>Task.FromResult(s.MalAccount==1002)},[movie]) is null,"changed MAL account denied");
        Check(Read(auth with {VerifyAsync=(s,c)=>throw new UnauthorizedAccessException()},[movie]) is null,"authorization exception fails closed");
        int ticket=1;
        Check(Read(auth with {StillCurrent=()=>ticket==1,VerifyAsync=(s,c)=>{ticket=2;return Task.FromResult(true);}},[movie]) is null,"access ticket changes during authorization");
        using(var cancel=new CancellationTokenSource())
        {
            bool cancelled=false;
            try{Read(auth with {VerifyAsync=(s,c)=>{cancel.Cancel();return Task.FromResult(true);}},[movie],cancel:cancel.Token);}
            catch(OperationCanceledException){cancelled=true;}
            Check(cancelled,"cancellation cannot return candidate");
        }
        var pending=Read(auth,[movie],revision,now.AddDays(2));
        Check(pending is {ReconciliationPending:true}&&pending.Revision==revision,"expired deadline reports pending independently of access");
        // Writes during authorization must not block on a held read
        // transaction (even default rollback journal), and invalidate capture.
        Check(Read(auth with {VerifyAsync=(s,c)=>{
            Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,movie))==AppendResult.Added,"write while authorizer runs");
            return Task.FromResult(true);
        }},[movie]) is null,"state changed while authorizing, no stale capture published");
        pending=Read(auth,[movie],revision);
        Check(pending is {ReconciliationPending:true}&&pending.Revision==revision,"known pending work read only after live authorization");
        Check(store.GetState(a).Head!=store.GetState(a).Cursor&&Rev(a)==revision,"pending read does not acknowledge or rebuild");
        Check(store.Append(a.Shared,new(Guid.NewGuid(),Domain.Metadata,EventKind.Invalidate,root,source))==AppendResult.Added,"pending shared source event");
        Check(Read(auth,[movie]) is {ReconciliationPending:true},"known shared pending work does not force reconciliation on read");
        Check(store.CommitSharedMetadata(store.Capture(a.Shared)!,(s,id,h,c)=>new([root],new string('c',64)),new string('c',64))==CommitResult.Committed,"shared receipt committed");
        Check(Read(auth,[movie]) is {ReconciliationPending:true},"shared generation lag marked pending");
        var updated=store.ReconcileProfile(Observe(a,rows,2),()=>now);
        Check(updated.Status==CommitResult.Committed&&updated.Header!.Revision!=revision&&Read(auth,[movie],revision) is null,"previous revision cannot be mixed with new rows");
        Check(Read(auth,[movie]) is {ReconciliationPending:false},"new anchor follows reconciled revision");
        var clean=store.GetState(a);var cleanRevision=Rev(a);
        Sql("CREATE TRIGGER reject_read_anchor BEFORE UPDATE ON united_read_anchor BEGIN SELECT RAISE(ABORT,'anchor fault'); END;");
        bool failed=false;try{store.ReconcileProfile(Observe(a,rows,3),()=>now);}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==clean&&Rev(a)==cleanRevision&&Read(auth,[movie])?.Revision==cleanRevision,"anchor write failure rolls back projection and seal");
        Sql("DROP TRIGGER reject_read_anchor;");
        // A missing anchor is not an implicit authorization grant.
        Sql("UPDATE united_read_anchor SET anchor_hash='broken' WHERE "+ScopeWhere(a));
        count=checks;Check(Read(auth,[movie]) is null&&checks==count,"corrupt anchor rejected");
        Check(store.ReconcileProfile(Observe(a,rows,3),()=>now).Status==CommitResult.Committed,"repair via full reconciliation");
        Sql("UPDATE profile_validation SET evidence_hash='broken' WHERE "+ScopeWhere(a));
        Check(Read(auth,[movie]) is null,"anchor and seal mismatch rejected");
        Check(store.ReconcileProfile(Observe(a,rows,4),()=>now).Status==CommitResult.Committed,"repair seal");
        Sql("UPDATE profile_items SET row_hash='broken' WHERE "+ScopeWhere(a)+" AND item='"+movie.ToString("N")+"'");
        Check(Read(auth,[movie,season]) is null,"corrupted requested row rejected before authorization");
        Check(store.ReconcileProfile(Observe(a,rows,5),()=>now).Status==CommitResult.Committed,"repair row");
        store.MarkGap(a,GapReason.Restart);
        Check(Read(auth,[movie]) is null,"unknown continuity gap fails closed");
        Check(store.GetState(b).SharedGeneration!=store.GetState(b.Shared).Generation&&Read(auth with {Scope=b,VerifyAsync=(s,c)=>Task.FromResult(s.Scope==b)},[foreignId]) is {ReconciliationPending:true},"sibling remains independently scoped");
        var missing=Path.Combine(directory,"missing-read.db");
        var absent=new EngineStore(missing);
        Check(absent.ReadAuthorizedSliceAsync(auth,[movie],null,()=>now).GetAwaiter().GetResult() is null&&!File.Exists(missing),"read-only mode never creates missing database");
        using(var db=new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False"))
        {
            db.Open();using var c=db.CreateCommand();
            c.CommandText="EXPLAIN QUERY PLAN "+EngineStore.StoredRowSql;
            c.Parameters.AddWithValue("$s",a.S);c.Parameters.AddWithValue("$p",a.P);c.Parameters.AddWithValue("$id",movie.ToString("N"));
            using var reader=c.ExecuteReader();var plans=new List<string>();while(reader.Read())plans.Add(reader.GetString(3));
            Check(plans.Count==2&&plans.All(p=>p.Contains("SEARCH")&&!p.Contains("SCAN")),"row query uses primary-key searches");
        }
        Console.WriteLine("All C# projection slice tests passed.");
    }
}
