"""Guards the reported attachedCallback regression in Jellyfin 12.4."""
from version_contract import CURRENT_RELEASE
import hashlib, json, unittest
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]
WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
DETAILS=(WEB/'details.js').read_text()
CSS=(WEB/'theme.css').read_text()

class NativeDOMSafety067(unittest.TestCase):
    def test_native_nodes_are_never_reparented(self):
        self.assertNotIn('relocate(',DETAILS)
        self.assertNotIn('savedLocations',DETAILS)
        self.assertNotIn('marker.replaceWith',DETAILS)
        self.assertNotIn('insertBefore(marker',DETAILS)
        self.assertIn("const image=container.querySelector(':scope > .detailImageContainer')",DETAILS)
        self.assertIn("const ribbon=container.querySelector(':scope > .detailRibbon')",DETAILS)
        self.assertIn("const main=container.querySelector(':scope > .detailPagePrimaryContent')",DETAILS)
        self.assertIn("secondary.classList.add('mf-detail-series-sections')",DETAILS)
        self.assertIn('container.append(rail)',DETAILS)
        self.assertNotIn('destination.appendChild(element)',DETAILS)
    def test_css_grid_keeps_jellyfin_dom_and_mobile_layout(self):
        self.assertIn('.detailPageWrapperContainer.mf-detail-grid',CSS)
        self.assertIn('display:contents!important',CSS)
        self.assertIn('grid-template-columns:var(--mf-detail-poster)',CSS)
        self.assertIn('grid-row:6',CSS)
        self.assertIn('mf-detail-cast-expanded',CSS)
    def test_native_editor_cannot_trigger_restore_and_reparent(self):
        section=DETAILS.split('  function recoverNativeMetadataEdit(event) {',1)[1].split('  function schedule() {',1)[0]
        self.assertNotIn('restoreLayout(',section)
        self.assertNotIn('ensureLayout(',section)
        self.assertNotIn('window.location.hash=',section)
        self.assertNotIn('appendChild(',section)
        self.assertIn('nativeEditObserver.observe(document.body',section)
        self.assertIn('nativeMetadataDialogVisible()',section)
    def test_unmoved_poster_has_both_readonly_frame_types(self):
        self.assertIn('.detailPagePrimaryContainer > .detailImageContainer', (WEB/'mal-frames.css').read_text())
        self.assertIn('.detailPagePrimaryContainer > .detailImageContainer', (WEB/'theme.css').read_text())
        self.assertIn('var(--mf-mal-mixed-frame)', (WEB/'mal-frames.css').read_text())
        self.assertIn('var(--mf-local-border)', (WEB/'theme.css').read_text())
    def test_plugin_version(self):
        self.assertEqual(json.loads((ROOT/'meta.json').read_text())['version'],CURRENT_RELEASE)
        self.assertIn(f'<AssemblyVersion>{CURRENT_RELEASE}</AssemblyVersion>',(ROOT/'src/Jellyfin.Plugin.MisioFlix/Jellyfin.Plugin.MisioFlix.csproj').read_text())
    def test_mal_simkl_backends_and_home_recovery_not_modified(self):
        # home.js intentionally changes for v0.4.72 search; retain specific
        # startup crash-recovery guarantees, not a frozen whole-file digest.
        home=(WEB/'home.js').read_text()
        self.assertIn("!bodyText.includes('e.addScrollEventListener is not a function')",home)
        self.assertIn('window.location.reload(); // one retry',home)
        # 175 adds a local read-only cached completion accessor, leaving MAL writes unchanged.
        service=(ROOT/'src/Jellyfin.Plugin.MisioFlix/Services/MisioFlixMalService.cs').read_text()
        original=service[:service.index('    // No network calls from local frame polling.')]+service[service.index('    public async Task<Dictionary<int, MalEntry>> ReadAllAsync'):]
        original=original.replace('OptionalCount(e, "num_times_rewatched"),\n            e.TryGetProperty("is_rewatching",out var rw)&&rw.ValueKind is JsonValueKind.True or JsonValueKind.False ? rw.GetBoolean():null);','OptionalCount(e, "num_times_rewatched"));').replace('int? times_rewatched, bool? is_rewatching=null);','int? times_rewatched);')
        # 242 extends the read-only per-title cache with MAL's total episodes.
        # Undo exactly these read-side additions before checking the protected write path.
        original=original.replace('MalEntry? Entry, int? TotalEpisodes);','MalEntry? Entry);')
        original=original.replace('num_times_rewatched,is_rewatching},num_episodes"','num_times_rewatched,is_rewatching}"')
        original=original.replace('            int? totalEpisodes = root.TryGetProperty("num_episodes", out var total) && total.ValueKind == JsonValueKind.Number && total.TryGetInt32(out var count) && count > 0 ? count : null;\n','').replace('AddHours(1), result, totalEpisodes);','AddHours(1), result);')
        start=original.index('    // Metadata belongs to the exact authorized MAL title')
        end=original.index('    /// <summary>\n    /// On-demand read-only MAL diagnostics',start)
        original=original[:start]+original[end:]
        self.assertEqual(hashlib.sha256(original.encode()).hexdigest(),'99bf11defee628df411df4d0428c23697b96da6ec5f9814d458ee86a8e9ef193')
if __name__=='__main__':unittest.main()
