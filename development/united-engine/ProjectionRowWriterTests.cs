using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;
using static MisioFlix.United.Development.ProjectionRowCodec;
namespace MisioFlix.United.Development;

internal static class ProjectionRowWriterTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"row-writer.db");
        var store=new EngineStore(path,32);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());
        var root=Guid.NewGuid();var season=Guid.NewGuid();var added=Guid.NewGuid();var untouched=Guid.NewGuid();
        var lib=Guid.NewGuid();var secondLib=Guid.NewGuid();var episode=Guid.NewGuid();
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Row writer: "+label);Console.WriteLine("PASS row writer: "+label);}
        SqliteConnection OpenFixture(){var db=new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");db.Open();return db;}
        void Exec(SqliteConnection db,SqliteTransaction? tx,string sql,params (string,object)[] args)
        {
            using var c=db.CreateCommand();c.Transaction=tx;c.CommandText=sql;
            foreach(var (key,value) in args)c.Parameters.AddWithValue(key,value);
            c.ExecuteNonQuery();
        }
        void Sql(string sql){using var db=OpenFixture();Exec(db,null,sql);}
        long Count(string sql){using var db=OpenFixture();using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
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
        Reconcile(a.Shared);
        foreach(var s in new[]{a,b})Reconcile(s,(db,tx)=>{
            Exec(db,tx,"INSERT INTO profiles VALUES($s,$p,'fixture-old','{}',3)",("$s",s.S),("$p",s.P));
            Seed(db,tx,s,oldRoot);Seed(db,tx,s,oldSeason);Seed(db,tx,s,otherRow);
        });
        var beforeA=Read(a,root);var beforeB=Read(b,root);var otherBefore=Read(a,untouched);var bState=store.GetState(b);
        Check(Count("SELECT count(*) FROM shared_items")==3,"shared metadata deduplicated across profiles");
        Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,root,episode))==AppendResult.Added,"source event");
        var batchA=store.Capture(a)!;var plan=store.PlanIncremental(batchA,(s,d,id,h,c)=>[root]).Plan!;
        var result=store.CalculateFamilyRows(plan,(s,id,c)=>new(a,root,[oldRoot,oldSeason]),(s,id,c)=>new(a,root,[newRoot,newSeason]));
        Check(result.Status==PlanStatus.Ready,"calculate family patch");
        var patch=result.Patch!;var prepared=new Prepared(patch.Delta,cps);
        // Only a test coordinator: deliberately simulate the remaining header
        // and count update. No production publication or proof is enabled.
        RowWriteResult? writes=null;
        void Apply(SqliteConnection db,SqliteTransaction tx)
        {
            writes=store.ApplyFamilyRows(db,tx,patch);
            Exec(db,tx,"UPDATE profiles SET revision='fixture-new',row_count=row_count+$n WHERE server=$s AND profile=$p",
                ("$n",writes.CountDelta),("$s",a.S),("$p",a.P));
        }
        // Unaffected rows must never be updated or removed.
        Sql("CREATE TRIGGER forbid_unrelated BEFORE UPDATE ON profile_items WHEN OLD.item='"+untouched.ToString("N")+"' OR OLD.profile='"+b.P+"' BEGIN SELECT RAISE(ABORT,'unrelated update'); END;");
        Sql("CREATE TRIGGER forbid_unrelated_delete BEFORE DELETE ON profile_items WHEN OLD.item='"+untouched.ToString("N")+"' OR OLD.profile='"+b.P+"' BEGIN SELECT RAISE(ABORT,'unrelated delete'); END;");
        Sql("CREATE TRIGGER reject_revision BEFORE INSERT ON united_revision_log BEGIN SELECT RAISE(ABORT,'journal failure'); END;");
        bool failed=false;try{store.Commit(batchA,prepared,Apply);}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a)==batchA.Base&&Read(a,root)==beforeA&&Read(a,added)==""&&Read(a,season)!=""&&Count("SELECT count(*) FROM shared_items")==3,"journal failure rolls back rows, relations, shared data and cursor");
        Check(Count("SELECT count(*) FROM profiles WHERE revision='fixture-new'")==0,"header rollback");
        Sql("DROP TRIGGER reject_revision;");
        // Bad baseline cannot be silently overwritten.
        var bad=patch with {PreviousRows=patch.PreviousRows.Select(r=>r.Id==root?r with {Hash=new string('b',64)}:r).ToArray()};
        failed=false;try{store.Commit(batchA,prepared,(db,tx)=>store.ApplyFamilyRows(db,tx,bad));}catch(InvalidDataException){failed=true;}
        Check(failed&&store.GetState(a)==batchA.Base&&Read(a,root)==beforeA,"row baseline mismatch rejected");
        Check(store.Commit(batchA,prepared,Apply)==CommitResult.Committed&&writes is {Upserts:2,Removed:1,CountDelta:0},"atomic changed row transaction");
        Check(Read(a,root)==patch.Upserts.Single(r=>r.Id==root).Json&&Read(a,added)==patch.Upserts.Single(r=>r.Id==added).Json&&Read(a,season)=="","exact roundtrip changed rows");
        Check(Read(b,root)==beforeB&&Read(b,season)!=""&&Read(a,untouched)==otherBefore&&store.GetState(b)==bState,"sibling profile and unrelated row unchanged");
        Check(Count("SELECT count(*) FROM shared_items")==5,"old shared version retained while referenced");
        Check(Count("SELECT count(*) FROM profile_items WHERE profile='"+a.P+"'")==3&&Count("SELECT count(*) FROM profiles WHERE revision='fixture-new' AND row_count=3")==1,"row count and simulated header correct");
        Check(store.GetState(a).Cursor==batchA.Base.Head&&store.GetState(a).Generation==batchA.Base.Generation+1,"revision and cursor advanced together");
        Check(store.Commit(batchA,prepared,Apply)==CommitResult.Superseded,"stale commit rejected");
        var reopened=new EngineStore(path,32);reopened.Initialize();
        Check(reopened.GetState(a)==store.GetState(a)&&Read(a,root)==patch.Upserts.Single(r=>r.Id==root).Json,"reopen durable transaction");
        Console.WriteLine("All C# projection row writer tests passed.");
    }
}
