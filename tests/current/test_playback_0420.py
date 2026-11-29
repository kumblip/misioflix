"""v0.4.20 regression contracts: full-card native Play/Resume and separate details controls (161)."""
import unittest
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]
JS=(ROOT/'src/Jellyfin.Plugin.MisioFlix/Web/home.js').read_text(encoding='utf8')
CSS=(ROOT/'src/Jellyfin.Plugin.MisioFlix/Web/theme.css').read_text(encoding='utf8')

class Playback0420(unittest.TestCase):
    def test_resume_poster_and_title_are_not_details_links(self):
        self.assertIn("const link=own('div','mf-home-resume-poster')",JS)
        self.assertIn("own('div','mf-home-resume-title'",JS)
        self.assertIn("if(play)play.click()",JS)
        self.assertIn("button.setAttribute('data-action','resume')",JS)
        self.assertIn("append(wrap,poster,nativePlayButton(",JS)
    def test_info_still_opens_root(self):
        self.assertIn('const details=nativeDetails(item.id,item.serverId)',JS)
        self.assertIn("own('a','mf-home-resume-info','i')",JS)
        self.assertIn(".mf-home-resume-card-actions'))return;",JS)
    def test_exact_id_and_native_player(self):
        self.assertIn('function nativeContainerReady(node)',JS)
        self.assertIn("typeof node.attachedCallback==='function'",JS)
        self.assertIn('showNativePlaybackWarning();',JS)
        self.assertNotIn('playViaItemDetails(',JS)
        self.assertNotIn('tryNativeResume(',JS)
    def test_no_shortcut_false_positive(self):
        self.assertIn('if(nativeContainerReady(container))return;',JS)
        self.assertNotIn('if(click.defaultPrevented)return',JS)
        self.assertNotIn('2200',JS)
    def test_do_not_touch_video_isolation(self):
        self.assertIn('mf-home-resume-poster:focus-visible',CSS)
        self.assertIn('mf-home-play-warning',CSS)
        self.assertIn('misioflix-skin',CSS)

if __name__=='__main__':unittest.main()
