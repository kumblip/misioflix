from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
H=(ROOT/'Services/MisioFlixWatchHistoryService.cs').read_text()
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
M=(ROOT/'Services/MisioFlixMalService.cs').read_text()
A=(ROOT/'Services/MisioFlixMalArchiveService.cs').read_text()
B=(ROOT/'Services/MisioFlixBackupService.cs').read_text()
J=(ROOT/'Web/home.js').read_text()
class Watchlist192(unittest.TestCase):
 def test_backup_and_persistence(self):
  self.assertIn('"watchlist.json"',B);self.assertIn('File.Move(tmp,_personalPath,true)',H);self.assertIn('Planned.TryGetValue(user,out var list)',H)
  self.assertIn('public HashSet<Guid> Dismissed',H);self.assertIn('value.Deserialize<Dictionary<Guid,DateTimeOffset>>()',H)
 def test_local_changes_never_export(self):
  block=C.split('public async Task<(bool planned, string mal)> SetWatchlistAsync',1)[1].split('private static double? ParseNfoRating',1)[0]
  self.assertIn('_history.SetWatchlist',block);self.assertIn('"local"',block)
  for x in ('_mal.', '_malArchive.', 'AuthorizedMalIdAsync','HttpMethod','plan_to_watch'):self.assertNotIn(x,block)
  self.assertNotIn('PlanIfAbsentAsync',M+C);self.assertNotIn('Zapisano także w MAL.',J);self.assertNotIn("result.mal==='planned'",J)
  self.assertIn('public async Task<MalEntry> UpdateAsync',M) # explicit existing MAL editor unchanged
 def test_read_only_import(self):
  block=C.split('private async Task ImportMalWatchlistAsync',1)[1].split('public async Task<(bool planned, string mal)>',1)[0]
  for x in ('ReadWatchStatuses(userId, watchlistOnly: true)','x.Value=="plan_to_watch"','light:true','x.anime','item.parent_series_id','roots.Contains(root)','archive.PlanDates','_history.ImportWatchlist(uid,candidates,account,reconciled,legacyNonPlan,legacyPlanDates)','previous.Archive==archive?.ExportedAtUtc','LinkedMalAccountId(userId)!=linked'):
   self.assertIn(x,block)
  for x in ('UpdateAsync','HttpMethod','CheckDue','BaseItemKind.Episode','FetchFullArchiveAsync'):self.assertNotIn(x,block)
  self.assertIn('"updated_at"',A);self.assertIn('PlanDates=planDates',A)
 def test_dismissed_and_played_not_resurrected(self):
  block=H.split('public void ImportWatchlist',1)[1].split('private static Guid Root',1)[0]
  for x in ('lock(_gate)','list.Dismissed.Contains(root)','list.Entries.ContainsKey(root)','PlaybackRoots(user)','last>=remoteDate.Value','if(changed)SaveWatchlist()'):self.assertIn(x,block)
  self.assertIn('list.Sources.Remove(root);list.Dismissed.Add(root);SaveWatchlist()',H)
  self.assertIn('list.Dismissed.Remove(root)',H)
 def test_actual_start_consumes_plan(self):
  self.assertEqual(H.count('SetWatchlist(user.Id,Root(e.Item),false)'),1)
  self.assertIn('"start",r.Number)); Save(title,Root(e.Item));',H)
