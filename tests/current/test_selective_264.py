from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
class Selective264(unittest.TestCase):
 def test_reset_admin_and_derived_only(self):
  c=(ROOT/'Controllers/MisioFlixController.cs').read_text(); p=c.split('[HttpPost("api/performance-cache/reset")]',1)[1].split('[Http',1)[0]
  self.assertIn('Policies.RequiresElevation',p);self.assertIn('ResetPerformanceCachesAsync(Request, cancel)',p)
  s=(ROOT/'Services/MisioFlixCatalogService.cs').read_text().split('public async Task ResetPerformanceCachesAsync',1)[1].split('public async Task<object>',1)[0]
  self.assertIn('AuthenticatedUserAsync(caller, cancel)',s);self.assertIn('WatchlistImports.TryRemove(uid',s);self.assertNotIn('File.Delete',s);self.assertNotIn('Directory.Delete',s)
 def test_browser_reset_scope(self):
  s=(ROOT/'Web/configPage.html').read_text().split('async function resetColdCache',1)[1].split("for(const action of ['on'",1)[0]
  self.assertIn('await window.MisioFlixResetUnited?.()',s)
  self.assertNotIn('misioflix-search-catalog-v1',s);self.assertNotIn('misioflix-own-catalog-v1',s)
  self.assertNotIn('localStorage.clear',s);self.assertNotIn('localStorage.removeItem',s);self.assertNotIn('deleteDatabase',s);self.assertIn('response.ok',s)
 def test_localwatch_no_unconditional_catchup(self):
  s=(ROOT/'Web/local-watch.js').read_text().split('async function refresh(',1)[1].split('function invalidate()',1)[0]
  self.assertLess(s.index('if(busy)'),s.index('const allRows=collect(only)'));self.assertIn('if(fullPending||dirtyPosters.size)schedule(400,true)',s);self.assertIn('same(who,identity())',s)
