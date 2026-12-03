from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
H=(ROOT/'Services/MisioFlixWatchHistoryService.cs').read_text()
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
M=(ROOT/'Services/MisioFlixMalService.cs').read_text()
B=(ROOT/'Services/MisioFlixBackupService.cs').read_text()
class Watchlist192(unittest.TestCase):
 def test_backup_and_persistence(self):
  self.assertIn('"watchlist.json"',B);self.assertIn('File.Move(tmp,_personalPath,true)',H);self.assertIn('Planned.TryGetValue(user,out var list)',H)
 def test_explicit_mal_add_only(self):
  block=M.split('public async Task<string> PlanIfAbsentAsync',1)[1].split('private static MalEntry',1)[0]
  self.assertLess(block.index('return existing.'),block.index('HttpMethod.Patch'));self.assertIn('"plan_to_watch"',block);self.assertNotIn('num_times_rewatched',block)
  self.assertIn('if(add&&!target.eligible)',C)
 def test_actual_start_consumes_plan(self):
  self.assertEqual(H.count('SetWatchlist(user.Id,Root(e.Item),false)'),1)
  self.assertIn('"start",r.Number)); Save(title,Root(e.Item));',H)
