from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
C=(ROOT/'Controllers/MisioFlixController.cs').read_text()
H=(ROOT/'Web/home.js').read_text()
class CatalogWarmup157(unittest.TestCase):
 def test_light_and_full_share_authorization_paging_roles_and_nfo(self):
  b=S.split('public async Task<CatalogResponse> ReadForAuthenticatedUserAsync(',1)[1].split('// An unknown/incomplete index',1)[0]
  for f in ['Users/Me','GetHomeLibrariesAsync(origin, auth, userId, cancel)','Requested library is not accessible','while (true)','start = checked(start + received)','AnimeSourceForLibraryMembership(libraryIds, mediaPath)','_library.GetCollectionFolders(originalItem)']:
   self.assertIn(f,b)
  light=b.split('if (light)',1)[1].split('if (isAnime)',1)[0]
  for f in ['ReadCompactNfo(guid, mediaPath, itemType, technicalGeneration)','NormalizeCatalogGuid(Get(json, "SeriesId"), Get(json, "ParentId"))','KnownPolishAudio(itemId, languageSnapshot)','KnownSubtitles(itemId, "pl", languageSnapshot)','KnownSubtitles(itemId, "en", languageSnapshot)','DateCreated']:
   self.assertIn(f,light)
  self.assertIn('Genres,DateCreated,ParentId&EnableUserData=false&EnableImages=false',b)
  self.assertIn('Genres,Overview,DateCreated,ChildCount,RecursiveItemCount,ParentId&EnableUserData=true',b)
  self.assertIn('ParsedNfoCache.TryGetValue(file',S)
 def test_wire_projection_contains_only_required_fields(self):
  b=C.split('[HttpGet("api/catalog")]',1)[1].split('[HttpGet("api/resume")]',1)[0]
  self.assertIn('[Authorize]',b);self.assertIn('private, no-store',b);self.assertIn('if (!light) return Ok(catalog)',b)
  projection=b.split('items = catalog.items.Select(item => new {',1)[1].split('}), catalog.genres',1)[0]
  import re
  self.assertEqual(set(re.findall(r'item\.(\w+)',projection)),{'id','library_ids','anime','type','parent_series_id','genres','date_added','pl_audio','pl_subtitles','en_subtitles','other_audio'})
 def test_home_loads_light_before_deferred_full_catalog_warmup(self):
  b=H.split('async function initializeRecommendations(serial){',1)[1].split('async function loadLibraries',1)[0]
  self.assertLess(b.index('await getRecommendationCatalog()'),b.index('paintRecommendationSets()'))
  self.assertNotIn('scheduleCatalogWarmup(serial)',b)
  mount=H.split('function mount(host){',1)[1].split('function unmountHome(){',1)[0]
  self.assertIn('Promise.allSettled([librariesReadyPromise,resumeReady,watchlistReady,proposalsReady])',mount)
  self.assertLess(mount.index('Promise.allSettled'),mount.index('scheduleCatalogWarmup(serial)'))
  self.assertIn('await initializeRecommendations(serial)',H.split('async function prepareRecommendations(serial){',1)[1].split('async function initializeRecommendations',1)[0])
  warm=H.split('function scheduleCatalogWarmup(serial){',1)[1].split('// Library/type choices',1)[0]
  self.assertNotIn('paintRecommendationSets',warm);self.assertNotIn('recommendationCandidates',warm)
