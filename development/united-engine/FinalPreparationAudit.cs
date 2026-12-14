using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace MisioFlix.United.Development;

// This seal binds a single verified staging transaction. It is not a
// FullSourceObservation, checkpoint, access lease or permission to serve v2.
internal sealed record FinalPreparationProfile(Guid Profile,string Revision,State Journal,string ReceiptHash,string DependencyHash,string? ProjectionHash=null);
internal sealed record FinalPreparationManifest(int Version,Guid Server,State Shared,FinalPreparationProfile[] Profiles,
    string FamilyHash,string NativeMetadataHash,string ExternalHash,int FamilyNodes,int ExternalEdges,int FolderChecks,
    long PrivateEdges,NfoWatcherCoverage Watchers,PreparationCoverageSummary Coverage,bool Authoritative,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? StagedContentHash=null,PublicationCandidateSeal[]? Candidates=null);
internal sealed record FinalPreparationAudit(int Profiles,int FamilyNodes,int MetadataRecords,int ExternalEdges,int FolderChecks,
    long PrivateEdges,int Blockers,string Fingerprint,NfoDeliveryAudit? NfoDelivery=null,int ProjectionSeals=0,int CandidateSeals=0);
internal sealed record CheckpointPublicationGate(string Status,bool ManifestCurrent,bool PublicationAllowed,int Profiles,string? Fingerprint,string[] Blockers);
internal sealed record PreparedPublicationBaseline(string ManifestFingerprint,FullServerBatch Batch);
internal sealed record PreparedPublicationInspection(CheckpointPublicationGate Gate,PreparedPublicationBaseline? Baseline);
internal sealed record PreparedSourceRecheck(int Profiles,int CandidateScopes,long LocalDomainObservations,
    bool ManifestCurrent,bool CandidatesMatched,bool PublicationAllowed,string Fingerprint);
// The independent producer must supply the actual candidate input again,
// not a digest copied from the manifest. Extra authoritative indices can
// exist, but a staged source key cannot silently disappear or change.
internal sealed record PreparedCandidateReplay(Scope Scope,PublicationIndexCandidate Index,IReadOnlyList<object> SourceKeys);

