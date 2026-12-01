from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]
SRC=ROOT/'src/Jellyfin.Plugin.MisioFlix'
class LocalWatch173(unittest.TestCase):
    def test_removed_runtime(self):
        self.assertFalse(any('simkl' in p.name.lower() for p in SRC.rglob('*')))
        for p in SRC.rglob('*.cs'):
            text=p.read_text()
            self.assertNotIn('MisioFlixSimkl',text,str(p))
            self.assertNotIn('WebSimklEnabled',text,str(p))
        config=(SRC/'Web/configPage.html').read_text()
        self.assertNotIn('SimklClientId',config)
        self.assertIn("saved?.Role==='simkl'?'other'",config)
    def test_authenticated_read_only_batched(self):
        controller=(SRC/'Controllers/MisioFlixController.cs').read_text()
        self.assertIn('[HttpGet("api/local-watch")]\n    [Authorize]',controller)
        self.assertIn('ids.Split(\',\').Length > 80',controller)
        service=(SRC/'Services/MisioFlixCatalogService.cs').read_text()
        method=service.split('public async Task<List<LocalWatchInfo>> ReadLocalWatchStatusesAsync(')[1].split('// Same inputs as the poster decorators')[0]
        for value in ('AuthenticatedUserAsync','EnableUserData=true','requested.Contains(id)','AnimeSourceForItem','Filters=IsResumable','PlaybackPositionTicks','Take(80)'):
            self.assertIn(value,method)
        self.assertNotIn('NextUp&',method)
        self.assertNotIn('MarkPlayed',method)
    def test_local_status_inputs(self):
        service=(SRC/'Services/MisioFlixCatalogService.cs').read_text()
        watch=service.split('private static string WatchStatus(JsonElement item)')[1].split('private static bool HasPrimaryImage')[0]
        for value in ('PlaybackPositionTicks','UnplayedItemCount','RecursiveItemCount','"watched"','"started"','"unwatched"','"unknown"'):
            self.assertIn(value,watch)
        self.assertNotIn('LastPlayedDate',watch)
    def test_local_frame_assets(self):
        js=(SRC/'Web/local-watch.js').read_text()
        self.assertIn('/MisioFlix/api/local-watch?ids=',js)
        self.assertIn('node.dataset.mfAnime',js)
        self.assertNotIn('localStorage',js)
        self.assertNotIn('https://',js)
        css=(SRC/'Web/theme.css').read_text()
        self.assertIn('data-mf-local-episode-watch',css)
        self.assertIn('data-mf-local-media',css)
        self.assertIn('pointer-events:none',css)
if __name__=='__main__': unittest.main()
