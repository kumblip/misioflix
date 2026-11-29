"""164: the own Play must be independent of the hidden native overlay."""
import pathlib
import re
import unittest
CSS = (pathlib.Path(__file__).resolve().parents[2] / 'src/Jellyfin.Plugin.MisioFlix/Web/theme.css').read_text()

class PlayVisualTests(unittest.TestCase):
    def rule(self, selector):
        return re.findall(re.escape(selector)+r'\s*\{([^}]+)\}', CSS)[-1]

    def test_detail_overlay_is_hidden(self):
        rule = self.rule('html.misioflix-skin #itemDetailPage .cardScalable.mf-detail-play-surface .cardOverlayContainer')
        for expected in ('display:none!important', 'pointer-events:none!important', 'background:none!important'):
            self.assertIn(expected, rule)
        self.assertNotIn('.cardOverlayContainer:has(.mf-native-detail-play)', CSS)

    def test_detail_triangle_is_centered_without_native_glyph(self):
        rule = self.rule('html.misioflix-skin #itemDetailPage .cardScalable .mf-native-detail-play')
        for expected in ('align-items:center!important', 'justify-content:center!important', 'pointer-events:auto!important'):
            self.assertIn(expected, rule)
        icon = self.rule('html.misioflix-skin #itemDetailPage .mf-native-detail-play .play_arrow')
        for expected in ('position:static!important','font-size:0!important','border-left:11px solid currentColor!important'):
            self.assertIn(expected, icon)
        self.assertIn('content:none!important', self.rule('html.misioflix-skin #itemDetailPage .mf-native-detail-play .play_arrow::after'))

    def test_detail_genre_labels_never_break_midword(self):
        rule = self.rule('html.misioflix-skin #itemDetailPage .cardScalable.mf-detail-play-surface .mf-native-genre')
        for expected in ('box-sizing:border-box', 'white-space:nowrap', 'text-overflow:ellipsis','overflow-wrap:normal'):
            self.assertIn(expected, rule)
