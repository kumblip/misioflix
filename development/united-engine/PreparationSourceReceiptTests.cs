using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Security.Cryptography;
namespace MisioFlix.United.Development;
internal static class PreparationSourceReceiptTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"preparation-receipt.db");var store=new EngineStore(path);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());
        var hash=new string('a',64);var rev=new string('b',64);
        SqliteConnection Open(){var db=new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");db.Open();return db;}
        void Sql(string sql){using var db=Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        long Scalar(string sql){using var db=Open();using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
        void Check(bool yes,string label){if(!yes)throw new Exception("Preparation receipt: "+label);Console.WriteLine("PASS preparation receipt: "+label);}
        store.Initialize();store.Register(a);store.Register(b);
        Sql(ProductionRowFixture.DatabaseDdl);
        Sql(EngineStore.ViewReadDdl);
        foreach(var s in new[]{a,b})
            Sql($"INSERT INTO profiles(server,profile,revision,header_json,row_count) VALUES('{s.S}','{s.P}','{rev}','{{}}',0); INSERT INTO united_view_read_state(server,profile,revision,manifest,universe,stamp_hash) VALUES('{s.S}','{s.P}','{rev}','{{}}','{hash}','{hash}');");
        PreparationJournalState Journal(Scope s){using var db=Open();using var tx=db.BeginTransaction(deferred:true);return EngineStore.CapturePreparationJournal(db,tx,s);}
        PreparationSourceReceipt Compose(Scope s,string revision= "",Scope? sourceScope=null)
        {
            var producerScope=sourceScope??s;
            var owned=new OwnedSourceObservation(s,[new(Domain.History,0,hash),new(Domain.Watchlist,1,hash),new(Domain.Preferences,1,hash)]);
            var producer=new ProducerSourceObservation(producerScope,new(producerScope,1,0,hash),new(producerScope,0,0,0,hash),
                new(producerScope,0,0,0,0,0,0,0,hash),new(producerScope,new(0,0,hash),new(0,false,hash),hash),hash);
            return EngineStore.ComposePreparationReceipt(Journal(s),revision.Length==0?rev:revision,0,owned,new(0,null),new(s,0,0,hash),producer);
        }
        void Write(PreparationSourceReceipt r,Func<bool>? guard=null,bool commit=true)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:false);
            EngineStore.WritePreparationReceipt(db,tx,r,CancellationToken.None,guard??(()=>true));
            if(commit)tx.Commit();
        }
        bool Refused(Action action){try{action();return false;}catch(InvalidDataException){return true;}}
        var first=Compose(a);var second=Compose(b);
        var listings=new Dictionary<Guid,NativeListingEvidence>{{a.Profile,new(a,1,0,hash)},{b.Profile,new(b,1,0,hash)}};
        EngineStore.VerifyRepeatedNativeListings(a.Server,[first,second],listings,default);
        Check(true,"final native listing recheck accepts exact profile-bound digests");
        listings[b.Profile]=new(b,1,0,rev);
        Check(Refused(()=>EngineStore.VerifyRepeatedNativeListings(a.Server,[first,second],listings,default)),
            "final native listing recheck rejects same-count changed content");
        listings[b.Profile]=new(b,1,1,hash);
        Check(Refused(()=>EngineStore.VerifyRepeatedNativeListings(a.Server,[first,second],listings,default)),
            "final native listing recheck rejects changed row count");
        listings[b.Profile]=new(a,1,0,hash);
        Check(Refused(()=>EngineStore.VerifyRepeatedNativeListings(a.Server,[first,second],listings,default)),
            "final native listing recheck rejects substituted scope");
        listings.Remove(b.Profile);
        Check(Refused(()=>EngineStore.VerifyRepeatedNativeListings(a.Server,[first,second],listings,default)),
            "final native listing recheck rejects omitted profile");
        var families=new Dictionary<Guid,NativeFamilyEvidence>{{a.Profile,new(a,0,0,0,hash)},{b.Profile,new(b,0,0,0,hash)}};
        EngineStore.VerifyRepeatedNativeFamilies(a.Server,[first,second],families,default);
        Check(true,"final native family recheck accepts exact profile-bound digests");
        families[b.Profile]=new(b,0,0,0,rev);
        Check(Refused(()=>EngineStore.VerifyRepeatedNativeFamilies(a.Server,[first,second],families,default)),
            "final native family recheck rejects same-count changed content");
        families[b.Profile]=new(b,1,0,0,hash);
        Check(Refused(()=>EngineStore.VerifyRepeatedNativeFamilies(a.Server,[first,second],families,default)),
            "final native family recheck rejects changed episode count");
        families[b.Profile]=new(a,0,0,0,hash);
        Check(Refused(()=>EngineStore.VerifyRepeatedNativeFamilies(a.Server,[first,second],families,default)),
            "final native family recheck rejects substituted scope");
        families.Remove(b.Profile);
        Check(Refused(()=>EngineStore.VerifyRepeatedNativeFamilies(a.Server,[first,second],families,default)),
            "final native family recheck rejects omitted profile");
        var policies=new Dictionary<Guid,PreparationAccessObservation>{{a.Profile,new(a,hash)},{b.Profile,new(b,hash)}};
        EngineStore.VerifyRepeatedAccessPolicies(a.Server,[first,second],policies,default);
        Check(true,"final native policy recheck accepts exact profile-bound digests");
        Check(Refused(()=>EngineStore.VerifyRepeatedAccessPolicies(a.Server,[first,second],
            new Dictionary<Guid,PreparationAccessObservation>{{a.Profile,new(a,hash)}},default)),
            "final native policy recheck rejects missing profile");
        policies[b.Profile]=new(a,hash);
        Check(Refused(()=>EngineStore.VerifyRepeatedAccessPolicies(a.Server,[first,second],policies,default)),
            "final native policy recheck rejects cross-profile substitution");
        policies[b.Profile]=new(b,rev);
        Check(Refused(()=>EngineStore.VerifyRepeatedAccessPolicies(a.Server,[first,second],policies,default)),
            "final native policy recheck rejects changed same-count policy");
        policies[b.Profile]=new(b,hash);
        Check(Refused(()=>EngineStore.VerifyRepeatedAccessPolicies(Guid.NewGuid(),[first,second],policies,default))&&
            Refused(()=>EngineStore.VerifyRepeatedAccessPolicies(a.Server,[first,first],policies,default)),
            "final native policy recheck rejects cross-server and duplicate receipt identities");
        Check(first.Sources.Length==11&&Refused(()=>Compose(a,sourceScope:b)),"eleven distinct inputs bound to correct scope");
        Check(store.ReadMatchingPreparationReceipt(a) is null,"no receipt before explicit preparation");
        Write(first);Write(second);
        Check(store.ReadMatchingPreparationReceipt(a)?.Sources.SequenceEqual(first.Sources)==true&&store.ReadMatchingPreparationReceipt(b) is not null,"durable receipts isolated by profile");
        Check(store.GetState(a)==first.Journal.Private&&store.GetState(a.Shared)==first.Journal.Shared&&
            Scalar("SELECT count(*) FROM united_source_checkpoint")==0,"receipt does not advance journal or create checkpoints");
        var movie=Guid.NewGuid();var series=Guid.NewGuid();var episode=Guid.NewGuid();
        var inventory=SharedFamilyInventory.Create(a.Shared,3,[new(movie,ItemAddressKind.Movie,movie),new(series,ItemAddressKind.Series,series),new(episode,ItemAddressKind.Episode,series)])!;
        SharedFamilyStageSummary Stage(SharedFamilyInventory input,Func<bool>? guard=null,bool commit=true,State? expected=null)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:false);
            var result=EngineStore.StageSharedFamilyInventory(db,tx,input,expected??first.Journal.Shared,
                new Dictionary<Guid,string>{{a.Profile,rev},{b.Profile,rev}},CancellationToken.None,guard??(()=>true));
            if(commit)tx.Commit();return result;
        }
        var staged=Stage(inventory);
        Check(staged is {Movies:1,Series:1,Episodes:1,Profiles:2,UnprojectedRoots:2}&&
            Scalar("SELECT count(*) FROM united_preparation_family_map")==3,"global inventory retains roots absent from every profile");
        Check(Scalar("SELECT count(*) FROM united_dependency")==0&&Scalar("SELECT count(*) FROM united_source_checkpoint")==0,
            "family staging is not authoritative dependency publication");
        var nativeFields=inventory.Nodes.ToDictionary(x=>x.Id,x=>hash);
        var nativeRepeated=new Dictionary<Guid,string>(nativeFields);
        SharedNativeMetadataAudit StageMetadata(Func<bool>? guard=null,bool commit=true)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:false);
            var result=EngineStore.StageNativeMetadata(db,tx,inventory,first.Journal.Shared,nativeFields,nativeRepeated,
                CancellationToken.None,guard??(()=>true));
            if(commit)tx.Commit();return result;
        }
        var metadataStaged=StageMetadata();
        Check(metadataStaged.Records==3&&Scalar("SELECT count(*) FROM united_preparation_native_metadata_map")==3,
            "all shared metadata hashes durably staged");
        nativeRepeated[episode]=rev;
        Check(Refused(()=>StageMetadata()),"changed native metadata rejected");
        nativeRepeated[episode]=hash;
        int metaCalls=0;
        Check(Refused(()=>StageMetadata(()=>++metaCalls==1))&&Scalar("SELECT count(*) FROM united_preparation_native_metadata_map")==3,
            "late native metadata guard loss rolls back");
        StageMetadata(commit:false);
        Check(Scalar("SELECT count(*) FROM united_source_checkpoint")==0,"native metadata staging grants no authority");
        var finalProfiles=new Dictionary<Guid,string>{{a.Profile,rev},{b.Profile,rev}};
        void VerifyFinalMaps(bool metadataOnly=false)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:true);
            if(!metadataOnly)EngineStore.VerifyFinalFamily(db,tx,inventory,first.Journal.Shared,finalProfiles,CancellationToken.None);
            EngineStore.VerifyFinalMetadata(db,tx,inventory,first.Journal.Shared,nativeFields,metadataStaged,CancellationToken.None);
        }
        VerifyFinalMaps();Check(true,"final audit verifies exact durable family and metadata rows");
        Sql($"UPDATE united_preparation_family_map SET root_id='{movie:N}' WHERE source_id='{episode:N}'");
        Check(Refused(()=>VerifyFinalMaps()),"final audit rejects same-count family substitution");
        Sql($"UPDATE united_preparation_family_map SET root_id='{series:N}' WHERE source_id='{episode:N}'");
        Sql($"UPDATE united_preparation_native_metadata_map SET content_hash='{rev}' WHERE source_id='{movie:N}'");
        Check(Refused(()=>VerifyFinalMaps(true)),"final audit rejects same-count metadata substitution");
        Sql($"UPDATE united_preparation_native_metadata_map SET content_hash='{hash}' WHERE source_id='{movie:N}'");
        Sql($"DELETE FROM united_preparation_native_metadata_map WHERE source_id='{episode:N}'");
        Check(Refused(()=>VerifyFinalMaps(true)),"final audit rejects missing metadata row");
        Sql($"INSERT INTO united_preparation_native_metadata_map VALUES('{a.S}','{episode:N}','{hash}')");
        Sql($"UPDATE united_preparation_family_state SET profiles_json='[]' WHERE server='{a.S}'");
        Check(Refused(()=>VerifyFinalMaps()),"final audit rejects profile set mismatch");
        Stage(inventory);
        VerifyFinalMaps();Check(true,"final audit accepts restored exact staging");
        var registry=new[]{a.Profile,b.Profile};
        Check(store.InspectCheckpointPublication(a.Server,registry) is {Status:"missing",PublicationAllowed:false,ManifestCurrent:false},
            "publication gate refuses absent manifest");
        var gateBlockers=EngineStore.UnprovenPublicationDomains.ToArray();
        var gateCoverage=new PreparationCoverageSummary(2,2,2,2,0,22,true,gateBlockers);
        string ProjectionDigest(Scope owner){using var db=Open();using var tx=db.BeginTransaction(deferred:true);return EngineStore.PreparationProjectionHash(db,tx,owner,default);}
        var projectionHash=ProjectionDigest(a);var otherHash=ProjectionDigest(b);
        Check(projectionHash!=otherHash,"projection seals are profile bound");
        Sql($"UPDATE profiles SET header_json='{{\"changed\":true}}' WHERE server='{a.S}' AND profile='{a.P}'");
        Check(ProjectionDigest(a)!=projectionHash&&ProjectionDigest(b)==otherHash,"same-revision header change invalidates only its profile");
        Sql($"UPDATE profiles SET header_json='{{}}' WHERE server='{a.S}' AND profile='{a.P}'");
        Check(ProjectionDigest(a)==projectionHash,"restored header restores exact projection seal");
        Sql($"INSERT INTO profile_carousel_views VALUES('{a.S}','{a.P}','test','[]')");
        var withView=ProjectionDigest(a);
        Sql($"UPDATE profile_carousel_views SET members_json='[\"test\"]' WHERE server='{a.S}' AND profile='{a.P}'");
        Check(ProjectionDigest(a)!=withView,"same-count view payload change invalidates projection seal");
        Sql($"DELETE FROM profile_carousel_views WHERE server='{a.S}' AND profile='{a.P}'");
        Check(ProjectionDigest(a)==projectionHash,"removed test view restores projection seal");
        var index=EngineStore.MergePublicationIndices([new FingerprintEdit(Domain.Metadata,movie,movie,hash)],
            [new DependencyEdit(DependencyKind.Family,movie,movie,false)],default);
        var candidate=EngineStore.SealPublicationCandidate(a.Shared,index,new object[]{new{source=hash,present=false}},default);
        var changedCandidate=EngineStore.SealPublicationCandidate(a.Shared,index,new object[]{new{source=hash,present=true}},default);
        Check(candidate.Fingerprint!=changedCandidate.Fingerprint,"candidate seal retains unresolved source material");
        Check(candidate.Fingerprint!=EngineStore.SealPublicationCandidate(a,index,new object[]{new{source=hash,present=false}},default).Fingerprint,"candidate seal binds scope");
        var candidates=new[]{candidate,new PublicationCandidateSeal(a,0,0,hash),new PublicationCandidateSeal(b,0,0,hash)};
        var gateManifest=new FinalPreparationManifest(3,a.Server,first.Journal.Shared,
            [new(a.Profile,rev,first.Journal.Private,hash,hash,projectionHash),new(b.Profile,rev,second.Journal.Private,hash,hash,otherHash)],
            inventory.Fingerprint,metadataStaged.Fingerprint,hash,3,0,0,0,new(true,0,0,0,0,0,0,0),gateCoverage,false,hash,candidates);
        // A fresh raw replay is distinct from the digest in a manifest.
        // Its staged subset must also be present in the full writer input.
        var emptyIndex=EngineStore.MergePublicationIndices([],[],default);
        var rawKeys=new object[]{new{source=hash,present=false}};
        var replays=new[]{new PreparedCandidateReplay(a.Shared,index,rawKeys),new PreparedCandidateReplay(a,emptyIndex,[]),new PreparedCandidateReplay(b,emptyIndex,[])};
        var replayManifest=gateManifest with{Candidates=replays.Select(x=>EngineStore.SealPublicationCandidate(x.Scope,x.Index,x.SourceKeys,default)).ToArray()};
        var replayBatch=store.CaptureFullServer(a.Server,registry)!;
        var checkpoints=Enum.GetValues<Domain>().Select(x=>new Checkpoint(x,hash)).ToArray();
        FullSourceObservation Full(Batch batch,PublicationIndexCandidate material)=>new(batch,true,checkpoints,material.Fingerprints,material.Dependencies);
        var replayObservation=new FullServerObservation(replayBatch,Full(replayBatch.Shared,index),
            replayBatch.Profiles.Select(x=>new FullProfileObservation(Full(x,emptyIndex),default,[],new Dictionary<Guid,int>())).ToArray());
        Check(EngineStore.CandidateSealsMatch(replayManifest,a.Server,registry,replayManifest.Candidates!.Reverse().ToArray()),
            "fresh candidate comparison independent of profile ordering");
        Check(!EngineStore.CandidateSealsMatch(replayManifest,a.Server,registry,null),
            "fresh candidate comparison requires actual material");
        Check(!EngineStore.CandidateSealsMatch(replayManifest,a.Server,registry,[replayManifest.Candidates![0],replayManifest.Candidates[1],replayManifest.Candidates[1]]),
            "fresh candidate comparison rejects duplicated scope");
        Check(!EngineStore.CandidateSealsMatch(replayManifest,a.Server,registry,replayManifest.Candidates!.Select(x=>x.Scope.IsShared?x with{Fingerprint=rev}:x).ToArray()),
            "fresh candidate comparison rejects same-count content change");
        Check(!EngineStore.CandidateSealsMatch(replayManifest,Guid.NewGuid(),registry,replayManifest.Candidates),
            "fresh candidate comparison cannot cross server");
        Check(EngineStore.VerifyPreparedCandidateReplay(replayManifest,replayObservation,replays,default),"raw candidate replay matches every scoped writer subset");
        Check(!EngineStore.VerifyPreparedCandidateReplay(replayManifest,replayObservation,null,default),"missing replay cannot promote staged material");
        Check(!EngineStore.VerifyPreparedCandidateReplay(replayManifest,replayObservation,[replays[0],replays[1],replays[1]],default),"duplicate replay cannot replace another profile");
        Check(!EngineStore.VerifyPreparedCandidateReplay(replayManifest,replayObservation,[replays[0] with{SourceKeys=[new{source=hash,present=true}]},replays[1],replays[2]],default),"same-count unresolved key change refuses writer material");
        Check(!EngineStore.VerifyPreparedCandidateReplay(replayManifest,replayObservation with{Shared=Full(replayBatch.Shared,emptyIndex)},replays,default),"writer cannot omit staged fingerprint");
        Check(!EngineStore.VerifyPreparedCandidateReplay(replayManifest,replayObservation with{Shared=Full(replayBatch.Shared,index with{Dependencies=[]})},replays,default),"writer cannot omit staged dependency");
        var extraIndex=EngineStore.MergePublicationIndices(index.Fingerprints.Append(new(Domain.Language,movie,movie,rev)),index.Dependencies,default);
        Check(EngineStore.VerifyPreparedCandidateReplay(replayManifest,replayObservation with{Shared=Full(replayBatch.Shared,extraIndex)},replays,default),"independent complete producer may add extra verified indices");
        Check(EngineStore.ValidPublicationManifest(gateManifest,a.Server,registry),"publication gate validates bounded manifest shape");
        Check(!EngineStore.ValidPublicationManifest(gateManifest with{Version=1},a.Server,registry),"publication gate rejects legacy unbound manifest");
        Check(!EngineStore.ValidPublicationManifest(gateManifest with{Version=2},a.Server,registry),"publication gate rejects manifest without v3 contract");
        Check(!EngineStore.ValidPublicationManifest(gateManifest with{Candidates=null},a.Server,registry),"publication gate rejects missing candidate evidence");
        Check(!EngineStore.ValidPublicationManifest(gateManifest with{Candidates=[candidate,candidates[1],candidates[1]]},a.Server,registry),"publication gate rejects duplicate and omitted scope");
        Check(!EngineStore.ValidPublicationManifest(gateManifest with{Profiles=[gateManifest.Profiles[0] with{ProjectionHash=null},gateManifest.Profiles[1]]},a.Server,registry),"publication gate rejects unsealed projection");
        Check(!EngineStore.ValidPublicationManifest(gateManifest with{Authoritative=true},a.Server,registry),"publication gate rejects self-declared authority");
        Check(!EngineStore.ValidPublicationManifest(gateManifest with{Coverage=gateCoverage with{Blockers=[]}},a.Server,registry),
            "publication gate refuses fabricated blocker clearance");
        Check(!EngineStore.ValidPublicationManifest(gateManifest,a.Server,[a.Profile]),"publication gate refuses missing registry profile");
        Check(!EngineStore.ValidPublicationManifest(gateManifest,a.Server,[a.Profile,a.Profile]),"publication gate refuses duplicate registry profile");
        Check(!EngineStore.ValidPublicationManifest(gateManifest with{StagedContentHash=null},a.Server,registry),"publication gate refuses unbound map content");
        Sql("CREATE TABLE united_preparation_final_audit(server TEXT PRIMARY KEY,payload TEXT NOT NULL,payload_hash TEXT NOT NULL) WITHOUT ROWID");
        void StoreManifest(FinalPreparationManifest manifest,bool corrupt=false)
        {
            var raw=JsonSerializer.Serialize(manifest);var digest=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
            using var db=Open();using var cmd=db.CreateCommand();
            cmd.CommandText="INSERT OR REPLACE INTO united_preparation_final_audit VALUES($s,$p,$h)";
            cmd.Parameters.AddWithValue("$s",a.S);cmd.Parameters.AddWithValue("$p",raw);cmd.Parameters.AddWithValue("$h",corrupt?hash:digest);
            cmd.ExecuteNonQuery();
        }
        Check(gateBlockers.Length==3&&EngineStore.UnprovenPublicationDomains is not string[],
            "publication domain registry is fixed and read-only");
        foreach(var missing in gateBlockers)
        {
            var incomplete=gateBlockers.Where(x=>x!=missing).ToArray();
            Check(!EngineStore.ValidPublicationBlockers(incomplete),"seal refuses missing domain "+missing);
            StoreManifest(gateManifest with{Coverage=gateCoverage with{Blockers=incomplete}});
            var denied=store.InspectCheckpointPublication(a.Server,registry);
            Check(denied is {Status:"invalid",ManifestCurrent:false,PublicationAllowed:false}&&
                gateBlockers.All(x=>denied.Blockers.Contains(x)),"gate refuses missing domain "+missing);
        }
        Check(!EngineStore.ValidPublicationBlockers(null)&&!EngineStore.ValidPublicationBlockers([..gateBlockers," "])&&
            !EngineStore.ValidPublicationBlockers([..gateBlockers,gateBlockers[0]])&&
            EngineStore.ValidPublicationBlockers([..gateBlockers,"additional-blocker"]),
            "publication blocker validation rejects malformed lists and preserves additional restrictions");
        StoreManifest(gateManifest,true);
        Check(store.InspectCheckpointPublication(a.Server,registry) is {Status:"invalid",ManifestCurrent:false,PublicationAllowed:false},
            "publication gate rejects corrupted manifest hash");
        StoreManifest(gateManifest with{Shared=gateManifest.Shared with{Serial=gateManifest.Shared.Serial+1}});
        Check(store.InspectCheckpointPublication(a.Server,registry) is {Status:"superseded",ManifestCurrent:false,PublicationAllowed:false},
            "publication gate rejects stale shared generation");
        StoreManifest(gateManifest);
        Check(store.InspectCheckpointPublication(a.Server,registry) is {Status:"superseded",ManifestCurrent:false,PublicationAllowed:false},
            "publication gate rejects mismatched profile receipt hash");
        var additional=new Scope(a.Server,Guid.NewGuid());
        store.Register(additional);
        var registryDenied=store.InspectCheckpointPublication(a.Server,registry);
        Check(registryDenied is {Status:"superseded",ManifestCurrent:false,PublicationAllowed:false}&&
            registryDenied.Blockers.Contains("publication-profile-registry-changed"),
            "publication gate rejects stale subset even when manifest and supplied registry agree");
        Check(store.SynchronizeFullServerRegistry(a.Server,registry,()=>true),
            "explicit native registry reconciliation retires extra scope");
        Check(!store.InspectCheckpointPublication(a.Server,registry).Blockers.Contains("publication-profile-registry-changed"),
            "retired scope no longer blocks active registry comparison");
        var staleCapture=store.CapturePreparedPublication(a.Server,registry);
        Check(staleCapture.Baseline is null&&!staleCapture.Gate.ManifestCurrent&&!staleCapture.Gate.PublicationAllowed,
            "invalid manifest cannot yield a staged publication baseline");
        Check(Scalar("SELECT count(*) FROM united_source_checkpoint")==0,"publication gate creates no authoritative checkpoint");
        var empty=SharedFamilyInventory.Create(a.Shared,0,[])!;
        int stageCalls=0;
        Check(Refused(()=>Stage(empty,()=>++stageCalls<3))&&Scalar("SELECT count(*) FROM united_preparation_family_map")==3,
            "late global guard loss rolls back map replacement");
        Stage(empty,commit:false);
        Check(Scalar("SELECT count(*) FROM united_preparation_family_map")==3,"global map rollback preserves previous generation");
        string ReceiptFailure(Action action)
        {try{action();return "";}catch(InvalidDataException ex){return ex.Message;}}
        Check(ReceiptFailure(()=>Write(first with{Sources=[]},()=>false))=="Preparation receipt invalid",
            "structurally invalid proof remains fatal even when guard is stale");
        Check(ReceiptFailure(()=>Write(first,()=>false))=="Preparation receipt superseded",
            "lost source guard has explicit retryable reason");
        Check(ReceiptFailure(()=>Write(Compose(a,new string('c',64))))=="Preparation receipt head mismatch",
            "different catalog revision remains a hard failure");
        int lateCalls=0;
        Check(ReceiptFailure(()=>Write(first,()=>++lateCalls==1))=="Preparation receipt superseded"&&
            store.ReadMatchingPreparationReceipt(a)?.Sources.SequenceEqual(first.Sources)==true,
            "late guard loss has explicit reason and preserves previous receipt");
        int calls=0;
        var replacement=first with{Sources=first.Sources.Select(x=>x with{Fingerprint=new string('d',64)}).ToArray()};
        Check(Refused(()=>Write(replacement,()=>++calls==1))&&store.ReadMatchingPreparationReceipt(a)?.Sources.SequenceEqual(first.Sources)==true,
            "late guard loss rolls back receipt replacement");
        Write(replacement,commit:false);
        Check(store.ReadMatchingPreparationReceipt(a)?.Sources.SequenceEqual(first.Sources)==true,"transaction rollback preserves previous receipt");
        store.MarkGap(a,GapReason.Unknown);
        Check(Refused(()=>Stage(inventory)),"stale profile receipt blocks global staging");
        Check(store.ReadMatchingPreparationReceipt(a) is null&&store.ReadMatchingPreparationReceipt(b) is not null&&Refused(()=>Write(first)),
            "private journal change invalidates only its matching receipt");
        var refreshed=Compose(a);Write(refreshed);store.MarkServerGap(a.Server,GapReason.Unknown);
        Check(store.ReadMatchingPreparationReceipt(a) is null&&store.ReadMatchingPreparationReceipt(b) is null,"shared journal change invalidates both");
        Write(Compose(a));Write(Compose(b));
        Sql($"UPDATE united_preparation_receipt SET payload_hash='{hash}' WHERE profile='{a.P}';");
        Check(store.ReadMatchingPreparationReceipt(a) is null&&store.ReadMatchingPreparationReceipt(b) is not null,"corrupted receipt rejected");
        Write(Compose(a));
        Sql($"UPDATE profiles SET revision='{hash}' WHERE profile='{a.P}';");
        Check(store.ReadMatchingPreparationReceipt(a) is null,"changed durable projection refuses receipt");
        store.MarkServerRestart(a.Server);
        Check(store.ReadMatchingPreparationReceipt(b) is null,"restart invalidates matching receipt");
        // Compare exact stored source values rather than trusting a producer
        // hash or a self-consistent header. A legacy disconnected archive is
        // an explicit unresolved condition, not an empty linked MAL archive.
        Sql("CREATE TABLE source_records(domain TEXT NOT NULL,owner TEXT NOT NULL,record_key TEXT NOT NULL,json TEXT NOT NULL,PRIMARY KEY(domain,owner,record_key)); CREATE TABLE source_migrations(domain TEXT PRIMARY KEY);");
        var date=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);var invisible=Guid.NewGuid();
        var plans=new Dictionary<Guid,DateTimeOffset>{{movie,date},{invisible,date.AddDays(1)}};
        void Put(string domain,string key,string json)
        {
            using var db=Open();using var cmd=db.CreateCommand();
            cmd.CommandText="INSERT INTO source_records VALUES($domain,$owner,$key,$json) ON CONFLICT(domain,owner,record_key) DO UPDATE SET json=excluded.json";
            cmd.Parameters.AddWithValue("$domain",domain);cmd.Parameters.AddWithValue("$owner",a.P);cmd.Parameters.AddWithValue("$key",key);cmd.Parameters.AddWithValue("$json",json);cmd.ExecuteNonQuery();
        }
        Put("watchlist","state",JsonSerializer.Serialize(new{Entries=plans}));
        string Row(Guid id,DateTimeOffset? at=null)=>at is null?JsonSerializer.Serialize(new{id=id.ToString("N")}):
            JsonSerializer.Serialize(new{id=id.ToString("N"),plannedAt=at});
        JsonElement Header(int account,object mal)=>JsonSerializer.SerializeToElement(new{schemaVersion=1,server=a.S,profile=a.P,malAccount=account,
            malConnection=new{connected=account>0,username=account>0?"fixture":null,malUserId=account>0?(int?)account:null},mal});
        var disconnected=Header(0,new{account=0,complete=false});
        var absent=new MalArchiveObservation(a,0,0,hash);
        var actual=new PrivateProjectionInput(plans,null);
        PrivateConsumptionAudit Audit(JsonElement header,IEnumerable<string> rows,PrivateProjectionInput consumed,MalArchiveObservation archive)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:true);
            return EngineStore.VerifyPrivateProjectionConsumption(db,tx,a,header,rows,consumed,
                new(archive.Account,archive.Account>0?"fixture":null),archive,CancellationToken.None);
        }
        Check(Audit(disconnected,[Row(movie,date),Row(series)],actual,absent) is {WatchlistEntries:2,ProjectedPlans:1,HistoricalMalUsed:false},
            "watchlist verifies dates and permits unprojected authorized source keys");
        Check(Refused(()=>Audit(disconnected,[Row(movie,date)],actual with{Watchlist=new Dictionary<Guid,DateTimeOffset>()},absent)),
            "stale consumed watchlist rejected");
        Check(Refused(()=>Audit(disconnected,[Row(movie,date.AddDays(1))],actual,absent))&&
            Refused(()=>Audit(disconnected,[Row(movie)],actual,absent))&&Refused(()=>Audit(disconnected,[Row(series,date)],actual,absent)),
            "wrong missing or invented projected watchlist dates rejected");
        Check(Audit(disconnected,[Row(movie,date)],actual with{Archive=new(a.Profile,17,1,hash)},absent).HistoricalMalUsed,
            "disconnected historical MAL is explicitly unresolved");
        const int account=17;const int entryId=101;
        var domain="mal-archive:"+a.P+":"+account;
        Sql($"INSERT INTO source_migrations VALUES('{domain}');");
        Put(domain,"meta",JsonSerializer.Serialize(new{Account=account,Complete=true,AsOf=date,Username="fixture",
            FullReadStarted=date,BaseAsOf=date,Revision=Guid.NewGuid().ToString("N")}));
        var rawEntry=JsonSerializer.Serialize(new{node=new{id=entryId,start_date="2020-04-01"},
            list_status=new{status="watching",score=7,num_episodes_watched=3,num_times_rewatched=1,is_rewatching=true}});
        Put(domain,"101",rawEntry);
        MalArchiveObservation Observe(){using var db=Open();using var tx=db.BeginTransaction(deferred:true);return EngineStore.ObserveMalArchive(db,tx,a,account)!;}
        var archive=Observe();
        using var hasher=new MalArchiveContentHasher(a.Profile,account,true,date,"fixture",date,date);
        hasher.Entry("101",rawEntry);
        var consumedArchive=hasher.Finish();
        Check(archive.Content==consumedArchive,"actual archive input digest matches durable archive");
        JsonElement Linked(int episodes=3)
        {
            var e=new{mal_id=entryId,status="watching",score=7,episodes_watched=(int?)episodes,times_rewatched=(int?)1,is_rewatching=(bool?)true};
            return Header(account,new{account,complete=true,full=true,asOf=date,count=1,entries=new Dictionary<string,object>{{"101",e}},
                versions=new Dictionary<string,string>{{"101",Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(e)))}},removed=Array.Empty<int>()});
        }
        var linkedInput=actual with{Archive=consumedArchive,PremiereDates=new Dictionary<int,string>{{entryId,"2020-04-01"}}};
        Check(Audit(Linked(),[Row(movie,date)],linkedInput,archive) is {LinkedMalRecords:1,HistoricalMalUsed:false},
            "linked archive snapshot and normalized MAL header verified");
        Check(Refused(()=>Audit(Linked(4),[Row(movie,date)],linkedInput,archive)),
            "self-consistent but wrong MAL header rejected");
        Check(Refused(()=>Audit(Linked(),[Row(movie,date)],linkedInput with{Archive=consumedArchive with{Fingerprint=hash}},archive))&&
            Refused(()=>Audit(Linked(),[Row(movie,date)],actual,archive)),
            "stale or absent consumed MAL snapshot rejected");
        Check(Refused(()=>Audit(Linked(),[Row(movie,date)],linkedInput with{PremiereDates=new Dictionary<int,string>{{entryId,"2021-04-01"}}},archive))&&
            Refused(()=>Audit(Linked(),[Row(movie,date)],linkedInput with{PremiereDates=null},archive)),
            "stale or absent consumed premiere map rejected despite matching archive digest");
        Put(domain,"101",rawEntry.Replace("2020-04-01","2021-04-01"));
        Check(Refused(()=>Audit(Linked(),[Row(movie,date)],linkedInput,Observe())),
            "changed premiere date detected even with unchanged wire MAL entry");
        // Direct SQL mutations deliberately bypass the journal in this fixture.
        Put(domain,"101",rawEntry);
        Sql("INSERT INTO source_migrations VALUES('watch-history'),('watchlist'),('home-preferences');");
        void SetSourceHeader(JsonElement header)
        {
            using var db=Open();using var c=db.CreateCommand();
            c.CommandText="UPDATE profiles SET header_json=$h WHERE server=$s AND profile=$p";
            c.Parameters.AddWithValue("$h",header.GetRawText());c.Parameters.AddWithValue("$s",a.S);c.Parameters.AddWithValue("$p",a.P);c.ExecuteNonQuery();
        }
        PreparationSourceReceipt SourceReceipt(MalLinkObservation link)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:true);
            var ds=EngineStore.ReadPrivateSourceDigests(db,tx,a,link,default);
            return first with{Revision=hash,Journal=Journal(a),Sources=[..ds,..first.Sources.Skip(4)]};
        }
        void VerifySource(PreparationSourceReceipt receipt,MalLinkObservation? link)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:true);
            EngineStore.VerifyCurrentPrivateSources(db,tx,receipt,link,default);
        }
        var linkedIdentity=new MalLinkObservation(account,"fixture");
        SetSourceHeader(Linked());var sourceReceipt=SourceReceipt(linkedIdentity);
        VerifySource(sourceReceipt,linkedIdentity);VerifySource(sourceReceipt,null);
        Check(true,"final private recheck accepts linked archive and all owned domains");
        Check(Refused(()=>VerifySource(sourceReceipt,new(account+1,"fixture"))),"final private recheck rejects switched account");
        Check(Refused(()=>VerifySource(sourceReceipt,new(account,"changed"))),"final private recheck rejects changed MAL username");
        Put(domain,"101",rawEntry.Replace("2020-04-01","2021-04-01"));
        Check(Refused(()=>VerifySource(sourceReceipt,linkedIdentity)),"final private recheck rejects same-count archive mutation");
        Put(domain,"101",rawEntry);
        Put("watchlist","state",JsonSerializer.Serialize(new{Entries=new Dictionary<Guid,DateTimeOffset>{{movie,date.AddDays(1)},{invisible,date}}}));
        Check(Refused(()=>VerifySource(sourceReceipt,linkedIdentity)),"final private recheck rejects same-count watchlist mutation");
        Put("watchlist","state",JsonSerializer.Serialize(new{Entries=plans}));
        Put("watch-history",movie.ToString("N"),"{}");
        Check(Refused(()=>VerifySource(sourceReceipt,linkedIdentity)),"final private recheck rejects newly inserted history");
        Sql($"DELETE FROM source_records WHERE domain='watch-history' AND owner='{a.P}';");
        Put("home-preferences","state","{}");
        Check(Refused(()=>VerifySource(sourceReceipt,linkedIdentity)),"final private recheck rejects newly inserted preferences");
        Sql($"DELETE FROM source_records WHERE domain='home-preferences' AND owner='{a.P}';");
        Sql("DELETE FROM source_migrations WHERE domain='watch-history'");
        Check(Refused(()=>VerifySource(sourceReceipt,linkedIdentity)),"final private recheck rejects absent migration marker");
        Sql("INSERT INTO source_migrations VALUES('watch-history')");
        SetSourceHeader(disconnected);
        Check(Refused(()=>VerifySource(sourceReceipt,null)),"final private recheck rejects stale linked receipt after disconnect");
        var disconnectedReceipt=SourceReceipt(new(0,null));
        VerifySource(disconnectedReceipt,new(0,null));
        Check(disconnectedReceipt.Sources[3].Records==0,"final private recheck isolates disconnected historical archive");
        SetSourceHeader(JsonSerializer.SerializeToElement(new{}));
        Check(Refused(()=>VerifySource(disconnectedReceipt,null)),"final private recheck rejects malformed prepared identity");
        Put(domain,"101",rawEntry.Replace("2020-04-01","2021-04-01"));
        Check(Scalar("SELECT count(*) FROM united_source_checkpoint")==0,"final private recheck grants no checkpoint authority");
        // Isolated fixture for the pure stored-data adapters. Production
        // uses the ordinary history summary / carousel normalization code.
        var playback=new PlaybackHistoryInput(date,"started",2,3,true,"on_hold");
        Put("watch-history",movie.ToString("N"),JsonSerializer.Serialize(playback));
        Put("watch-history",series.ToString("N"),"{}"); // manual-only history, no playback
        Put("watch-history",invisible.ToString("N"),JsonSerializer.Serialize(playback));
        var customKey="custom:"+Guid.NewGuid().ToString("N");
        var rules=JsonSerializer.SerializeToElement(new{genreOrder=new[]{"Drama"},genres=new[]{"Drama"},
            genreLanguages=new Dictionary<string,string[]>(),customCarousels=new[]{new{key=customKey,name="Fixture"}}});
        Put("home-preferences","state",JsonSerializer.Serialize(new{Rules=rules,Unsupported=1}));
        JsonElement RulesHeader(JsonElement actualRules)=>JsonSerializer.SerializeToElement(new{schemaVersion=1,server=a.S,profile=a.P,carouselRules=actualRules});
        var historyInput=new HistoryPreferencesInput(new Dictionary<Guid,PlaybackHistoryInput>{{movie,playback},{invisible,playback}},
            rules,(id,json)=>json=="{}"?null:JsonSerializer.Deserialize<PlaybackHistoryInput>(json),
            json=>{using var doc=JsonDocument.Parse(json??throw new InvalidDataException());return new(doc.RootElement.GetProperty("Rules").Clone(),doc.RootElement.GetProperty("Unsupported").GetInt32());});
        string HistoryRow(Guid id,PlaybackHistoryInput? value=null,string nativeType="Movie")=>value is null?
            JsonSerializer.Serialize(new{id=id.ToString("N"),type="Movie",nativeType}):
            JsonSerializer.Serialize(new{id=id.ToString("N"),type="Movie",nativeType,history=new{id=id.ToString("N"),type="Movie",
                watchStatus=value.State,count=value.Count,round=value.Round,malPending=value.MalPending,malStatus=value.MalStatus,lastPlayed=value.LastPlayed}});
        HistoryPreferencesAudit HistoryAudit(HistoryPreferencesInput input,JsonElement header,IEnumerable<string> rows)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:true);
            return EngineStore.VerifyHistoryPreferencesConsumption(db,tx,a,header,rows,input,CancellationToken.None);
        }
        var rulesHeader=RulesHeader(rules);var historyRows=new[]{HistoryRow(movie,playback),HistoryRow(series)};
        Check(HistoryAudit(historyInput,rulesHeader,historyRows) is {HistoryRecords:3,PlaybackRoots:2,ProjectedHistory:1,PreferenceRecords:1,SupportedCarousels:1,UnsupportedCarousels:1},
            "history and preferences verified with inaccessible root and unsupported definition retained");
        Check(Refused(()=>HistoryAudit(historyInput with{History=new Dictionary<Guid,PlaybackHistoryInput>()},rulesHeader,historyRows)),
            "stale consumed playback index rejected");
        Check(Refused(()=>HistoryAudit(historyInput,rulesHeader,[HistoryRow(movie),HistoryRow(series)])),
            "missing positive playback history rejected");
        Check(Refused(()=>HistoryAudit(historyInput,rulesHeader,[HistoryRow(movie,playback),HistoryRow(series,playback)])),
            "manual-only history cannot invent playback");
        Check(Refused(()=>HistoryAudit(historyInput,rulesHeader,[HistoryRow(movie,playback with{LastPlayed=date.AddDays(1)})]))&&
            Refused(()=>HistoryAudit(historyInput,rulesHeader,[HistoryRow(movie,playback with{Count=4})]))&&
            Refused(()=>HistoryAudit(historyInput,rulesHeader,[HistoryRow(movie,playback with{MalStatus=null})])),
            "changed history date count or MAL state rejected");
        Check(Refused(()=>HistoryAudit(historyInput,rulesHeader,[HistoryRow(movie,playback,"Folder")])),
            "folder cannot impersonate native playback root");
        var otherRules=JsonSerializer.SerializeToElement(new{genreOrder=Array.Empty<string>(),genres=Array.Empty<string>(),
            genreLanguages=new Dictionary<string,string[]>(),customCarousels=Array.Empty<object>()});
        Check(Refused(()=>HistoryAudit(historyInput with{CarouselRules=otherRules},rulesHeader,historyRows)),
            "stale consumed preferences rejected");
        Check(Refused(()=>HistoryAudit(historyInput,RulesHeader(otherRules),historyRows)),
            "incorrect projected preferences rejected");
        Put("home-preferences","state",JsonSerializer.Serialize(new{Rules=otherRules,Unsupported=0}));
        Check(Refused(()=>HistoryAudit(historyInput,rulesHeader,historyRows)),
            "durable preference change invalidates old observation");
        var frameHistory=new RecommendationHistoryInput("unwatched","on_hold",false);
        Put("watch-history",movie.ToString("N"),JsonSerializer.Serialize(frameHistory));
        Put("watch-history",series.ToString("N"),"{}");
        var frames=new RecommendationProjectionInput(new Dictionary<Guid,RecommendationFrameSource>{
            {movie,new(true,101,false,frameHistory)},{series,new(false,null,true,new("watched",null,true))}},
            (key,json)=>json=="{}"?new(true,null):new(false,JsonSerializer.Deserialize<RecommendationHistoryInput>(json)));
        JsonElement FrameHeader(bool next=false)=>JsonSerializer.SerializeToElement(new{schemaVersion=1,server=a.S,profile=a.P,
            resume=new{items=Array.Empty<object>(),hidden=new[]{new{catalog_id=series.ToString("N"),next_up=next,position_ticks=100L}}}});
        JsonElement FrameRow(Guid key,bool anime,int? malId,string fallback,bool resuming,string? localState)=>JsonSerializer.SerializeToElement(new{
            id=key.ToString("N"),type="Movie",nativeType="Movie",watch_status="unwatched",
            watch=new{anime,malId,watchStatus=fallback,resuming,localState}});
        var movieFrame=FrameRow(movie,true,101,"unwatched",false,"started");
        var seriesFrame=FrameRow(series,false,null,"started",true,"watched");
        RecommendationProjectionAudit FrameAudit(RecommendationProjectionInput input,JsonElement header,IEnumerable<JsonElement> rows)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:true);
            return EngineStore.VerifyRecommendationConsumption(db,tx,a,header,rows,input,CancellationToken.None);
        }
        var frameRows=new[]{movieFrame,seriesFrame};
        Check(FrameAudit(frames,FrameHeader(),frameRows) is {Roots:2,DurableSummaries:1,LegacyFallbacks:1,Resuming:1},
            "recommendation verifies durable pause and hidden native resume, exposes legacy fallback");
        Check(Refused(()=>FrameAudit(frames,FrameHeader(true),frameRows)),"NextUp cannot impersonate actual resume");
        Check(Refused(()=>FrameAudit(frames,FrameHeader(),[FrameRow(movie,true,101,"unwatched",false,null),seriesFrame])),
            "paused MAL history must project started frame");
        Check(Refused(()=>FrameAudit(frames,FrameHeader(),[FrameRow(movie,true,102,"unwatched",false,"started"),seriesFrame])),
            "wrong recommendation MAL identity rejected");
        Check(Refused(()=>FrameAudit(frames,FrameHeader(),[movieFrame])),"missing recommendation root rejected");
        Check(Refused(()=>FrameAudit(frames,FrameHeader(),[movieFrame,FrameRow(series,false,null,"unwatched",false,"watched")])),
            "hidden actual resume must decorate native recommendation");
        var hiddenAnimeHeader=JsonSerializer.SerializeToElement(new{schemaVersion=1,server=a.S,profile=a.P,
            resume=new{items=Array.Empty<object>(),hidden=new[]{new{catalog_id=movie.ToString("N"),next_up=false,position_ticks=100L}}}});
        var visibleAnimeHeader=JsonSerializer.SerializeToElement(new{schemaVersion=1,server=a.S,profile=a.P,
            resume=new{hidden=Array.Empty<object>(),items=new[]{new{catalog_id=movie.ToString("N"),next_up=false,position_ticks=100L}}}});
        var onlyAnime=frames with{Frames=new Dictionary<Guid,RecommendationFrameSource>{{movie,frames.Frames[movie]}}};
        Check(FrameAudit(onlyAnime,hiddenAnimeHeader,[movieFrame]) is {Resuming:0}&&
            FrameAudit(onlyAnime,visibleAnimeHeader,[FrameRow(movie,true,101,"unwatched",true,"started")]) is {Resuming:1},
            "only visible actual resume decorates anime recommendation");
        Put("watch-history",movie.ToString("N"),JsonSerializer.Serialize(frameHistory with{Paused=null}));
        Check(Refused(()=>FrameAudit(frames,FrameHeader(),frameRows)),"stale recommendation summary rejected against durable history");
        var viewingHistory=new ViewingSummaryInput("watched",1,2,1,1,true,1);
        var searchHistory=new SearchWatchInput("watched",1,2,true,false,null);
        var savedViewing=new StoredViewingInput(viewingHistory,searchHistory,[new(Guid.Empty,1,1,"watched")]);
        Put("watch-history",movie.ToString("N"),JsonSerializer.Serialize(savedViewing));
        var movieInputs=new ViewingProjectionInput(new Dictionary<Guid,ViewingFactSource>{{movie,new(viewingHistory,null)}},
            new Dictionary<Guid,LocalWatchSource>{{movie,new(movie,"Movie",false,false,searchHistory,[],[])}},null,
            (root,json,scopes)=>scopes.ToDictionary(x=>x.Id,x=>JsonSerializer.Deserialize<StoredViewingInput>(json)!));
        JsonElement ViewingHeader(bool resume=false)=>JsonSerializer.SerializeToElement(new{schemaVersion=1,server=a.S,profile=a.P,
            resume=new{items=resume?new[]{new{catalog_id=movie.ToString("N"),next_up=false,position_ticks=100L}}:Array.Empty<object>(),hidden=Array.Empty<object>()}});
        JsonElement ViewingRow()
        {
            return JsonSerializer.SerializeToElement(new{id=movie.ToString("N"),nativeType="Movie",type="Movie",title="Fixture",year="2025",parent_series_id="",
                anime=false,mal_id=(int?)null,season_count=(int?)null,episode_count=(int?)null,community_rating=7.0,duration_minutes=90.0,
                favorite=false,rating=(double?)null,rating_known=true,last_played="",remaining=0,completed_count=(int?)null,cycle=(int?)null,watch_status="unwatched",
                facts=new{id=movie.ToString("N"),type="Movie",title="Fixture",year="2025",parent_series_id="",season_count=(int?)null,
                    episode_count=(int?)null,community_rating=7.0,duration_minutes=90.0,favorite=false,rating=(double?)null,rating_known=true,last_played="",
                    remaining=(int?)null,completed_count=1,cycle=1,watch_status="watched"},
                localWatch=new{id=movie.ToString("N"),type="Movie",watchStatus="watched",count=1,round=2,positionTicks=0L,malPending=false,malStatus=(string?)null,nextItem=(string?)null,nextPosition=0L,rootId=movie.ToString("N")}});
        }
        JsonElement AlterViewing(string group,string key,object? value)
        {
            var node=System.Text.Json.Nodes.JsonNode.Parse(ViewingRow().GetRawText())!.AsObject();
            node[group]!.AsObject()[key]=JsonSerializer.SerializeToNode(value);return JsonSerializer.SerializeToElement(node);
        }
        ViewingProjectionAudit ViewingAudit(ViewingProjectionInput input,JsonElement row,bool resume=false,int linked=0)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:true);
            return EngineStore.VerifyViewingConsumption(db,tx,a,ViewingHeader(resume),[row],input,linked,CancellationToken.None);
        }
        Check(ViewingAudit(movieInputs,ViewingRow()) is {Rows:1,WithViewingHistory:1,WithSearchHistory:1},"viewing facts and local watch match durable completed movie");
        Check(Refused(()=>ViewingAudit(movieInputs,AlterViewing("facts","completed_count",2)))&&
            Refused(()=>ViewingAudit(movieInputs,AlterViewing("facts","cycle",2)))&&
            Refused(()=>ViewingAudit(movieInputs,AlterViewing("facts","remaining",0))),"incorrect completion cycle or movie remainder rejected");
        Check(Refused(()=>ViewingAudit(movieInputs,AlterViewing("localWatch","watchStatus","unwatched")))&&
            Refused(()=>ViewingAudit(movieInputs,AlterViewing("localWatch","round",0))),"local watch state and round must match history");
        Check(ViewingAudit(movieInputs,ViewingRow(),true) is {ResumeOverrides:0},"resume cannot replace a recorded local round");
        Check(Refused(()=>ViewingAudit(movieInputs with{Facts=new Dictionary<Guid,ViewingFactSource>{{movie,new(null,null)}}},ViewingRow())),
            "stale consumed viewing summary rejected");
        Check(Refused(()=>ViewingAudit(movieInputs,AlterViewing("facts","rating_known",false))),"native facts rating knowledge preserved");
        var archiveMap=new ViewingMalArchiveInput(account,true,new Dictionary<int,int>{{entryId,7}},
            new Dictionary<int,MalViewingProgress>{{entryId,new(2,3,true,"watching")}});
        Check(ViewingAudit(movieInputs with{Archive=archiveMap},ViewingRow(),linked:account) is {Rows:1,HistoricalArchive:false},
            "exact linked MAL progress and score maps verified");
        Check(Refused(()=>ViewingAudit(movieInputs with{Archive=archiveMap with{Scores=new Dictionary<int,int>{{entryId,0}}}},ViewingRow(),linked:account))&&
            Refused(()=>ViewingAudit(movieInputs with{Archive=archiveMap with{Progress=new Dictionary<int,MalViewingProgress>{{entryId,new(1,3,true,"watching")}}}},ViewingRow(),linked:account)),
            "stale MAL score and completion progress rejected");
        Check(ViewingAudit(movieInputs with{Archive=archiveMap},ViewingRow()) is {HistoricalArchive:true},"historical archive explicitly unresolved");
        // A linked archive is independently verified above; exercise the
        // actual precedence rules with and without a durable local round.
        Put("watch-history",movie.ToString("N"),JsonSerializer.Serialize(new StoredViewingInput(null,null,[])));
        JsonElement AnimeViewingRow(int? malId,int? score,string watchState,int count,bool pending=false)
        {
            var node=System.Text.Json.Nodes.JsonNode.Parse(ViewingRow().GetRawText())!.AsObject();
            node["anime"]=true;node["mal_id"]=JsonSerializer.SerializeToNode(malId);
            var f=node["facts"]!.AsObject();f["rating"]=JsonSerializer.SerializeToNode(score is >0?score:null);f["rating_known"]=score.HasValue;
            f["completed_count"]=0;f["cycle"]=null;f["watch_status"]="unwatched";
            var w=node["localWatch"]!.AsObject();w["watchStatus"]=watchState;w["count"]=count;w["round"]=0;w["malPending"]=pending;
            return JsonSerializer.SerializeToElement(node);
        }
        var remote=archiveMap.Progress[entryId];
        var animeInput=movieInputs with{
            Facts=new Dictionary<Guid,ViewingFactSource>{{movie,new(null,7)}},
            Local=new Dictionary<Guid,LocalWatchSource>{{movie,new(movie,"Movie",true,false,null,[new(movie,"Movie",entryId)],[new(movie,remote,null)])}},
            Archive=archiveMap};
        var animeView=AnimeViewingRow(entryId,7,"started",2);
        Check(ViewingAudit(animeInput,animeView,linked:account) is {Rows:1,MalMappings:1,MalComparisons:1,UnknownComparisons:1},
            "MAL rewatch count floor and started fallback, no fabricated local activity");
        Check(Refused(()=>ViewingAudit(animeInput,AnimeViewingRow(entryId,7,"watched",2),linked:account))&&
            Refused(()=>ViewingAudit(animeInput,AnimeViewingRow(entryId,7,"started",1),linked:account)),
            "MAL rewatch fallback cannot invent completion or discard count");
        Check(Refused(()=>ViewingAudit(animeInput with{Local=new Dictionary<Guid,LocalWatchSource>{{movie,animeInput.Local[movie] with
            {Comparisons=[new(movie,remote,true)]}}}},animeView,linked:account)),"MAL unknown comparison cannot become true");
        // A valid MAL entry with no score field isn't a confirmed unrated entry.
        Put(domain,"101",rawEntry.Replace("\"score\":7,",""));
        var unknownScore=animeInput with{Archive=archiveMap with{Scores=new Dictionary<int,int>()},
            Facts=new Dictionary<Guid,ViewingFactSource>{{movie,new(null,null)}}};
        Check(ViewingAudit(unknownScore,AnimeViewingRow(entryId,null,"started",2),linked:account) is {Rows:1}&&
            Refused(()=>ViewingAudit(unknownScore,AnimeViewingRow(entryId,0,"started",2),linked:account)),
            "missing MAL score remains unknown, not zero");
        Put(domain,"101",rawEntry);
        const int notInList=404;
        var emptyMal=animeInput with{Facts=new Dictionary<Guid,ViewingFactSource>{{movie,new(null,0)}},
            Local=new Dictionary<Guid,LocalWatchSource>{{movie,new(movie,"Movie",true,false,null,[new(movie,"Movie",notInList)],
                [new(movie,new(0,null,false,"not_in_list"),null)])}}};
        Check(ViewingAudit(emptyMal,AnimeViewingRow(notInList,0,"unwatched",0),linked:account) is {UnknownComparisons:1}&&
            Refused(()=>ViewingAudit(emptyMal,AnimeViewingRow(notInList,null,"unwatched",0),linked:account)),
            "complete MAL archive proves absent list entry, known zero score");
        Check(ViewingAudit(emptyMal,AnimeViewingRow(notInList,0,"started",0),true,account) is {ResumeOverrides:1}&&
            Refused(()=>ViewingAudit(emptyMal,AnimeViewingRow(notInList,0,"unwatched",0),true,account)),
            "real resume overrides native fallback only without local round");
        var seasonId=Guid.NewGuid();
        var seriesHistory=new ViewingSummaryInput("started",3,4,2,6,true,4);
        var seasonHistory=new ViewingSummaryInput("started",1,4,1,3,true,2);
        var seriesSearch=new SearchWatchInput("started",3,4,true,false,null);
        var seasonSearch=new SearchWatchInput("started",1,4,true,false,null);
        var storedSeries=new Dictionary<Guid,StoredViewingInput>{
            {series,new(seriesHistory,seriesSearch,[])},{seasonId,new(seasonHistory,seasonSearch,[])}};
        Put("watch-history",series.ToString("N"),JsonSerializer.Serialize(storedSeries));
        var seriesInput=new ViewingProjectionInput(new Dictionary<Guid,ViewingFactSource>{{series,new(seriesHistory,null)},{seasonId,new(seasonHistory,null)}},
            new Dictionary<Guid,LocalWatchSource>{{series,new(series,"Series",false,false,seriesSearch,[],[])},
                {seasonId,new(series,"Season",false,false,seasonSearch,[],[])}},null,
            (root,json,scopes)=>JsonSerializer.Deserialize<Dictionary<Guid,StoredViewingInput>>(json)!);
        JsonElement TvRow(Guid key,string type,ViewingSummaryInput viewing,SearchWatchInput search,int? nativeEpisodes,int remaining)
        {
            var node=System.Text.Json.Nodes.JsonNode.Parse(ViewingRow().GetRawText())!.AsObject();
            node["id"]=key.ToString("N");node["type"]=type;node["nativeType"]=type;
            node["parent_series_id"]=type=="Season"?series.ToString("N"):"";node["episode_count"]=JsonSerializer.SerializeToNode(nativeEpisodes);
            var f=node["facts"]!.AsObject();f["id"]=key.ToString("N");f["type"]=type;f["parent_series_id"]=node["parent_series_id"]!.DeepClone();
            f["watch_status"]=viewing.State;f["episode_count"]=nativeEpisodes??viewing.Total;f["remaining"]=remaining;
            f["completed_count"]=viewing.Count;f["cycle"]=viewing.Cycle;
            var w=node["localWatch"]!.AsObject();w["id"]=key.ToString("N");w["type"]=type;w["watchStatus"]=search.State;
            w["count"]=search.Count;w["round"]=search.Round;w["rootId"]=series.ToString("N");
            return JsonSerializer.SerializeToElement(node);
        }
        var seriesRow=TvRow(series,"Series",seriesHistory,seriesSearch,8,4);
        var seasonRow=TvRow(seasonId,"Season",seasonHistory,seasonSearch,null,2);
        ViewingProjectionAudit TvAudit(JsonElement[] rows,ViewingProjectionInput input)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:true);
            return EngineStore.VerifyViewingConsumption(db,tx,a,ViewingHeader(),rows,input,0,CancellationToken.None);
        }
        Check(TvAudit([seriesRow,seasonRow],seriesInput) is {Rows:2,WithViewingHistory:2,WithSearchHistory:2},
            "series and season preserve independent counts, cycles and remainder, native total precedence");
        Check(Refused(()=>TvAudit([seriesRow,TvRow(seasonId,"Season",seasonHistory,seasonSearch,null,4)],seriesInput))&&
            Refused(()=>TvAudit([seriesRow],seriesInput)),"wrong season remainder or missing season refused");
        // A receipt can predate projection audits. It remains readable for
        // diagnostics but cannot satisfy aggregate coverage.
        var cov=new ProjectionConsumptionCoverage(new(0,0,0,0,0,0,0),new(0,0,0),new(0,0,0,0));
        var emptyConsumption=new PrivateConsumptionAudit(0,0,0,false,null,
            new(0,0,0,1,0,0),new(0,0,0,0,0,0,0),new(0,0,0,0,0),new(0,0,0,0,0,0,0,0,false));
        var completeA=Compose(a) with{Projection=cov,Consumption=emptyConsumption};
        var completeB=Compose(b) with{Projection=cov,Consumption=emptyConsumption};
        // Restore a matching head for the isolated coverage fixture.
        Sql($"UPDATE profiles SET revision='{rev}' WHERE profile='{a.P}';");
        Write(completeA);Write(completeB);
        Check(store.ReadMatchingPreparationReceipt(a)?.Projection==cov,"projection consumption durable and revision bound");
        Check(Refused(()=>Write(completeA with{Projection=cov with{Language=new(1,0,1)}}))&&
            Refused(()=>Write(completeA with{Projection=cov with{Nfo=new(0,1,0,1)}})),"inconsistent projection counts rejected");
        void Shape(PreparationSourceReceipt r)
        {
            using var db=Open();using var tx=db.BeginTransaction(deferred:true);
            EngineStore.VerifyPreparationProjectionShape(db,tx,r,CancellationToken.None);
        }
        Shape(completeA);
        var emptyResume=JsonSerializer.SerializeToElement(new{items=Array.Empty<object>(),hidden=Array.Empty<object>()});
        var resumeHeader=JsonSerializer.SerializeToElement(new{server=a.S,profile=a.P,resume=emptyResume});
        var resumeAudit=EngineStore.VerifyResumeOutput(a,emptyResume,resumeHeader,new Dictionary<Guid,string>(),CancellationToken.None);
        Sql($"UPDATE profiles SET header_json='{resumeHeader.GetRawText()}' WHERE profile='{a.P}';");
        var resumeReceipt=completeA with{Projection=cov with{ResumeOutput=resumeAudit}};
        Write(resumeReceipt);Shape(resumeReceipt);
        Check(store.ReadMatchingPreparationReceipt(a)?.Projection?.ResumeOutput==resumeAudit,"resume output audit bound to durable receipt");
        Check(Refused(()=>Shape(resumeReceipt with{Projection=cov with{ResumeOutput=resumeAudit with{Fingerprint=hash}}})),
            "stored resume header must match durable fingerprint");
        Sql($"UPDATE profiles SET header_json='{{}}' WHERE profile='{a.P}';");
        Check(Refused(()=>Shape(resumeReceipt)),"missing stored resume output rejected");
        Write(completeA);
        Check(Refused(()=>Shape(completeA with{Rows=1,Projection=new(new(1,1,0,0,1,1,0),new(1,0,1),new(0,0,0,0))})),
            "producer counters cannot fabricate stored projection rows");
        var expected=new Dictionary<Guid,string>{{a.Profile,rev},{b.Profile,rev}};
        var family=new SharedFamilyStageSummary(0,0,0,0,2,0,0,0);
        var external=new SharedExternalSummary(0,0,0,0,0,0,0,0);
        var metadata=new SharedNativeMetadataAudit(0,hash);
        var watchers=new NfoWatcherCoverage(true,0,0,0,0,0,0,0);
        var dependencies=new[]{new PrivateDependencyStageSummary(a.Profile,0,0,0,0,0,hash),new PrivateDependencyStageSummary(b.Profile,0,0,0,0,0,hash)};
        PreparationCoverageSummary Summary(PreparationSourceReceipt[] receipts,SharedFamilyStageSummary? f=null,PrivateDependencyStageSummary[]? deps=null)
            =>EngineStore.SummarizePreparationCoverage(a.Server,expected,receipts,f??family,external,metadata,watchers,deps??dependencies);
        var all=Summary([completeA,completeB]);
        Check(all.CrossChecked&&all.SourceDigests==22&&all.ProjectionProfiles==2&&all.PrivateProfiles==2&&
            all.Blockers.Contains("authoritative-publication-not-integrated")&&all.Blockers.Contains("resume-output-consumption"),
            "all profile coverage checked without promoting incomplete authority");
        Check(!Summary([completeA,completeA]).CrossChecked&&Summary([completeA,completeA]).Blockers.Contains("profile-receipt-coverage")&&
            !Summary([completeA,completeB with{Revision=hash}]).CrossChecked,"duplicate profile or mismatched revision refused");
        Check(!Summary([completeA,completeB with{Projection=null}]).CrossChecked&&
            Summary([completeA,completeB with{Consumption=null}]).Blockers.Contains("private-consumption"),"older incomplete receipts cannot satisfy coverage");
        Check(!Summary([completeA,completeB],family with{ProjectedNativeRows=1}).CrossChecked&&
            !Summary([completeA,completeB],deps:[dependencies[0],dependencies[0]]).CrossChecked,"cross-profile rows and dependency identities checked");
        var unresolved=Summary([completeA,completeB with{Consumption=emptyConsumption with{HistoryPreferences=new(0,0,0,1,0,1)}}],
            deps:[dependencies[0] with{Unresolved=1},dependencies[1]]);
        Check(unresolved.Blockers.Contains("unsupported-carousel-definitions")&&unresolved.Blockers.Contains("unresolved-private-dependencies"),
            "unresolved inputs explicitly preserved as blockers");
        Check(Scalar("SELECT count(*) FROM united_source_checkpoint")==0,"coverage does not create authoritative checkpoints");
        // Pending output is independently recalculated; an absent remote entry
        // in a complete archive is distinct from an unavailable comparison.
        var pendingMid=12345;
        var pendingLocal=new ViewingSummaryInput("watched",1,1,1,1,true,1);
        var pendingStored=new Dictionary<Guid,StoredViewingInput>{{movie,new(pendingLocal,null,[new(Guid.Empty,1,1,"watched")])}};
        var pendingAuthorized=new Dictionary<Guid,LocalWatchSource>{{movie,new(movie,"Movie",true,false,null,[new(movie,"Movie",pendingMid)],[])}};
        var pendingCandidate=new PendingCandidateInput(movie,movie,"Movie","Test",pendingMid,false);
        var pendingArchive=new ViewingMalArchiveInput(42,true,new Dictionary<int,int>(),new Dictionary<int,MalViewingProgress>());
        JsonElement PendingHeader(object[] items,int unknown,bool connected=true)=>JsonSerializer.SerializeToElement(new{server=a.S,profile=a.P,pendingMal=new{items,count=items.Length,unknown,connected}});
        object PendingRow(string[] reasons)=>new{id=movie,scopeId=movie,type="Movie",title="Test",malId=pendingMid,
            local=new{state="watched",count=1,round=1,watched=1,total=1,localActivity=true,cycle=1},
            remote=new{count=0,episodes=(int?)null,rewatching=false,status="not_in_list"},reasons};
        var pendingInput=new PendingProjectionInput([pendingCandidate],new Dictionary<Guid,int>());
        var expectedReasons=new[]{"Brak wpisu w MAL","Ukończono oglądanie","Status ukończenia"};
        PendingOutputAudit PendingAudit(JsonElement header,PendingProjectionInput input,ViewingMalArchiveInput? remote= null,int linked=42)
            =>EngineStore.VerifyPendingOutput(a,linked,header,input,pendingAuthorized,pendingStored,remote,CancellationToken.None);
        Check(PendingAudit(PendingHeader([PendingRow(expectedReasons)],0),pendingInput,pendingArchive) is {Items:1,Unknown:0,Connected:true},
            "pending MAL independently verifies positive report and reasons");
        Check(Refused(()=>PendingAudit(PendingHeader([PendingRow(["Status ukończenia"])],0),pendingInput,pendingArchive)),
            "pending MAL rejects altered reason list");
        Check(Refused(()=>PendingAudit(PendingHeader([],0),pendingInput,pendingArchive)),"pending MAL rejects missing discrepancy");
        var unknownInput=pendingInput with{UnknownByRoot=new Dictionary<Guid,int>{{movie,1}}};
        Check(PendingAudit(PendingHeader([],1),unknownInput) is {Items:0,Unknown:1},"unavailable archive remains unknown");
        Check(Refused(()=>PendingAudit(PendingHeader([],0),pendingInput)),"pending MAL rejects unknown converted to zero");
        Check(PendingAudit(PendingHeader([],0,false),new([],new Dictionary<Guid,int>()),linked:0) is {Connected:false,Items:0,Unknown:0},"disconnected profile has positively empty pending report");
        Check(Refused(()=>PendingAudit(PendingHeader([],0,false),pendingInput,linked:0)),"disconnected profile cannot carry foreign candidates");
        var coverageInput=pendingInput with{HistoryCandidates=[movie]};
        PendingCandidateAudit CandidateAudit(PendingProjectionInput input,IReadOnlyCollection<Guid> stored,int linked=42,
            IReadOnlyDictionary<Guid,LocalWatchSource>? authorized=null)
            =>EngineStore.VerifyPendingCandidateCoverage(linked,input,stored,authorized??pendingAuthorized,CancellationToken.None);
        Check(CandidateAudit(coverageInput,[movie]) is {HistoryCandidates:1,Eligible:1,Excluded:0},"complete pending candidate coverage");
        Check(Refused(()=>CandidateAudit(coverageInput with{HistoryCandidates=[]},[movie])),"omitted durable history candidate refused");
        Check(Refused(()=>CandidateAudit(coverageInput with{Candidates=[]},[movie])),"omitted eligible MAL candidate refused");
        Check(Refused(()=>CandidateAudit(coverageInput with{HistoryCandidates=[movie,movie]},[movie])),"duplicate raw history candidate refused");
        Check(Refused(()=>CandidateAudit(coverageInput with{Candidates=[pendingCandidate with{MalId=999}]},[movie])),"changed MAL mapping refused");
        var inaccessible=Guid.NewGuid();
        Check(CandidateAudit(coverageInput with{HistoryCandidates=[movie,inaccessible]},[movie,inaccessible]) is {HistoryCandidates:2,Eligible:1,Excluded:1},"inaccessible history positively excluded");
        Check(CandidateAudit(new([],new Dictionary<Guid,int>(),[]),[],linked:0) is {Eligible:0,HistoryCandidates:0},"disconnected profile has complete empty candidate traversal");
        Check(Refused(()=>CandidateAudit(coverageInput,[movie],linked:0)),"disconnected profile cannot claim raw candidates");
        var seasonCandidate=new PendingCandidateInput(seasonId,series,"Season","Season",pendingMid,true);
        var parentMappings=new[]{new ViewingMalMapping(seasonId,"Season",pendingMid),new ViewingMalMapping(Guid.NewGuid(),"Season",pendingMid)};
        var seasonAuthorized=new Dictionary<Guid,LocalWatchSource>{
            {series,new(series,"Series",true,false,null,parentMappings,[])},
            {seasonId,new(series,"Season",true,false,null,[new(seasonId,"Season",pendingMid)],[])}};
        var seasonPending=new PendingProjectionInput([seasonCandidate],new Dictionary<Guid,int>{{series,1}},[series,seasonId]);
        Check(CandidateAudit(seasonPending,[series,seasonId],authorized:seasonAuthorized) is {Eligible:1,Excluded:1},"ambiguous season verified against sibling mappings");
        Check(Refused(()=>CandidateAudit(seasonPending with{Candidates=[seasonCandidate with{Ambiguous=false}]},[series,seasonId],authorized:seasonAuthorized)),
            "false unique season mapping rejected");
        // Final replay binds the fresh report, account, history candidates,
        // mappings and per-root unknown distribution to the durable audit.
        var finalHeader=JsonSerializer.SerializeToElement(new{server=a.S,profile=a.P,malAccount=42,
            pendingMal=PendingHeader([PendingRow(expectedReasons)],0).GetProperty("pendingMal")});
        var initialAudit=PendingAudit(finalHeader,coverageInput,pendingArchive) with{Coverage=CandidateAudit(coverageInput,[movie])};
        var replay=EngineStore.CapturePendingReplay(a,42,coverageInput,finalHeader.GetProperty("pendingMal"),CancellationToken.None);
        void VerifyPendingReplay(PendingMalReplay value,JsonElement? header=null,PendingOutputAudit? audit=null)
            =>EngineStore.VerifyRepeatedPendingProjection(a,audit??initialAudit,value,header??finalHeader,CancellationToken.None);
        VerifyPendingReplay(replay);
        Check(Refused(()=>VerifyPendingReplay(replay with{Scope=new(a.Server,Guid.NewGuid())})),"pending replay rejects other profile");
        Check(Refused(()=>VerifyPendingReplay(replay with{Account=43})),"pending replay rejects relink");
        Check(Refused(()=>VerifyPendingReplay(replay with{HistoryCandidates=[movie,inaccessible]})),"raw pending history substitution refused");
        Check(Refused(()=>VerifyPendingReplay(replay with{Candidates=[pendingCandidate with{MalId=999}]})),"raw pending mapping substitution refused");
        var replayArchive=new MalArchiveConsumed(a.Profile,42,1,hash);
        var durableReplayArchive=new MalArchiveObservation(a,42,1,rev,replayArchive);
        void VerifyPendingSources(PendingMalReplay value,MalArchiveObservation source,IReadOnlyCollection<Guid> ids)
            =>EngineStore.VerifyPendingReplaySources(a,value,source,ids,CancellationToken.None);
        VerifyPendingSources(replay with{Archive=replayArchive},durableReplayArchive,[movie]);
        Check(Refused(()=>VerifyPendingSources(replay,durableReplayArchive,[movie])),"pending replay requires actually consumed archive");
        Check(Refused(()=>VerifyPendingSources(replay with{Archive=replayArchive with{Fingerprint=rev}},durableReplayArchive,[movie])),
            "pending replay rejects stale archive even when report matches");
        Check(Refused(()=>VerifyPendingSources(replay with{Archive=replayArchive},durableReplayArchive,[inaccessible])),
            "pending replay rejects same-count durable history substitution");
        Check(Refused(()=>VerifyPendingSources(replay with{Archive=replayArchive with{Profile=b.Profile}},durableReplayArchive,[movie])),
            "pending replay refuses another profile archive");
        Check(Refused(()=>VerifyPendingReplay(replay with{Output=PendingHeader([],0).GetProperty("pendingMal")})),"pending replay rejects substituted report");
        Check(Refused(()=>VerifyPendingReplay(replay,audit:initialAudit with{UnknownFingerprint=null})),"old pending receipt cannot prove final replay");
        Check(Refused(()=>VerifyPendingReplay(EngineStore.CapturePendingReplay(a,42,coverageInput with{HistoryCandidates=[movie,inaccessible]},
            replay.Output,CancellationToken.None))),"pending replay rejects changed excluded history");
        Check(Refused(()=>VerifyPendingReplay(EngineStore.CapturePendingReplay(a,42,coverageInput with{Candidates=[pendingCandidate with{MalId=999}]},
            replay.Output,CancellationToken.None))),"pending replay rejects changed mapping");
        var unknownHeader=JsonSerializer.SerializeToElement(new{server=a.S,profile=a.P,malAccount=42,pendingMal=PendingHeader([],1).GetProperty("pendingMal")});
        var unknownCoverage=unknownInput with{HistoryCandidates=[movie]};
        var initialUnknown=PendingAudit(unknownHeader,unknownCoverage) with{Coverage=CandidateAudit(unknownCoverage,[movie])};
        var replayUnknown=EngineStore.CapturePendingReplay(a,42,unknownCoverage,unknownHeader.GetProperty("pendingMal"),CancellationToken.None);
        VerifyPendingReplay(replayUnknown,unknownHeader,initialUnknown);
        Check(replayUnknown.UnknownByRoot.GetValueOrDefault(movie)==1,"actual pending unknown distribution retained for writer");
        Check(Refused(()=>VerifyPendingReplay(replayUnknown with{UnknownByRoot=new Dictionary<Guid,int>{{inaccessible,1}}},unknownHeader,initialUnknown)),
            "raw unknown root substitution refused even with same total and audit");
        Check(Refused(()=>VerifyPendingReplay(EngineStore.CapturePendingReplay(a,42,unknownCoverage with{UnknownByRoot=new Dictionary<Guid,int>{{inaccessible,1}}},
            replayUnknown.Output,CancellationToken.None),unknownHeader,initialUnknown)),"pending replay rejects changed unknown root with identical total");
        var disconnectedHeader=JsonSerializer.SerializeToElement(new{server=a.S,profile=a.P,malAccount=0,pendingMal=PendingHeader([],0,false).GetProperty("pendingMal")});
        var disconnectedInput=new PendingProjectionInput([],new Dictionary<Guid,int>(),[]);
        var disconnectedAudit=PendingAudit(disconnectedHeader,disconnectedInput,linked:0) with{Coverage=CandidateAudit(disconnectedInput,[],linked:0)};
        VerifyPendingReplay(EngineStore.CapturePendingReplay(a,0,disconnectedInput,disconnectedHeader.GetProperty("pendingMal"),CancellationToken.None),disconnectedHeader,disconnectedAudit);
        Check(Refused(()=>EngineStore.CapturePendingReplay(a,0,coverageInput,replay.Output,CancellationToken.None)),"disconnected pending replay cannot carry candidates");
        var resumeTime=DateTimeOffset.UnixEpoch.AddDays(1);
        var earlierEpisode=Guid.NewGuid();var missingEpisode=Guid.NewGuid();
        var nativeEpisode=new ResumeNativeIdentity(episode,series,"Episode",1,2);
        var earlierNative=new ResumeNativeIdentity(earlierEpisode,series,"Episode",1,1);
        var nativeMovie=new ResumeNativeIdentity(movie,movie,"Movie",0,0);
        var storedResume=new Dictionary<Guid,StoredResumeTitle>{
            {series,new(resumeTime,[new(earlierEpisode,"unwatched",0,null),new(episode,"started",250,resumeTime),new(missingEpisode,"started",900,resumeTime)])},
            {movie,new(null,[new(movie,"watched",0,null)])}};
        var historyProof=new ResumeHistoryProof([new(series,episode,250,resumeTime)],
            [new(series,earlierEpisode,earlierNative),new(series,episode,nativeEpisode),new(series,missingEpisode,null)],
            [new(movie,nativeMovie,true),new(episode,nativeEpisode,false)],(_,_)=>throw new NotSupportedException());
        ResumeHistoryAudit HistoryResumeAudit(ResumeHistoryProof proof,IReadOnlyDictionary<Guid,StoredResumeTitle>? titles=null)
            =>EngineStore.VerifyResumeHistory(a,proof,titles??storedResume,CancellationToken.None);
        Check(HistoryResumeAudit(historyProof) is {HistoryRecords:2,Candidates:1,Lookups:3,WatchedDecisions:2},"resume independently selects started episode with actual position");
        Check(Refused(()=>HistoryResumeAudit(historyProof with{Candidates=[]})),"omitted resume root refused");
        Check(Refused(()=>HistoryResumeAudit(historyProof with{Candidates=[new(series,earlierEpisode,0,resumeTime)]})),"incorrect next episode refused");
        Check(Refused(()=>HistoryResumeAudit(historyProof with{Candidates=[new(series,episode,251,resumeTime)]})),"altered resume position refused");
        Check(Refused(()=>HistoryResumeAudit(historyProof with{Lookups=historyProof.Lookups.Take(2).ToArray()})),"unresolved native lookup cannot be omitted");
        Check(Refused(()=>HistoryResumeAudit(historyProof with{Watched=[new(movie,nativeMovie,false),new(episode,nativeEpisode,false)]})),"false watched decision refused");
        Check(Refused(()=>HistoryResumeAudit(historyProof with{Watched=[new(movie,nativeMovie,true),new(episode,nativeEpisode,true)]})),"false watched exclusion refused");
        Check(HistoryResumeAudit(historyProof with{Watched=[..historyProof.Watched,new(Guid.NewGuid(),null,false)]}).WatchedDecisions==3,"missing native item remains explicitly unresolved");
        Check(Refused(()=>HistoryResumeAudit(historyProof with{Lookups=[..historyProof.Lookups,new(series,episode,nativeEpisode)]})),"duplicate native lookup refused");
        Check(Refused(()=>HistoryResumeAudit(historyProof with{Watched=[..historyProof.Watched,new(Guid.NewGuid(),null,true)]})),"missing native item cannot prove watched");
        Console.WriteLine("All C# preparation source receipt tests passed.");
    }
}
