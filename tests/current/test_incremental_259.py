from pathlib import Path
import unittest
R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'; C=(R/'Services/MisioFlixCatalogService.cs').read_text(); W=R/'Web'
class Incremental259(unittest.TestCase):
 def test_removal_only_filter_before_membership(self):
  block=C.split('public async Task<CatalogResponse> ReadForAuthenticatedUserAsync',1)[1]
  self.assertLess(block.index('GetJsonAsync(origin, path, auth, cancel)'),block.index('watchlistRoots.Contains(rootId)'))
  self.assertLess(block.index('watchlistRoots.Contains(rootId)'),block.index('_library.GetItemById(guid)'))
  self.assertIn('plans.Count == 0 ? _history.WatchlistReconciliationRoots(uid, account) : null',C)
  self.assertIn('reconciliationRoots is null && WatchlistMalMappingIndex.TryRead(uid, catalog.items, out savedMap)',C)
  self.assertIn('if (reconciliationRoots is null) WatchlistMalMappingIndex.Store(uid, catalog.items, mapped)',C)
  self.assertIn('includeLanguageRevision: false',C)
 def test_index_bounded_and_exact(self):
  code=(R/'Services/WatchlistMalMappingIndex.cs').read_text()
  for term in ('MaxUsers = 4, MaxLinks = 8192','row.MalId != item.mal_id','row.Parent != item.parent_series_id','previous.Rows.Length != current.Count','TimeSpan.FromMinutes(2)','Entries.TryGetValue(user','Entries.Count > MaxUsers'):self.assertIn(term,code)
 def test_player_guards_only_presentation(self):
  for name in ('client','mal','details','home','language-flags','local-watch'):
   s=(W/(name+'.js')).read_text();self.assertIn('MisioFlixPlayerActive',s);self.assertIn('misioflix-player-returned',s)
 def test_incremental_flags_keeps_explicit_full_path(self):
  s=(W/'language-flags.js').read_text()
  for term in ('scope!==lastScope','lastEpoch!==observeEpoch','dirtyCards.size>256','if(partial!==true)fullScan=true','scheduleFlush();'):self.assertIn(term,s)
 def test_no_raw_error_details(self):
  s=(W/'diagnostics.js').read_text().split('function recordError(',1)[1].split('function on(',1)[0]
  self.assertNotIn('event.message',s);self.assertNotIn('event.target.src',s);self.assertIn("source='element:'",s)
