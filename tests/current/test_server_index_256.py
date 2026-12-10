from pathlib import Path
import re
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
A=(ROOT/'Controllers/MisioFlixController.cs').read_text()
H=(ROOT/'Services/MisioFlixWatchHistoryService.cs').read_text()
D=(ROOT/'Web/diagnostics.js').read_text()
class ServerIndex256(unittest.TestCase):
 def test_fingerprint_covers_wire_fields(self):
  action=A.split("public IActionResult OwnCatalogSync(",1)[1].split("[HttpGet(",1)[0]
  self.assertIn("StatusCode(410",action);self.assertNotIn("OwnCatalogFingerprintCache",action)
  self.assertNotIn("OwnCatalogFingerprintCache",C)
  self.assertFalse((ROOT/"Services/OwnCatalogFingerprintCache.cs").exists())
 def test_scoped_catalog_optimization_only_for_authenticated_anime_view(self):
  scope=C.split("public async Task<CatalogResponse> ReadForAuthenticatedUserAsync",1)[1].split("private static bool? KnownPolishAudio",1)[0]
  self.assertIn("if (selected is null) throw",scope);self.assertIn("United required for full catalog reads",scope)
  self.assertIn('"&ParentId=',scope);self.assertIn("var originalItem = _library.GetItemById(guid)",scope)
  self.assertNotIn("ownIndex",scope)
 def test_targeted_watch_status_reuses_auth_and_projection(self):
  block=A.split('public async Task<IActionResult> HomeRecommendationWatchStatus(',1)[1].split('[HttpGet',1)[0]
  self.assertIn('parts.Length is < 1 or > 80',block);self.assertIn('Guid.TryParse',block)
  self.assertIn('if (ids is null)',block)
  block=C.split('public async Task<Dictionary<string, RecommendationFrameInput>> ReadRecommendationWatchStatusesAsync(',1)[1].split('public async Task<HomeResumeResponse>',1)[0]
  for x in ('AuthenticatedUserAsync(caller, cancel)','ReadResumeAsync(origin, auth, userId, cancel, actualOnly: true)','ids.Select(id => id.ToString("N"))','var requestedIds = ids?.ToHashSet()','requestedIds is null || requestedIds.Contains(id)','var profileId = Guid.Parse(userId)','_history.Read(profileId,local,false)','RecommendationFrameInput'):self.assertIn(x,block)
 def test_watchlist_noop_only_with_no_relevant_entries(self):
  block=C.split('private async Task ImportMalWatchlistAsync',1)[1].split('public async Task<(bool planned, string mal)>',1)[0]
  self.assertLess(block.index('plans.Count == 0 && !_history.NeedsWatchlistReconciliation(uid, account)'),block.index('ReadForAuthenticatedUserAsync(caller,cancel,light:true,watchlistMapping:true,watchlistRoots:reconciliationRoots)'))
  helper=H.split('public bool NeedsWatchlistReconciliation',1)[1].split('public bool SetWatchlist',1)[0]
  self.assertIn('lock (_gate)',helper);self.assertIn('!list.Sources.TryGetValue(root, out var source) || source == account',helper)
  self.assertIn('candidates.Count==0 ? null : PlaybackRoots(user)',H)
  projection=C.split('if (watchlistMapping)\n',1)[1].split('if (light)',1)[0]
  for x in ('ReadCompactNfo(guid, mediaPath, itemType, technicalGeneration, copyGenres: false)?.MalId','NormalizeCatalogGuid','!isAnime'):self.assertIn(x,projection)
  for x in ('KnownPolishAudio','genres =','_history.'):self.assertNotIn(x,projection)
 def test_child_root_for_status_patch(self):
  self.assertIn('watchEpisode.SeriesId',C);self.assertIn('watchSeason.SeriesId',C);self.assertIn('rootId:watchRoot',C)
  self.assertIn('string? rootId=null',C)
 def test_diagnostics_recovers_only_opted_in_session(self):
  self.assertIn("window.addEventListener('pageshow',recoverRecorder)",D)
  self.assertIn("if(scopeFingerprint(key)!==saved.scopeKey",D)
  self.assertIn("if(info.loggedOut){erase();return;}",D)
  self.assertIn("if(!key){if(!Number.isFinite(saved.deadline)",D)
if __name__=='__main__':unittest.main()
