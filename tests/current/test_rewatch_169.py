from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
J=(ROOT/'Services/MisioFlixMalLocalWatchService.cs').read_text()
F=(ROOT/'Services/MisioFlixMalJournalFiles.cs').read_text()
M=(ROOT/'Services/MisioFlixMalService.cs').read_text()
H=(ROOT/'Web/home.js').read_text()
C=(ROOT/'Web/mal-frames.css').read_text()
class Rewatch169(unittest.TestCase):
 def test_native_completion_guard_and_exact_mapping(self):
  for x in ('_sessions.PlaybackStart += Started','_sessions.PlaybackStopped += Stopped','!e.PlayedToCompletion','episode!=known.TotalEpisodes','active.WasCompleted','active.BaselineCount.Value+1','LastCompletion==active.Token','x.Value.Token==active.Token','LocalMalWatchId','LinkedMalAccountId(user)!=account'):
   self.assertIn(x,J)
  for x in ('SaveUserData(','HttpMethod.Patch','UpdateAsync('):self.assertNotIn(x,J)
 def test_settlement_and_counter_observation(self):
  for x in ('confirmed.Status=="completed"','confirmed.ObservedAt>=row.At','countAt>=row.At&&confirmed.TimesRewatched>=row.Target','FirstCompletion=first,Target=target','Settled=true'):
   self.assertIn(x,J)
  self.assertIn('RewatchObservedAt=keepOlder?olderCountAt:newerCountAt',M)
 def test_backup_contract(self):
  for x in ('for(int i=1;i<=3;i++)','stream.Flush(true)','File.Move(tmp,path,true)','TryRead<T>(path) is not null','Atomic(Backup(path,1),bytes)','Valid(value)'):
   self.assertIn(x,F)
 def test_four_filter_modes_only_and_mal_scope(self):
  self.assertNotIn('Stan: Do aktualizacji w MAL',H)
  self.assertIn("status==='rewatch-pending'",H)
  self.assertIn('[data-mf-mal-frame="rewatch-pending"]',C)
  self.assertNotIn('mf-simkl-',C)
