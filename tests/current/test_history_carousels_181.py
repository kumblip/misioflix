from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
H=(ROOT/'Services/MisioFlixWatchHistoryService.cs').read_text()
A=(ROOT/'Services/MisioFlixMalArchiveService.cs').read_text()
W=(ROOT/'Web/home.js').read_text()
L=(ROOT/'Web/local-watch.js').read_text()
CSS=(ROOT/'Web/theme.css').read_text()
CONT=(ROOT/'Controllers/MisioFlixController.cs').read_text()
class HistoryCarousels181(unittest.TestCase):
 def test_root_only_authenticated_read(self):
  b=C.split('public async Task<List<HistoryIndexRow>> ReadHistoryIndexAsync',1)[1].split('public async Task<List<HomeTile>> ReadHomeRecommendationCardsAsync',1)[0]
  self.assertIn('AuthenticatedUserAsync(caller,cancel)',b)
  self.assertIn('Where(visible.Contains)',b)
  self.assertIn('IncludeItemTypes=Movie,Series&EnableUserData=true',b)
  self.assertIn('IncludeItemTypes=Movie,Series&CollapseBoxSetItems=false',b)
  self.assertIn('_history.ReadRootHistory(uid,local)',b)
  for x in ('IncludeItemTypes=Episode','BaseItemKind.Episode','ImportMal(','ReadResumeForAuthenticatedUserAsync','Save('):self.assertNotIn(x,b)
  self.assertIn('[HttpGet("api/home/history-index")]\n    [Authorize]',CONT)
 def test_chronology_and_historical_status(self):
  self.assertIn('state is not ("watched" or "started") && count==0 && paused is null',C)
  self.assertIn('OrderByDescending(x=>x.lastPlayed.HasValue).ThenByDescending(x=>x.lastPlayed)',C)
  self.assertIn('LastPlayedDate',C)
  self.assertIn('new[]{"start_date","finish_date"}',A)
  self.assertIn('Brak daty oglądania',W)
  b=H.split('public RootHistory? ReadRootHistory',1)[1].split('public SearchSummary? ReadSearchSummary',1)[0]
  self.assertIn('t.Rounds.Select(r=>r.LastPlayback)',b)
  self.assertNotIn('"mal-import"',b)
  for x in ('_library.','Save(','Leaves(','UpgradeFinales('):self.assertNotIn(x,b)
 def test_history_cards_use_existing_index(self):
  self.assertIn('mfHistorySummary',W)
  self.assertIn('search:search||history',L)
  self.assertIn('history?window.MisioFlixHistoryWatchRow?.(id)',L)
  self.assertIn('mf-home-history-launch{order:3}',CSS)
  self.assertIn(':not(.mf-home-history-launch){order:0}',CSS)
  self.assertIn('historyIndexCache=null',W)
  self.assertIn('row.historyRows=entries.filter',W)
if __name__=='__main__':unittest.main()
