from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
HOME=(ROOT/'Web/home.js').read_text(); SERVICE=(ROOT/'Services/MisioFlixCatalogService.cs').read_text(); API=(ROOT/'Controllers/MisioFlixController.cs').read_text()
class CatalogSync255(unittest.TestCase):
 def test_authorized_read_only_delta(self):
  b=API.split('[HttpPost("api/catalog/sync")]',1)[1].split('[HttpGet(',1)[0]
  for term in ('[Authorize]','[RequestSizeLimit(2_000_000)]','private, no-store','ReadForAuthenticatedUserAsync(Request, cancel, input.LibraryId, ownIndex: true)','SHA256.HashData','if (!same) changed.Add(row)','versions.Clear()','catch (UnauthorizedAccessException) { return Forbid(); }'): self.assertIn(term,b)
  self.assertNotIn('File.Write',b)
 def test_compact_index_parity(self):
  b=SERVICE.split('if (ownIndex)\n',1)[1].split('if (light)',1)[0]
  for term in ('ReadCompactNfo(guid, mediaPath, itemType, technicalGeneration)','nfo?.OriginalTitle ?? "Brak tytułu w NFO"','nfo?.Year','nfo?.Genres','LastPlayedDate','KnownPolishAudio','KnownSubtitles','KnownOtherLanguage'): self.assertIn(term,b)
  self.assertNotIn('ReadWatchStatuses',b);self.assertNotIn('Overview',b)
  self.assertIn('ownIndex ? "&Recursive=true&IncludeItemTypes=Movie,Series" : "&Recursive=true&IncludeItemTypes=Movie,Series,Season"',SERVICE)
 def test_no_disk_render_and_separate_card_authorization(self):
  body=HOME.split('function readOwnCatalog(lib,baseline=null){',1)[1].split('const rows = new Map();',1)[0]
  self.assertIn("request('/catalog/sync','POST'",body);self.assertIn('if(!alive())throw',body);self.assertIn('mergeOwnCatalogDelta(raw,known)',body);self.assertIn('deleteOwnCatalogSnapshot(key)',body)
  self.assertIn("statusRead=needsWatch?readWatchIndex",HOME);self.assertIn("request('/home/library-cards?",HOME)
 def test_watch_index_wired_to_surfaces(self):
  self.assertEqual(HOME.count("readWatchIndex('/home/recommendation-watch-status')"),4)
  self.assertNotIn('scheduleWatchWarmup',HOME)
  self.assertIn("const pending=readWatchIndex('/home/recommendation-watch-status')",HOME)
  self.assertIn("filters.watch==='all'?null:readWatchIndex",HOME)
  self.assertIn("statusRead=needsWatch?readWatchIndex",HOME)
  self.assertIn("void Promise.allSettled([librariesReadyPromise,resumeReady,watchlistReady,proposalsReady]).then(",HOME)
  self.assertIn('clearWatchForChange();',HOME);self.assertIn('WATCH_INDEX_TTL=300000',HOME)
if __name__=='__main__':unittest.main()
