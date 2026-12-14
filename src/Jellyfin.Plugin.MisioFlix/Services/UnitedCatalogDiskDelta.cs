using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class UnitedCatalogStore
{
    private static readonly string[] RelationFields={"library_ids","shelf_ids","collection_ids","member_ids"};
    private sealed record DatabaseRelation(string Kind,int Ordinal,string Target);
    private static (string State,List<DatabaseRelation> Links) SplitRelations(string json)
    {
        var row=JsonNode.Parse(json)!.AsObject();var links=new List<DatabaseRelation>();
        foreach(var field in RelationFields)if(row[field] is JsonArray ids)
        {
            for(var i=0;i<ids.Count;i++){var target=ids[i]?.GetValue<string>();Require(GuidN(target),"Invalid United relation");links.Add(new(field,i,target!));}
            row[field]=new JsonArray();
        }
        return(CanonicalNode(row),links);
    }
    private static JsonObject RestoreRelations(string json,List<DatabaseRelation>? links)
    {
        var row=JsonNode.Parse(json)!.AsObject();
        if(links is not null)foreach(var link in links)
        {
            Require(RelationFields.Contains(link.Kind)&&row[link.Kind] is JsonArray&&GuidN(link.Target),"Invalid United relation");
            var array=row[link.Kind]!.AsArray();Require(array.Count==link.Ordinal,"Invalid United relation order");array.Add(link.Target);
        }
        return row;
    }
    private static Dictionary<string,List<DatabaseRelation>> ReadRelations(SqliteConnection db,SqliteTransaction tx,string server,string profile,CancellationToken cancel,string[]? selected=null)
    {
        var result=new Dictionary<string,List<DatabaseRelation>>(StringComparer.Ordinal);long count=0;
        const string query="SELECT p.item,p.kind,p.ordinal,p.target FROM profile_relations p JOIN shared_relations s ON s.server=p.server AND s.item=p.item AND s.kind=p.kind AND s.target=p.target WHERE p.server=$p0 AND p.profile=$p1";
        using var cmd=selected is null?Command(db,tx,query+" ORDER BY p.item,p.kind,p.ordinal",server,profile):
            Command(db,tx,query+" AND p.item IN (SELECT value FROM json_each($p2)) ORDER BY p.item,p.kind,p.ordinal",server,profile,JsonSerializer.Serialize(selected));
        using var reader=cmd.ExecuteReader();while(reader.Read())
        {
            cancel.ThrowIfCancellationRequested();Require(++count<=MaxSnapshotBytes/64,"Too many United relations");var id=reader.GetString(0);Require(GuidN(id),"Invalid United relation item");
            if(!result.TryGetValue(id,out var rows))result[id]=rows=new();rows.Add(new(reader.GetString(1),reader.GetInt32(2),reader.GetString(3)));
        }
        return result;
    }
    private static void SaveRelations(SqliteConnection db,SqliteTransaction tx,string server,string profile,string item,List<DatabaseRelation> links,List<DatabaseRelation>? before)
    {
        if(before is not null&&before.SequenceEqual(links))return;
        var old=(before??new()).ToDictionary(x=>(x.Kind,x.Ordinal));var next=links.ToDictionary(x=>(x.Kind,x.Ordinal));
        foreach(var (key,link) in old)if(!next.ContainsKey(key))Execute(db,tx,"DELETE FROM profile_relations WHERE server=$p0 AND profile=$p1 AND item=$p2 AND kind=$p3 AND ordinal=$p4",server,profile,item,link.Kind,link.Ordinal);
        foreach(var (key,link) in next)
        {
            if(old.TryGetValue(key,out var previous)&&previous==link)continue;
            Execute(db,tx,"INSERT OR IGNORE INTO shared_relations VALUES($p0,$p1,$p2,$p3)",server,item,link.Kind,link.Target);
            Execute(db,tx,"INSERT INTO profile_relations VALUES($p0,$p1,$p2,$p3,$p4,$p5) ON CONFLICT(server,profile,item,kind,ordinal) DO UPDATE SET target=excluded.target",server,profile,item,link.Kind,link.Ordinal,link.Target);
        }
    }
    private static readonly HashSet<string> LibraryFields=new(StringComparer.Ordinal){"id","name","category","href","animeRole"};
    private sealed record DatabaseLibrary(int Ordinal,string Hash,string Common,string Personal);
    private sealed record DatabaseMal(string? Entry,string? Version);
    private sealed record DatabaseHeader(string Core,Dictionary<string,DatabaseLibrary> Libraries,Dictionary<string,DatabaseMal> Mal,Dictionary<string,string> Carousels);
    private static string CanonicalNode(JsonNode? node)=>Canonical(JsonSerializer.SerializeToElement(node));
    private static DatabaseHeader SplitDatabaseHeader(string json,DatabaseHeader? before=null,string? previousJson=null)
    {
        var header=JsonNode.Parse(json)!.AsObject();var libraries=new Dictionary<string,DatabaseLibrary>(StringComparer.Ordinal);var i=0;
        foreach(var value in header["libraries"]!.AsArray())
        {
            var personal=value!.AsObject();var id=personal["id"]!.GetValue<string>();var common=new JsonObject();
            foreach(var field in LibraryFields)if(personal.TryGetPropertyValue(field,out var v)){common[field]=v?.DeepClone();personal.Remove(field);}
            var shared=CanonicalNode(common);libraries.Add(id,new(i++,Digest(shared),shared,CanonicalNode(personal)));
        }
        header["libraries"]=new JsonArray();var mal=new Dictionary<string,DatabaseMal>(StringComparer.Ordinal);
        if(header["mal"] is JsonObject archive)
        {
            // Reuse only the byte-identical archive from this exact durable base.
            var reuseMal=false;
            if(before is not null&&previousJson is not null)
            {
                using var oldDoc=JsonDocument.Parse(previousJson);using var newDoc=JsonDocument.Parse(json);
                reuseMal=oldDoc.RootElement.TryGetProperty("mal",out var oldMal)&&newDoc.RootElement.TryGetProperty("mal",out var newMal)&&oldMal.GetRawText()==newMal.GetRawText();
            }
            var entries=archive["entries"] as JsonObject;var versions=archive["versions"] as JsonObject;
            if(reuseMal)mal=before!.Mal;
            else foreach(var key in (entries?.Select(x=>x.Key)??Enumerable.Empty<string>()).Concat(versions?.Select(x=>x.Key)??Enumerable.Empty<string>()).Distinct(StringComparer.Ordinal))
            {
                var entry=entries is not null&&entries.TryGetPropertyValue(key,out var e)?CanonicalNode(e):null;
                var version=versions is not null&&versions.TryGetPropertyValue(key,out var v)?CanonicalNode(v):null;
                mal.Add(key,new(entry,version));
            }
            if(entries is not null)archive["entries"]=new JsonObject();if(versions is not null)archive["versions"]=new JsonObject();
        }
        var carousels=new Dictionary<string,string>(StringComparer.Ordinal);
        if(header["carouselIndex"] is JsonObject index)
        {
            foreach(var (key,value) in index)carousels.Add(key,CanonicalNode(value));
            header["carouselIndex"]=new JsonObject();
        }
        return new(CanonicalNode(header),libraries,mal,carousels);
    }
    private static void ReadDatabaseLibraries(SqliteConnection db,SqliteTransaction tx,string server,string profile,JsonArray libraries,CancellationToken cancel)
    {
        using(var cmd=Command(db,tx,"SELECT p.library,p.ordinal,p.shared_hash,s.json,p.personal_json FROM profile_libraries p JOIN shared_libraries s ON s.server=p.server AND s.library=p.library AND s.content_hash=p.shared_hash WHERE p.server=$p0 AND p.profile=$p1 ORDER BY p.ordinal",server,profile))
        using(var reader=cmd.ExecuteReader())while(reader.Read())
        {
            cancel.ThrowIfCancellationRequested();var id=reader.GetString(0);var common=reader.GetString(3);Require(GuidN(id)&&reader.GetInt32(1)==libraries.Count&&Digest(common)==reader.GetString(2),"Invalid United shared library");
            var row=JsonNode.Parse(reader.GetString(4))!.AsObject();foreach(var (key,value) in JsonNode.Parse(common)!.AsObject())
            {Require(LibraryFields.Contains(key)&&!row.ContainsKey(key),"Invalid shared library field");row[key]=value?.DeepClone();}
            Require(row["id"]?.GetValue<string>()==id,"Invalid United library identity");libraries.Add(row);
        }
    }
    private static string ReadDatabaseHeader(SqliteConnection db,SqliteTransaction tx,string server,string profile,string core,CancellationToken cancel,out IReadOnlyDictionary<string,string>? externalViews)
    {
        var header=JsonNode.Parse(core)!.AsObject();var libraries=header["libraries"]!.AsArray();Require(libraries.Count==0,"Invalid United library header");
        ReadDatabaseLibraries(db,tx,server,profile,libraries,cancel);
        using(var cmd=Command(db,tx,"SELECT mal_id,entry_json,version_json FROM profile_mal_entries WHERE server=$p0 AND profile=$p1 ORDER BY mal_id",server,profile))
        using(var reader=cmd.ExecuteReader())while(reader.Read())
        {
            cancel.ThrowIfCancellationRequested();var id=reader.GetString(0);var archive=header["mal"] as JsonObject??throw new InvalidDataException("Invalid United MAL partition");
            if(!reader.IsDBNull(1)){var entries=archive["entries"] as JsonObject??throw new InvalidDataException("Invalid United MAL entries");entries.Add(id,JsonNode.Parse(reader.GetString(1)));}
            if(!reader.IsDBNull(2)){var versions=archive["versions"] as JsonObject??throw new InvalidDataException("Invalid United MAL versions");versions.Add(id,JsonNode.Parse(reader.GetString(2)));}
        }
        // Old experimental headers contained their full index. An additive
        // table migration does not change their checksum until the next save.
        var external=header.ContainsKey("carouselIndexHash")?new Dictionary<string,string>(StringComparer.Ordinal):null;
        externalViews=external;long carouselBytes=0;
        if(HasCarouselTable(db,tx))
        {
            using var cmd=Command(db,tx,"SELECT view_key,members_json FROM profile_carousel_views WHERE server=$p0 AND profile=$p1 ORDER BY view_key",server,profile);
            using var reader=cmd.ExecuteReader();while(reader.Read())
            {
                cancel.ThrowIfCancellationRequested();
                var key=reader.GetString(0);var value=reader.GetString(1);
                carouselBytes+=128L+System.Text.Encoding.UTF8.GetByteCount(key)+System.Text.Encoding.UTF8.GetByteCount(value);
                Require(carouselBytes<=MaxCarouselBytes,"United carousel partition too large");
                if(external is not null){Require(external.Count<MaxCarouselViews,"Too many United carousels");external.Add(key,value);}
                else
                {
                    var index=header["carouselIndex"] as JsonObject??throw new InvalidDataException("Invalid United carousel partition");
                    index.Add(key,JsonNode.Parse(value));
                }
            }
        }
        return CanonicalNode(header);
    }
    private static bool HasCarouselTable(SqliteConnection db,SqliteTransaction? tx)=>
        Scalar(db,tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='profile_carousel_views'") is not null;
    private static void SaveCarouselViews(SqliteConnection db,SqliteTransaction tx,string server,string profile,Dictionary<string,string> next,CancellationToken cancel)
    {
        // Compare actual durable rows, including a previous inline index.
        var old=new Dictionary<string,string>(StringComparer.Ordinal);
        using(var cmd=Command(db,tx,"SELECT view_key,members_json FROM profile_carousel_views WHERE server=$p0 AND profile=$p1",server,profile))
        using(var reader=cmd.ExecuteReader())while(reader.Read())old.Add(reader.GetString(0),reader.GetString(1));
        foreach(var key in old.Keys.Where(key=>!next.ContainsKey(key)))
        {cancel.ThrowIfCancellationRequested();Execute(db,tx,"DELETE FROM profile_carousel_views WHERE server=$p0 AND profile=$p1 AND view_key=$p2",server,profile,key);}
        foreach(var (key,value) in next)
        {
            cancel.ThrowIfCancellationRequested();if(old.GetValueOrDefault(key)==value)continue;
            Execute(db,tx,"INSERT INTO profile_carousel_views VALUES($p0,$p1,$p2,$p3) ON CONFLICT(server,profile,view_key) DO UPDATE SET members_json=excluded.members_json",server,profile,key,value);
        }
    }
    private static void SaveDatabaseHeader(SqliteConnection db,SqliteTransaction tx,string server,string profile,DatabaseHeader next,DatabaseHeader? before,CancellationToken cancel)
    {
        if(!ReferenceEquals(next.Libraries,before?.Libraries))
        {
        if(before is not null)foreach(var id in before.Libraries.Keys.Where(id=>!next.Libraries.ContainsKey(id)))
            Execute(db,tx,"DELETE FROM profile_libraries WHERE server=$p0 AND profile=$p1 AND library=$p2",server,profile,id);
        foreach(var (id,library) in next.Libraries)
        {
            cancel.ThrowIfCancellationRequested();if(before is not null&&before.Libraries.TryGetValue(id,out var old)&&old==library)continue;
            Execute(db,tx,"INSERT INTO shared_libraries VALUES($p0,$p1,$p2,$p3) ON CONFLICT(server,library,content_hash) DO UPDATE SET json=excluded.json WHERE json<>excluded.json",server,id,library.Hash,library.Common);
            Execute(db,tx,"INSERT INTO profile_libraries VALUES($p0,$p1,$p2,$p3,$p4,$p5) ON CONFLICT(server,profile,library) DO UPDATE SET ordinal=excluded.ordinal,shared_hash=excluded.shared_hash,personal_json=excluded.personal_json",server,profile,id,library.Ordinal,library.Hash,library.Personal);
        }
        }
        if(ReferenceEquals(next.Mal,before?.Mal))return;
        if(before is not null)foreach(var id in before.Mal.Keys.Where(id=>!next.Mal.ContainsKey(id)))
            Execute(db,tx,"DELETE FROM profile_mal_entries WHERE server=$p0 AND profile=$p1 AND mal_id=$p2",server,profile,id);
        foreach(var (id,entry) in next.Mal)
        {
            cancel.ThrowIfCancellationRequested();if(before is not null&&before.Mal.TryGetValue(id,out var old)&&old==entry)continue;
            Execute(db,tx,"INSERT INTO profile_mal_entries VALUES($p0,$p1,$p2,$p3,$p4) ON CONFLICT(server,profile,mal_id) DO UPDATE SET entry_json=excluded.entry_json,version_json=excluded.version_json",server,profile,id,entry.Entry,entry.Version);
        }
    }
}
