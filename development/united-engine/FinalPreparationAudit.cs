using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MisioFlix.United.Development;

// This seal binds a single verified staging transaction. It is not a
// FullSourceObservation, checkpoint, access lease or permission to serve v2.
internal sealed record FinalPreparationProfile(Guid Profile,string Revision,State Journal,string ReceiptHash,string DependencyHash);
internal sealed record FinalPreparationManifest(int Version,Guid Server,State Shared,FinalPreparationProfile[] Profiles,
    string FamilyHash,string NativeMetadataHash,string ExternalHash,int FamilyNodes,int ExternalEdges,int FolderChecks,
    long PrivateEdges,NfoWatcherCoverage Watchers,PreparationCoverageSummary Coverage,bool Authoritative);
internal sealed record FinalPreparationAudit(int Profiles,int FamilyNodes,int MetadataRecords,int ExternalEdges,int FolderChecks,
    long PrivateEdges,int Blockers,string Fingerprint);

internal sealed partial class EngineStore
{
    // Match exact typed rows, not just totals or stored hash labels. The
    // SQLite writer guarantees the same snapshot for every comparison.
    private static void VerifyFinalRows<T>(SqliteConnection db,SqliteTransaction tx,string sql,
        IEnumerable<T> expected,Func<SqliteDataReader,T> read,CancellationToken cancel,params (string,object)[] parameters)
    {
        var remaining=new HashSet<T>();
        foreach(var value in expected)
        {
            cancel.ThrowIfCancellationRequested();
            if(!remaining.Add(value))throw new InvalidDataException("United final preparation duplicate expectation");
        }
        using var c=Command(db,tx,sql,parameters);using var r=c.ExecuteReader();
        while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(!remaining.Remove(read(r)))throw new InvalidDataException("United final preparation stored rows differ");
        }
        if(remaining.Count!=0)throw new InvalidDataException("United final preparation stored rows missing");
    }
    private static Guid FinalId(string value)
        =>Guid.TryParseExact(value,"N",out var id)?id:throw new InvalidDataException("United final preparation invalid identity");
    internal static void VerifyFinalFamily(SqliteConnection db,SqliteTransaction tx,SharedFamilyInventory family,State expected,
        IReadOnlyDictionary<Guid,string> profiles,CancellationToken cancel)
    {
        var scope=family.Scope;
        if(!scope.IsShared||expected.Prepared||!expected.Gap||Read(db,tx,scope)!=expected)
            throw new InvalidDataException("United final preparation shared state changed");
        VerifyFinalRows(db,tx,"SELECT fingerprint,journal_json,profiles_json,node_count FROM united_preparation_family_state WHERE server=$s",
            new[]{(family.Fingerprint,JsonSerializer.Serialize(expected),JsonSerializer.Serialize(profiles.OrderBy(x=>x.Key)),family.Nodes.Length)},
            r=>(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3)),cancel,("$s",scope.S));
        VerifyFinalRows(db,tx,"SELECT source_id,kind,root_id,season_id FROM united_preparation_family_map WHERE server=$s",family.Nodes,
            r=>new SharedFamilyNode(FinalId(r.GetString(0)),(ItemAddressKind)r.GetInt32(1),FinalId(r.GetString(2)),FinalId(r.GetString(3))),cancel,("$s",scope.S));
    }
    internal static void VerifyFinalMetadata(SqliteConnection db,SqliteTransaction tx,SharedFamilyInventory family,State expected,
        IReadOnlyDictionary<Guid,string> fields,SharedNativeMetadataAudit metadata,CancellationToken cancel)
    {
        var scope=family.Scope;
        if(SharedNativeMetadataAudit.Compare(family,fields,fields,cancel)!=metadata)
            throw new InvalidDataException("United final preparation metadata differs");
        VerifyFinalRows(db,tx,"SELECT family_hash,journal_json,fingerprint,record_count FROM united_preparation_native_metadata_state WHERE server=$s",
            new[]{(family.Fingerprint,JsonSerializer.Serialize(expected),metadata.Fingerprint,metadata.Records)},
            r=>(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3)),cancel,("$s",scope.S));
        VerifyFinalRows(db,tx,"SELECT source_id,content_hash FROM united_preparation_native_metadata_map WHERE server=$s",fields,
            r=>new KeyValuePair<Guid,string>(FinalId(r.GetString(0)),r.GetString(1)),cancel,("$s",scope.S));
    }
    internal static void VerifyFinalExternal(SqliteConnection db,SqliteTransaction tx,SharedExternalInventory external,State expected,
        IReadOnlyDictionary<Guid,string> receipts,CancellationToken cancel)
    {
        var scope=external.Scope;
        VerifyFinalRows(db,tx,"SELECT family_hash,fingerprint,journal_json,profiles_json,configuration_hash,language_hash,edge_count,summary_json FROM united_preparation_external_state WHERE server=$s",
            new[]{(external.FamilyFingerprint,external.Fingerprint,JsonSerializer.Serialize(expected),JsonSerializer.Serialize(receipts.OrderBy(x=>x.Key)),
                external.Configuration,external.Language.Fingerprint,external.Edges.Length,JsonSerializer.Serialize(external.Summary))},
            r=>(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetInt32(6),r.GetString(7)),cancel,("$s",scope.S));
        VerifyFinalRows(db,tx,"SELECT kind,source_key,root_id,content_hash FROM united_preparation_external_map WHERE server=$s",external.Edges,
            r=>new SharedExternalEdge((SharedExternalKind)r.GetInt32(0),r.GetString(1),FinalId(r.GetString(2)),r.IsDBNull(3)?null:r.GetString(3)),cancel,("$s",scope.S));
        VerifyFinalRows(db,tx,"SELECT profile,folder_id,tv_key,movie_key,media_type FROM united_preparation_folder_nfo WHERE server=$s",
            external.Profiles.SelectMany(p=>(p.Folders??Array.Empty<FolderNfoCheck>()).Select(f=>(p.Scope.Profile,f))),
            r=>(FinalId(r.GetString(0)),new FolderNfoCheck(FinalId(r.GetString(1)),r.GetString(2),r.GetString(3),r.GetString(4))),cancel,("$s",scope.S));
    }
    internal static void VerifyFinalPrivate(SqliteConnection db,SqliteTransaction tx,PreparationSourceReceipt receipt,
        PrivateDependencyStageSummary dependency,CancellationToken cancel)
    {
        var scope=receipt.Scope;
        var count=checked(dependency.History+dependency.Watchlist+dependency.Mal+dependency.Collections);
        if(scope.IsShared||scope.Profile!=dependency.Profile||count<0||count>PrivateDependencyInventory.Limit)
            throw new InvalidDataException("United final private dependency identity invalid");
        VerifyFinalRows(db,tx,"SELECT revision,receipt_hash,fingerprint,edge_count FROM united_preparation_dependency_state WHERE server=$s AND profile=$p",
            new[]{(receipt.Revision,ReceiptDigest(JsonSerializer.Serialize(receipt)),dependency.Fingerprint,count)},
            r=>(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3)),cancel,Args(scope));
        var edges=new List<PrivatePreparationEdge>();
        using(var c=Command(db,tx,"SELECT kind,source_id,root_id FROM united_preparation_dependency_map WHERE server=$s AND profile=$p",Args(scope)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(edges.Count>=count)throw new InvalidDataException("United final private dependency extra edge");
            var edge=new PrivatePreparationEdge((PrivatePreparationKind)r.GetInt32(0),FinalId(r.GetString(1)),FinalId(r.GetString(2)));
            if(edge.Source==Guid.Empty||!Enum.IsDefined(edge.Kind))throw new InvalidDataException("United final private dependency invalid edge");
            edges.Add(edge);
        }
        var ordered=edges.OrderBy(x=>x.Kind).ThenBy(x=>x.Source).ThenBy(x=>x.Target).ToArray();
        var digest=ProjectionRowCodec.Hash(JsonSerializer.Serialize(new{version="mf-private-dependencies-v1",server=scope.S,profile=scope.P,edges=ordered}));
        if(edges.Count!=count||edges.Count(e=>e.Kind==PrivatePreparationKind.History)!=dependency.History||
           edges.Count(e=>e.Kind==PrivatePreparationKind.Watchlist)!=dependency.Watchlist||
           edges.Count(e=>e.Kind==PrivatePreparationKind.Mal)!=dependency.Mal||
           edges.Count(e=>e.Kind==PrivatePreparationKind.Collection)!=dependency.Collections||
           edges.Count(e=>e.Target==Guid.Empty)!=dependency.Unresolved||digest!=dependency.Fingerprint)
            throw new InvalidDataException("United final private dependency content differs");
    }
    internal static FinalPreparationAudit SealFinalPreparation(SqliteConnection db,SqliteTransaction tx,SharedFamilyInventory family,
        SharedExternalInventory external,State expected,IReadOnlyDictionary<Guid,string> profiles,
        IReadOnlyDictionary<Guid,string> nativeFields,SharedNativeMetadataAudit metadata,
        IReadOnlyCollection<PreparationSourceReceipt> receipts,IReadOnlyCollection<PrivateDependencyStageSummary> dependencies,
        NfoWatcherCoverage watchers,PreparationCoverageSummary coverage,CancellationToken cancel,Func<bool> stillCurrent)
    {
        cancel.ThrowIfCancellationRequested();
        var scope=family.Scope;
        if(!stillCurrent()||!scope.IsShared||external.Scope!=scope||external.FamilyFingerprint!=family.Fingerprint||
           profiles.Count is <1 or >4096||receipts.Count!=profiles.Count||dependencies.Count!=profiles.Count||
           !receipts.Select(r=>r.Scope.Profile).ToHashSet().SetEquals(profiles.Keys)||
           !dependencies.Select(d=>d.Profile).ToHashSet().SetEquals(profiles.Keys)||
           !coverage.CrossChecked||coverage.Profiles!=profiles.Count||
           !coverage.Blockers.Contains("authoritative-publication-not-integrated"))
            throw new InvalidDataException("United final preparation coverage incomplete");
        VerifyFinalFamily(db,tx,family,expected,profiles,cancel);
        VerifyFinalMetadata(db,tx,family,expected,nativeFields,metadata,cancel);
        var hashes=new Dictionary<Guid,string>();
        var stamps=new List<FinalPreparationProfile>();
        long privateEdges=0;
        var byProfile=dependencies.ToDictionary(d=>d.Profile);
        foreach(var receipt in receipts.OrderBy(r=>r.Scope.Profile))
        {
            cancel.ThrowIfCancellationRequested();
            var profile=receipt.Scope.Profile;
            var durable=ReadMatchingPreparationReceipt(db,tx,receipt.Scope);
            if(receipt.Scope.Server!=scope.Server||receipt.Journal.Shared!=expected||receipt.Revision!=profiles[profile]||
               durable is null||receipt.Projection?.ResumeOutput is null||receipt.Consumption?.ResumeHistory is null||
               receipt.Consumption.Viewing?.Pending?.Coverage is null)
                throw new InvalidDataException("United final preparation profile coverage incomplete");
            var hash=ReceiptDigest(JsonSerializer.Serialize(receipt));
            if(hash!=ReceiptDigest(JsonSerializer.Serialize(durable)))throw new InvalidDataException("United final preparation receipt differs");
            hashes.Add(profile,hash);
            var d=byProfile[profile];
            VerifyFinalPrivate(db,tx,durable,d,cancel);
            stamps.Add(new(profile,receipt.Revision,receipt.Journal.Private,hash,d.Fingerprint));
            privateEdges+= (long)d.History+d.Watchlist+d.Mal+d.Collections;
        }
        VerifyFinalExternal(db,tx,external,expected,hashes,cancel);
        if(!stillCurrent()||Read(db,tx,scope)!=expected)throw new InvalidDataException("United final preparation superseded");
        var manifest=new FinalPreparationManifest(1,scope.Server,expected,stamps.ToArray(),family.Fingerprint,metadata.Fingerprint,
            external.Fingerprint,family.Nodes.Length,external.Edges.Length,external.Summary.FolderChecks,privateEdges,watchers,coverage,false);
        var payload=JsonSerializer.Serialize(manifest);var fingerprint=ReceiptDigest(payload);
        Run(db,tx,"CREATE TABLE IF NOT EXISTS united_preparation_final_audit(server TEXT PRIMARY KEY,payload TEXT NOT NULL,payload_hash TEXT NOT NULL) WITHOUT ROWID");
        Run(db,tx,"INSERT INTO united_preparation_final_audit(server,payload,payload_hash) VALUES($s,$j,$h) ON CONFLICT(server) DO UPDATE SET payload=excluded.payload,payload_hash=excluded.payload_hash",
            ("$s",scope.S),("$j",payload),("$h",fingerprint));
        VerifyFinalRows(db,tx,"SELECT payload,payload_hash FROM united_preparation_final_audit WHERE server=$s",new[]{(payload,fingerprint)},
            r=>(r.GetString(0),r.GetString(1)),cancel,("$s",scope.S));
        if(!stillCurrent()||Read(db,tx,scope)!=expected)throw new InvalidDataException("United final preparation superseded");
        return new(profiles.Count,family.Nodes.Length,metadata.Records,external.Edges.Length,external.Summary.FolderChecks,privateEdges,coverage.Blockers.Length,fingerprint);
    }
}
