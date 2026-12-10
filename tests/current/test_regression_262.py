"""Static source contracts; live Jellyfin/.NET integration is separate."""
from pathlib import Path
import unittest
R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(R/'Services/MisioFlixCatalogService.cs').read_text(); H=(R/'Services/MisioFlixWatchHistoryService.cs').read_text(); D=(R/'Services/MisioFlixDiagnostics.cs').read_text(); I=(R/'Services/WatchlistMalMappingIndex.cs').read_text(); W=R/'Web'
class Regression262(unittest.TestCase):
 def test_queue_does_not_preempt_for_nonvisible_buffer(self):
  block=(W/'home.js').read_text().split('function scheduleData(v,start,end',1)[1].split('function paint()',1)[0]
  self.assertIn('if(need(i))',block)
  self.assertIn('missingPage(first,last,true)',block)
  self.assertLess(block.index('if(!visible){if(!busy.keptOverscan)'),block.index("abortPage(nearby?'near':'far')"))
  self.assertIn('Math.min(90,',block);self.assertIn('requestPage(key,!visible)',block)
  self.assertIn('first-3',block);self.assertIn('last+3',block)
 def test_watchlist_fresh_projection_before_delta_and_scope(self):
  b=C.split('private async Task ImportMalWatchlistAsync',1)[1]
  self.assertLess(b.index('ReadForAuthenticatedUserAsync(caller,cancel,light:true,watchlistMapping:true'),b.index('WatchlistMalMappingIndex.TryUpdate'))
  self.assertIn('reconciliationRoots is null && WatchlistMalMappingIndex.TryUpdate',b)
  self.assertIn('if (reconciliationRoots?.Count == 0) return;',b)
  self.assertIn('changed.Add(Root(prior)); changed.Add(Root(row));',I)
  self.assertIn('foreach (var root in changed) updated.Remove(root);',I)
  self.assertIn('!changed.Contains(root) || !roots.Contains(root)',I)
  self.assertIn('changed.Count > 128',I)
 def test_season_skips_only_after_authorized_root_resolution(self):
  b=C.split('public async Task<CatalogResponse> ReadForAuthenticatedUserAsync',1)[1].split('if (ownIndex) return new CatalogResponse',1)[0]
  self.assertLess(b.index('seen.Add(guid)'),b.index('deferredMappingSeasons.Add'))
  self.assertLess(b.index('!roots.Contains(root)'),b.index('_library.GetItemById(season.Id)'))
  self.assertIn('ReadCompactNfo(season.Id, local.Path, "Season", technicalGeneration, copyGenres: false)?.MalId',b)
 def test_status_optimization_preserves_history_and_auth(self):
  b=C.split('public async Task<List<LocalWatchInfo>> ReadLocalWatchStatusesAsync',1)[1].split('// Same inputs as the poster decorators',1)[0]
  self.assertIn('AuthenticatedUserAsync(caller, cancel)',b);self.assertIn('new InternalItemsQuery(watchUser)',b)
  self.assertIn('_history.ImportMal',b);self.assertIn('_history.Read(userGuid,local,requested.Count==1 && !includeNative)',b)
  self.assertIn('var next=includeNext ?',H)
 def test_diagnostics_counts_and_guarded_write_phase(self):
  self.assertIn('generation != _generation',D);self.assertIn('AllowedWork.Contains(name)',D)
  self.assertIn('workCounts = new Dictionary<string, long>(WorkCounts)',D)
  for key in ('watchlistMappingQuery','watchlistMappingMembership','watchlistMappingNfo','recommendationWatchQuery','recommendationWatchProjection','watchlistIndexDelta'):
   self.assertIn(key,D);self.assertIn(key,C)
  self.assertIn('window.MisioFlixFrameBatch.request(prepare)',(W/'local-watch.js').read_text())
  self.assertIn('job.serial===serial&&job.owner===owner',(W/'language-flags.js').read_text())
