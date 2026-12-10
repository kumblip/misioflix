from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(ROOT/'Controllers/MisioFlixController.cs').read_text()
D=(ROOT/'Controllers/MisioFlixDiagnosticsController.cs').read_text()
N=(ROOT/'Controllers/MisioFlixNfoCollectionsController.cs').read_text()
S=(ROOT/'Services/MisioFlixNfoCollectionsService.cs').read_text()
A=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
H=(ROOT/'Web/configPage.html').read_text()
class DiagnosticCenter215(unittest.TestCase):
 def test_admin_only(self):
  for src,route in [(D,'state'),(N,'scan')]:
   self.assertIn('[Authorize(Policy = Policies.RequiresElevation)]',src.split('public sealed class')[0]);self.assertIn(f'[HttpGet("{route}")]',src)
   self.assertIn('private, no-store',src)
 def test_nfo_scan_readonly_and_bounded(self):
  scan=S.split('public object ScanNfo(',1)[1].split('protected override async Task ExecuteAsync',1)[0]
  for term in ('_runGate.Wait(0, cancel)','finally { _runGate.Release(); }','cancel.ThrowIfCancellationRequested()','ReadNfoSnapshot(path)','problems.Count < 500','LineNumber','LinePosition','MaxMediaItems','problemsTruncated','BaseItemKind.Season','BaseItemKind.Folder'):self.assertIn(term,scan)
  for term in ('SynchronizeAsync','File.Write','File.Delete','SaveLedger','_collections.','File.Move'):self.assertNotIn(term,scan)
  self.assertIn('DtdProcessing = DtdProcessing.Prohibit',S);self.assertIn('XmlResolver = null',S)
 def test_local_diagnostic_read_no_mal_import(self):
  body=A.split('public async Task<object> ReadDiagnosticStorageAsync(',1)[1].split('public async Task<Dictionary<Guid,DateTimeOffset>> ReadWatchlistAsync',1)[0]
  for term in ('AuthenticatedUserAsync','_history.ReadPlaybackRoots(uid)','_history.ReadWatchlist(uid)'):self.assertIn(term,body)
  self.assertNotIn('ImportMalWatchlistAsync',body);self.assertIn('ReadLocalConnectionAsync',D)
 def test_only_disconnected_cancellation_is_suppressed(self):
  for method in ('LocalWatch','HomeWatchlist','RatingOffers'):
   part=C.split(f'public async Task<IActionResult> {method}(',1)[1].split('[Http',1)[0]
   self.assertIn('catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { return new EmptyResult(); }',part)
 def test_on_demand_and_safe_text_output(self):
  panel=H.split('const healthPanel=',1)[1].split('// Independent status.',1)[0]
  for term in ('button.addEventListener','tokenOf(api)!==token','textContent','JSON.stringify','nfo-collections/scan','diagnostics/state','AbortController'):self.assertIn(term,panel)
  self.assertNotIn('innerHTML',panel);self.assertNotIn('setInterval',panel)
