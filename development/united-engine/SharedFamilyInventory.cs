using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MisioFlix.United.Development;

internal sealed record SharedFamilyNode(Guid Id,ItemAddressKind Kind,Guid Root,Guid Season=default);
internal sealed record SharedFamilyInventory(Scope Scope,SharedFamilyNode[] Nodes,string Fingerprint)
{
    internal const int Limit=250000;
    // The total is supplied by the unrestricted native query, not inferred
    // from the union of profile projections. No titles, paths or user data.
    internal static SharedFamilyInventory? Create(Scope scope,int total,IReadOnlyCollection<SharedFamilyNode> nodes,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.Server==Guid.Empty||!scope.IsShared||total<0||total>Limit||nodes.Count!=total)return null;
        var byId=new Dictionary<Guid,SharedFamilyNode>();
        foreach(var n in nodes)
        {
            cancel.ThrowIfCancellationRequested();
            if(n.Id==Guid.Empty||n.Root==Guid.Empty||!byId.TryAdd(n.Id,n))return null;
        }
        foreach(var n in nodes)
        {
            cancel.ThrowIfCancellationRequested();
            if(n.Kind is ItemAddressKind.Movie or ItemAddressKind.Series)
            {
                if(n.Root!=n.Id||n.Season!=Guid.Empty)return null;
            }
            else if(n.Kind is ItemAddressKind.Season or ItemAddressKind.Episode)
            {
                if(n.Id==n.Root||!byId.TryGetValue(n.Root,out var root)||root.Kind!=ItemAddressKind.Series)return null;
                if(n.Kind==ItemAddressKind.Season&&n.Season!=Guid.Empty)return null;
                if(n.Season!=Guid.Empty&&(!byId.TryGetValue(n.Season,out var season)||season.Kind!=ItemAddressKind.Season||season.Root!=n.Root))return null;
            }
            else return null;
        }
        var sorted=nodes.OrderBy(x=>x.Id).ToArray();
        return new(scope,sorted,ProjectionRowCodec.Hash(JsonSerializer.Serialize(new{version="mf-shared-family-v1",server=scope.S,nodes=sorted})));
    }
}
// Diagnostic coverage of the selected native common fields. It is not a
// complete metadata checkpoint (e.g. images, collection metadata and NFO
// overrides have independent sources).
internal sealed record SharedNativeMetadataAudit(int Records,string Fingerprint)
{
    internal static SharedNativeMetadataAudit? Compare(SharedFamilyInventory family,
        IReadOnlyDictionary<Guid,string> first,IReadOnlyDictionary<Guid,string> second,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(first.Count!=family.Nodes.Length||second.Count!=family.Nodes.Length)return null;
        foreach(var node in family.Nodes)
        {
            cancel.ThrowIfCancellationRequested();
            if(!first.TryGetValue(node.Id,out var hash)||!SharedExternalInventory.Hash(hash)||
               !second.TryGetValue(node.Id,out var repeated)||hash!=repeated)return null;
        }
        return new(first.Count,ProjectionRowCodec.Hash(JsonSerializer.Serialize(new{version="mf-native-common-fields-v1",
            family=family.Fingerprint,rows=first.OrderBy(x=>x.Key)})));
    }
}
internal sealed record SharedFamilyStageSummary(int Movies,int Series,int Seasons,int Episodes,int Profiles,int ProjectedNativeRows,int UnsupportedProjectedRows,int UnprojectedRoots);