internal sealed partial class EngineStore
{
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
    // The final manifest binds the exact persisted staging tables. Recompute
    // this digest on reopening, rather than trusting their stored hash labels.
    // The queries are administrative only, streamed and bounded; no raw
    // paths, credentials, or row content are copied into the manifest.
    private static string PreparationContentHash(SqliteConnection db,SqliteTransaction tx,Scope scope,
        IReadOnlyCollection<Guid> profiles,CancellationToken cancel)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long rows=0,bytes=0;
        void Add(string value)
        {
            var data=Encoding.UTF8.GetBytes(value+"\n");
            bytes+=data.Length;
            if(bytes>512L*1024*1024)throw new InvalidDataException("United final content audit byte budget exceeded");
            hash.AppendData(data);
        }
        Add("mf-final-preparation-content-v2");
        // Bind the durable callback accounting, not an assertion that all
        // filesystem changes generated callbacks.
        Add(ReadNfoDeliveryAudit(db,tx,scope).Fingerprint);
        void ReadTable(string label,string sql,params (string,object)[] parameters)
        {
            Add(label);
            using var c=Command(db,tx,sql,parameters);using var r=c.ExecuteReader();
            while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();
                if(++rows>4000000)throw new InvalidDataException("United final content audit row budget exceeded");
                var values=new object?[r.FieldCount];
                for(int i=0;i<values.Length;i++)values[i]=r.IsDBNull(i)?null:r.GetValue(i);
                Add(JsonSerializer.Serialize(values));
            }
        }
        var shared=new[]{("$s",(object)scope.S)};
        ReadTable("family-state","SELECT fingerprint,journal_json,profiles_json,node_count FROM united_preparation_family_state WHERE server=$s",shared);
        ReadTable("family-map","SELECT source_id,kind,root_id,season_id FROM united_preparation_family_map WHERE server=$s ORDER BY source_id COLLATE BINARY",shared);
        ReadTable("metadata-state","SELECT family_hash,journal_json,fingerprint,record_count FROM united_preparation_native_metadata_state WHERE server=$s",shared);
        ReadTable("metadata-map","SELECT source_id,content_hash FROM united_preparation_native_metadata_map WHERE server=$s ORDER BY source_id COLLATE BINARY",shared);
        ReadTable("external-state","SELECT family_hash,fingerprint,journal_json,profiles_json,configuration_hash,language_hash,edge_count,summary_json FROM united_preparation_external_state WHERE server=$s",shared);
        ReadTable("external-map","SELECT kind,source_key,root_id,content_hash FROM united_preparation_external_map WHERE server=$s ORDER BY kind,source_key COLLATE BINARY,root_id COLLATE BINARY",shared);
        ReadTable("folder-map","SELECT profile,folder_id,tv_key,movie_key,media_type FROM united_preparation_folder_nfo WHERE server=$s ORDER BY profile COLLATE BINARY,folder_id COLLATE BINARY",shared);
        foreach(var profile in profiles.Order())
        {
            cancel.ThrowIfCancellationRequested();Add(profile.ToString("N"));
            var args=Args(new(scope.Server,profile));
            ReadTable("receipt","SELECT revision,payload_hash FROM united_preparation_receipt WHERE server=$s AND profile=$p",args);
            ReadTable("private-state","SELECT revision,receipt_hash,fingerprint,edge_count FROM united_preparation_dependency_state WHERE server=$s AND profile=$p",args);
            ReadTable("private-map","SELECT kind,source_id,root_id FROM united_preparation_dependency_map WHERE server=$s AND profile=$p ORDER BY kind,source_id COLLATE BINARY,root_id COLLATE BINARY",args);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    // Bind actual normalized projection payloads, not just row counts or
    // revision labels. The reader's derived indices are included as well.
    // Administrative only; stream one row at a time, never copy a catalogue.
    internal static string PreparationProjectionHash(SqliteConnection db,SqliteTransaction tx,Scope scope,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||scope.Server==Guid.Empty)throw new InvalidDataException("United final projection scope invalid");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long rows=0,bytes=0;
        void Add(object value)
        {
            cancel.ThrowIfCancellationRequested();
            var raw=JsonSerializer.SerializeToUtf8Bytes(value);bytes+=raw.Length+1;
            if(bytes>512L*1024*1024)throw new InvalidDataException("United final projection audit byte budget exceeded");
            hash.AppendData(raw);hash.AppendData(new byte[]{10});
        }
        Add(new{version="mf-final-projection-v1",server=scope.S,profile=scope.P});
        int ReadTable(string label,string sql)
        {
            Add(label);int count=0;
            using var c=Command(db,tx,sql,Args(scope));using var r=c.ExecuteReader();
            while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();
                if(++rows>4000000)throw new InvalidDataException("United final projection audit row budget exceeded");
                var values=new object?[r.FieldCount];
                for(int i=0;i<values.Length;i++)values[i]=r.IsDBNull(i)?null:r.GetValue(i);
                Add(values);count++;
            }
            return count;
        }
        if(ReadTable("profile","SELECT revision,header_json,row_count FROM profiles WHERE server=$s AND profile=$p")!=1||
           ReadTable("view-state","SELECT revision,manifest,universe,stamp_hash FROM united_view_read_state WHERE server=$s AND profile=$p")!=1)
            throw new InvalidDataException("United final projection head missing");
        ReadTable("items","SELECT p.item,p.row_hash,p.shared_hash,s.json,p.personal_json FROM profile_items p LEFT JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=$s AND p.profile=$p ORDER BY p.item COLLATE BINARY");
        ReadTable("relations","SELECT item,kind,ordinal,target FROM profile_relations WHERE server=$s AND profile=$p ORDER BY item COLLATE BINARY,kind COLLATE BINARY,ordinal");
        ReadTable("libraries","SELECT p.library,p.ordinal,p.shared_hash,s.json,p.personal_json FROM profile_libraries p LEFT JOIN shared_libraries s ON s.server=p.server AND s.library=p.library AND s.content_hash=p.shared_hash WHERE p.server=$s AND p.profile=$p ORDER BY p.library COLLATE BINARY");
        ReadTable("mal","SELECT mal_id,entry_json,version_json FROM profile_mal_entries WHERE server=$s AND profile=$p ORDER BY mal_id COLLATE BINARY");
        ReadTable("views","SELECT view_key,members_json FROM profile_carousel_views WHERE server=$s AND profile=$p ORDER BY view_key COLLATE BINARY");
        ReadTable("view-hashes","SELECT view_key,receipt FROM united_view_read_hash WHERE server=$s AND profile=$p ORDER BY view_key COLLATE BINARY");
        ReadTable("latest","SELECT view_key,revision,ids,receipt FROM united_view_latest WHERE server=$s AND profile=$p ORDER BY view_key COLLATE BINARY");
        ReadTable("history","SELECT view_key,mode,revision,ids,receipt FROM united_view_history_rank WHERE server=$s AND profile=$p ORDER BY view_key COLLATE BINARY,mode COLLATE BINARY");
        ReadTable("id-blocks","SELECT block_no,ids,block_hash FROM united_view_id_block WHERE server=$s AND profile=$p ORDER BY block_no");
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    internal static bool ValidCandidateSeals(PublicationCandidateSeal[]? candidates,Guid server,IReadOnlyCollection<Guid> profiles)
        =>candidates is not null&&candidates.Length==profiles.Count+1&&
          candidates.All(x=>x is not null&&x.Scope.Server==server&&x.Fingerprints>=0&&x.Dependencies>=0&&ReceiptHash(x.Fingerprint))&&
          candidates.Select(x=>x.Scope.Profile).ToHashSet().SetEquals(profiles.Append(Guid.Empty));

    // These are the remaining unconditional blockers. Output consumption
    // has its own actual final source replay in the host, not a mandatory
    // fixed blocker. Even if a caller edits the manifest to claim no
    // blockers, no checkpoint can be published here.
    // A future authoritative producer must establish independent domain
    // coverage and invoke the real CAS writer; never synthesize checkpoints
    // from these receipts or infer source continuity from a digest.
    internal static IReadOnlyList<string> UnprovenPublicationDomains { get; } = Array.AsReadOnly(new[]
        {"authoritative-publication-not-integrated","nfo-event-delivery","source-consumption-proof"});

    internal static bool ValidPublicationBlockers(string[]? blockers)
        =>blockers is not null&&!blockers.Any(string.IsNullOrWhiteSpace)&&
          blockers.Distinct(StringComparer.Ordinal).Count()==blockers.Length&&
          UnprovenPublicationDomains.All(x=>blockers.Contains(x,StringComparer.Ordinal));

    internal static bool ValidPublicationManifest(FinalPreparationManifest? manifest,Guid server,IReadOnlyCollection<Guid> profiles)
    {
        if(manifest is null||manifest.Version!=3||manifest.Server!=server||server==Guid.Empty||manifest.Authoritative||
           manifest.Shared is not {Prepared:false,Gap:true}||profiles.Count is <1 or >4096||
           profiles.Any(p=>p==Guid.Empty)||profiles.Distinct().Count()!=profiles.Count||
           manifest.Profiles is null||manifest.Profiles.Length!=profiles.Count||
           manifest.Profiles.Any(p=>p is null||p.Profile==Guid.Empty||p.Journal is not {Prepared:false,Gap:true}||
                !ReceiptHash(p.Revision)||!ReceiptHash(p.ReceiptHash)||!ReceiptHash(p.DependencyHash)||!ReceiptHash(p.ProjectionHash??""))||
           !manifest.Profiles.Select(p=>p.Profile).ToHashSet().SetEquals(profiles)||
           !ValidCandidateSeals(manifest.Candidates,server,profiles)||
           !ReceiptHash(manifest.FamilyHash)||!ReceiptHash(manifest.NativeMetadataHash)||!ReceiptHash(manifest.ExternalHash)||
           !ReceiptHash(manifest.StagedContentHash??"")||manifest.FamilyNodes is <0 or >SharedFamilyInventory.Limit||
           manifest.ExternalEdges is <0 or >SharedExternalInventory.Limit||manifest.FolderChecks is <0 or >SharedExternalInventory.Limit||
           manifest.PrivateEdges<0||manifest.PrivateEdges>(long)PrivateDependencyInventory.Limit*profiles.Count||
           manifest.Watchers is null||manifest.Coverage is not {CrossChecked:true} coverage||
           coverage.Profiles!=profiles.Count||coverage.ReceiptProfiles!=profiles.Count||
           coverage.ProjectionProfiles!=profiles.Count||coverage.PrivateProfiles!=profiles.Count||
           coverage.Rows<0||coverage.SourceDigests!=11L*profiles.Count||!ValidPublicationBlockers(coverage.Blockers))
            return false;
        return true;
    }

    // Compare fresh producer material with the sealed candidate set, not
    // just counts. This check is useful BEFORE all authoritative domains
    // exist; it never creates FullSourceObservation or advances a cursor.
    internal static bool CandidateSealsMatch(FinalPreparationManifest manifest,Guid server,
        IReadOnlyCollection<Guid> profiles,IReadOnlyCollection<PublicationCandidateSeal>? repeated)
        =>manifest.Server==server&&ValidCandidateSeals(manifest.Candidates,server,profiles)&&
          repeated is not null&&repeated.Count==profiles.Count+1&&
          ValidCandidateSeals(repeated.ToArray(),server,profiles)&&
          manifest.Candidates!.OrderBy(x=>x.Scope.Profile).SequenceEqual(repeated.OrderBy(x=>x.Scope.Profile));

    // The host calls this in a fresh read transaction AFTER committing
    // staging. Only the producer is allowed to supply freshly observed
    // material. It is not enough to copy candidate seals out of the DB.
    // Re-read durable source rows, including local MAL, inside that same
    // snapshot; independently compare the actual writer-shaped keys.
    internal static PreparedSourceRecheck RecheckPreparedSources(SqliteConnection db,SqliteTransaction tx,
        SharedFamilyInventory family,IReadOnlyDictionary<Guid,string> nativeFields,
        IReadOnlyDictionary<Guid,string> repeatedFields,ExternalPublicationMaterial external,
        IReadOnlyDictionary<Guid,MalLinkObservation> links,IReadOnlyDictionary<Guid,string> revisions,
        string expectedManifest,CancellationToken cancel,Func<bool> stillCurrent)
    {
        cancel.ThrowIfCancellationRequested();
        var server=family.Scope.Server;var profiles=revisions.Keys.ToArray();
        if(!stillCurrent()||!ReceiptHash(expectedManifest)||!family.Scope.IsShared||profiles.Length==0)
            throw new InvalidDataException("United publication source recheck superseded");
        var gate=InspectCheckpointPublication(db,tx,server,profiles,cancel);
        if(!gate.ManifestCurrent||gate.Fingerprint!=expectedManifest||gate.PublicationAllowed)
            throw new InvalidDataException("United publication source recheck manifest differs");
        string raw;
        using(var c=Command(db,tx,"SELECT payload FROM united_preparation_final_audit WHERE server=$s AND payload_hash=$h AND length(CAST(payload AS BLOB))<=4194304",
            ("$s",family.Scope.S),("$h",expectedManifest)))
            raw=c.ExecuteScalar() as string??throw new InvalidDataException("United publication source recheck manifest missing");
        var manifest=JsonSerializer.Deserialize<FinalPreparationManifest>(raw);
        if(ReceiptDigest(raw)!=expectedManifest||!ValidPublicationManifest(manifest,server,profiles))
            throw new InvalidDataException("United publication source recheck manifest invalid");
        var receipts=profiles.Order().Select(id=>ReadMatchingPreparationReceipt(db,tx,new(server,id))
            ??throw new InvalidDataException("United publication source recheck receipt missing")).ToArray();
        if(receipts.Any(r=>r.Revision!=revisions[r.Scope.Profile])||!stillCurrent())
            throw new InvalidDataException("United publication source recheck revision differs");
        foreach(var receipt in receipts)
        {
            cancel.ThrowIfCancellationRequested();
            if(!links.TryGetValue(receipt.Scope.Profile,out var link)||link is null)
                throw new InvalidDataException("United publication source recheck account missing");
            VerifyCurrentPrivateSources(db,tx,receipt,link,cancel);
        }
        // This re-runs the real material producer on the new SQLite snapshot,
        // with the guarded native/external observations from the host.
        var repeated=ObservePublicationMaterials(db,tx,family,nativeFields,repeatedFields,receipts,links,external,cancel);
        if(!CandidateSealsMatch(manifest!,server,profiles,repeated.Candidates))
            throw new InvalidDataException("United publication source recheck candidate material differs");
        if(!stillCurrent())throw new InvalidDataException("United publication source recheck superseded");
        return new(profiles.Length,repeated.Candidates.Length,repeated.Owned.Domains+repeated.NativeMal.Profiles,
            true,true,false,expectedManifest);
    }

    internal static bool VerifyPreparedCandidateReplay(FinalPreparationManifest manifest,FullServerObservation observation,
        IReadOnlyCollection<PreparedCandidateReplay>? replay,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var server=observation.Batch.Shared.Scope.Server;
        var sources=observation.Profiles.Select(p=>p.Sources).Prepend(observation.Shared).ToArray();
        var profiles=observation.Batch.Profiles.Select(p=>p.Scope.Profile).ToArray();
        if(!ValidCandidateSeals(manifest.Candidates,server,profiles)||manifest.Server!=server||
           replay is null||replay.Count!=sources.Length||replay.Count!=profiles.Length+1||
           replay.Select(x=>x.Scope).Distinct().Count()!=replay.Count||
           sources.Select(x=>x.Batch.Scope).Distinct().Count()!=sources.Length||
           !replay.Select(x=>x.Scope).ToHashSet().SetEquals(sources.Select(x=>x.Batch.Scope)))
            return false;
        try
        {
            var repeated=replay.Select(item=>SealPublicationCandidate(item.Scope,item.Index,item.SourceKeys,cancel)).ToArray();
            if(!CandidateSealsMatch(manifest,server,profiles,repeated))return false;
            foreach(var item in replay)
            {
                cancel.ThrowIfCancellationRequested();
                var source=sources.Single(x=>x.Batch.Scope==item.Scope);
                if(!ValidFullSources(source))return false;
                var fingerprints=source.Fingerprints.ToDictionary(x=>(x.Domain,x.Source));
                var dependencies=source.Dependencies.ToHashSet();
                if(item.Index.Fingerprints.Any(x=>!fingerprints.TryGetValue((x.Domain,x.Source),out var actual)||actual!=x)||
                   item.Index.Dependencies.Any(x=>!dependencies.Contains(x)))return false;
            }
            return true;
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidOperationException or OverflowException)
        {return false;}
    }

    // Host-facing staged path: a matching baseline is NOT source authority.
    // The independently produced observations and a durable gate permitting
    // publication are both required. Current preparation manifests deny it.
    internal CommitResult ReconcilePreparedServer(PreparedPublicationBaseline baseline,FullServerObservation observation,
        Func<DateTimeOffset> clock,Func<bool> stillCurrent,CancellationToken cancel=default,
        IReadOnlyCollection<PreparedCandidateReplay>? replay=null)
    {
        ArgumentNullException.ThrowIfNull(clock);ArgumentNullException.ThrowIfNull(stillCurrent);
        cancel.ThrowIfCancellationRequested();
        if(baseline is null||observation is null||!ReferenceEquals(baseline.Batch,observation.Batch)||
           !ReceiptHash(baseline.ManifestFingerprint))return CommitResult.Ineligible;
        var server=baseline.Batch.Shared.Scope.Server;
        var profiles=baseline.Batch.Profiles.Select(x=>x.Scope.Profile).ToArray();
        return ReconcileFullServerCore(observation,clock,stillCurrent,cancel,(db,tx,frozenObservation)=>
        {
            var refused=CheckPreparedPublicationGate(baseline,InspectCheckpointPublication(db,tx,server,profiles,cancel));
            if(refused is not null)return refused;
            // Do not trust a previously inspected manifest or a caller's
            // digest. Bind the independent replay at the actual writer CAS.
            using var c=Command(db,tx,"SELECT payload FROM united_preparation_final_audit WHERE server=$s AND payload_hash=$h",
                ("$s",server.ToString("N")),("$h",baseline.ManifestFingerprint));
            if(c.ExecuteScalar() is not string raw||ReceiptDigest(raw)!=baseline.ManifestFingerprint||
               JsonSerializer.Deserialize<FinalPreparationManifest>(raw) is not { } manifest||
               !VerifyPreparedCandidateReplay(manifest,frozenObservation,replay,cancel))return CommitResult.Ineligible;
            return null;
        });
    }

    // Capture the exact current preparation manifest and the complete CAS
    // batch in the SAME snapshot. This is diagnostic/baseline data only.
    internal PreparedPublicationInspection CapturePreparedPublication(Guid server,IReadOnlyCollection<Guid> profiles,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        return CapturePreparedPublication(db,tx,server,profiles,cancel);
    }
    internal static PreparedPublicationInspection CapturePreparedPublication(SqliteConnection db,SqliteTransaction tx,
        Guid server,IReadOnlyCollection<Guid> profiles,CancellationToken cancel)
    {
        var gate=InspectCheckpointPublication(db,tx,server,profiles,cancel);
        if(!gate.ManifestCurrent||gate.Fingerprint is not { } fingerprint||!ReceiptHash(fingerprint))
            return new(gate,null);
        var batch=CaptureFullServer(db,tx,server,profiles,cancel);
        if(batch is null)return new(gate,null);
        return new(gate,new(fingerprint,batch));
    }
    // Never interpret current as allowed. The guard is reevaluated in the
    // actual writer transaction, not trusted from a previous inspection.
    internal static CommitResult? CheckPreparedPublicationGate(PreparedPublicationBaseline baseline,CheckpointPublicationGate gate)
    {
        if(!gate.ManifestCurrent||gate.Fingerprint!=baseline.ManifestFingerprint||gate.Profiles!=baseline.Batch.Profiles.Count)
            return CommitResult.Superseded;
        if(!gate.PublicationAllowed||gate.Status!="ready"||gate.Blockers is null||gate.Blockers.Length!=0)
            return CommitResult.Ineligible;
        return null;
    }

    internal CheckpointPublicationGate InspectCheckpointPublication(Guid server,IReadOnlyCollection<Guid> profiles,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        return InspectCheckpointPublication(db,tx,server,profiles,cancel);
    }

    internal static CheckpointPublicationGate InspectCheckpointPublication(SqliteConnection db,SqliteTransaction tx,
        Guid server,IReadOnlyCollection<Guid> profiles,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        CheckpointPublicationGate Refuse(string status,string reason,string? fingerprint=null)
            =>new(status,false,false,profiles.Count,fingerprint,[..UnprovenPublicationDomains,reason]);
        if(server==Guid.Empty||profiles.Count is <1 or >4096||profiles.Any(p=>p==Guid.Empty)||profiles.Distinct().Count()!=profiles.Count)
            return Refuse("invalid","publication-profile-registry");
        var scope=new Scope(server,Guid.Empty);
        string payload,fingerprint;
        try
        {
            using(var table=Command(db,tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='united_preparation_final_audit'"))
                if(table.ExecuteScalar() is null)return Refuse("missing","publication-manifest-missing");
            using(var c=Command(db,tx,"SELECT payload,payload_hash FROM united_preparation_final_audit WHERE server=$s AND length(CAST(payload AS BLOB))<=4194304",("$s",scope.S)))
            using(var r=c.ExecuteReader())
            {
                if(!r.Read())return Refuse("missing","publication-manifest-missing");
                payload=r.GetString(0);fingerprint=r.GetString(1);
            }
            if(!ReceiptHash(fingerprint)||ReceiptDigest(payload)!=fingerprint)
                return Refuse("invalid","publication-manifest-integrity");
            var manifest=JsonSerializer.Deserialize<FinalPreparationManifest>(payload);
            if(!ValidPublicationManifest(manifest,server,profiles))
                return Refuse("invalid","publication-manifest-coverage",fingerprint);
            if(!FullServerRegistryMatches(db,tx,server,profiles,cancel))
                return Refuse("superseded","publication-profile-registry-changed",fingerprint);
            if(Read(db,tx,scope)!=manifest!.Shared)
                return Refuse("superseded","publication-shared-generation",fingerprint);
            foreach(var p in manifest.Profiles)
            {
                cancel.ThrowIfCancellationRequested();
                var owner=new Scope(server,p.Profile);
                var receipt=ReadMatchingPreparationReceipt(db,tx,owner);
                if(receipt is null||receipt.Journal.Private!=p.Journal||receipt.Journal.Shared!=manifest.Shared||
                   receipt.Revision!=p.Revision||ReceiptDigest(JsonSerializer.Serialize(receipt))!=p.ReceiptHash)
                    return Refuse("superseded","publication-profile-generation",fingerprint);
                if(receipt.Consumption?.ResumeVisibility is null)
                    return Refuse("invalid","publication-resume-visibility-coverage",fingerprint);
                if(receipt.Consumption.NativeResume is null||!receipt.Consumption.NativeResume.CompleteForRecheck(owner))
                    return Refuse("invalid","publication-native-resume-recheck-coverage",fingerprint);
                // The staging host separately rechecks the live account
                // identity; this gate can independently reread SQLite.
                if(receipt.Projection?.Native.Shared is not { } shared||
                   !manifest.Coverage.Blockers.Contains("shared-metadata-coverage",StringComparer.Ordinal)&&
                    !ReceiptHash(shared.ListingFingerprint??""))
                    return Refuse("invalid","publication-shared-metadata-consumption-coverage",fingerprint);
                VerifyCurrentPrivateSources(db,tx,receipt,null,cancel);
                VerifyPreparationProjectionShape(db,tx,receipt,cancel);
                if(receipt.Consumption?.Viewing?.Pending is not {Coverage:not null,UnknownFingerprint:not null})
                    return Refuse("invalid","publication-pending-mal-recheck-coverage",fingerprint);
                if(PreparationProjectionHash(db,tx,owner,cancel)!=p.ProjectionHash)
                    return Refuse("invalid","publication-projection-content-integrity",fingerprint);
            }
            if(PreparationContentHash(db,tx,scope,profiles,cancel)!=manifest.StagedContentHash)
                return Refuse("invalid","publication-staged-content-integrity",fingerprint);
            // The profile limit here is a publishing constraint, not
            // permission to silently omit profiles to fit the limit.
            var blockers=manifest.Coverage.Blockers.ToHashSet(StringComparer.Ordinal);
            if(profiles.Count>FullServerProfileLimit)blockers.Add("publication-profile-budget");
            if(manifest.Candidates!.Any(x=>x.Fingerprints>(x.Scope.IsShared?SharedFullPublicationIndexLimit:PublicationIndexLimit)||
                 x.Dependencies>(x.Scope.IsShared?SharedFullPublicationIndexLimit:PublicationIndexLimit)))
                blockers.Add("publication-index-budget");
            return new("blocked",true,false,profiles.Count,fingerprint,blockers.Order(StringComparer.Ordinal).ToArray());
        }
        catch(Exception ex) when(ex is JsonException or InvalidDataException or InvalidOperationException or SqliteException or ArgumentException or OverflowException)
        {return Refuse("invalid","publication-manifest-unreadable");}
    }

    internal static FinalPreparationAudit SealFinalPreparation(SqliteConnection db,SqliteTransaction tx,SharedFamilyInventory family,
        SharedExternalInventory external,State expected,IReadOnlyDictionary<Guid,string> profiles,
        IReadOnlyDictionary<Guid,string> nativeFields,SharedNativeMetadataAudit metadata,
        IReadOnlyCollection<PreparationSourceReceipt> receipts,IReadOnlyCollection<PrivateDependencyStageSummary> dependencies,
        NfoWatcherCoverage watchers,PreparationCoverageSummary coverage,PublicationCandidateSeal[] candidates,CancellationToken cancel,Func<bool> stillCurrent)
    {
        cancel.ThrowIfCancellationRequested();
        var scope=family.Scope;
        if(!stillCurrent())throw new InvalidDataException("United final preparation superseded");
        if(!scope.IsShared||external.Scope!=scope||external.FamilyFingerprint!=family.Fingerprint||
           profiles.Count is <1 or >4096||receipts.Count!=profiles.Count||dependencies.Count!=profiles.Count||
           !receipts.Select(r=>r.Scope.Profile).ToHashSet().SetEquals(profiles.Keys)||
           !dependencies.Select(d=>d.Profile).ToHashSet().SetEquals(profiles.Keys)||
           !coverage.CrossChecked||coverage.Profiles!=profiles.Count||!ValidCandidateSeals(candidates,scope.Server,profiles.Keys.ToArray())||
           !ValidPublicationBlockers(coverage.Blockers))
            throw new InvalidDataException("United final preparation coverage incomplete");
        if(!FullServerRegistryMatches(db,tx,scope.Server,profiles.Keys,cancel))
            throw new InvalidDataException("United final preparation profile registry changed");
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
               receipt.Consumption.Viewing?.Pending is not {Coverage:not null,UnknownFingerprint:not null}||receipt.Consumption.ResumeVisibility is null||receipt.Consumption.NativeResume is null||receipt.Projection.Native.Shared is null)
                throw new InvalidDataException("United final preparation profile coverage incomplete");
            var hash=ReceiptDigest(JsonSerializer.Serialize(receipt));
            if(hash!=ReceiptDigest(JsonSerializer.Serialize(durable)))throw new InvalidDataException("United final preparation receipt differs");
            hashes.Add(profile,hash);
            var d=byProfile[profile];
            VerifyFinalPrivate(db,tx,durable,d,cancel);
            stamps.Add(new(profile,receipt.Revision,receipt.Journal.Private,hash,d.Fingerprint,PreparationProjectionHash(db,tx,receipt.Scope,cancel)));
            privateEdges+= (long)d.History+d.Watchlist+d.Mal+d.Collections;
        }
        VerifyFinalExternal(db,tx,external,expected,hashes,cancel);
        if(!stillCurrent()||Read(db,tx,scope)!=expected)throw new InvalidDataException("United final preparation superseded");
        var contentHash=PreparationContentHash(db,tx,scope,profiles.Keys.ToArray(),cancel);
        var manifest=new FinalPreparationManifest(3,scope.Server,expected,stamps.ToArray(),family.Fingerprint,metadata.Fingerprint,
            external.Fingerprint,family.Nodes.Length,external.Edges.Length,external.Summary.FolderChecks,privateEdges,watchers,coverage,false,contentHash,candidates);
        if(!ValidPublicationManifest(manifest,scope.Server,profiles.Keys.ToArray()))
            throw new InvalidDataException("United final preparation manifest coverage invalid");
        var payload=JsonSerializer.Serialize(manifest);var fingerprint=ReceiptDigest(payload);
        Run(db,tx,"CREATE TABLE IF NOT EXISTS united_preparation_final_audit(server TEXT PRIMARY KEY,payload TEXT NOT NULL,payload_hash TEXT NOT NULL) WITHOUT ROWID");
        Run(db,tx,"INSERT INTO united_preparation_final_audit(server,payload,payload_hash) VALUES($s,$j,$h) ON CONFLICT(server) DO UPDATE SET payload=excluded.payload,payload_hash=excluded.payload_hash",
            ("$s",scope.S),("$j",payload),("$h",fingerprint));
        VerifyFinalRows(db,tx,"SELECT payload,payload_hash FROM united_preparation_final_audit WHERE server=$s",new[]{(payload,fingerprint)},
            r=>(r.GetString(0),r.GetString(1)),cancel,("$s",scope.S));
        if(!stillCurrent()||Read(db,tx,scope)!=expected)throw new InvalidDataException("United final preparation superseded");
        return new(profiles.Count,family.Nodes.Length,metadata.Records,external.Edges.Length,external.Summary.FolderChecks,privateEdges,coverage.Blockers.Length,fingerprint,
            ReadNfoDeliveryAudit(db,tx,scope),stamps.Count,candidates.Length);
    }
}
