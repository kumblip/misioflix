"""175 wiring/security guards; actual state transitions are exercised by the .NET harness."""
from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]
SRC=ROOT/'src/Jellyfin.Plugin.MisioFlix'
H=(SRC/'Services/MisioFlixWatchHistoryService.cs').read_text()
C=(SRC/'Services/MisioFlixCatalogService.cs').read_text()
J=(SRC/'Web/local-watch.js').read_text()
CSS=(SRC/'Web/theme.css').read_text()
class WatchRounds175(unittest.TestCase):
    def test_persistent_user_scope(self):
        self.assertIn('Dictionary<Guid, Dictionary<Guid, Title>>',H)
        self.assertIn('Db.TryGetValue(user.Id,out var titles)',H)
        self.assertIn('SourceDb.WriteSource(HistoryDomain',H)
        self.assertIn('db.ImportSource(HistoryDomain',H)
        self.assertNotIn('File.Move(tmp,_path,true)',H)
        self.assertIn('title.Key.ToString("N")',H)
    def test_real_playback_and_idempotency(self):
        self.assertIn('_sessions.PlaybackStart+=Start',H)
        self.assertIn('_sessions.PlaybackStopped+=Stop',H)
        self.assertIn('e.PlayedToCompletion',H)
        self.assertIn('if(!e.Credited){e.Count++;e.Credited=true;}',H)
        self.assertIn('_closed.ContainsKey(key)',H)
        self.assertIn('previous.WatchRound',(SRC/'Services/MisioFlixNextEpisodeWatchService.cs').read_text())
    def test_native_flags_not_reset_by_rounds(self):
        self.assertNotIn('.MarkUnplayed(',H)
        self.assertNotIn('.MarkPlayed(',H)
        self.assertIn('Next(Title t, Round old)',H)
        self.assertIn('Count=e.Count',H)
    def test_mal_is_import_only_for_rounds(self):
        self.assertIn('MalStates',H)
        self.assertIn('t.MalStates[item.Id]=progress',H)
        self.assertIn('e.Count<count',H)
        self.assertIn('r.LastPlayback is null',H)
        self.assertNotIn('UpdateAsync(',H)
        self.assertIn('archive.Progress.TryGetValue',C)
    def test_shelf_removal_does_not_change_position(self):
        method=C.split('public async Task RemoveResumeForAuthenticatedUserAsync',1)[1].split('public sealed record RemovedResume',1)[0]
        self.assertNotIn('HttpMethod.Post',method)
        self.assertNotIn('PlaybackPositionTicks',method)
        self.assertIn('userRemoved[catalogId.ToString("N")]',method)
        self.assertIn('includeRemoved ||',C)
    def test_round_display_and_pending(self):
        for state in ('rewatch-waiting','rewatching','watched'):
            self.assertIn('data-mf-round-state="'+state+'"',CSS)
        self.assertIn('data-mf-round-pending',J)
        self.assertIn('data-mf-round-count',J)
        self.assertIn('clearRound(node)',J)
    def test_authorized_resume_merge(self):
        section=C.split('foreach(var batch in _history.ResumeCandidates',1)[1].split('var hidden =',1)[0]
        self.assertIn('GetJsonAsync(origin',section)
        self.assertIn('candidates.TryGetValue(id',section)
        self.assertIn('parent!=candidate.Catalog',section)
if __name__=='__main__':unittest.main()
