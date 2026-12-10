from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=ROOT/'Services';W=ROOT/'Web'
class UnitedPrecise(unittest.TestCase):
 def test_resume_dependencies_are_scoped_and_reused(self):
  family=(S/'MisioFlixUnitedFamily.cs').read_text();proof=(S/'MisioFlixUnitedProof.cs').read_text()
  self.assertIn('roots.UnionWith(UnitedResumeDependencies.Changed',family)
  self.assertIn('if(roots.Count>UnitedSourceClock.MaxPatchRoots||UnitedSourceClock.Current(scope.Profile)!=clock',family)
  self.assertIn('new UnitedFamilyInputs(roots,previous){Resume=resume,MetadataItems=metadataItems}',family)
  self.assertIn('family?.Resume??await ReadResumeAsync',proof)
  self.assertIn('if(!affected.SetEquals(family.Selected.Keys)',family)
  self.assertIn('!trace.SourcesMatch(previous)',family)
 def test_detailed_resume_is_scoped_to_authorized_parent(self):
  source=(S/'MisioFlixCatalogService.cs').read_text();block=source.split('public async Task<List<LocalWatchInfo>> ReadLocalWatchStatusesAsync(',1)[1].split('// Same inputs as the poster decorators',1)[0]
  self.assertIn('authorizedSeries.Contains(root)',block)
  self.assertIn('&ParentId={parentScope:N}&Recursive=true&Filters=IsResumable',block)
  self.assertIn('if(summaryOnly)return result;',block)
 def test_family_history_reads_use_selected_ids(self):
  self.assertIn('roots.Where(titles.ContainsKey)',(S/'MisioFlixViewingStatistics.cs').read_text())
  self.assertIn('if(changed)invalidateFamily(affected)',(W/'local-watch.js').read_text())
  self.assertIn('domains:event.domains',(W/'home.js').read_text())
 def test_narrow_native_rating_does_not_rebuild_family(self):
  family=(S/'MisioFlixUnitedFamily.cs').read_text();store=(S/'UnitedCatalogStore.cs').read_text()
  self.assertLess(family.index('UnitedCatalogStore.NativeRatingRow'),family.index('ReadCarouselFactsAsync'))
  self.assertIn('page.RatingIndependentHash==x.Value.RatingIndependentHash',family)
  self.assertIn('ResumeDigest(resume)==previous.Resume',family)
  self.assertIn('if(!anime.Value&&row["facts"] is JsonObject facts)',store)
