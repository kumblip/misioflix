using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MisioFlix.United.Development;

// Private candidate dependencies, NOT the authoritative incremental index.
// Empty target is explicit absence from this profile's projection, never an
// authorization decision and never a deletion of history or watchlist data.
internal enum PrivatePreparationKind { History=1,Watchlist=2,Mal=3,Collection=4 }
internal sealed record PrivateDependencyRow(Guid Id,string Type,Guid Parent,int? MalId,bool Anime,int? FrameMalId,bool FrameAnime);
internal sealed record PrivateCollectionEdge(Guid Collection,Guid Member);
internal sealed record PrivatePreparationEdge(PrivatePreparationKind Kind,Guid Source,Guid Target);
internal sealed record PrivateDependencyInventory(Scope Scope,PrivatePreparationEdge[] Edges,string Fingerprint)
{
    internal const int Limit=1000000;
    internal static PrivateDependencyInventory Build(Scope scope,int account,IReadOnlyCollection<PrivateDependencyRow> rows,
        IReadOnlyCollection<Guid> history,IReadOnlyCollection<Guid> watchlist,IReadOnlyCollection<PrivateCollectionEdge> forward,
        IReadOnlyCollection<PrivateCollectionEdge> reverse,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.Server==Guid.Empty||scope.IsShared||account<0||rows.Count>60000||
           history.Count>Limit||watchlist.Count>Limit||forward.Count>Limit||reverse.Count>Limit)
            throw new InvalidDataException("Invalid private dependency coverage");
        var byId=new Dictionary<Guid,PrivateDependencyRow>();
        foreach(var row in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(row.Id==Guid.Empty||row.Type is not ("Movie" or "Series" or "Season" or "BoxSet")||
               row.MalId is <=0||row.FrameMalId is <=0||!byId.TryAdd(row.Id,row))
                throw new InvalidDataException("Invalid private dependency row");
        }
        Guid Root(PrivateDependencyRow row)
        {
            if(row.Type is "Movie" or "Series")return row.Id;
            if(row.Type=="Season"&&byId.TryGetValue(row.Parent,out var parent)&&parent.Type=="Series")return parent.Id;
            throw new InvalidDataException("Missing private family root");
        }
        var edges=new HashSet<PrivatePreparationEdge>();
        void Add(PrivatePreparationKind kind,Guid source,Guid target)
        {
            if(source==Guid.Empty)throw new InvalidDataException("Empty private dependency source");
            edges.Add(new(kind,source,target));
            if(edges.Count>Limit)throw new InvalidDataException("Private dependency budget exceeded");
        }
        void AddOwned(PrivatePreparationKind kind,IReadOnlyCollection<Guid> ids)
        {
            if(ids.Distinct().Count()!=ids.Count)throw new InvalidDataException("Duplicate private owned identity");
            foreach(var id in ids)
            {
                cancel.ThrowIfCancellationRequested();
                // The event source is the persisted key. Keep absent keys
                // distinct from a resolved root, even if globally present.
                Add(kind,id,byId.TryGetValue(id,out var row)&&row.Type!="BoxSet"?Root(row):Guid.Empty);
            }
        }
        AddOwned(PrivatePreparationKind.History,history);
        AddOwned(PrivatePreparationKind.Watchlist,watchlist);
        foreach(var row in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(row.Type=="BoxSet")continue;
            var root=Root(row);
            if(account==0)continue;
            // Direct season mappings and the actual recommendation frame can
            // reference different MAL entries. Keep both; fan out to family.
            if(row.Anime&&row.MalId is int mal)Add(PrivatePreparationKind.Mal,MalSourceKey.Encode(account,mal),root);
            if(row.FrameAnime&&row.FrameMalId is int frame)Add(PrivatePreparationKind.Mal,MalSourceKey.Encode(account,frame),root);
        }
        var collectionEdges=forward.ToHashSet();
        if(collectionEdges.Count!=forward.Count||reverse.Distinct().Count()!=reverse.Count||!collectionEdges.SetEquals(reverse))
            throw new InvalidDataException("Private collection relations disagree");
        foreach(var edge in collectionEdges)
        {
            cancel.ThrowIfCancellationRequested();
            if(!byId.TryGetValue(edge.Collection,out var box)||box.Type!="BoxSet"||
               !byId.TryGetValue(edge.Member,out var member)||member.Type is not ("Movie" or "Series"))
                throw new InvalidDataException("Private collection relation outside projection");
            Add(PrivatePreparationKind.Collection,edge.Collection,Root(member));
        }
        var ordered=edges.OrderBy(x=>x.Kind).ThenBy(x=>x.Source).ThenBy(x=>x.Target).ToArray();
        return new(scope,ordered,ProjectionRowCodec.Hash(JsonSerializer.Serialize(new{version="mf-private-dependencies-v1",server=scope.S,profile=scope.P,edges=ordered})));
    }
}

internal sealed record PrivateDependencyStageSummary(Guid Profile,int History,int Watchlist,int Mal,int Collections,int Unresolved,string Fingerprint);

