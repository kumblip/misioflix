from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=ROOT/'Services';W=ROOT/'Web'
class UnitedRecordScope(unittest.TestCase):
 def test_language_patch_only_updates_flag_fields(self):
  source=(S/'MisioFlixUnitedLanguage.cs').read_text();store=(S/'UnitedCatalogStore.cs').read_text();proof=(S/'MisioFlixUnitedProof.cs').read_text()
  self.assertIn('VerifyUnitedSourcesAsync',source)
  self.assertIn('if(previous.LanguageFlags.GetValueOrDefault(id)==flag)continue;',source)
  self.assertIn('!ReferenceEquals(flags,_languageIndex)',source)
  self.assertIn('LanguageRows:rows,LanguageRevision:flags.Revision',source)
  self.assertIn('if(!entries.TryGetValue(id,out var old))return null;',store)
  self.assertIn('exceptLanguage:true',proof)
  self.assertIn('previous with {Views=viewsDigest}',source)
  self.assertIn('AdvanceLanguageHeader(header,patch.LanguageRevision)',store)
  self.assertNotIn('ReadCarouselFactsAsync',source)
 def test_resume_visibility_records_root_and_avoids_noop_write(self):
  block=(S/'MisioFlixCatalogService.cs').read_text().split('public async Task HideResumeForAuthenticatedUserAsync',1)[1].split('public sealed record RemovedResume',1)[0]
  self.assertIn('if (!changed) return;',block)
  self.assertEqual(block.count('UnitedSourceClock.TouchProfile(Guid.Parse(userId),catalogId);'),2)
  self.assertIn('UnitedResumeDependencies.Changed',(S/'MisioFlixUnitedFamily.cs').read_text())
 def test_full_projection_shares_each_source_observation(self):
  source=(S/'MisioFlixUnitedCatalog.cs').read_text();block=source.split('private async Task<UnitedCatalogProjection> BuildUnitedProjectionAsync',1)[1]
  self.assertEqual(block.count('CaptureUnitedExternal(uid)'),3)
  self.assertIn('afterImport?.Stamp(exceptImportedPlans:true)==importGuard',block)
  self.assertIn('beforeSources?.Stamp(exceptLanguage:true)',block)
  self.assertIn('afterSources?.Stamp(exceptFamily:true)',block)
 def test_manual_check_upgrades_queued_mutation(self):
  home=(W/'home.js').read_text()
  self.assertIn('if(fullCheck)state.mutationFullCheck=true;return state.mutationPromise;',home)
  self.assertIn('ensureUnited(state,true,false,fullCheck).then(resolve,reject);',home)
 def test_record_storage_is_transactional_and_scoped(self):
  source=(W/'united-catalog.js').read_text()
  self.assertIn("async function tx(mode,fn,names=stores)",source)
  self.assertIn("db.transaction(names,mode)",source)
  self.assertIn("tx('readwrite',(s,done,safe)=>",source)
  revision=source.split("async readRevision(key){",1)[1].split("read:(key,includeViews=false)=>",1)[0]
  self.assertIn("if(createdEmpty){createdEmpty=false;return null;}",revision)
  self.assertIn("return tx('readonly'",revision)
  self.assertIn("['snapshots']",revision)
  self.assertIn("value.packet.revision:null)),['snapshots'])",source)
  self.assertIn('old.packet.revision===baseRevision',source)
  self.assertIn('if(!delta){s.rows.delete(range(key));',source)
  self.assertIn('for(const id of packet.removed)s.rows.delete([key,id]);',source)
  self.assertIn('if(previous&&typeof storage.writeDelta',source)
