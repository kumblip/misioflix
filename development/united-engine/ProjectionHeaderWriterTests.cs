using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;
using static MisioFlix.United.Development.ProjectionRowCodec;
namespace MisioFlix.United.Development;

internal static class ProjectionHeaderWriterTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"header-writer.db");
        var store=new EngineStore(path,32);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());
        var root=Guid.Parse("00000000-0000-0000-0000-000000000030");var season=Guid.Parse("00000000-0000-0000-0000-000000000040");var added=Guid.Parse("00000000-0000-0000-0000-000000000010");var untouched=Guid.Parse("00000000-0000-0000-0000-000000000020");
        var lib=Guid.NewGuid();var secondLib=Guid.NewGuid();var episode=Guid.NewGuid();
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Header writer: "+label);Console.WriteLine("PASS header writer: "+label);}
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
            collection_ids=Array.Empty<string>(),card=new{title,progress},facts=new{title,watch_status="started"},
            history=new{count=progress},cardVariants=new{anime=new{title,progress}},extraField="private"});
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
        JsonElement Archive(int progress)=>JsonSerializer.SerializeToElement(new{
            account=101,complete=true,full=true,asOf=now,count=2,
            entries=new Dictionary<string,object>{{"1",Entry(1,progress)},{"2",Entry(2,2)}},
            versions=new Dictionary<string,string>{{"1",Version(Entry(1,progress))},{"2",Version(Entry(2,2))}},
            removed=Array.Empty<int>()});
        object Entry(int id,int progress)=>new{mal_id=id,status="watching",score=7,episodes_watched=(int?)progress,times_rewatched=(int?)2,is_rewatching=(bool?)true};
        string Version(object x)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(x)));
        var views=new Dictionary<string,string>{{"library:"+lib.ToString("N"),JsonSerializer.Serialize(new[]{root.ToString("N"),untouched.ToString("N")}.Order(StringComparer.Ordinal))},
            {"library:"+secondLib.ToString("N"),"[]"},{"library:collections","[]"}};
        string manifest=EngineStore.StoredViewManifest(views);
        JsonElement Resume()=>JsonSerializer.SerializeToElement(new{items=Array.Empty<object>(),hidden=Array.Empty<object>()});
        JsonElement Pending()=>JsonSerializer.SerializeToElement(new{connected=true,items=Array.Empty<object>(),count=0,unknown=0});
        JsonElement Header(Scope s)=>JsonSerializer.SerializeToElement(new{schemaVersion=1,server=s.S,profile=s.P,
            libraries=new[]{new{id=lib.ToString("N"),name="One",category="movies",count=2},new{id=secondLib.ToString("N"),name="Two",category="movies",count=0}},
            carouselRules=new{customCarousels=Array.Empty<object>()},carouselIndexHash=manifest,carouselNextCheck=Ms(1),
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
        var prepared=new Prepared(rows.Delta.Concat([new Delta(DeltaKind.View,CarouselTimeAddress.View)]).ToArray(),cps,Temporal:new(false,membership.Deadlines));
        HeaderWriteResult? written=null;
        void Apply(SqliteConnection db,SqliteTransaction tx)
        {
            var baseline=store.CaptureHeaderWriteBase(db,tx,draft,before);
            var stored=store.ApplyStoredViews(db,tx,membership,manifest);
            var count=store.ApplyFamilyRows(db,tx,rows);
            written=store.ApplyCoreHeader(db,tx,baseline,draft,stored,count,membership,now);
        }
        // Test harness only; does not claim complete source evidence or a
        // production-ready coordinator. Old validation row is not relabelled.
        Sql("CREATE TRIGGER forbid_other_mal BEFORE UPDATE ON profile_mal_entries WHEN OLD.profile='"+b.P+"' OR OLD.mal_id='2' BEGIN SELECT RAISE(ABORT,'unrelated archive'); END;");
        Sql("CREATE TRIGGER reject_header_revision BEFORE INSERT ON united_revision_log BEGIN SELECT RAISE(ABORT,'revision fault'); END;");
        bool failed=false;try{store.Commit(batchA,prepared,Apply);}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==batchA.Base&&Rev(a)==oldRevision&&Core(a)==oldCore&&Mal(a,1)==oldMal&&Read(a,added)=="","revision fault rolls back header, MAL, rows and cursor");
        Sql("DROP TRIGGER reject_header_revision;");
        // Actual durable baseline, not just caller's hash.
        Sql("UPDATE profile_mal_entries SET entry_json='{}' WHERE profile='"+a.P+"' AND mal_id='1'");
        failed=false;try{store.Commit(batchA,prepared,Apply);}catch(InvalidDataException){failed=true;}
        Check(failed&&store.GetState(a)==batchA.Base&&Rev(a)==oldRevision,"corrupted old MAL partition refused");
        using(var db=OpenFixture())Exec(db,null,"UPDATE profile_mal_entries SET entry_json=$json WHERE profile=$p AND mal_id='1'",("$json",oldMal),("$p",a.P));
        Check(store.Commit(batchA,prepared,Apply)==CommitResult.Committed&&written is {MalWrites:1,Count:3},"combined row/view/header write");
        Check(written!.NextCheck==Ms(2)&&Scalar(a,"SELECT json_extract(header_json,'$.carouselNextCheck') FROM profiles WHERE server=$s AND profile=$p")==Ms(2).ToString(),"unaffected deadline becomes global header deadline");
        Check(written.Revision==Revision(written.FullHeader,newRoot,newSeason,otherRow)&&Rev(a)==written.Revision,"production revision formula exact");
        using(var d=JsonDocument.Parse(written.FullHeader))
        {
            Check(d.RootElement.GetProperty("extraField").GetProperty("keep").GetBoolean()&&d.RootElement.GetProperty("mal").GetProperty("entries").GetProperty("1").GetProperty("episodes_watched").GetInt32()==3,"complete header and new archive retained");
        }
        using(var d=JsonDocument.Parse(Core(a)))
            Check(d.RootElement.GetProperty("libraries").GetArrayLength()==0&&!d.RootElement.GetProperty("mal").GetProperty("entries").EnumerateObject().Any(),"header stored without duplicate library or MAL payload");
        Check(Mal(a,1)!=oldMal&&Mal(a,2)==otherMal&&Rev(b)==bRev&&Mal(b,1)==oldMal&&store.GetState(b)==b0,"only changed account entry and profile written");
        Check(Scalar(a,"SELECT revision FROM profile_validation WHERE server=$s AND profile=$p")==oldRevision&&oldRevision!=Rev(a),"old evidence never relabelled");
        Check(store.GetState(a).Cursor==batchA.Base.Head&&store.GetState(a).Generation==batchA.Base.Generation+1,"revision and cursor committed together");
        Check(store.Commit(batchA,prepared,Apply)==CommitResult.Superseded,"stale write refused");
        var reopened=new EngineStore(path,32);reopened.Initialize();
        Check(reopened.GetState(a)==store.GetState(a)&&Rev(a)==written.Revision,"reopen durable state");
        // Boundary of the actual SQLite revision writer, not only the
        // JSON codec: verify 60k ordered hashes and reject 60,001.
        using(var large=new SqliteConnection("Data Source=:memory:"))
        {
            large.Open();
            Exec(large,null,"CREATE TABLE profile_items(server TEXT,profile TEXT,item TEXT,row_hash TEXT,PRIMARY KEY(server,profile,item)) WITHOUT ROWID");
            using var tx=large.BeginTransaction();
            var hash=new string('a',64);
            Exec(large,tx,"WITH RECURSIVE seq(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM seq WHERE i<60000) INSERT INTO profile_items SELECT $s,$p,printf('%032x',i),$h FROM seq",
                ("$s",a.S),("$p",a.P),("$h",hash));
            var manifestText=new System.Text.StringBuilder(Hash("{}")).Append('\n');
            for(int i=1;i<=FullProjectionCodec.MaxRows;i++)manifestText.Append(i.ToString("x32",System.Globalization.CultureInfo.InvariantCulture)).Append(':').Append(hash).Append('\n');
            Check(EngineStore.RevisionFromHashes(large,tx,a,"{}",FullProjectionCodec.MaxRows,CancellationToken.None)==Hash(manifestText.ToString()),"actual SQLite revision writer accepts exactly 60000 rows");
            bool over=false;try{EngineStore.RevisionFromHashes(large,tx,a,"{}",FullProjectionCodec.MaxRows+1,CancellationToken.None);}catch(InvalidDataException){over=true;}
            Check(over,"actual SQLite revision writer rejects 60001 rows");
            tx.Rollback();
        }
        Console.WriteLine("All C# projection header writer tests passed.");
    }
}
