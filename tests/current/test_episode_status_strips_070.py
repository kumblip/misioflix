"""Episode-only side/bottom markers, no full borders, no provider mutations."""
from version_contract import CURRENT_RELEASE
from pathlib import Path
import json, unittest
ROOT=Path(__file__).resolve().parents[2]
WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
MAL=(WEB/'mal-frames.css').read_text('utf8')
LOCAL=(WEB/'theme.css').read_text('utf8')
MALJS=(WEB/'mal.js').read_text('utf8')
LOCALJS=(WEB/'local-watch.js').read_text('utf8')
DETAILS=(WEB/'details.js').read_text('utf8')

class StatusStrips070(unittest.TestCase):
    def test_current_version(self):
        self.assertEqual(json.loads((ROOT/'meta.json').read_text())['version'],CURRENT_RELEASE)
    def test_colors_are_only_on_left_except_mixed_bottom(self):
        for css,key in [(MAL,'mal')]:
            for state,color in [('unwatched','pink'),('started','gold'),('watched','green'),('mixed','mal-mixed-second')]:
                self.assertIn(f'[data-mf-{key}-episode-watch="{state}"]',css)
                self.assertIn(f'[data-mf-{key}-episode-watch="{state}"] {{' + f'--mf-{key}-episode-left:var(--mf-frame-{color})' + '}',css)
            block=css[css.index('/* v0.4.70'):css.index('/* v0.4.6',css.index('/* v0.4.70')+5)]
            self.assertIn('width:4px;',block)
            self.assertIn('height:4px;',block)
            self.assertIn('background:var(--mf-frame-mal-mixed-first)',block)
            self.assertIn('--mf-frame-mal-mixed-first:var(--mf-frame-gold)',LOCAL)
            self.assertIn('--mf-frame-mal-mixed-second:var(--mf-frame-green)',LOCAL)
            self.assertIn('pointer-events:none',block)
            self.assertIn('background:none!important',block)
            self.assertNotIn('mask-composite:exclude',block)
            self.assertNotIn('padding:2px',block)
    def test_local_episode_strips(self):
        for state,color in [('unwatched','pink'),('started','gold'),('watched','green')]:
            self.assertIn(f'[data-mf-local-episode-watch="{state}"]',LOCAL)
            self.assertIn(f'--mf-local-border:var(--mf-frame-{color})',LOCAL)
        self.assertIn('width:4px;z-index:5;pointer-events:none',LOCAL)
    def test_mal_read_only_series_support(self):
        segment=MALJS[MALJS.index('const malEpisodeIndexes=new Map();'):MALJS.index('function saveIndexEntry(')]
        self.assertIn('session.seasonId||session.catalogId',segment)
        self.assertIn('cache.multipleSeasons=seasonIds.size!==1;',segment)
        self.assertIn('!episodeData.multipleSeasons',segment)
        self.assertIn('malResumeEpisodes.has(episodeId)',segment)
        self.assertNotIn("request('/update'",segment)
        self.assertNotIn('POST',segment)
    def test_no_reparent_or_simkl_sync_changes(self):
        self.assertIn('NEVER reparent a Jellyfin-owned node',DETAILS)
        self.assertIn("'data-mf-local-episode-watch'",LOCALJS)
        self.assertNotIn('mf-simkl-episode-row',MALJS)

if __name__=='__main__':unittest.main()
