"""On-demand MAL diagnostic is scoped, non-mutating and cannot expose credentials."""
from pathlib import Path
import json, unittest, subprocess
ROOT=Path(__file__).resolve().parents[2]
SERVICE=(ROOT/'src/Jellyfin.Plugin.MisioFlix/Services/MisioFlixMalService.cs').read_text()
CTRL=(ROOT/'src/Jellyfin.Plugin.MisioFlix/Controllers/MisioFlixController.cs').read_text()
JS=(ROOT/'src/Jellyfin.Plugin.MisioFlix/Web/mal.js').read_text()

class MalDiagnostics0438(unittest.TestCase):
    def test_version(self):
        self.assertGreaterEqual(tuple(map(int,json.loads((ROOT/'meta.json').read_text())['version'].split('.'))),(0,4,38,0))
    def test_authenticated_and_nfo_bound(self):
        text=CTRL.split('[HttpGet("api/mal/diagnostics")]')[1].split('[HttpGet("api/mal/connect")]')[0]
        self.assertIn('[Authorize]',text)
        self.assertIn('AuthorizedMalIdAsync(Request, catalogId, seasonId',text)
        self.assertIn('GetAuthenticatedUserIdAsync(Request',text)
        self.assertIn('DiagnoseItemAsync(user, malId',text)
        self.assertIn('"private, no-store"',text)
        self.assertNotIn('ReadAllAsync',text)
    def test_manual_and_no_writes(self):
        body=SERVICE.split('public Task<object> DiagnoseItemAsync(')[1].split('internal async Task<MalEntry> UpdateAsync(',1)[0]
        self.assertIn('ReadLinkedArchive(userId)',body)
        for term in ('SendJsonAsync','HttpMethod','WriteAllText','ReadAllAsync','AccessAsync'): self.assertNotIn(term,body)
    def test_missing_is_not_zero(self):
        body=SERVICE.split('public Task<object> DiagnoseItemAsync(')[1].split('internal async Task<MalEntry> UpdateAsync(',1)[0]
        self.assertIn('timesRewatched=item?.times_rewatched',body)
        self.assertIn('watchedEpisodes=item?.episodes_watched',body)
        self.assertIn('ReadEntry(malId,row.GetProperty("list_status"))',body)
    def test_never_echo_secret_material(self):
        body=SERVICE.split('public Task<object> DiagnoseItemAsync(')[1].split('internal async Task<MalEntry> UpdateAsync(',1)[0]
        for term in ('accessToken','token =','rawJson','request.Headers','GetRawText','AccessAsync'): self.assertNotIn(term,body)
        self.assertIn('probes=Array.Empty<object>()',body)
    def test_diagnostics_ui_removed_but_backend_stays_private(self):
        # The debugging endpoint remains protected for future troubleshooting,
        # but the end-user panel no longer displays or invokes it.
        self.assertNotIn("el('summary','','Diagnostyka MAL')",JS)
        self.assertNotIn('diagRun.addEventListener',JS)
        self.assertNotIn('request(`/diagnostics?',JS)
        self.assertIn('showMalSaveToast',JS)
    def test_mixed_cards_share_original_0429_badges(self):
        ui=(ROOT/'src/Jellyfin.Plugin.MisioFlix/Web/client.js').read_text()
        part=ui.split('function attachOverlay(card){',1)[1].split('function attachDescription',1)[0]
        self.assertIn('MisioFlixMarks.nativePosterContent',part)
        part=(ROOT/'src/Jellyfin.Plugin.MisioFlix/Web/marks.js').read_text()
        self.assertIn("icon:pawIcon(s.color)",part)
        self.assertIn("'mf-native-year'",part)
        self.assertIn("'mf-native-genres'",part)

    def test_javascript_syntax(self):
        subprocess.run(['node','--check',str(ROOT/'src/Jellyfin.Plugin.MisioFlix/Web/mal.js')],check=True)
if __name__=='__main__':unittest.main()
