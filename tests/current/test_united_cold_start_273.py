from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=ROOT/'Services'
class ColdStart273(unittest.TestCase):
 def test_no_disk_authorization_grant(self):
  store=(S/'UnitedCatalogStore.cs').read_text();proof=(S/'MisioFlixUnitedProof.cs').read_text();service=(S/'MisioFlixUnitedCatalog.cs').read_text()
  self.assertIn('verifyUnchanged is not null&&recoverColdProof is not null',store)
  self.assertIn('await recoverColdProof(evidence,cancel)',store)
  self.assertIn('if(liveProof is not null)',store)
  self.assertIn('recoverColdProof:fullCheck?null:',service)
  for term in ('UnitedColdPolicyAsync(origin,auth,scope.Profile,cancel)','UnitedColdStamp(uid,observed)!=evidence.Stamp','ValidColdPage(x.Key,x.Value,scope.Profile)','VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,external,cancel,coldPages:evidence.FullPages)','VerifyUnitedColdCollectionsAsync(origin,auth,uid,evidence,cancel)','AuthenticatedUserAsync(caller,cancel)'):
   self.assertIn(term,proof)
 def test_revision_and_scope_bound_private_evidence(self):
  disk=(S/'UnitedCatalogDisk.cs').read_text();store=(S/'UnitedCatalogStore.cs').read_text();src=(S/'UnitedSourceDatabase.cs').read_text()
  self.assertIn('profile_validation',disk)
  self.assertIn('profile=$p1 AND revision=$p2',disk)
  self.assertIn('evidence_hash',disk)
  self.assertIn('PutColdEvidence(db,tx,server,profile,snapshot)',disk)
  self.assertIn('FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE',disk)
  self.assertIn('internal string? ColdEvidence',store)
  self.assertIn("domain IN ('watch-history','watchlist')",src)
 def test_first_device_parallel_check_and_warm_path_preserved(self):
  proof=(S/'MisioFlixUnitedProof.cs').read_text();service=(S/'MisioFlixUnitedCatalog.cs').read_text()
  self.assertIn('firstLoad:revision is null',service)
  self.assertIn('parallelPages:true',proof)
  self.assertIn('previous.Pages.ToArray().Chunk(3)',proof)
  self.assertIn('var verified=await VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,previous.External,cancel,parallelPages:true)',proof)
 def test_disk_avoids_repeat_canonicalization(self):
  disk=(S/'UnitedCatalogDisk.cs').read_text();delta=(S/'UnitedCatalogDiskDelta.cs').read_text();store=(S/'UnitedCatalogStore.cs').read_text()
  self.assertIn('JoinRow(string shared,JsonObject row)',disk)
  self.assertIn('private static JsonObject RestoreRelations',delta)
  self.assertIn('Digest(reconstructed)==rowHash',disk)
  self.assertIn('materialize?Canonical(row):row.GetRawText()',store)
 def test_new_device_startup_is_access_only_and_deferred(self):
  startup=(S/'MisioFlixUnitedStartup.cs').read_text();store=(S/'UnitedCatalogStore.cs').read_text();home=(ROOT/'Web/home.js').read_text()
  self.assertIn('if(!policy.Value.Unrestricted',startup)
  self.assertIn('ReadUnitedStartupIdsAsync(origin,auth,uid,references,cancel)',startup)
  self.assertIn('!allowed||!DiskHeadMatches(scope,snapshot.Revision)||!stillCurrent()',store)
  self.assertIn('ReconciliationPending=true',store)
  self.assertIn('state.reconciliationPending&&state.store.ready()&&!state.dirty&&!force&&!verifyAccess&&!fullCheck',home)
 def test_cold_metadata_diff_uses_scoped_patch(self):
  proof=(S/'MisioFlixUnitedProof.cs').read_text();store=(S/'UnitedCatalogStore.cs').read_text()
  self.assertIn('old.Other!=current.Other',proof)
  self.assertIn('old.Full!=current.Full',proof)
  self.assertIn('TryUnitedMetadataPatchAsync(caller,origin,auth,uid,scope,input,previous,baseline',proof)
  self.assertIn('patchColdRows(cold,new(previous.Entries,previous.HeaderJson),cancel)',store)
  self.assertIn('ColdEvidence=Encoding.UTF8.GetByteCount(sealedEvidence)',proof)
if __name__=='__main__':unittest.main()
