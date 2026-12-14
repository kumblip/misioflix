from pathlib import Path
import unittest
R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(R/'Services/MisioFlixCatalogService.cs').read_text(); A=(R/'Controllers/MisioFlixController.cs').read_text(); H=(R/'Services/MisioFlixWatchHistoryService.cs').read_text(); I=(R/'Services/WatchlistMalMappingIndex.cs').read_text()
class StartupCombined265(unittest.TestCase):
 def test_shared_import_only_after_complete_global_authenticated_projection(self):
  b=C.split('public async Task<CatalogResponse> ReadForAuthenticatedUserAsync',1)[1].split('// An unknown/incomplete index',1)[0]
  self.assertNotIn('includeWatchlist',C);self.assertNotIn('StartupWatchlist',C)
  self.assertNotIn('ImportMalWatchlistAsync',b)
  self.assertLess(b.index('"Users/Me"'),b.index('start = checked(start + received)'))
  u=(R/'Services/MisioFlixUnitedCatalog.cs').read_text().split('private async Task<UnitedCatalogProjection> BuildUnitedProjectionAsync',1)[1]
  self.assertLess(u.index('ReadForAuthenticatedUserAsync(caller,ct,carouselFacts:true,united:capture)'),u.index('ImportMalWatchlistAsync(caller,uid,scope.Profile,ct'))
  self.assertLess(u.index('if(capture.Profile!=scope.Profile'),u.index('ImportMalWatchlistAsync(caller,uid,scope.Profile,ct'))
  self.assertLess(u.index('ImportMalWatchlistAsync(caller,uid,scope.Profile,ct'),u.index('_history.ReadWatchlist(scope.Profile)'))
  self.assertIn('catch(WatchlistImportBusyException) { throw new InvalidOperationException',u)
  route=A.split('[HttpPost("api/catalog/united/sync")]',1)[1].split('public sealed record CachedShelfAccessRequest',1)[0]
  for term in ('[Authorize]','private, no-store','ReadUnitedCatalogAsync'):self.assertIn(term,route)
 def test_standalone_import_and_fresh_scope_preserved(self):
  b=C.split('private async Task ImportMalWatchlistAsync',1)[1].split('public async Task<(bool planned',1)[0]
  self.assertIn('if (!await gate.WaitAsync(0, cancel)',b);self.assertIn('else await gate.WaitAsync(cancel)',b)
  self.assertIn('ReadForAuthenticatedUserAsync(caller,cancel,light:true,watchlistMapping:true,watchlistRoots:reconciliationRoots)',b)
  self.assertIn('ProjectFreshLightCatalog(freshLightCatalog.items, reconciliationRoots)',b);self.assertIn('if(_mal.LinkedMalAccountId(userId)!=linked)return;',b)
  self.assertIn('roots.Contains(parent)',I);self.assertIn('reconciliationRoots.Contains(id)',I)
 def test_aggregate_version_and_profile_scope(self):
  b=H.split('public bool TryReadRecommendationSummary',1)[1].split('public Snapshot? Read',1)[0]
  self.assertIn('lock (_gate)',b);self.assertIn('Db.TryGetValue(userId',b);self.assertIn('t.FinaleRulesVersion < 176',b);self.assertIn('if (summary is null) return false',b)
  self.assertIn('hasSummary ? null : _history.Read(profileId,local,false)',C)
 def test_skip_only_resume_decoration_that_cannot_change(self):
  b=C.split('public async Task<List<LocalWatchInfo>> ReadLocalWatchStatusesAsync',1)[1].split('// Same inputs as the poster decorators',1)[0]
  self.assertIn('x.round==0 && x.watchStatus!="started" && (x.type is "Series" or "Season")',b)
  self.assertIn('result[i].round == 0 && active.Contains(result[i].id)',b)
  self.assertIn('MakeHomeTile(json, category, local)',C.split('public async Task<HomeResumeResponse> ReadHomeResumeAsync',1)[1].split('HomeResumeTile? Project',1)[0])
if __name__=='__main__':unittest.main()
