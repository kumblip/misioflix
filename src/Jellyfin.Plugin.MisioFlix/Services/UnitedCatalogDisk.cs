using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class UnitedCatalogStore
{
    // Shared records are content addressed. A different authorized metadata
    // variant never replaces another profile's verified generation. Membership,
    // personal state and access-sensitive counts stay in the profile partition.
    internal const string DatabaseName="misioflix-united.db";
    private const int DatabaseSchema=1;
    private string DatabasePath=>Path.Combine(_directory,DatabaseName);
    private static readonly HashSet<string> TechnicalFields=new(StringComparer.Ordinal)
    {
        "id","type","nativeType","title","search_titles","year","air_year","air_season","plot","kind","genres","has_image","date_added","season_number","mal_id","parent_series_id","pl_audio","pl_subtitles","en_subtitles","other_audio","other_subtitles","community_rating","duration_minutes","flags"
    };
    private static readonly HashSet<string> TechnicalCardFields=new(StringComparer.Ordinal)
    {"id","serverId","type","title","year","format","description","genres","hasPrimary","malId"};
    private static readonly HashSet<string> TechnicalFactFields=new(StringComparer.Ordinal)
    {"id","type","title","year","parent_series_id","community_rating","duration_minutes"};
    private static (string Technical,string Personal) SplitRow(string json)
    {
        var personal=JsonNode.Parse(json)!.AsObject();var technical=new JsonObject();
        static void Move(JsonObject from,JsonObject to,IEnumerable<string> names)
        {
            foreach(var name in names)if(from.TryGetPropertyValue(name,out var value)){to[name]=value?.DeepClone();from.Remove(name);}
        }
        Move(personal,technical,TechnicalFields);
        if(personal["facts"] is JsonObject facts){var shared=new JsonObject();Move(facts,shared,TechnicalFactFields);technical["facts"]=shared;}
        if(personal["card"] is JsonObject card){var shared=new JsonObject();Move(card,shared,TechnicalCardFields);technical["card"]=shared;}
        if(personal["cardVariants"] is JsonObject variants)
        {
            var sharedVariants=new JsonObject();foreach(var (key,value) in variants)if((key is "anime" or "movies") && value is JsonObject variant)
            {var shared=new JsonObject();Move(variant,shared,TechnicalCardFields);sharedVariants[key]=shared;}
            if(sharedVariants.Count>0)technical["cardVariants"]=sharedVariants;
        }
        return (Canonical(JsonSerializer.SerializeToElement(technical)),Canonical(JsonSerializer.SerializeToElement(personal)));
    }
    private static string JoinRow(string shared,JsonObject row)
    {
        var common=JsonNode.Parse(shared)!.AsObject();
        static void Merge(JsonObject target,JsonObject source,IReadOnlySet<string> allowed)
        {
            foreach(var (key,value) in source){Require(allowed.Contains(key)&&!target.ContainsKey(key),"Invalid shared United field");target[key]=value?.DeepClone();}
        }
        foreach(var (key,value) in common)
        {
            if(key=="facts") {Require(value is JsonObject&&row["facts"] is JsonObject,"Invalid shared United facts");Merge(row["facts"]!.AsObject(),value!.AsObject(),TechnicalFactFields);}
            else if(key=="card") {Require(value is JsonObject&&row["card"] is JsonObject,"Invalid shared United card");Merge(row["card"]!.AsObject(),value!.AsObject(),TechnicalCardFields);}
            else if(key=="cardVariants")
            {
                Require(value is JsonObject&&row["cardVariants"] is JsonObject,"Invalid shared United variants");
                foreach(var (category,variant) in value!.AsObject())
                {Require((category is "anime" or "movies")&&variant is JsonObject&&row["cardVariants"]![category] is JsonObject,"Invalid shared United variant");Merge(row["cardVariants"]![category]!.AsObject(),variant!.AsObject(),TechnicalCardFields);}
            }
            else {Require(TechnicalFields.Contains(key)&&!row.ContainsKey(key),"Invalid shared United property");row[key]=value?.DeepClone();}
        }
        return Canonical(JsonSerializer.SerializeToElement(row));
    }
    // One SQLite database per installation, never open the rollback JSON store.
    // No persistent authorization grant or credential. Validation evidence is
    // server-private and separate from the transmitted catalogue.
    internal const string DatabaseDdl = """
CREATE TABLE IF NOT EXISTS profiles (
 server TEXT NOT NULL, profile TEXT NOT NULL, revision TEXT NOT NULL,
 header_json TEXT NOT NULL, row_count INTEGER NOT NULL CHECK(row_count>=0),
 PRIMARY KEY(server,profile)
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS carousel_due ON profiles(json_extract(header_json,'$.carouselNextCheck')) WHERE json_extract(header_json,'$.carouselNextCheck') IS NOT NULL;
CREATE TABLE IF NOT EXISTS profile_carousel_views (
 server TEXT NOT NULL, profile TEXT NOT NULL, view_key TEXT NOT NULL,
 members_json TEXT NOT NULL CHECK(json_valid(members_json)),
 PRIMARY KEY(server,profile,view_key),
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS shared_items (
 server TEXT NOT NULL, item TEXT NOT NULL, content_hash TEXT NOT NULL, json TEXT NOT NULL,
 PRIMARY KEY(server,item,content_hash)
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS profile_items (
 server TEXT NOT NULL, profile TEXT NOT NULL, item TEXT NOT NULL,
 row_hash TEXT NOT NULL, shared_hash TEXT NOT NULL, personal_json TEXT NOT NULL,
 PRIMARY KEY(server,profile,item),
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE,
 FOREIGN KEY(server,item,shared_hash) REFERENCES shared_items(server,item,content_hash)
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS item_refs ON profile_items(server,item,shared_hash);
CREATE TABLE IF NOT EXISTS shared_relations (
 server TEXT NOT NULL, item TEXT NOT NULL, kind TEXT NOT NULL, target TEXT NOT NULL,
 PRIMARY KEY(server,item,kind,target)
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS profile_relations (
 server TEXT NOT NULL, profile TEXT NOT NULL, item TEXT NOT NULL, kind TEXT NOT NULL,
 ordinal INTEGER NOT NULL, target TEXT NOT NULL,
 PRIMARY KEY(server,profile,item,kind,ordinal),
 FOREIGN KEY(server,profile,item) REFERENCES profile_items(server,profile,item) ON DELETE CASCADE,
 FOREIGN KEY(server,item,kind,target) REFERENCES shared_relations(server,item,kind,target)
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS relation_refs ON profile_relations(server,item,kind,target);
CREATE INDEX IF NOT EXISTS carousel_members ON profile_relations(server,profile,kind,target,item);
CREATE TRIGGER IF NOT EXISTS relation_unref_delete AFTER DELETE ON profile_relations BEGIN
 DELETE FROM shared_relations WHERE server=OLD.server AND item=OLD.item AND kind=OLD.kind AND target=OLD.target
 AND NOT EXISTS(SELECT 1 FROM profile_relations WHERE server=OLD.server AND item=OLD.item AND kind=OLD.kind AND target=OLD.target);
END;
CREATE TRIGGER IF NOT EXISTS relation_unref_update AFTER UPDATE OF target ON profile_relations
 WHEN OLD.target<>NEW.target BEGIN
 DELETE FROM shared_relations WHERE server=OLD.server AND item=OLD.item AND kind=OLD.kind AND target=OLD.target
 AND NOT EXISTS(SELECT 1 FROM profile_relations WHERE server=OLD.server AND item=OLD.item AND kind=OLD.kind AND target=OLD.target);
END;
CREATE TABLE IF NOT EXISTS shared_libraries (
 server TEXT NOT NULL, library TEXT NOT NULL, content_hash TEXT NOT NULL, json TEXT NOT NULL,
 PRIMARY KEY(server,library,content_hash)
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS profile_libraries (
 server TEXT NOT NULL, profile TEXT NOT NULL, library TEXT NOT NULL, ordinal INTEGER NOT NULL,
 shared_hash TEXT NOT NULL, personal_json TEXT NOT NULL,
 PRIMARY KEY(server,profile,library),
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE,
 FOREIGN KEY(server,library,shared_hash) REFERENCES shared_libraries(server,library,content_hash)
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS library_refs ON profile_libraries(server,library,shared_hash);
CREATE TABLE IF NOT EXISTS profile_mal_entries (
 server TEXT NOT NULL, profile TEXT NOT NULL, mal_id TEXT NOT NULL,
 entry_json TEXT, version_json TEXT,
 CHECK(entry_json IS NOT NULL OR version_json IS NOT NULL),
 PRIMARY KEY(server,profile,mal_id),
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
CREATE TRIGGER IF NOT EXISTS item_unref_delete AFTER DELETE ON profile_items BEGIN
 DELETE FROM shared_items WHERE server=OLD.server AND item=OLD.item AND content_hash=OLD.shared_hash
 AND NOT EXISTS(SELECT 1 FROM profile_items WHERE server=OLD.server AND item=OLD.item AND shared_hash=OLD.shared_hash);
END;
CREATE TRIGGER IF NOT EXISTS item_unref_update AFTER UPDATE OF shared_hash ON profile_items
 WHEN OLD.shared_hash<>NEW.shared_hash BEGIN
 DELETE FROM shared_items WHERE server=OLD.server AND item=OLD.item AND content_hash=OLD.shared_hash
 AND NOT EXISTS(SELECT 1 FROM profile_items WHERE server=OLD.server AND item=OLD.item AND shared_hash=OLD.shared_hash);
END;
CREATE TRIGGER IF NOT EXISTS library_unref_delete AFTER DELETE ON profile_libraries BEGIN
 DELETE FROM shared_libraries WHERE server=OLD.server AND library=OLD.library AND content_hash=OLD.shared_hash
 AND NOT EXISTS(SELECT 1 FROM profile_libraries WHERE server=OLD.server AND library=OLD.library AND shared_hash=OLD.shared_hash);
END;
CREATE TRIGGER IF NOT EXISTS library_unref_update AFTER UPDATE OF shared_hash ON profile_libraries
 WHEN OLD.shared_hash<>NEW.shared_hash BEGIN
 DELETE FROM shared_libraries WHERE server=OLD.server AND library=OLD.library AND content_hash=OLD.shared_hash
 AND NOT EXISTS(SELECT 1 FROM profile_libraries WHERE server=OLD.server AND library=OLD.library AND shared_hash=OLD.shared_hash);
END;
""";
    private const int MaxColdEvidenceBytes=8*1024*1024;
    private const string ColdEvidenceDdl="CREATE TABLE IF NOT EXISTS profile_validation (server TEXT NOT NULL, profile TEXT NOT NULL, revision TEXT NOT NULL, evidence_json TEXT NOT NULL CHECK(json_valid(evidence_json)), evidence_hash TEXT NOT NULL, PRIMARY KEY(server,profile), FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE) WITHOUT ROWID";
    private static bool HasColdEvidenceTable(SqliteConnection db,SqliteTransaction? tx)=>Scalar(db,tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='profile_validation'") is not null;
    private static string? ReadColdEvidence(SqliteConnection db,SqliteTransaction tx,string server,string profile,string revision)
    {
        if(!HasColdEvidenceTable(db,tx))return null;
        using var cmd=Command(db,tx,"SELECT evidence_json,evidence_hash FROM profile_validation WHERE server=$p0 AND profile=$p1 AND revision=$p2 AND length(CAST(evidence_json AS BLOB))<=$p3",server,profile,revision,MaxColdEvidenceBytes);
        using var reader=cmd.ExecuteReader();if(!reader.Read())return null;
        var json=reader.GetString(0);return Digest(server+"\n"+profile+"\n"+revision+"\n"+json)==reader.GetString(1)?json:null;
    }
    private static void PutColdEvidence(SqliteConnection db,SqliteTransaction tx,string server,string profile,Snapshot snapshot)
    {
        if(snapshot.ColdEvidence is not { } json||System.Text.Encoding.UTF8.GetByteCount(json)>MaxColdEvidenceBytes)
        {
            if(HasColdEvidenceTable(db,tx))Execute(db,tx,"DELETE FROM profile_validation WHERE server=$p0 AND profile=$p1",server,profile);
            return;
        }
        Execute(db,tx,ColdEvidenceDdl);
        Execute(db,tx,"INSERT INTO profile_validation VALUES($p0,$p1,$p2,$p3,$p4) ON CONFLICT(server,profile) DO UPDATE SET revision=excluded.revision,evidence_json=excluded.evidence_json,evidence_hash=excluded.evidence_hash WHERE revision<>excluded.revision OR evidence_hash<>excluded.evidence_hash",server,profile,snapshot.Revision,json,Digest(server+"\n"+profile+"\n"+snapshot.Revision+"\n"+json));
    }
    private async Task SaveColdEvidenceAsync(UnitedCatalogScope scope,Snapshot snapshot,CancellationToken cancel,Func<bool>? stillCurrent)
    {
        await DiskGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            using var db=OpenDatabase(true);using var tx=db.BeginTransaction();
            if(ReadRevision(db,tx,scope)!=snapshot.Revision||stillCurrent is not null&&!stillCurrent())return;
            PutColdEvidence(db,tx,scope.Server.ToString("N"),scope.Profile.ToString("N"),snapshot);
            cancel.ThrowIfCancellationRequested();if(stillCurrent is not null&&!stillCurrent())return;tx.Commit();
        }
        catch(Exception ex) when(IsDiskError(ex)){/* Optional accelerator; never blocks authorized full reads. */}
        finally{DiskGate.Release();}
    }
    private static SqliteCommand Command(SqliteConnection db,SqliteTransaction? tx,string sql,params object?[] values)
    {
        var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText=sql;
        for(var i=0;i<values.Length;i++)cmd.Parameters.AddWithValue("$p"+i,(object?)values[i]??DBNull.Value);
        return cmd;
    }
    private static int Execute(SqliteConnection db,SqliteTransaction? tx,string sql,params object?[] values)
    {using var cmd=Command(db,tx,sql,values);return cmd.ExecuteNonQuery();}
    private static object? Scalar(SqliteConnection db,SqliteTransaction? tx,string sql,params object?[] values)
    {using var cmd=Command(db,tx,sql,values);return cmd.ExecuteScalar();}
    private SqliteConnection OpenDatabase(bool write)
    {
        if(write)
        {
            Directory.CreateDirectory(_directory);
            if(!OperatingSystem.IsWindows())File.SetUnixFileMode(_directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        }
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=DatabasePath,Mode=write?SqliteOpenMode.ReadWriteCreate:SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=10}.ToString());
        try
        {
            db.Open();Execute(db,null,"PRAGMA foreign_keys=ON");
            var version=Convert.ToInt32(Scalar(db,null,"PRAGMA user_version"));
            if(write)
            {
                if(!OperatingSystem.IsWindows())File.SetUnixFileMode(DatabasePath,UnixFileMode.UserRead|UnixFileMode.UserWrite);
                Execute(db,null,"PRAGMA synchronous=FULL");
                // No PRAGMA max_page_count cache quota: history and MAL source
                // records must be writable independently of the derived catalogue.
                // SQLite and the actual available filesystem space remain limits.
                if(version==0)
                {
                    using var init=db.BeginTransaction();Execute(db,init,DatabaseDdl);Execute(db,init,SourceDdl);Execute(db,init,"PRAGMA user_version=1");init.Commit();version=1;
                }
            }
            Require(version==DatabaseSchema,"Unsupported United database schema; preserve and migrate before writing");
            if(write&&!HasCarouselTable(db,null))
                Execute(db,null,"CREATE TABLE IF NOT EXISTS profile_carousel_views (server TEXT NOT NULL, profile TEXT NOT NULL, view_key TEXT NOT NULL, members_json TEXT NOT NULL CHECK(json_valid(members_json)), PRIMARY KEY(server,profile,view_key), FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE) WITHOUT ROWID");
            return db;
        }
        catch{db.Dispose();throw;}
    }
    private static string? ReadRevision(SqliteConnection db,SqliteTransaction? tx,UnitedCatalogScope scope)=>
        Scalar(db,tx,"SELECT revision FROM profiles WHERE server=$p0 AND profile=$p1",scope.Server.ToString("N"),scope.Profile.ToString("N")) as string;
    private bool DiskHeadMatches(UnitedCatalogScope scope,string revision)
    {
        try{if(!File.Exists(DatabasePath))return false;using var db=OpenDatabase(false);return ReadRevision(db,null,scope)==revision;}
        catch(Exception ex) when(IsDiskError(ex)){return false;}
    }
    private static bool IsDiskError(Exception ex)=>ex is SqliteException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException or InvalidOperationException or NullReferenceException;
    // Fixed categories only: no exception messages, paths, profile or item IDs.
    private static void ObserveDiskError(Exception ex,Action<string,double>? observe)
    {
        if(observe is null)return;
        if(ex is SqliteException sql)observe(sql.SqliteErrorCode switch
        {
            5 or 6=>"unitedSqliteBusy",
            8=>"unitedSqliteReadOnly",
            11 or 26=>"unitedSqliteCorrupt",
            13=>"unitedSqliteFull",
            14=>"unitedSqliteCannotOpen",
            19=>"unitedSqliteConstraint",
            _=>"unitedSqliteOther"
        },0);
        else observe(ex is IOException or UnauthorizedAccessException?"unitedDiskIoFailed":"unitedDiskDataFailed",0);
    }
    // A small, read-only view over the same durable catalogue. It is not a
    // complete snapshot, a freshness proof or an authorization decision.
    internal sealed record LatestLibraryPage(string Revision,JsonElement Library,string LanguageRevision,int MalAccount,UnitedCatalogEntry[] Rows,bool HasMore);
    internal LatestLibraryPage? ReadLatestLibraryPage(UnitedCatalogScope scope,Guid? library,int limit,CancellationToken cancel)
    {
        if(scope.Server==Guid.Empty||scope.Profile==Guid.Empty||library==Guid.Empty||limit is <1 or >25)return null;
        try
        {
            cancel.ThrowIfCancellationRequested();if(!File.Exists(DatabasePath))return null;
            using var db=OpenDatabase(false);using var tx=db.BeginTransaction(deferred:true);
            var server=scope.Server.ToString("N");var profile=scope.Profile.ToString("N");var lib=library?.ToString("N")??"";
            string revision,core;
            using(var cmd=Command(db,tx,"SELECT revision,header_json FROM profiles WHERE server=$p0 AND profile=$p1",server,profile))
            using(var r=cmd.ExecuteReader()){if(!r.Read())return null;revision=r.GetString(0);core=r.GetString(1);}
            using var header=JsonDocument.Parse(core);var h=header.RootElement;
            Require(Hash(revision)&&Field(h,"server")==server&&Field(h,"profile")==profile&&ArrayField(h,"libraries").Length==0,"Invalid United page scope");
            if(StringArray(h,"legacyLibraries").Contains(lib)||!h.GetProperty("malAccount").TryGetInt32(out int malAccount))return null;
            var libraries=new JsonArray();ReadDatabaseLibraries(db,tx,server,profile,libraries,cancel);
            var savedLibrary=libraries.SingleOrDefault(x=>x?["id"]?.GetValue<string>()==lib);
            var category=library is null?"collections":savedLibrary?["category"]?.GetValue<string>();
            if(category is not ("movies" or "series" or "mixed" or "anime" or "collections"))return null;
            var variant=category=="anime"?"anime":"movies";
            // Rank only indexed members and return one extra ID for pagination.
            // JSON rows and their relationships are reconstructed only below.
            const string rankedSql="""
SELECT p.item FROM profile_relations r
JOIN profile_items p ON p.server=r.server AND p.profile=r.profile AND p.item=r.item
JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash
WHERE r.server=$p0 AND r.profile=$p1 AND r.kind='shelf_ids' AND r.target=$p2
 AND json_extract(s.json,'$.type') IN ('Movie','Series')
 AND json_type(p.personal_json,'$.card')='object'
 AND COALESCE(json_extract(p.personal_json,'$.cardVariants.'||$p3||'.anime'),json_extract(p.personal_json,'$.card.anime'))=$p4
ORDER BY COALESCE(json_extract(s.json,'$.date_added'),'') COLLATE BINARY DESC,p.item COLLATE BINARY
LIMIT $p5
""";
            // BoxSets use the same stored rows, without reconstructing their members.
            const string boxSql="""
SELECT p.item FROM profile_items p
JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash
WHERE p.server=$p0 AND p.profile=$p1 AND json_extract(s.json,'$.type')='BoxSet'
 AND json_type(p.personal_json,'$.card')='object'
 AND ($p2='' OR EXISTS(SELECT 1 FROM profile_relations r WHERE r.server=p.server AND r.profile=p.profile AND r.item=p.item AND r.kind='shelf_ids' AND r.target=$p2))
ORDER BY COALESCE(json_extract(s.json,'$.date_added'),'') COLLATE BINARY DESC,p.item COLLATE BINARY
LIMIT $p3
""";
            var ids=new List<string>(limit+1);
            using(var cmd=category=="collections"?Command(db,tx,boxSql,server,profile,lib,limit+1):Command(db,tx,rankedSql,server,profile,lib,variant,category=="anime"?1:0,limit+1))
            using(var r=cmd.ExecuteReader())while(r.Read()){cancel.ThrowIfCancellationRequested();ids.Add(r.GetString(0));}
            Require(ids.All(GuidN)&&ids.Distinct(StringComparer.Ordinal).Count()==ids.Count,"Invalid United page ranking");
            var selected=ids.ToArray();var relations=ReadRelations(db,tx,server,profile,cancel,selected);
            var rows=new Dictionary<string,UnitedCatalogEntry>(StringComparer.Ordinal);
            using(var cmd=Command(db,tx,"SELECT p.item,p.row_hash,p.shared_hash,s.json,p.personal_json FROM json_each($p2) m JOIN profile_items p ON p.server=$p0 AND p.profile=$p1 AND p.item=m.value JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash",server,profile,JsonSerializer.Serialize(selected)))
            using(var r=cmd.ExecuteReader())while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();var id=r.GetString(0);var rowHash=r.GetString(1);var commonHash=r.GetString(2);var common=r.GetString(3);
                Require(GuidN(id)&&Hash(rowHash)&&Hash(commonHash)&&Digest(common)==commonHash,"Invalid United shared record");
                var json=JoinRow(common,RestoreRelations(r.GetString(4),relations.GetValueOrDefault(id)));
                Require(Digest(json)==rowHash,"Invalid United personal record");
                using var row=JsonDocument.Parse(json);var e=row.RootElement;
                Require(Field(e,"id")==id&&(library is null?Field(e,"type")=="BoxSet":StringArray(e,"shelf_ids").Contains(lib)&&StringArray(e,"library_ids").Contains(lib)),"Invalid United page membership");
                rows.Add(id,new(id,rowHash,json));
            }
            Require(rows.Count==selected.Length,"Incomplete United page");
            var result=new LatestLibraryPage(revision,JsonSerializer.SerializeToElement(savedLibrary),Field(h,"languageRevision")??"",malAccount,selected.Select(id=>rows[id]).ToArray(),selected.Length>limit);
            tx.Commit();return result;
        }
        catch(Exception ex) when(IsDiskError(ex)){return null;}
    }
    // The existing materialized membership is an optional first-page hint,
    // never a permission grant. Decode just this view (IDs only for a bitset).
    internal sealed record ProposalPage(string Revision,JsonElement Libraries,string LanguageRevision,int MalAccount,string[] Ids,bool HasMore);
    internal ProposalPage? ReadProposalPage(UnitedCatalogScope scope,string key,string mode,int limit,JsonElement currentRules,CancellationToken cancel)
    {
        if(scope.Server==Guid.Empty||scope.Profile==Guid.Empty||key.Length is <1 or >2000||mode is not ("random" or "latest")||limit is <1 or >25)return null;
        try
        {
            cancel.ThrowIfCancellationRequested();if(!File.Exists(DatabasePath))return null;
            using var db=OpenDatabase(false);using var tx=db.BeginTransaction(deferred:true);
            var server=scope.Server.ToString("N");var profile=scope.Profile.ToString("N");
            string revision,core;int count;
            using(var cmd=Command(db,tx,"SELECT revision,header_json,row_count FROM profiles WHERE server=$p0 AND profile=$p1",server,profile))
            using(var r=cmd.ExecuteReader()){if(!r.Read())return null;revision=r.GetString(0);core=r.GetString(1);count=r.GetInt32(2);}
            using var header=JsonDocument.Parse(core);var h=header.RootElement;
            Require(Hash(revision)&&Field(h,"server")==server&&Field(h,"profile")==profile&&ArrayField(h,"libraries").Length==0&&count is >=0 and <=MaxRows,"Invalid United proposal scope");
            if(!h.GetProperty("malAccount").TryGetInt32(out int malAccount)||!JsonElement.DeepEquals(CGet(h,"carouselRules"),currentRules))return null;
            var indexKey=key;
            if(key.StartsWith("genre:",StringComparison.Ordinal))
            {
                var order=CStrings(currentRules,"genreOrder");
                if(order.Length!=0?!order.Contains(key,StringComparer.Ordinal):!CStrings(currentRules,"genres").Any(g=>UnitedCarouselText.SingleGenreKey(UnitedCarouselText.Normalize(g))==key))return null;
                // The normal saved language rule uses an already materialized view.
                if(CStrings(CGet(currentRules,"genreLanguages"),key).Length is >0 and <4)indexKey="genre-lang:"+key;
            }
            else if(key.StartsWith("custom:",StringComparison.Ordinal)&&GuidN(key[7..]))
            {
                var defs=CGet(currentRules,"customCarousels");if(defs.ValueKind!=JsonValueKind.Array)return null;
                var def=defs.EnumerateArray().SingleOrDefault(d=>CText(d,"key")==key);
                if(def.ValueKind!=JsonValueKind.Object||CTrue(def,"hidden")||CText(def,"pending")=="yes"||CTemporal(def))return null;
                if((CText(def,"sort") is ""?"random":CText(def,"sort"))!=mode)return null;
            }
            else return null;
            if(!HasCarouselTable(db,tx))return null;
            var value=Scalar(db,tx,"SELECT members_json FROM profile_carousel_views WHERE server=$p0 AND profile=$p1 AND view_key=$p2",server,profile,indexKey) as string;
            if(value is null||value.Length>MaxCarouselBytes)return null;
            using var encoded=JsonDocument.Parse(value);
            string[] orderedIds=Array.Empty<string>();
            if(encoded.RootElement.ValueKind==JsonValueKind.String)
            {
                var all=new List<string>(count);
                using(var cmd=Command(db,tx,"SELECT item FROM profile_items WHERE server=$p0 AND profile=$p1 ORDER BY item COLLATE BINARY",server,profile))
                using(var r=cmd.ExecuteReader())while(r.Read()){cancel.ThrowIfCancellationRequested();all.Add(r.GetString(0));}
                Require(all.Count==count&&all.All(GuidN),"Invalid United proposal bitset scope");orderedIds=all.ToArray();
            }
            var members=CarouselMembers(encoded.RootElement,orderedIds);
            if(members is null||members.Length>count||!members.All(GuidN)||members.Distinct(StringComparer.Ordinal).Count()!=members.Length)return null;
            var ids=new List<string>(limit+1);
            if(mode=="random")Random.Shared.Shuffle(members);
            // Rank only the saved members; random uses a sampled prefix.
            // No JSON row or related records are reconstructed here.
            var candidates=mode=="random"?members.Take(limit+1).ToArray():members;
            var rank=mode=="random"?"CAST(m.key AS INTEGER)":"COALESCE(json_extract(s.json,'$.date_added'),'') COLLATE BINARY DESC,p.item COLLATE BINARY";
            using(var cmd=Command(db,tx,$"""
SELECT p.item FROM json_each($p2) m
JOIN profile_items p ON p.server=$p0 AND p.profile=$p1 AND p.item=m.value
JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash
WHERE json_extract(s.json,'$.type') IN ('Movie','Series')
 AND json_extract(s.json,'$.nativeType')=json_extract(s.json,'$.type')
 AND json_type(p.personal_json,'$.card')='object'
ORDER BY {rank} LIMIT $p3
""",server,profile,JsonSerializer.Serialize(candidates),limit+1))
            using(var r=cmd.ExecuteReader())while(r.Read()){cancel.ThrowIfCancellationRequested();ids.Add(r.GetString(0));}
            if(ids.Count!=Math.Min(members.Length,limit+1))return null;
            var libraries=new JsonArray();ReadDatabaseLibraries(db,tx,server,profile,libraries,cancel);
            var result=new ProposalPage(revision,JsonSerializer.SerializeToElement(libraries),Field(h,"languageRevision")??"",malAccount,ids.Take(limit).ToArray(),ids.Count>limit);
            tx.Commit();return result;
        }
        catch(Exception ex) when(IsDiskError(ex)){return null;}
    }

    private Task<Snapshot?> ReadAsync(UnitedCatalogScope scope,CancellationToken cancel,Action<string,double>? observe=null)
    {
        var phase="unitedDiskOpenFailed";
        try
        {
            cancel.ThrowIfCancellationRequested();if(!File.Exists(DatabasePath)){observe?.Invoke("unitedDiskMissingFile",0);return Task.FromResult<Snapshot?>(null);}
            using var db=OpenDatabase(false);using var tx=db.BeginTransaction(deferred:true);
            phase="unitedDiskProfileFailed";
            var server=scope.Server.ToString("N");var profile=scope.Profile.ToString("N");string revision,core;int count;
            using(var cmd=Command(db,tx,"SELECT revision,header_json,row_count FROM profiles WHERE server=$p0 AND profile=$p1",server,profile))
            using(var reader=cmd.ExecuteReader())
            {
                if(!reader.Read()){observe?.Invoke("unitedDiskMissingProfile",0);return Task.FromResult<Snapshot?>(null);}
                revision=reader.GetString(0);core=reader.GetString(1);count=reader.GetInt32(2);
            }
            Require(Hash(revision)&&count>=0&&count<=MaxRows,"Invalid United database manifest");
            phase="unitedDiskHeaderFailed";
            var header=ReadDatabaseHeader(db,tx,server,profile,core,cancel,out var externalViews);
            phase="unitedDiskRowsFailed";
            var relations=ReadRelations(db,tx,server,profile,cancel);
            var rows=new List<JsonElement>(count);long bytes=header.Length+CarouselBytes(externalViews);
            using(var cmd=Command(db,tx,"SELECT p.item,p.row_hash,p.shared_hash,s.json,p.personal_json FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=$p0 AND p.profile=$p1 ORDER BY p.item",server,profile))
            using(var reader=cmd.ExecuteReader())while(reader.Read())
            {
                cancel.ThrowIfCancellationRequested();var id=reader.GetString(0);var rowHash=reader.GetString(1);var commonHash=reader.GetString(2);var common=reader.GetString(3);
                Require(GuidN(id)&&Hash(rowHash)&&Hash(commonHash)&&Digest(common)==commonHash,"Invalid United shared record");
                var reconstructed=JoinRow(common,RestoreRelations(reader.GetString(4),relations.GetValueOrDefault(id)));
                Require(Digest(reconstructed)==rowHash,"Invalid United personal record");
                bytes+=System.Text.Encoding.UTF8.GetByteCount(reconstructed)+256;Require(bytes<=MaxSnapshotBytes&&rows.Count<count,"United database size mismatch");
                using var row=JsonDocument.Parse(reconstructed);Require(Field(row.RootElement,"id")==id,"Invalid United item identity");rows.Add(row.RootElement.Clone());
            }
            Require(rows.Count==count,"Incomplete United database profile");
            phase="unitedDiskValidationFailed";
            using var h=JsonDocument.Parse(header);var rebuilt=Build(scope,new(scope,h.RootElement,rows),cancel,materialize:false,storedViews:externalViews);
            var evidence=ReadColdEvidence(db,tx,server,profile,revision);
            tx.Commit();
            if(rebuilt.Revision!=revision){observe?.Invoke("unitedDiskRevisionMismatch",0);return Task.FromResult<Snapshot?>(null);}
            observe?.Invoke("unitedDiskReadOk",0);
            return Task.FromResult<Snapshot?>(rebuilt with {ColdEvidence=evidence});
        }
        catch(Exception ex) when(IsDiskError(ex)){observe?.Invoke(phase,0);ObserveDiskError(ex,observe);return Task.FromResult<Snapshot?>(null);}
    }
    private async Task<bool> SaveAsync(UnitedCatalogScope scope,Snapshot snapshot,CancellationToken cancel,Snapshot? previous=null,Func<bool>? stillCurrent=null,Action<string,double>? observe=null)
    {
        var phase="unitedSaveOpenFailed";
        var at=System.Diagnostics.Stopwatch.GetTimestamp();
        void Time(string name){observe?.Invoke(name,System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds);at=System.Diagnostics.Stopwatch.GetTimestamp();}
        await DiskGate.WaitAsync(cancel).ConfigureAwait(false);
        Time("unitedSaveGate");
        try
        {
            using var db=OpenDatabase(true);using var tx=db.BeginTransaction();
            Time("unitedSaveOpen");
            var server=scope.Server.ToString("N");var profile=scope.Profile.ToString("N");
            // Delta is legal ONLY against the exact durable base. Never use a
            // RAM revision to overwrite an unrelated on-disk generation.
            if(stillCurrent is not null&&!stillCurrent())return false;
            var diskRevision=ReadRevision(db,tx,scope);
            var delta=previous is not null&&diskRevision==previous.Revision;
            if(!delta)previous=null;
            observe?.Invoke(delta?"unitedSaveDelta":"unitedSaveFull",0);
            phase="unitedSaveHeaderFailed";
            var before=previous is null?null:SplitDatabaseHeader(previous.HeaderJson);
            var header=before is not null&&previous!.HeaderJson==snapshot.HeaderJson?before:SplitDatabaseHeader(snapshot.HeaderJson,before,previous?.HeaderJson);
            Time("unitedSaveSplitHeader");
            Execute(db,tx,"INSERT INTO profiles(server,profile,revision,header_json,row_count) VALUES($p0,$p1,$p2,$p3,$p4) ON CONFLICT(server,profile) DO UPDATE SET revision=excluded.revision,header_json=excluded.header_json,row_count=excluded.row_count WHERE revision<>excluded.revision OR header_json<>excluded.header_json OR row_count<>excluded.row_count",server,profile,snapshot.Revision,header.Core,snapshot.Entries.Count);
            if(!delta)
            {
                Execute(db,tx,"DELETE FROM profile_items WHERE server=$p0 AND profile=$p1",server,profile);
                Execute(db,tx,"DELETE FROM profile_libraries WHERE server=$p0 AND profile=$p1",server,profile);
                Execute(db,tx,"DELETE FROM profile_mal_entries WHERE server=$p0 AND profile=$p1",server,profile);
            }
            else foreach(var id in previous!.Entries.Keys.Where(id=>!snapshot.Entries.ContainsKey(id)))
                Execute(db,tx,"DELETE FROM profile_items WHERE server=$p0 AND profile=$p1 AND item=$p2",server,profile,id);
            Time("unitedSaveProfile");
            phase="unitedSaveRowsFailed";
            foreach(var entry in snapshot.Entries.Values)
            {
                cancel.ThrowIfCancellationRequested();
                if(previous is not null&&previous.Entries.TryGetValue(entry.Id,out var prior)&&prior.Hash==entry.Hash)continue;
                var (common,personal)=SplitRow(entry.Json);var hash=Digest(common);
                var (state,links)=SplitRelations(personal);
                Execute(db,tx,"INSERT INTO shared_items VALUES($p0,$p1,$p2,$p3) ON CONFLICT(server,item,content_hash) DO UPDATE SET json=excluded.json WHERE json<>excluded.json",server,entry.Id,hash,common);
                Execute(db,tx,"INSERT INTO profile_items VALUES($p0,$p1,$p2,$p3,$p4,$p5) ON CONFLICT(server,profile,item) DO UPDATE SET row_hash=excluded.row_hash,shared_hash=excluded.shared_hash,personal_json=excluded.personal_json",server,profile,entry.Id,entry.Hash,hash,state);
                var oldLinks=previous is not null&&previous.Entries.TryGetValue(entry.Id,out var priorEntry)?SplitRelations(priorEntry.Json).Links:null;
                SaveRelations(db,tx,server,profile,entry.Id,links,oldLinks);
            }
            Time("unitedSaveRows");
            phase="unitedSaveHeaderFailed";
            SaveDatabaseHeader(db,tx,server,profile,header,before,cancel);
            Time("unitedSaveHeader");
            phase="unitedSaveCarouselFailed";
            SaveCarouselViews(db,tx,server,profile,snapshot.CarouselViews?.ToDictionary(x=>x.Key,x=>x.Value,StringComparer.Ordinal)??header.Carousels,cancel);
            Time("unitedSaveCarousels");
            phase="unitedSaveEvidenceFailed";
            PutColdEvidence(db,tx,server,profile,snapshot);
            Time("unitedSaveEvidence");
            cancel.ThrowIfCancellationRequested();if(stillCurrent is not null&&!stillCurrent())return false;
            phase="unitedSaveCommitFailed";
            tx.Commit();Time("unitedSaveCommit");return true;
        }
        catch(Exception ex) when(IsDiskError(ex)){observe?.Invoke(phase,0);ObserveDiskError(ex,observe);return false;}
        finally{DiskGate.Release();}
    }
    internal UnitedCatalogScope[] PreparedScopes()
    {
        if(!File.Exists(DatabasePath))return Array.Empty<UnitedCatalogScope>();
        using var db=OpenDatabase(false);using var cmd=Command(db,null,"SELECT server,profile FROM profiles ORDER BY server,profile");
        using var reader=cmd.ExecuteReader();var result=new List<UnitedCatalogScope>();
        while(reader.Read())if(Guid.TryParseExact(reader.GetString(0),"N",out var server)&&Guid.TryParseExact(reader.GetString(1),"N",out var profile)&&server!=Guid.Empty&&profile!=Guid.Empty)result.Add(new(server,profile));
        return result.ToArray();
    }
    internal object DatabaseSummary(Guid server)
    {
        if(!File.Exists(DatabasePath))return new{items=0,itemVersions=0,relations=0,libraries=0,profiles=0,personalRows=0,malEntries=0,carouselViews=0,bytes=0L,warningBytes=DatabaseWarningBytes,storageWarning=false};
        using var db=OpenDatabase(false);using var tx=db.BeginTransaction(deferred:true);var key=server.ToString("N");
        int Count(string sql)=>Convert.ToInt32(Scalar(db,tx,sql,key));
        var bytes=new FileInfo(DatabasePath).Length;
        var result=new{items=Count("SELECT COUNT(DISTINCT item) FROM shared_items WHERE server=$p0"),itemVersions=Count("SELECT COUNT(*) FROM shared_items WHERE server=$p0"),relations=Count("SELECT COUNT(*) FROM shared_relations WHERE server=$p0"),libraries=Count("SELECT COUNT(DISTINCT library) FROM shared_libraries WHERE server=$p0"),profiles=Count("SELECT COUNT(*) FROM profiles WHERE server=$p0"),personalRows=Count("SELECT COUNT(*) FROM profile_items WHERE server=$p0"),malEntries=Count("SELECT COUNT(*) FROM profile_mal_entries WHERE server=$p0"),carouselViews=HasCarouselTable(db,tx)?Count("SELECT COUNT(*) FROM profile_carousel_views WHERE server=$p0"):0,bytes,warningBytes=DatabaseWarningBytes,storageWarning=bytes>=DatabaseWarningBytes};tx.Commit();return result;
    }
    private void ClearDatabase()
    {
        if(!File.Exists(DatabasePath))return;
        using var db=OpenDatabase(true);using var tx=db.BeginTransaction();
        Execute(db,tx,"DELETE FROM profiles");Execute(db,tx,"DELETE FROM shared_items");Execute(db,tx,"DELETE FROM shared_libraries");Execute(db,tx,"DELETE FROM shared_relations");tx.Commit();
    }
}
