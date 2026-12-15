from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
W=(ROOT/'Services/MisioFlixCatalogWarmupHostedService.cs').read_text()
D=(ROOT/'Services/MisioFlixDiagnostics.cs').read_text()
S=(ROOT/'Services/MisioFlixStartupCatalog.cs').read_text()
STORE=(ROOT/'Services/StartupCatalogStore.cs').read_text()
class SharedHomeFinal(unittest.TestCase):
 def test_ready_rows_still_authorized_and_current_nfo(self):
  b=C.split('public async Task<CatalogResponse> ReadForAuthenticatedUserAsync(',1)[1].split('// An unknown/incomplete index',1)[0]
  self.assertLess(b.index('"Users/Me"'),b.index('_sharedHomeCatalog.ReadShared'))
  self.assertLess(b.index('GetJsonAsync(origin, path, auth, cancel)'),b.index('cachedHome.MatchesAuthorized'))
  self.assertIn('ReadCompactNfo(guid, currentItem!.Path, currentType, technicalGeneration, work: sharedNfoWork)',b)
  self.assertLess(b.index('changes.ReadyRevision != sharedTicket'),b.index('await ImportMalWatchlistAsync'))
  self.assertIn('allowSharedHome: false',b)
 def test_restart_hints_not_consumed_as_authoritative_nfo(self):
  self.assertIn('previousRows?.TryGetValue',W)
  self.assertIn('_library.GetCollectionFolders(item)',W)
  self.assertIn('freshNfo?.MalId, Text(Get(json, "DateCreated"))',C)
  self.assertIn('mal_id = currentMal',STORE)
  self.assertIn('rememberParsed: false',C.split('private LocalNfo? ReadCompactNfo',1)[1].split('private static LocalNfo? ReadNfo',1)[0])
 def test_disk_preflight_backoff_and_measurement(self):
  self.assertIn('!_sharedHomeCatalog.CanWriteShared()',W)
  self.assertIn('Math.Min(900, 60 *',W)
  self.assertIn('PauseAfterDiagnosticReset()',C)
  self.assertIn('ResetPause || _sessions.Sessions',W)
  for key in ('sharedHomeDiskRead','sharedHomePrepare','sharedHomeUpdate','sharedHomePublished','sharedHomeDeferredOrFailed'):
   self.assertIn(key,D)
 def test_active_startup_and_refresh_can_consume_shared_rows(self):
  eligible=C.split('var sharedEligible =',1)[1].split(';',1)[0]
  self.assertNotIn('!includeStartupPersonal',eligible)
  self.assertIn('light && !libraryId.HasValue',eligible)
  self.assertIn('!carouselFacts && !watchlistMapping',eligible)
  self.assertEqual(S.count('light:true, includeWatchlist:true, includeStartupPersonal:true'),2)
  fast=C.split('if (sharedRows is not null)',1)[1].split('var membershipStarted',1)[0]
  self.assertIn('startupGeneration >= 0 ? ReadStartupNative(json, cachedHome.anime) : null',fast)
  self.assertIn('includeStartupPersonal: includeStartupPersonal,',C)
  self.assertIn('StartupPersonal = currentPersonal',STORE)
  for key in ('startupProfileHits','startupProfileMisses','sharedHomeStartupAttempts','sharedHomeNotReady','sharedHomeMissingInvalidOrRevision','sharedHomePreferredStorage','sharedHomeDefaultStorage'):
   self.assertIn(key,D)
 def test_warm_reads_reduce_round_trips_without_skipping_permissions(self):
  self.assertIn('WarmCatalogPageSize = 800',S)
  for name,end in [('ReadCachedCatalogAccessAsync','ReadCachedShelfAccessAsync'),('ReadStartupCatalogAsync','RefreshStartupMalAsync')]:
   b=S.split('public async Task<object> '+name,1)[1].split('public async Task<object> '+end,1)[0]
   for term in ('Limit={WarmCatalogPageSize}','if (count == 0) break','start = checked(start + count)','AuthenticatedUserAsync','GetHomeLibrariesAsync','pagination did not advance'):
    self.assertIn(term,b)
  for key in ('startupAccessQuery','startupProfileQuery','startupAccessPages','startupProfilePages','sharedHomeNfo','sharedNfoCompactHits','sharedNfoXmlReads'):
   self.assertIn(key,D)
