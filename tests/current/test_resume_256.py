"""Source contracts only; actual C# compilation and Jellyfin queries need integration CI."""
from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
A=(ROOT/'Controllers/MisioFlixController.cs').read_text()
M=(ROOT/'Web/mal.js').read_text()
D=(ROOT/'Web/details.js').read_text()
class Resume256(unittest.TestCase):
 def test_full_and_visual_paths_separate(self):
  home=C.split('public async Task<HomeResumeResponse> ReadHomeResumeAsync',1)[1].split('HomeResumeTile? Project',1)[0]
  self.assertIn('ReadResumeAsync(origin, auth, userId, cancel)',home)
  watch=C.split('ReadRecommendationWatchStatusesAsync(',1)[1].split('public async Task<HomeResumeResponse>',1)[0]
  self.assertIn('ReadResumeAsync(origin, auth, userId, cancel, actualOnly: true)',watch)
  self.assertIn("fetch(API+'/resume?includeRemoved=true'",D)
  self.assertIn("fetch('/MisioFlix/api/resume/active'",M)
 def test_next_up_only_full_mode_and_local_rounds_preserved(self):
  b=C.split('private async Task<ResumeResponse> ReadResumeAsync(',1)[1].split('public async Task HideResumeForAuthenticatedUserAsync',1)[0]
  before,next_up=b.split('if (!actualOnly)',1)
  query,after=next_up.split('// A rewatch may',1)
  self.assertNotIn('Shows/NextUp?',before);self.assertIn('Shows/NextUp?',query);self.assertNotIn('Shows/NextUp?',after)
  self.assertIn('ReadResumePages("UserItems/Resume"',before);self.assertIn('Filters=IsResumable',before)
  self.assertLess(after.index('_history.ResumeCandidates'),after.index('if (actualOnly) result.RemoveAll'))
  self.assertLess(after.index('result.RemoveAll(x=>Guid.TryParse(x.catalog_id'),after.index('if (actualOnly) result.RemoveAll'))
  self.assertLess(after.index('_history.IsLocallyWatched'),after.index('if (actualOnly) result.RemoveAll'))
  self.assertIn('x.next_up || x.position_ticks <= 0',after)
  self.assertIn('ReadHiddenForUserAsync',after);self.assertIn('ReadRemovedForUserAsync',after);self.assertIn('includeRemoved ||',after)
  self.assertIn('candidates.TryGetValue(id,out var candidate)',after);self.assertIn('parent!=candidate.Catalog',after)
 def test_authorized_and_no_stored_positions(self):
  b=A.split('[HttpGet("api/resume/active")]',1)[1].split('[HttpPost(',1)[0]
  for x in ('[Authorize]','[MisioFlixMeasure("actualResume")]','private, no-store','actualOnly: true','UnauthorizedAccessException'): self.assertIn(x,b)
  wrapper=C.split('public async Task<ResumeResponse> ReadResumeForAuthenticatedUserAsync(',1)[1].split('private async Task<ResumeResponse>',1)[0]
  self.assertLess(wrapper.index('AuthenticatedUserAsync(caller, cancel)'),wrapper.index('ReadResumeAsync(origin, auth, userId'))
  self.assertIn('bool actualOnly=false',wrapper)
  self.assertIn('"actualResume"',(ROOT/'Services/MisioFlixDiagnostics.cs').read_text())
  self.assertIn("'resume/active'",(ROOT/'Web/diagnostics.js').read_text())
if __name__=='__main__':unittest.main()