internal sealed partial class EngineStore
{
    private const string PrivateDependencyStageDdl="""
CREATE TABLE IF NOT EXISTS united_preparation_dependency_state (
 server TEXT NOT NULL, profile TEXT NOT NULL, revision TEXT NOT NULL,
 receipt_hash TEXT NOT NULL, fingerprint TEXT NOT NULL, edge_count INTEGER NOT NULL,
 PRIMARY KEY(server,profile),
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_preparation_dependency_map (
 server TEXT NOT NULL, profile TEXT NOT NULL, kind INTEGER NOT NULL,
 source_id TEXT NOT NULL, root_id TEXT NOT NULL,
 PRIMARY KEY(server,profile,kind,source_id,root_id),
 FOREIGN KEY(server,profile) REFERENCES united_preparation_dependency_state(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
""";
    private static Guid PrivateDependencyId(string? value)
        =>Guid.TryParse(value,out var id)&&id!=Guid.Empty?id:throw new InvalidDataException("Invalid private dependency identity");
    private static int? PrivateDependencyMalId(JsonElement field)
    {
        if(field.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)return null;
        if(field.ValueKind!=JsonValueKind.Number||!field.TryGetInt32(out int id)||id<=0)
            throw new InvalidDataException("Invalid MAL dependency identity");
        return id;
    }
    private static IReadOnlyCollection<Guid> PrivateWatchlistKeys(string json,CancellationToken cancel)
    {
        using var doc=JsonDocument.Parse(json);var state=doc.RootElement;
        if(state.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Invalid watchlist dependencies");
        var ids=new HashSet<Guid>();
        foreach(var field in new[]{"Entries","Dismissed","Sources"})
        {
            cancel.ThrowIfCancellationRequested();
            if(!state.TryGetProperty(field,out var value))continue;
            var seen=new HashSet<Guid>();
            if(field=="Dismissed")
            {
                if(value.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("Invalid dismissed watchlist");
                foreach(var item in value.EnumerateArray())
                {
                    cancel.ThrowIfCancellationRequested();
                    if(item.ValueKind!=JsonValueKind.String||!seen.Add(PrivateDependencyId(item.GetString())))throw new InvalidDataException("Invalid dismissed identity");
                }
            }
            else
            {
                if(value.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Invalid watchlist map");
                foreach(var item in value.EnumerateObject())
                {
                    cancel.ThrowIfCancellationRequested();
                    if(!seen.Add(PrivateDependencyId(item.Name)))throw new InvalidDataException("Duplicate watchlist identity");
                }
            }
            ids.UnionWith(seen);
            if(ids.Count>PrivateDependencyInventory.Limit)throw new InvalidDataException("Watchlist dependency budget exceeded");
        }
        return ids;
    }
    // Called in the same writer transaction as the shared family map.
    // Recheck the real owned-source digests before using their keys.
    internal static PrivateDependencyStageSummary StagePrivateDependencies(SqliteConnection db,SqliteTransaction tx,Scope scope,
        string revision,State shared,CancellationToken cancel,Func<bool> stillCurrent)
    {
        cancel.ThrowIfCancellationRequested();
        var receipt=ReadMatchingPreparationReceipt(db,tx,scope);
        if(scope.IsShared||receipt is null||receipt.Revision!=revision||receipt.Journal.Shared!=shared||!stillCurrent())
            throw new InvalidDataException("Private dependency preparation superseded");
        var owned=ObserveOwnedSources(db,tx,scope,cancel)??throw new InvalidDataException("Missing owned dependency source");
        foreach(var (domain,kind) in new[]{(Domain.History,PreparationSourceKind.History),(Domain.Watchlist,PreparationSourceKind.Watchlist),(Domain.Preferences,PreparationSourceKind.Preferences)})
        {
            var observed=owned.Domains.Single(d=>d.Domain==domain);var saved=receipt.Sources.Single(d=>d.Kind==kind);
            if(observed.Records!=saved.Records||observed.Fingerprint!=saved.Fingerprint)
                throw new InvalidDataException("Owned dependency source differs from receipt");
        }
        int account;
        string? username;
        using(var c=Command(db,tx,"SELECT header_json FROM profiles WHERE server=$s AND profile=$p",Args(scope)))
        using(var doc=JsonDocument.Parse((string?)c.ExecuteScalar()??throw new InvalidDataException("Missing profile header")))
        {
            var header=doc.RootElement;var field=CGet(header,"malAccount");var name=CGet(CGet(header,"malConnection"),"username");
            if(field.ValueKind!=JsonValueKind.Number||!field.TryGetInt32(out account)||account<0||
               name.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))throw new InvalidDataException("Invalid MAL dependency account");
            username=name.ValueKind==JsonValueKind.String?name.GetString():null;
            if(!new MalLinkObservation(account,username).MatchesHeader(header))throw new InvalidDataException("Invalid MAL dependency link");
        }
        var archive=ObserveMalArchive(db,tx,scope,account,cancel)??throw new InvalidDataException("Missing MAL dependency archive");
        var mal=receipt.Sources.Single(d=>d.Kind==PreparationSourceKind.MalArchive);
        if(mal.Records!=archive.Records||mal.Fingerprint!=ReceiptDigest(JsonSerializer.Serialize(new{Account=account,Username=username,archive.Fingerprint})))
            throw new InvalidDataException("MAL dependency archive differs from receipt");
        var rows=new List<PrivateDependencyRow>();
        using(var c=Command(db,tx,"SELECT p.item,s.json,p.personal_json FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=$s AND p.profile=$p",Args(scope)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(rows.Count>=receipt.Rows)throw new InvalidDataException("Extra private dependency row");
            using var common=JsonDocument.Parse(r.GetString(1));using var personal=JsonDocument.Parse(r.GetString(2));
            var a=common.RootElement;var b=personal.RootElement;var frame=CGet(b,"watch");
            var type=CGet(a,"type").GetString()??throw new InvalidDataException("Missing dependency type");
            var parent=type=="Season"?PrivateDependencyId(CGet(a,"parent_series_id").GetString()):Guid.Empty;
            rows.Add(new(PrivateDependencyId(r.GetString(0)),type,parent,PrivateDependencyMalId(CGet(a,"mal_id")),
                CGet(b,"anime").ValueKind==JsonValueKind.True,PrivateDependencyMalId(CGet(frame,"malId")),CGet(frame,"anime").ValueKind==JsonValueKind.True));
        }
        if(rows.Count!=receipt.Rows)throw new InvalidDataException("Incomplete private dependency rows");
        var history=new List<Guid>();IReadOnlyCollection<Guid> watchlist=Array.Empty<Guid>();
        using(var c=Command(db,tx,"SELECT record_key FROM source_records WHERE domain='watch-history' AND owner=$p ORDER BY record_key LIMIT $limit",("$p",scope.P),("$limit",PrivateDependencyInventory.Limit+1)))
        using(var r=c.ExecuteReader())while(r.Read()){cancel.ThrowIfCancellationRequested();history.Add(PrivateDependencyId(r.GetString(0)));}
        using(var c=Command(db,tx,"SELECT json FROM source_records WHERE domain='watchlist' AND owner=$p AND record_key='state'",("$p",scope.P)))
            if(c.ExecuteScalar() is string json)watchlist=PrivateWatchlistKeys(json,cancel);
        var forward=new List<PrivateCollectionEdge>();var reverse=new List<PrivateCollectionEdge>();
        using(var c=Command(db,tx,"SELECT item,kind,target FROM profile_relations WHERE server=$s AND profile=$p AND kind IN ('collection_ids','member_ids') LIMIT $limit",Args(scope,("$limit",PrivateDependencyInventory.Limit*2+1))))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            var id=PrivateDependencyId(r.GetString(0));var target=PrivateDependencyId(r.GetString(2));
            if(r.GetString(1)=="collection_ids")forward.Add(new(target,id));else reverse.Add(new(id,target));
            if(forward.Count>PrivateDependencyInventory.Limit||reverse.Count>PrivateDependencyInventory.Limit)throw new InvalidDataException("Collection dependency budget exceeded");
        }
        var inventory=PrivateDependencyInventory.Build(scope,account,rows,history,watchlist,forward,reverse,cancel);
        Run(db,tx,PrivateDependencyStageDdl);
        Run(db,tx,"DELETE FROM united_preparation_dependency_map WHERE server=$s AND profile=$p",Args(scope));
        Run(db,tx,"INSERT INTO united_preparation_dependency_state(server,profile,revision,receipt_hash,fingerprint,edge_count) VALUES($s,$p,$r,$h,$f,$n) ON CONFLICT(server,profile) DO UPDATE SET revision=excluded.revision,receipt_hash=excluded.receipt_hash,fingerprint=excluded.fingerprint,edge_count=excluded.edge_count",
            Args(scope,("$r",revision),("$h",ReceiptDigest(JsonSerializer.Serialize(receipt))),("$f",inventory.Fingerprint),("$n",inventory.Edges.Length)));
        using(var c=Command(db,tx,"INSERT INTO united_preparation_dependency_map(server,profile,kind,source_id,root_id) VALUES($s,$p,$k,$id,$root)",Args(scope,("$k",0),("$id",""),("$root",""))))
            foreach(var edge in inventory.Edges)
            {
                cancel.ThrowIfCancellationRequested();
                c.Parameters["$k"].Value=(int)edge.Kind;c.Parameters["$id"].Value=edge.Source.ToString("N");c.Parameters["$root"].Value=edge.Target.ToString("N");c.ExecuteNonQuery();
            }
        if(!stillCurrent()||!JournalMatches(db,tx,receipt.Journal)||!ReceiptHeadMatches(db,tx,receipt))
            throw new InvalidDataException("Private dependency preparation superseded");
        int Count(PrivatePreparationKind k)=>inventory.Edges.Count(x=>x.Kind==k);
        return new(scope.Profile,Count(PrivatePreparationKind.History),Count(PrivatePreparationKind.Watchlist),Count(PrivatePreparationKind.Mal),
            Count(PrivatePreparationKind.Collection),inventory.Edges.Count(x=>x.Target==Guid.Empty),inventory.Fingerprint);
    }
}
