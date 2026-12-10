from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix/Services'
class Startup274(unittest.TestCase):
 def test_no_expensive_count_projection_for_unrestricted_start(self):
  source=(ROOT/'MisioFlixUnitedStartup.cs').read_text()
  self.assertIn('if(!policy.Value.Unrestricted',source)
  self.assertIn('Fields=ParentId&EnableUserData=false&EnableImages=false&EnableTotalRecordCount=false',source)
  self.assertNotIn('Fields=ParentId,ChildCount,RecursiveItemCount',source)
  self.assertIn('ReadCollectionMembershipAsync(origin,auth,uid,oldBadges.Keys,cancel,memberships)',source)
 def test_bounded_batches_still_require_all_authorized_ids(self):
  source=(ROOT/'MisioFlixUnitedStartup.cs').read_text()
  for term in ('requested.Chunk(192).Chunk(3)','batch.Chunk(128)','batch.Length>128','RequestUriTooLong','remaining.Remove(id)','remaining.Count==0?rows:null','if(result is null)return null','parent:lib'):
   self.assertIn(term,source)
 def test_initial_policy_is_request_local_and_final_policy_is_live(self):
  service=(ROOT/'MisioFlixUnitedCatalog.cs').read_text();startup=(ROOT/'MisioFlixUnitedStartup.cs').read_text();auth=(ROOT/'MisioFlixCatalogService.cs').read_text()
  self.assertIn('startup&&revision is null&&!fresh&&!fullCheck?me=>startupUser=me.Clone():null',service)
  self.assertIn('captureUser?.Invoke(me.RootElement)',auth)
  self.assertIn('var finalPolicy=await UnitedStartupPolicyAsync(origin,auth,scope.Profile,cancel)',startup)
  self.assertIn('finalPolicy==policy&&_mal.LinkedMalAccountId(uid)==linked',startup)
  self.assertIn('caller.Headers.Authorization.ToString()==auth',startup)
 def test_audio_generation_is_not_an_acl_change(self):
  startup=(ROOT/'MisioFlixUnitedStartup.cs').read_text()
  for term in ('oldRevision.EndsWith(oldSuffix,StringComparison.Ordinal)','liveRevision.EndsWith(liveSuffix,StringComparison.Ordinal)','oldRevision[..^oldSuffix.Length]!=liveRevision[..^liveSuffix.Length]','(savedView with {catalogRevision=currentView.catalogRevision})==currentView','sortedOld.Length!=sortedLive.Length'):
   self.assertIn(term,startup)
 def test_disk_diagnostics_are_fixed_labels_and_keep_integrity_checks(self):
  disk=(ROOT/'UnitedCatalogDisk.cs').read_text();store=(ROOT/'UnitedCatalogStore.cs').read_text();diagnostics=(ROOT/'MisioFlixDiagnostics.cs').read_text()
  for metric in ('unitedDiskMissingFile','unitedDiskMissingProfile','unitedDiskHeaderFailed','unitedDiskRowsFailed','unitedDiskValidationFailed','unitedDiskRevisionMismatch','unitedDiskReadOk'):
   self.assertIn('"'+metric+'"',disk);self.assertIn('"'+metric+'"',diagnostics)
  for metric in ('unitedStartupDenied','unitedStartupHeadChanged','unitedStartupRamHit','unitedStartupNoSnapshot','unitedSaveFailed'):
   self.assertIn('"'+metric+'"',store);self.assertIn('"'+metric+'"',diagnostics)
  for guard in ('Digest(reconstructed)==rowHash','rebuilt.Revision!=revision','rows.Count==count'):
   self.assertIn(guard,disk)
  self.assertIn('!allowed||!DiskHeadMatches(scope,snapshot.Revision)||!stillCurrent()',store)
if __name__=='__main__':unittest.main()
