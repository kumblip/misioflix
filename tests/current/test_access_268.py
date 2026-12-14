from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/"src/Jellyfin.Plugin.MisioFlix"
HOME=(ROOT/"Web/home.js").read_text(); SERVICE=(ROOT/"Services/MisioFlixStartupCatalog.cs").read_text(); API=(ROOT/"Controllers/MisioFlixController.cs").read_text()
class Access268(unittest.TestCase):
 def test_fresh_permission_only(self):
  b=SERVICE.split("public async Task<object> ReadCachedCatalogAccessAsync",1)[1].split("public async Task<object> ReadStartupCatalogAsync",1)[0]
  for term in ("AuthenticatedUserAsync", "GetHomeLibrariesAsync", "EnableUserData=false", "EnableImages=false", "remaining.Count == 0", "actualParent == expectedParent", "roots.Contains(season.Value)", "revision == _languageIndex.Revision", "ParentId={libraryId.Value:N}"):
   self.assertIn(term,b)
  for term in ("ReadCompactNfo", "ReadForAuthenticatedUserAsync", "AttachStartupHistory", "RefreshForHomeAsync"):
   self.assertNotIn(term,b)
  endpoint=API.split('[HttpPost("api/catalog/access")]',1)[1].split('[HttpGet(',1)[0]
  for term in ("[Authorize]", "private, no-store", "Guid.TryParse", "return Forbid()"):
   self.assertIn(term,endpoint)
 def test_warm_access_separated(self):
  b=HOME.split("async function getRecommendationCatalog()",1)[1].split("let catalogInteractionUntil",1)[0]
  self.assertIn("return getCatalogForSearch('proposals')",b)
  self.assertNotIn("/catalog/startup/validate",b)
  self.assertIn("Promise.allSettled([librariesReadyPromise,resumeReady,watchlistReady,proposalsReady])",HOME)
  self.assertIn("if(signal?.aborted||state.identity!==registryIdentity())",HOME)
 def test_disk_snapshot_requires_current_revision(self):
  self.assertIn("const [raw,statuses]=await Promise.all([readOwnCatalog(lib),statusRead])",HOME)
  self.assertIn("if(!current(job))return",HOME)
  self.assertNotIn("await cachedOwnCatalog(lib,identity)",HOME)
  self.assertNotIn("function knownOwnCatalog(",HOME)
 def test_scoped_shelf_access_and_saved_pages(self):
  b=SERVICE.split("public async Task<object> ReadCachedShelfAccessAsync",1)[1].split("public async Task<object> ReadStartupCatalogAsync",1)[0]
  for term in ("AuthenticatedUserAsync", "GetHomeLibrariesAsync", 'group.Key == "collections"', "CollectionLibraryIds(_library, media)", "remaining.Count != 0", "actualType != group.Value[id]", "EnableImages=false&EnableUserData=false", "revision == _languageIndex.Revision"):
   self.assertIn(term,b)
  endpoint=API.split('[HttpPost("api/catalog/shelf-access")]',1)[1].split("public sealed record CachedCatalogAccessRequest",1)[0]
  for term in ("[Authorize]", "private, no-store", "Guid.TryParse", "6000", "input.Hydrate && total > 25"):
   self.assertIn(term,endpoint)
  self.assertIn("row.rail.hydrate(restored,row.mode)",HOME)
  self.assertIn("accessRows?.has(id)",HOME)
  self.assertIn("u.views.card(id,spec.id)",HOME)
  self.assertNotIn("scopedSharedCard(",HOME)
  self.assertIn("restoreHomePositionSoon()",HOME)
if __name__=="__main__":unittest.main()
