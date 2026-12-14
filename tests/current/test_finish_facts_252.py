"""Source contracts only. Actual server behavior requires .NET/Jellyfin integration."""
from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
class FinishFacts252(unittest.TestCase):
    def test_authenticated_read_and_pagination(self):
        code=(ROOT/'Services/MisioFlixCustomCarousels.cs').read_text()
        body=code.split('public async Task<object> ReadFinishFactsAsync(',1)[1].split('public async Task<object> ReadCarouselFactsAsync(',1)[0]
        for required in ['AuthenticatedUserAsync(caller, cancel)', 'GetJsonAsync(origin, path, auth, cancel)', 'IncludeItemTypes=Series', 'EnableUserData=true&EnableImages=false', 'ReadViewingHistory(user, item, false)', 'history.total - history.watched', 'ReadRootHistory(user, item)', 'state != "started" || remaining is not > 0', 'start = checked(start + received)', 'seen.Count == before', 'if (received == 0) break']:
            self.assertIn(required,body)
        for unnecessary in ['ReadForAuthenticatedUserAsync','ReadNfo','_malArchive','ReadWatchlist','Overview']:
            self.assertNotIn(unnecessary,body)
    def test_endpoint_and_diagnostics(self):
        code=(ROOT/'Controllers/MisioFlixController.cs').read_text().split('[HttpGet("api/home/finish-facts")]',1)[1].split('[HttpGet("api/home/carousel-facts")]',1)[0]
        for required in ['[Authorize]','private, no-store','ReadUnitedRows(cancel)','UnauthorizedAccessException','RequestAborted.IsCancellationRequested']:
            self.assertIn(required,code)
        self.assertIn('"finishFacts"',(ROOT/'Services/MisioFlixDiagnostics.cs').read_text())
        self.assertIn("'home/finish-facts'",(ROOT/'Web/diagnostics.js').read_text())
    def test_ordinary_rails_use_light_facts_only(self):
        code=(ROOT/'Web/home.js').read_text()
        self.assertIn('const facts=await finishFacts(pool.map(item=>compactId(item.id)))',code)
        self.assertIn('row.finishOrder=finishOrdered(pool,facts)',code)
        self.assertIn('await (row.customFacts?carouselFacts():finishFacts(row.base.map(item=>compactId(item.id))))',code)
        self.assertIn("row.customFacts?customOrdered(row.base,'finish',facts):finishOrdered(row.base,facts)",code)
