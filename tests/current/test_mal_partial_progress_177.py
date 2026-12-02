from pathlib import Path
import unittest
P=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
H=(P/'Services/MisioFlixWatchHistoryService.cs').read_text()
C=(P/'Services/MisioFlixCatalogService.cs').read_text()
D=(P/'Web/details.js').read_text()
class MalPartialProgress177(unittest.TestCase):
    def test_partial_import_has_local_edit_guard(self):
        self.assertIn('partialBaseline=item is not Movie && baseline && partial && numbered',H)
        self.assertIn('r.LastPlayback is null && !t.Changes.Any(c=>c.Action!="mal-import")',H)
        self.assertIn('e.Count=Math.Max(e.Count,count+1)',H)
        self.assertIn('scope.Select(e=>e.Number).Distinct().Count()==scope.Length',H)
    def test_paused_status_is_independent_and_persistent(self):
        self.assertIn('Dictionary<Guid,string> MalResumedStatuses',H)
        self.assertIn('oldRemote?.Status!=progress.Status',H)
        self.assertIn('entry.LastStarted=now; RecordPlayback(user.Id,Root(e.Item),r,now);',H)
    def test_next_episode_validated_against_parent_and_user(self):
        self.assertIn('history?.NextItem?.ToString("N")',C)
        self.assertIn('compact(next.SeriesId)===compact(seriesId)',D)
        self.assertIn('compact(next.SeasonId)===compact(itemId)',D)
        self.assertIn('requestId===quickRequest&&serial===generation',D)
    def test_remote_count_missing_is_not_a_reason_to_drop_progress(self):
        self.assertIn('entry.episodes_watched,entry.is_rewatching==true,entry.status', (P/'Services/MisioFlixMalService.cs').read_text())
        self.assertIn('episodes,rewatching,statuses[id]', (P/'Services/MisioFlixMalArchiveService.cs').read_text())
