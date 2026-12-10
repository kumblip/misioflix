from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
H=(ROOT/'Services/MisioFlixWatchHistoryService.cs').read_text()
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
W=(ROOT/'Web/home.js').read_text()
L=(ROOT/'Web/local-watch.js').read_text()
class SearchPerformance180(unittest.TestCase):
 def test_read_only_persisted_summary(self):
  block=H.split('public SearchSummary? ReadSearchSummary',1)[1].split('public Snapshot? Read',1)[0]
  self.assertIn('Db.TryGetValue(userId',block)
  self.assertIn('t.SearchSummaries??=BuildSearchSummaries',block)
  self.assertIn('t.SearchSummaries.GetValueOrDefault(item.Id)',block)
  for forbidden in ('Save(', 'Leaves(', 'UpgradeFinales(', '_library.', 'ImportMal('):self.assertNotIn(forbidden,block)
  self.assertIn('title.SearchSummaries=BuildSearchSummaries(title,root)',H)
 def test_root_only_query_native_fallback_only_for_missing(self):
  block=C.split('public async Task<List<LocalWatchInfo>> ReadLocalWatchStatusesAsync',1)[1].split('ReadRecommendationWatchStatusesAsync',1)[0]
  self.assertIn('summaryOnly ? "&IncludeItemTypes=Movie,Series,Season&EnableUserData=false',block)
  self.assertIn('Where(x=>x.Value.Summary is null)',block)
  self.assertIn('if(summaryOnly){remoteSummaries.Add(remote);continue;}',block)
  self.assertLess(block.index('if(summaryOnly)return result;'),block.index('Filters=IsResumable'))
  self.assertIn('ReadSearchSummary(userGuid,local)',block)
 def test_cards_share_the_snapshot(self):
  self.assertIn('MisioFlixSearchWatchRow',W)
  self.assertIn('MisioFlixSearchWatchRow',L)
  self.assertIn('allRows.filter(r=>!r.search)',L)
  self.assertIn('if(state.watchSnapshot)void loadWatchStatusSnapshot(state)',W)
  handler=W.split('state.watchCacheHandler=event=>',1)[1].split('closeWhenNavigate(state);',1)[0]
  self.assertNotIn('resetWatchStatusSnapshot',handler)
if __name__=='__main__':unittest.main()
