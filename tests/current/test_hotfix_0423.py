"""Regressions reported by a real Jellyfin 12.4 user after v0.4.22."""
from pathlib import Path
import json
import unittest
ROOT=Path(__file__).resolve().parents[2]
WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
H=(WEB/'home.js').read_text(encoding='utf-8')
D=(WEB/'details.js').read_text(encoding='utf-8')
class Hotfix0423(unittest.TestCase):
    def test_version(self):
        self.assertRegex(json.loads((ROOT/'meta.json').read_text())['version'],r'^0\.4\.\d+\.0$')
    def test_library_routes_use_original_legacy_jellyfin_view(self):
        self.assertIn("'#/list?parentId='",H)
        self.assertIn('safeLibraryHref(lib.href,lib.id)',H)
        self.assertIn('LIBRARY_ROUTE.test(href)',H)
        self.assertIn("document.addEventListener('click',interceptLibraryNavigation,true)",H)
        self.assertIn('normalizeLibraryRoute()',H)
    def test_single_resume_path_guards_exact_media_id(self):
        self.assertIn('const nativePlay=window.MisioFlixPlayItem;',H)
        self.assertIn('await nativePlay(entry.resumeId)',H)
        self.assertIn('if (itemRoute() !== target) return false;',D)
        self.assertIn('nativeId === target',D)
        self.assertNotIn('tryNativeResume(',H)
        # 158 may READ the existing native card position to verify the target,
        # but must never manufacture a synthetic shortcut or overwrite it.
        self.assertIn("button.getAttribute('data-positionticks')",H)
        self.assertNotRegex(H, r"(?:setAttribute|set)\([^\n]*['\"]data-positionticks['\"]")
        self.assertNotIn('mf-home-native-play-proxy',H)
    def test_details_restore_when_leaving(self):
        self.assertIn('restoreLayout(lastPage)',D)
        self.assertIn("page.querySelector('.mf-detail-poster-rail')?.remove()",D)
        self.assertNotIn('marker.replaceWith(element)',D)
        self.assertIn('lastPage=null;lastItem=',D)
    def test_non_destructive(self):
        self.assertNotIn('DeleteItems',H+D)
        self.assertNotIn('DELETE /Items',H+D)
if __name__=='__main__':unittest.main()