internal sealed partial class EngineStore
{
    // Staging is intentionally distinct from united_dependency and
    // united_source_checkpoint. Identity coverage alone cannot attest
    // shared metadata contents, collection edges or arbitrary legacy folders.
    // Diagnostic evidence only. No raw fields, private data or paths.
    internal static SharedNativeMetadataAudit StageNativeMetadata(SqliteConnection db,SqliteTransaction tx,
        SharedFamilyInventory family,State expected,IReadOnlyDictionary<Guid,string> first,
        IReadOnlyDictionary<Guid,string> second,CancellationToken cancel,Func<bool> stillCurrent)
    {
        cancel.ThrowIfCancellationRequested();
        var scope=family.Scope;
        var audit=SharedNativeMetadataAudit.Compare(family,first,second,cancel);
        if(!scope.IsShared||expected.Prepared||!expected.Gap||audit is null)
            throw new InvalidDataException("United native metadata staging invalid");
        if(!stillCurrent()||Read(db,tx,scope)!=expected)
            throw new InvalidDataException("United native metadata staging superseded");
        using(var c=Command(db,tx,"SELECT fingerprint,journal_json FROM united_preparation_family_state WHERE server=$s",("$s",scope.S)))
        using(var r=c.ExecuteReader())
            if(!r.Read()||r.GetString(0)!=family.Fingerprint||r.GetString(1)!=JsonSerializer.Serialize(expected))
                throw new InvalidDataException("United native metadata family differs");
        Run(db,tx,"CREATE TABLE IF NOT EXISTS united_preparation_native_metadata_state(server TEXT PRIMARY KEY,family_hash TEXT NOT NULL,journal_json TEXT NOT NULL,fingerprint TEXT NOT NULL,record_count INTEGER NOT NULL,FOREIGN KEY(server) REFERENCES united_preparation_family_state(server) ON DELETE CASCADE) WITHOUT ROWID");
        Run(db,tx,"CREATE TABLE IF NOT EXISTS united_preparation_native_metadata_map(server TEXT NOT NULL,source_id TEXT NOT NULL,content_hash TEXT NOT NULL,PRIMARY KEY(server,source_id),FOREIGN KEY(server) REFERENCES united_preparation_native_metadata_state(server) ON DELETE CASCADE) WITHOUT ROWID");
        Run(db,tx,"DELETE FROM united_preparation_native_metadata_map WHERE server=$s",("$s",scope.S));
        Run(db,tx,"INSERT INTO united_preparation_native_metadata_state(server,family_hash,journal_json,fingerprint,record_count) VALUES($s,$f,$j,$h,$n) ON CONFLICT(server) DO UPDATE SET family_hash=excluded.family_hash,journal_json=excluded.journal_json,fingerprint=excluded.fingerprint,record_count=excluded.record_count",
            ("$s",scope.S),("$f",family.Fingerprint),("$j",JsonSerializer.Serialize(expected)),("$h",audit.Fingerprint),("$n",audit.Records));
        using(var insert=Command(db,tx,"INSERT INTO united_preparation_native_metadata_map(server,source_id,content_hash) VALUES($s,$id,$h)",
            ("$s",scope.S),("$id",""),("$h","")))
            foreach(var (id,hash) in first)
            {
                cancel.ThrowIfCancellationRequested();
                insert.Parameters["$id"].Value=id.ToString("N");insert.Parameters["$h"].Value=hash;insert.ExecuteNonQuery();
            }
        var durable=new Dictionary<Guid,string>();
        using(var c=Command(db,tx,"SELECT m.source_id,m.content_hash FROM united_preparation_native_metadata_map m JOIN united_preparation_family_map f ON f.server=m.server AND f.source_id=m.source_id WHERE m.server=$s",("$s",scope.S)))
        using(var r=c.ExecuteReader())
            while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();
                if(durable.Count>=family.Nodes.Length||!Guid.TryParseExact(r.GetString(0),"N",out var id)||!durable.TryAdd(id,r.GetString(1)))
                    throw new InvalidDataException("United native metadata durable identity differs");
            }
        if(SharedNativeMetadataAudit.Compare(family,first,durable,cancel)!=audit)
            throw new InvalidDataException("United native metadata durable evidence differs");
        if(!stillCurrent()||Read(db,tx,scope)!=expected)
            throw new InvalidDataException("United native metadata durable evidence superseded");
        return audit;
    }

    // The global descriptive map comes from two independent unrestricted
    // family observations. Match each profile's exact authorized DTO subset,
    // never require that a restricted profile sees the whole server.
    internal static FinalSharedMetadataConsumption VerifySharedMetadataConsumption(SqliteConnection db,SqliteTransaction tx,
        PreparationSourceReceipt receipt,IReadOnlyDictionary<Guid,string> core,CancellationToken cancel,SharedMetadataReplay listing)
    {
        var proof=receipt.Projection?.Native.Shared??throw new InvalidDataException("United shared metadata consumption missing");
        var authorized=new List<Guid>();var common=new Dictionary<Guid,string>();
        using(var c=Command(db,tx,"SELECT p.item,s.json,json_extract(s.json,'$.nativeType') FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=$s AND p.profile=$p",Args(receipt.Scope)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(common.Count>=receipt.Rows||!Guid.TryParseExact(r.GetString(0),"N",out var id)||id==Guid.Empty||
               !common.TryAdd(id,ProjectionRowCodec.Hash(r.GetString(1))))
                throw new InvalidDataException("United shared metadata projection identity differs");
            if(!r.IsDBNull(2)&&r.GetString(2) is "Movie" or "Series" or "Season")authorized.Add(id);
        }
        SharedMetadataConsumption.Verify(receipt.Scope,proof,authorized,core,common,listing);
        return new(receipt.Scope,receipt.Revision,proof);
    }

    private const string SharedFamilyStageDdl="""
CREATE TABLE IF NOT EXISTS united_preparation_family_state (
 server TEXT PRIMARY KEY, fingerprint TEXT NOT NULL, journal_json TEXT NOT NULL,
 profiles_json TEXT NOT NULL, node_count INTEGER NOT NULL
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_preparation_family_map (
 server TEXT NOT NULL, source_id TEXT NOT NULL, kind INTEGER NOT NULL,
 root_id TEXT NOT NULL, season_id TEXT NOT NULL,
 PRIMARY KEY(server,source_id),
 FOREIGN KEY(server) REFERENCES united_preparation_family_state(server) ON DELETE CASCADE
) WITHOUT ROWID;
""";
    internal static SharedFamilyStageSummary StageSharedFamilyInventory(SqliteConnection db,SqliteTransaction tx,
        SharedFamilyInventory inventory,State expected,IReadOnlyDictionary<Guid,string> profiles,
        CancellationToken cancel,Func<bool> stillCurrent)
    {
        cancel.ThrowIfCancellationRequested();
        var scope=inventory.Scope;
        var verified=SharedFamilyInventory.Create(scope,inventory.Nodes.Length,inventory.Nodes,cancel);
        if(verified is null||verified.Fingerprint!=inventory.Fingerprint||profiles.Count==0||profiles.Count>4096||
           expected.Prepared||!expected.Gap)
            throw new InvalidDataException("Shared family preparation invalid");
        if(!stillCurrent()||Read(db,tx,scope)!=expected)
            throw new InvalidDataException("Shared family preparation superseded");
        var byId=verified.Nodes.ToDictionary(x=>x.Id);
        var visibleRoots=new HashSet<Guid>();int projected=0,unsupported=0;
        foreach(var (profile,revision) in profiles.OrderBy(x=>x.Key))
        {
            cancel.ThrowIfCancellationRequested();
            if(profile==Guid.Empty)throw new InvalidDataException("Invalid prepared profile");
            var privateScope=new Scope(scope.Server,profile);
            var receipt=ReadMatchingPreparationReceipt(db,tx,privateScope);
            if(receipt is null||receipt.Revision!=revision||receipt.Journal.Shared!=expected)
                throw new InvalidDataException("Shared family preparation has stale profile receipt");
            using var c=Command(db,tx,"SELECT p.item,json_extract(s.json,'$.nativeType'),json_extract(s.json,'$.type'),json_extract(s.json,'$.parent_series_id') FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=$s AND p.profile=$p",Args(privateScope));
            using var r=c.ExecuteReader();int count=0;
            while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();count++;
                if(!Guid.TryParseExact(r.GetString(0),"N",out var id)||id==Guid.Empty)throw new InvalidDataException("Invalid projected identity");
                var native=r.IsDBNull(1)?"":r.GetString(1);var type=r.IsDBNull(2)?"":r.GetString(2);
                // Collections are not family roots. Legacy Folder/Video
                // mappings remain explicit unsupported evidence.
                if(native=="BoxSet"&&type=="BoxSet")continue;
                var kind=native switch{"Movie"=>ItemAddressKind.Movie,"Series"=>ItemAddressKind.Series,"Season"=>ItemAddressKind.Season,_=>ItemAddressKind.Unknown};
                if(kind==ItemAddressKind.Unknown){unsupported++;continue;}
                if(!byId.TryGetValue(id,out var node)||node.Kind!=kind||native!=type||
                   kind==ItemAddressKind.Season&&(r.IsDBNull(3)||!Guid.TryParse(r.GetString(3),out var parent)||parent!=node.Root))
                    throw new InvalidDataException("Projected native family differs from global inventory");
                visibleRoots.Add(node.Root);projected++;
            }
            if(count!=receipt.Rows)throw new InvalidDataException("Prepared row count differs from inventory comparison");
        }
        if(!stillCurrent()||Read(db,tx,scope)!=expected)throw new InvalidDataException("Shared family preparation superseded");
        Run(db,tx,SharedFamilyStageDdl);
        Run(db,tx,"DELETE FROM united_preparation_family_map WHERE server=$s",("$s",scope.S));
        Run(db,tx,"INSERT INTO united_preparation_family_state(server,fingerprint,journal_json,profiles_json,node_count) VALUES($s,$h,$j,$p,$n) ON CONFLICT(server) DO UPDATE SET fingerprint=excluded.fingerprint,journal_json=excluded.journal_json,profiles_json=excluded.profiles_json,node_count=excluded.node_count",
            ("$s",scope.S),("$h",verified.Fingerprint),("$j",JsonSerializer.Serialize(expected)),("$p",JsonSerializer.Serialize(profiles.OrderBy(x=>x.Key))),("$n",verified.Nodes.Length));
        // Reuse a parameterized statement for the complete map.
        using(var insert=Command(db,tx,"INSERT INTO united_preparation_family_map(server,source_id,kind,root_id,season_id) VALUES($s,$id,$k,$r,$season)",
            ("$s",scope.S),("$id",""),("$k",0),("$r",""),("$season","")))
        {
            foreach(var node in verified.Nodes)
            {
                cancel.ThrowIfCancellationRequested();
                insert.Parameters["$id"].Value=node.Id.ToString("N");insert.Parameters["$k"].Value=(int)node.Kind;
                insert.Parameters["$r"].Value=node.Root.ToString("N");insert.Parameters["$season"].Value=node.Season.ToString("N");
                insert.ExecuteNonQuery();
            }
        }
        if(!stillCurrent()||Read(db,tx,scope)!=expected)throw new InvalidDataException("Shared family preparation superseded");
        var movies=verified.Nodes.Count(x=>x.Kind==ItemAddressKind.Movie);var series=verified.Nodes.Count(x=>x.Kind==ItemAddressKind.Series);
        return new(movies,series,verified.Nodes.Count(x=>x.Kind==ItemAddressKind.Season),verified.Nodes.Count(x=>x.Kind==ItemAddressKind.Episode),
            profiles.Count,projected,unsupported,movies+series-visibleRoots.Count);
    }
}
