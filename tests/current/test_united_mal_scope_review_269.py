from pathlib import Path
import unittest
S=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix/Services'
def src(name): return (S/name).read_text()
class MalScopeReview269(unittest.TestCase):
 def test_partial_archive_does_not_expire_other_observations(self):
  archive=src('MisioFlixMalArchiveService.cs');mal=src('MisioFlixMalService.cs');catalog=src('MisioFlixCatalogService.cs')
  for term in ('previous?.FullReadStarted??DateTimeOffset.MinValue','misioflix_confirmed_at','misioflix_plan_observed_at','EntryConfirmedAt=confirmedDates','SnapshotAsOfUtc=snapshot.AsOf','needsPlanObservation=false'):
   self.assertIn(term,archive)
  self.assertIn('if(fullRead>asOf)return null',mal)
  self.assertIn('AcceptObservation(id,observation.At,archive?.EntryConfirmedAt)',catalog)
  self.assertIn('priorPlanDate??LocalPlanDate',archive)
 def test_nfo_event_is_scoped_and_never_waives_auth(self):
  clock=src('UnitedSourceClock.cs');proof=src('MisioFlixUnitedProof.cs');family=src('MisioFlixUnitedFamily.cs');meta=src('MisioFlixUnitedMetadata.cs');events=src('MisioFlixUnitedChanges.cs')
  self.assertIn('_library.ItemUpdated+=MetadataChanged',events)
  self.assertIn('unknownShared>since',clock)
  self.assertIn('ChangedMetadata(previous.SharedRevision,clock,scope.Profile)',proof)
  self.assertIn('metadataItems.Any(id=>!previous.NativeRows.TryGetValue',meta)
  self.assertIn('MetadataStructureDigest(path,items)!=check.MetadataStructureHash',proof)
  self.assertIn('!family.MetadataItems.Contains(id)&&now.MetadataHash!=old.MetadataHash',proof)
  self.assertIn('!remaining.Remove(id)',family);self.assertIn('NativeProof(item,id)!=expected',family)
  self.assertLess(family.index('VerifyUnitedSourcesAsync'),family.index('!await ReadUnitedMetadataItemsAsync'))
  self.assertIn('UnitedSourceClock.Current(scope.Profile)!=clock',family)
 def test_known_import_is_not_unknown_history_event(self):
  hist=src('MisioFlixWatchHistoryService.cs');united=src('MisioFlixUnitedCatalog.cs')
  self.assertIn('SaveWatchlist(user,importedRoots:changedRoots)',hist)
  self.assertIn('afterImport?.Stamp(exceptImportedPlans:true)==importGuard',united)
  self.assertIn('beforeSources=afterImport;before=afterImport.Stamp()',united)
 def test_old_proof_is_only_used_for_known_metadata_changes(self):
  proof=src('MisioFlixUnitedProof.cs');block=proof.split('private async Task<UnitedWatchlistPatch?> TryUnitedPrivatePatchCoreAsync',1)[1]
  self.assertNotIn('TimeSpan.FromDays(8)',block)
  self.assertNotIn('TimeSpan.FromMinutes(10)',proof)
  self.assertIn('VerifyUnitedSourcesAsync',block)
  self.assertIn('ChangedMetadata(previous.SharedRevision,clock,scope.Profile)',block)
