"""Static source contracts for durable technical rows and the fast, authorized paths."""
from pathlib import Path
import unittest
R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(R/'Services/MisioFlixCatalogService.cs').read_text(); A=(R/'Controllers/MisioFlixController.cs').read_text(); I=(R/'Services/TechnicalNfoIndex.cs').read_text(); F=(R/'Services/OwnCatalogFingerprintCache.cs').read_text(); H=(R/'Web/home.js').read_text()
class Technical265(unittest.TestCase):
 def test_durable_index_is_technical_and_bounded(self):
  row=I.split('internal sealed record Entry(',1)[1].split(');',1)[0]
  for term in ('MalId','OriginalTitle','ModifiedUtc','CreatedUtc','Genres'):self.assertIn(term,row)
  for term in ('UserId','Token','Rating','WatchStatus','LibraryIds','Plot'):self.assertNotIn(term,row)
  for term in ('MaxEntries = 8192','MaxBytes = 4 * 1024 * 1024','MaxEntryBytes = 32 * 1024','_bytes + size > MaxBytes','SHA256.HashData','File.Move(temp, _path, true)','generation != _generation','File.Delete(_path)'):self.assertIn(term,I)
  self.assertIn('item.ToString("N")',I)
 def test_read_checks_current_file_before_reuse(self):
  b=C.split('private static LocalNfo? ReadNfo(',1)[1].split('// Broadcast season',1)[0]
  self.assertLess(b.index('if (!info.Exists)'),b.index('technicalIndex.TryRead'))
  self.assertNotIn('if (!File.Exists(file))',b)
  for check in ('info.Length','info.LastWriteTimeUtc','info.CreationTimeUtc'):
   self.assertLess(b.index(check),b.index('technicalIndex.TryRead'))
  self.assertLess(b.index('technicalIndex.TryRead'),b.index('XDocument.Load(xmlReader)'))
  self.assertLess(b.index('after.CreationTimeUtc == created'),b.index('RememberCompact(parsed)'))
  self.assertIn('DtdProcessing.Prohibit',b)
  self.assertIn('saved.ModifiedUtc != current.LastWriteTimeUtc',I);self.assertIn('saved.CreatedUtc != current.CreationTimeUtc',I)
  reset=C.split('public async Task ResetPerformanceCachesAsync',1)[1].split('public async Task<object>',1)[0]
  self.assertIn('_technicalNfoIndex.Clear()',reset)
 def test_targeted_mapping_still_requires_authorized_rows_and_classification(self):
  method=C.split('public async Task<CatalogResponse> ReadForAuthenticatedUserAsync',1)[1].split('private static bool? KnownPolishAudio',1)[0]
  self.assertLess(method.index('GetJsonAsync(origin, path, auth, cancel)'),method.index('mappingCandidates.Add'))
  self.assertLess(method.index('!seen.Add(guid)'),method.index('mappingCandidates.Add'))
  b=method.split('var wanted = WatchlistMalMappingIndex.SelectRelevantRoots',1)[1].split('if (watchlistMapping)',1)[0]
  self.assertIn('CollectionLibraryIds(_library, row.Local)',b);self.assertIn('if (!anime) return false',b)
  self.assertIn('wanted.Contains(row.Id) && AddMapped(row)',b);self.assertIn('!accepted.Contains(parent)',b)
  self.assertIn('watchlistRelevantRoots: _history.WatchlistReconciliationRoots(uid, account)',C)
 def test_unchanged_response_requires_complete_verified_rows(self):
  b=A.split('public async Task<IActionResult> OwnCatalogSync',1)[1].split('[HttpGet(',1)[0]
  self.assertLess(b.index('ReadForAuthenticatedUserAsync'),b.index('TryVerifyKnown'))
  self.assertLess(b.index('TryVerifyKnown'),b.index('var versions = new List<object>()'))
  for term in ('known.Count != rows.Count','(scope, row.id)','ReferenceEquals(node.Value.Row, row)','node.Value.Hash != hash','now - node.Value.At >= Lifetime'):self.assertIn(term,F)
 def test_ready_probe_never_imports_or_uses_another_profile(self):
  b=C.split('public async Task<object> ReadReadyWatchlistAsync',1)[1].split('public async Task<Dictionary<Guid,DateTimeOffset>>',1)[0]
  for term in ('AuthenticatedUserAsync(caller, cancel)','WatchlistImports.TryGetValue(uid','WaitAsync(0, cancel)','previous.Account != account','previous.Input != input.Signature','WatchlistInput(archive, observations)','_history.ReadWatchlist(uid)'):self.assertIn(term,b)
  self.assertNotIn('ImportMalWatchlistAsync',b);self.assertNotIn('ReadForAuthenticatedUserAsync',b)
  route=A.split('[HttpGet("api/home/watchlist/ready")]',1)[1].split('public sealed record WatchlistEdit',1)[0]
  self.assertIn('[Authorize]',route);self.assertIn('private, no-store',route)
  self.assertIn("request('/home/watchlist/ready'",H);self.assertIn('cache!==watchlistCache||job.token!==currentToken()',H)
if __name__=='__main__':unittest.main()
