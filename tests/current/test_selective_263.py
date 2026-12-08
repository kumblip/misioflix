"""Static source contracts only; C# compile and real Jellyfin remain integration tests."""
from pathlib import Path
import unittest
R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(R/'Services/MisioFlixCatalogService.cs').read_text(); H=(R/'Services/MisioFlixWatchHistoryService.cs').read_text(); D=(R/'Services/MisioFlixDiagnostics.cs').read_text(); A=(R/'Controllers/MisioFlixController.cs').read_text(); W=R/'Web'; HOME=(W/'home.js').read_text()
class Selective263(unittest.TestCase):
 def test_no_catalog_authorization_shortcut(self):
  b=C.split('public async Task<CatalogResponse> ReadForAuthenticatedUserAsync',1)[1].split('// An unknown/incomplete index entry',1)[0]
  self.assertIn('"Users/Me"',b); self.assertIn('GetHomeLibrariesAsync(origin, auth, userId, cancel, includeLanguageRevision: false)',b);self.assertIn('selected is null) throw new UnauthorizedAccessException',b)
  self.assertIn('GetHomeLibrariesAsync(origin, auth, userId, cancel)',b)
  self.assertEqual(b.count('await EnsureLanguageIndexAsync(cancel)'),1)
  self.assertIn('if (!watchlistMapping) await EnsureLanguageIndexAsync(cancel)',b)
  self.assertLess(b.index(': await GetHomeLibrariesAsync(origin, auth, userId, cancel)'),b.index('var languageSnapshot = _languageIndex'))
  helper=C.split('private async Task<List<HomeLibrary>> GetHomeLibrariesAsync(',1)[1].split('private static readonly',1)[0]
  self.assertIn('bool includeLanguageRevision = true',helper); self.assertEqual(helper.count('EnsureLanguageIndexAsync(cancel)'),1)
  self.assertIn('if (includeLanguageRevision && !_languageFlagsLoaded) await EnsureLanguageIndexAsync(cancel)',helper)
  self.assertIn('/Views',helper);self.assertIn('GetJsonAsync(origin, path, auth, cancel)',b);self.assertIn('OwnCatalogFingerprintCache.FindRow(ownScope',b)
  self.assertIn('ReadForAuthenticatedUserAsync(Request, cancel, input.LibraryId, ownIndex: true)',A)
  for phase in ('catalogAuthorization','catalogViews','catalogQuery','catalogProjection','catalogFingerprint'): self.assertIn(phase,D);self.assertIn(phase,C+A)
 def test_legacy_catalog_contracts_and_bounded_cache_only_warmup(self):
  # Reproduce the exact two assertions reported by GitHub without replacing the old tests.
  mount=HOME.split('function mount(host)',1)[1].split('function unmountHome()',1)[0]
  self.assertLess(mount.index('Promise.allSettled'),mount.index('scheduleCatalogWarmup(serial)'))
  method=C.split('public async Task<CatalogResponse> ReadForAuthenticatedUserAsync',1)[1].split('private static bool? KnownPolishAudio',1)[0]
  self.assertIn('await EnsureLanguageIndexAsync(cancel)',method)
  self.assertIn('GetHomeLibrariesAsync(origin, auth, userId, cancel)',method)
  self.assertLess(method.index('await EnsureLanguageIndexAsync(cancel)'),method.index('var languageSnapshot = _languageIndex'))
  warm=HOME.split('async function warmCatalogSnapshot(',1)[1].split('// Library/type choices',1)[0]
  self.assertIn('readCatalogSnapshot(key)',warm);self.assertNotIn('fetchCurrentCatalog(',warm);self.assertNotIn('getCatalogForSearch(',warm)
  self.assertIn('const expires=Date.now()+5000',warm);self.assertIn('Date.now()>expires',warm)
 def test_watchlist_nfo_without_mapping_skips_membership_only(self):
  b=C.split('foreach (var season in deferredMappingSeasons)',1)[1].split('if (mappingDiagnostic is long gen)',1)[0]
  self.assertLess(b.index('!roots.Contains(root)'),b.index('ReadCompactNfo(season.Id, local.Path'))
  self.assertLess(b.index('if (!malId.HasValue)'),b.index('_library.GetCollectionFolders(local)'))
  self.assertIn('if (!anime) continue;',b);self.assertIn('mal_id = malId',b)
  import_body=C.split('private async Task ImportMalWatchlistAsync',1)[1]
  self.assertIn('WatchlistMalMappingIndex.TryRead(uid, catalog.items',import_body);self.assertIn('_history.ImportWatchlist(uid,candidates,account',import_body)
 def test_flag_batch_matches_authorized_server_limit(self):
  b=C.split('public async Task<LanguageFlagBatch> ReadLanguageFlagsForAuthenticatedUserAsync',1)[1].split('public async Task',1)[0]
  self.assertIn('Distinct().Take(24)',b);self.assertIn('Limit=24',b);self.assertLess(b.index('AuthenticatedUserAsync(caller, cancel)'),b.index('snapshot.Items.TryGetValue'))
  controller=A.split('public async Task<IActionResult> LanguageFlags(',1)[1].split('// Tiny authenticated generation check',1)[0];self.assertIn('ids.Length > 1000',controller);self.assertIn('Length > 24',controller)
  flags=(W/'language-flags.js').read_text();self.assertIn('pending.entries()].slice(0,24)',flags);self.assertIn('job.serial===serial&&job.owner===owner',flags)
 def test_history_reads_remain_profile_scoped(self):
  b=H.split('public Snapshot? Read(Guid userId',1)[1].split('public bool IsLocallyWatched',1)[0]
  self.assertIn('Db.TryGetValue(userId,out var titles)',b);self.assertIn('lock(_gate)',b);self.assertIn('bool? oneSeason=null',b);self.assertIn('IsOneSeason()',b);self.assertIn('entries.Any(PendingEntry)',b);self.assertIn('Pending(t,root,item.Id,entry,IsOneSeason())',b)
 def test_private_card_invalidation_and_public_image_reuse(self):
  self.assertIn('origin.identity!==identity||origin.epoch!==sharedPosterEpoch',HOME);self.assertIn('owner===currentToken()',HOME)
  self.assertIn('clearPool(alive()&&!!sharedPosterIdentity())',HOME);self.assertIn('recycled.clear();poolStats()',HOME);self.assertIn('saved.dto!==dto',HOME)
 def test_keep_262_window_and_bilateral_buffer(self):
  b=HOME.split('const desiredStart=start,desiredEnd=end;',1)[1].split('readMs=performance.now()',1)[0]
  self.assertIn('start=visibleStart;end=visibleEnd',b);self.assertIn('rowReady(start-1)',b);self.assertIn('rowReady(end)',b);self.assertIn('scheduleData(v,desiredStart,desiredEnd',b)
  self.assertNotIn('mountRetryTimer',HOME);self.assertIn('first-3',HOME);self.assertIn('last+3',HOME)
 def test_inflight_local_watch_cancels_on_profile_switch(self):
  b=(W/'local-watch.js').read_text();self.assertIn('activeController?.abort()',b);self.assertIn('if(!same(identity(),owner)){checkOwner();',b);self.assertIn('rev!==revision||!same(who,identity())',b)
if __name__=='__main__':unittest.main()
