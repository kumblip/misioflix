from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
HOME=(ROOT/'Web/home.js').read_text(); SERVICE=(ROOT/'Services/MisioFlixCatalogService.cs').read_text(); API=(ROOT/'Controllers/MisioFlixController.cs').read_text()
class CatalogSync255(unittest.TestCase):
 def test_authorized_read_only_delta(self):
  self.assertNotIn('[HttpPost("api/catalog/sync")]',API)
  b=API.split('[HttpPost("api/catalog/united/sync")]',1)[1].split('public sealed record CachedShelfAccessRequest',1)[0]
  for term in ("[Authorize]","private, no-store","ReadUnitedCatalogAsync"): self.assertIn(term,b)
  self.assertIn('[HttpPost("api/catalog/united/sync")]',API)
 def test_compact_index_parity(self):
  self.assertNotIn("if (ownIndex)",SERVICE)
  self.assertIn("United required for full catalog reads",SERVICE)
  self.assertIn("ReadCompactNfo",SERVICE)
  self.assertIn("&Recursive=true&IncludeItemTypes=Movie,Series,Season",SERVICE)
 def test_no_disk_render_and_separate_card_authorization(self):
  body=HOME.split("function readOwnCatalog(lib){",1)[1].split("const rows = new Map();",1)[0]
  self.assertIn("unitedCatalog('own',lib.id)",body);self.assertNotIn("request(",body)
  self.assertNotIn("function ownCatalogDb(",HOME)
  self.assertIn("statusRead=needsWatch?readWatchIndex",HOME);self.assertIn("request('/home/library-cards?",HOME)
 def test_watch_index_wired_to_surfaces(self):
  self.assertGreaterEqual(HOME.count("readWatchIndex('/home/recommendation-watch-status')"),4)
  self.assertNotIn('scheduleWatchWarmup(serial);scheduleCatalogWarmup(serial)',HOME)
  self.assertIn("Promise.allSettled([librariesReadyPromise,resumeReady,watchlistReady,proposalsReady])",HOME)
        self.assertIn("initialJobs.then(()=>early.mark?.('home-initial-jobs-settled'))",HOME)
  self.assertIn('clearWatchForChange();',HOME);self.assertNotIn('WATCH_INDEX_TTL',HOME)
  self.assertIn("await unitedRead(path,'GET')",HOME)
if __name__=='__main__':unittest.main()
