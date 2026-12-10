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
  self.assertIn('IncludeItemTypes=Movie,Series&CollapseBoxSetItems=false',b)
  self.assertIn('_history.ReadPlaybackRoots(uid)',b)
  self.assertIn('roots.Keys.Chunk(80)',b)
  self.assertIn('allowed.Contains(id)',b)
  for x in ('IncludeItemTypes=Episode','BaseItemKind.Episode','ImportMal(','ReadResumeForAuthenticatedUserAsync','Save(','LastPlayedDate','ReadWatchStatuses','CachedWatchProgress','StartIndex=','GetItemList('):self.assertNotIn(x,b)
  self.assertIn('[HttpGet("api/home/history-index")]\n    [Authorize]',CONT)
 def test_chronology_and_historical_status(self):
  b=C.split('public async Task<List<HistoryIndexRow>> ReadHistoryIndexAsync',1)[1].split('public async Task<List<HomeTile>> ReadHomeRecommendationCardsAsync',1)[0]
  self.assertIn('history.LastPlayed is not DateTimeOffset date',b)
  self.assertIn('OrderByDescending(x=>x.lastPlayed)',b)
  self.assertNotIn('summary.State==',b)
  self.assertIn('new[]{"start_date","finish_date"}',A)
  self.assertIn('Number.isFinite(Date.parse(row.lastPlayed))',W)
  b=H.split('private static DateTimeOffset? PlaybackDate',1)[1].split('public SearchSummary? ReadSearchSummary',1)[0]
  self.assertIn('t.Rounds.Select(r=>r.LastPlayback)',b)
  self.assertIn('c.Action is "start" or "complete"',b)
  self.assertIn('foreach(var (id,date) in PlaybackRoots(userId))',b)
  self.assertIn('_playbackRoots.TryGetValue(userId,out var cached)',b)
  for x in ('"mal-import"','"next"','"series-finale-80"','"season-finale-80"','_library.','Save(','Leaves(','UpgradeFinales('):self.assertNotIn(x,b)
 def test_playback_updates_only_on_events(self):
  b=H.split('private void Playback(',1)[1].split('public int? CurrentRound',1)[0]
  self.assertIn('RecordPlayback(user.Id,Root(e.Item),r,now)',b)
  self.assertIn('else if(stop) Save(title,Root(e.Item),false,user.Id)',b)
  self.assertIn('_playbackRoots.Clear()',H)
  for method,end in [('public void ImportMal(', 'private void Manual('),('private void Manual(', 'private void Safe(')]:
   self.assertNotIn('RecordPlayback(',H.split(method,1)[1].split(end,1)[0])
 def test_history_cards_use_existing_index(self):
  self.assertIn('mfHistorySummary',W)
  self.assertIn('search:search||history',L)
  self.assertIn('history?window.MisioFlixHistoryWatchRow?.(id)',L)
  self.assertIn('mf-home-history-launch{order:3}',CSS)
  self.assertIn(':not(.mf-home-history-launch):not(.mf-home-watchlist-launch){order:0}',CSS)
  self.assertIn('historyIndexCache=null',W)
  self.assertIn('row.historyRows=entries.filter',W)
if __name__=='__main__':unittest.main()
