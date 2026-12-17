"""176 wiring guards; the real service scenarios run in tests/watch-rounds."""
from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]
SRC=ROOT/'src/Jellyfin.Plugin.MisioFlix'
H=(SRC/'Services/MisioFlixWatchHistoryService.cs').read_text()
CSS=(SRC/'Web/theme.css').read_text()
J=(SRC/'Web/local-watch.js').read_text()
class Finale176(unittest.TestCase):
    def test_exact_threshold_not_native_flag_alone(self):
        self.assertIn('(decimal)p*5 >= (decimal)duration*4',H)
        self.assertIn('AtFinaleThreshold(e.PlaybackPositionTicks,e.Item.RunTimeTicks)',H)
        self.assertIn('completed && !earlyFinale',H)
        self.assertIn('CompleteFinale(user,finale,title,r)',H)
    def test_last_episode_not_enumeration_order(self):
        self.assertIn('OrderByDescending(x=>x.ParentIndexNumber).ThenByDescending(x=>x.IndexNumber)',H)
        self.assertIn('leaves.Where(x=>x.SeasonId==episode.SeasonId)',H)
        self.assertIn('regular.Length>0?regular:leaves',H)
    def test_inferred_credits_are_idempotent_and_logged(self):
        self.assertIn('if(!e.Credited){e.Count++;e.Credited=true;}',H)
        self.assertIn('if(id==episode.Id || entry.State=="watched")continue;',H)
        self.assertIn('"finale-inferred"',H)
        self.assertIn('"series-finale-80":"season-finale-80"',H)
    def test_repair_only_recorded_175_completion(self):
        self.assertIn('if(t.FinaleRulesVersion>=176)return;',H)
        self.assertIn('c.Round==r.Number && c.Action=="complete"',H)
        self.assertIn('c.Action=="manual-unwatched"',H)
        self.assertIn('t.FinaleRulesVersion=176;Save(t,Root(item))',H)
        self.assertIn('scope.Any(x=>!r.Items.ContainsKey(x.Id))',H)
    def test_resume_uses_local_watched_state(self):
        c=(SRC/'Services/MisioFlixCatalogService.cs').read_text()
        self.assertIn('_history.IsLocallyWatched(Guid.Parse(userId),media)',c)
    def test_episode_edges_and_separate_mal(self):
        for state,left,bottom in [('unwatched','var(--mf-frame-pink)','transparent'),('started','var(--mf-frame-gold)','transparent'),('watched','var(--mf-frame-green)','transparent'),('rewatch-waiting','var(--mf-frame-rewatch-waiting-first)','var(--mf-frame-rewatch-waiting-second)'),('rewatching','var(--mf-frame-rewatching-first)','var(--mf-frame-rewatching-second)')]:
            self.assertIn(f'[data-mf-round-state="{state}"]{{--mf-episode-left:{left};--mf-episode-bottom:{bottom}}}',CSS)
        self.assertIn('left / 4px 100% no-repeat',CSS)
        self.assertIn('bottom / 100% 4px no-repeat',CSS)
        self.assertIn('data-mf-round-episode="1"',CSS)
        self.assertIn('data-mf-round-pending="1"',CSS)
        self.assertIn('edgeAnchor.appendChild(edges)',J)
        self.assertIn("edges.setAttribute('aria-hidden','true')",J)
if __name__=='__main__':unittest.main()
