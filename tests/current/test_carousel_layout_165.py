"""Scope the native playback container to MisioFlix's own scrolling layout."""
import pathlib
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
CSS = (ROOT / 'src/Jellyfin.Plugin.MisioFlix/Web/theme.css').read_text()
BLOCK = CSS.split('/* 0.4.165:', 1)[1]

class CarouselLayout165(unittest.TestCase):
    def test_definite_scrollport(self):
        for declaration in ('flex-flow:row nowrap!important', 'width:100%!important',
                            'max-width:100%!important', 'min-width:0!important',
                            'overflow-x:auto!important', 'contain:inline-size',
                            'transform:none!important', 'touch-action:pan-x pan-y!important'):
            self.assertIn(declaration, BLOCK)
        self.assertIn(':is(.mf-home-shelf-scroll,.mf-home-resume-items).mf-native-play-container', BLOCK)

    def test_mobile_width_is_three_across(self):
        self.assertIn('--mf-shelf-card-width:calc((100% - 8px)/3)', BLOCK)
        self.assertIn('max-width:var(--mf-shelf-card-width)!important', BLOCK)
        self.assertIn('.mf-home-rows > .mf-home-shelf > .mf-home-shelf-scroll.mf-native-play-container > .mf-home-card', BLOCK)

    def test_only_main_detail_poster_shrinks(self):
        self.assertIn('@media(max-width:680px)', BLOCK)
        self.assertEqual(BLOCK.count('max-width:min(70%,189px)!important'), 2)
        self.assertIn('.detailPagePrimaryContainer > .detailImageContainer', BLOCK)
        self.assertIn('.mf-detail-poster-rail > .detailImageContainer', BLOCK)
