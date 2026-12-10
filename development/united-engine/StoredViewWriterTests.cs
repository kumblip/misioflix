using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;
using static MisioFlix.United.Development.ProjectionRowCodec;
namespace MisioFlix.United.Development;

internal static class StoredViewWriterTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"view-writer.db");
        var store=new EngineStore(path,32);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());
        var root=Guid.Parse("00000000-0000-0000-0000-000000000030");var season=Guid.Parse("00000000-0000-0000-0000-000000000040");var added=Guid.Parse("00000000-0000-0000-0000-000000000010");var untouched=Guid.Parse("00000000-0000-0000-0000-000000000020");
        var lib=Guid.NewGuid();var secondLib=Guid.NewGuid();var episode=Guid.NewGuid();
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("View writer: "+label);Console.WriteLine("PASS view writer: "+label);}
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
        void Reconcile(Scope s,Action<SqliteConnection,SqliteTransaction>? seed=null)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Check(store.Commit(batch,new Prepared([new(DeltaKind.Reset,root)],cps),seed??((db,tx)=>{}))==CommitResult.Committed,"setup reconciliation");
        }
        store.Initialize();Sql(ProductionRowFixture.DatabaseDdl);store.Register(a);store.Register(b);
        string changedKey="library:"+lib.ToString("N");string unchangedKey="genre:fixture";string arrayKey="custom:fixture";
        // Old order: untouched, root, season. New order: added, untouched, root.
        var views=new Dictionary<string,string>{{changedKey,JsonSerializer.Serialize(new[]{root.ToString("N")})},
            {unchangedKey,JsonSerializer.Serialize("b1:AQ")},{arrayKey,JsonSerializer.Serialize(new[]{untouched.ToString("N")})}};
        string manifest=EngineStore.StoredViewManifest(views);
        string Header(string hash)=>JsonSerializer.Serialize(new{carouselIndexHash=hash});
        string View(Scope s,string key)
        {
            using var db=OpenFixture();using var c=db.CreateCommand();
            c.CommandText="SELECT members_json FROM profile_carousel_views WHERE server=$s AND profile=$p AND view_key=$key";
            c.Parameters.AddWithValue("$s",s.S);c.Parameters.AddWithValue("$p",s.P);c.Parameters.AddWithValue("$key",key);
            return (string)c.ExecuteScalar()!;
        }
        Reconcile(a.Shared);
        foreach(var s in new[]{a,b})Reconcile(s,(db,tx)=>{
            Exec(db,tx,"INSERT INTO profiles VALUES($s,$p,'fixture-old',$header,3)",("$s",s.S),("$p",s.P),("$header",Header(manifest)));
            Seed(db,tx,s,oldRoot);Seed(db,tx,s,oldSeason);Seed(db,tx,s,otherRow);
            foreach(var (key,value) in views)Exec(db,tx,"INSERT INTO profile_carousel_views VALUES($s,$p,$key,$json)",("$s",s.S),("$p",s.P),("$key",key),("$json",value));
        });
        var b0=store.GetState(b);
        Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,root,episode))==AppendResult.Added,"source event");
        var batchA=store.Capture(a)!;var plan=store.PlanIncremental(batchA,(s,d,id,h,c)=>[root]).Plan!;
        var calc=store.CalculateFamilyRows(plan,(s,id,c)=>new(a,root,[oldRoot,oldSeason]),(s,id,c)=>new(a,root,[newRoot,newSeason]));
        Check(calc.Status==PlanStatus.Ready,"row patch with changed ID universe");
        var rows=calc.Patch!;
        // Storage fixture: membership edit from an internal producer. No new
        // rule evaluation here; it was tested in FamilyViewTests.
        var patch=new ViewMembershipPatch(rows,[new(changedKey,root,true)],[changedKey],null,1,[new(root,null)]);
        var prepared=new Prepared(rows.Delta,cps);
        StoredViewPatch? written=null;
        void Apply(SqliteConnection db,SqliteTransaction tx)
        {
            written=store.ApplyStoredViews(db,tx,patch,manifest);
            var count=store.ApplyFamilyRows(db,tx,rows);
            Exec(db,tx,"UPDATE profiles SET revision='fixture-new',header_json=$header,row_count=row_count+$n WHERE server=$s AND profile=$p",
                ("$header",Header(written.Manifest)),("$n",count.CountDelta),("$s",a.S),("$p",a.P));
        }
        Sql("CREATE TRIGGER forbid_other_view BEFORE UPDATE ON profile_carousel_views WHEN OLD.profile='"+b.P+"' OR OLD.view_key='"+arrayKey+"' BEGIN SELECT RAISE(ABORT,'unrelated view'); END;");
        Sql("CREATE TRIGGER reject_view_revision BEFORE INSERT ON united_revision_log BEGIN SELECT RAISE(ABORT,'revision fault'); END;");
        bool failed=false;try{store.Commit(batchA,prepared,Apply);}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==batchA.Base&&View(a,changedKey)==views[changedKey]&&View(a,unchangedKey)==views[unchangedKey]&&Read(a,added)=="","revision fault rolls back bitsets and rows");
        Sql("DROP TRIGGER reject_view_revision;");
        failed=false;
        try{store.Commit(batchA,prepared,(db,tx)=>store.ApplyStoredViews(db,tx,patch,new string('b',64)));}catch(InvalidDataException){failed=true;}
        Check(failed&&store.GetState(a)==batchA.Base,"wrong manifest rejected");
        failed=false;
        try{store.Commit(batchA,prepared,(db,tx)=>store.ApplyStoredViews(db,tx,patch with {Edits=[new(changedKey,root,false)]},manifest));}catch(InvalidDataException){failed=true;}
        Check(failed&&store.GetState(a)==batchA.Base,"duplicate addition rejected");
        failed=false;
        try{store.Commit(batchA,prepared,(db,tx)=>store.ApplyStoredViews(db,tx,patch with {Edits=[new("missing",root,false)],ChangedKeys=["missing"]},manifest));}catch(InvalidDataException){failed=true;}
        Check(failed&&store.GetState(a)==batchA.Base,"missing view is not an empty view");
        Check(store.Commit(batchA,prepared,Apply)==CommitResult.Committed,"atomic view and row transaction");
        Check(written is {ReencodedViews:1}&&written.ChangedKeys.ToHashSet().SetEquals([changedKey,unchangedKey]),"only changed view and ordinal-dependent bitset written");
        Check(View(a,changedKey)=="[]"&&View(a,unchangedKey)==JsonSerializer.Serialize("b1:Ag")&&View(a,arrayKey)==views[arrayKey],"packed unaffected membership retained at new ordinal");
        var expected=new Dictionary<string,string>(views);
        expected[changedKey]="[]";expected[unchangedKey]=JsonSerializer.Serialize("b1:Ag");
        Check(written!.Manifest==EngineStore.StoredViewManifest(expected),"new manifest binds exact persisted view bytes");
        Check(Read(a,added)!=""&&Read(a,season)==""&&Read(b,season)!=""&&View(b,unchangedKey)==views[unchangedKey]&&store.GetState(b)==b0,"row universe and sibling profile isolation");
        Check(store.Commit(batchA,prepared,Apply)==CommitResult.Superseded,"stale view transaction refused");
        Console.WriteLine("All C# stored view writer tests passed.");
    }
}
