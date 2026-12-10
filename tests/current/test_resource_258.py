from pathlib import Path
import unittest,re
R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(R/'Services/MisioFlixCatalogService.cs').read_text();A=(R/'Services/MisioFlixMalArchiveService.cs').read_text();W=R/'Web'
class Resource258(unittest.TestCase):
 def test_watchlist_projection_preserves_status_and_dates(self):
  b=A.split('public ArchivedWatchStatuses? ReadWatchStatuses',1)[1].split('private static bool ValidKey',1)[0]
  self.assertIn('snapshot.Complete&&statuses.Count==expected',b)
  self.assertLess(b.index('ReadLocalArchive(user,accountId)'),b.index('if (watchlistOnly) continue;'))
  self.assertLess(b.index('planDates[id]=plannedAt'),b.index('if (watchlistOnly) continue;'))
  self.assertLess(b.index('if (watchlistOnly) continue;'),b.index('scores[id]=points'))
  self.assertIn('if (currentLinked != linkedId) return null;',b)
  # Catalog explicitly loads the existing index; the views helper avoids duplicate work.
  catalog=C.split('public async Task<CatalogResponse> ReadForAuthenticatedUserAsync',1)[1].split('var animeLibraryIds',1)[0]
  self.assertIn('var allowed = united?.Input?.TakeViews() ?? (watchlistMapping',catalog)
  self.assertIn('? await GetHomeLibrariesAsync(origin, auth, userId, cancel, includeLanguageRevision: false)',catalog)
  self.assertIn(': await GetHomeLibrariesAsync(origin, auth, userId, cancel)',catalog)
  self.assertEqual(catalog.count('await EnsureLanguageIndexAsync(cancel)'),1)
  self.assertIn('if (!watchlistMapping) await EnsureLanguageIndexAsync(cancel)',catalog)
  helper=C.split('private async Task<List<HomeLibrary>> GetHomeLibrariesAsync(',1)[1].split('using var doc',1)[0]
  self.assertIn('bool includeLanguageRevision = true',helper)
  self.assertIn('if (includeLanguageRevision && !_languageFlagsLoaded) await EnsureLanguageIndexAsync(cancel)',helper)
  self.assertIn('watchlistMapping", mappingGeneration',C)
 def test_compact_row_cache_covers_every_wire_field(self):
  project=(R/"Jellyfin.Plugin.MisioFlix.csproj").read_text()
  self.assertFalse((R/"Services/OwnCatalogFingerprintCache.cs").exists())
  self.assertNotIn("OwnCatalogFingerprintCache.FindRow",C)
  self.assertIn("United required for full catalog reads",C)
 def test_collection_reads_join_only_in_flight(self):
  body=C.split('private async Task<int> JoinCollectionCountAsync',1)[1].split('private async Task<Dictionary',1)[0]
  self.assertIn('(origin.AbsoluteUri, userId, collectionId, credential)',body)
  self.assertIn('current.Task.WaitAsync(cancel)',body)
  self.assertEqual(body.count('CollectionReads.TryRemove(key, out _)'),3)
  self.assertIn('catch (OperationCanceledException) when (!cancel.IsCancellationRequested)',body)
  self.assertIn('GetCollectionsContainingItem(user, itemId)',C)
 def test_root_mapping_does_not_scan_first_season(self):
  self.assertNotIn('FirstSeasonMalId',C)
  b=C.split('private static LocalNfo? ReadNfoCore',1)[1].split('private static (int? Year, string Season) ReadNfoAirSeason',1)[0]
  for x in ('if (requireMalId && !identityFile) continue;', 'value with { MalId = null }','cached.ModifiedUtc == stamp','cached.CreatedUtc == created','DtdProcessing.Prohibit','ScopeIdentity(parsed)'):self.assertIn(x,b)
 def test_shared_body_observer_scoped_and_fallback(self):
  for name in ('client','home','mal','details','local-watch','language-flags','library-scroll'):
   self.assertIn('new (window.MisioFlixBodyObserver||MutationObserver)',(W/(name+'.js')).read_text())
  b=(W/'client.js').read_text();self.assertIn('options.attributeFilter.includes(record.attributeName)',b);self.assertIn('target!==document.body',b)
 def test_resume_events_after_confirmation(self):
  home=(W/'home.js').read_text();self.assertEqual(home.count("dispatchEvent(new Event('misioflix-resume-changed'))"),2)
  self.assertIn("window.addEventListener('misioflix-resume-changed',invalidateMalResume)",(W/'mal.js').read_text())
if __name__=='__main__':unittest.main()
