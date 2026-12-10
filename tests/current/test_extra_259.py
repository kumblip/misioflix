"""Source contracts and an independent projection model, not a C# execution test."""
from pathlib import Path
import unittest
import itertools
R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(R/'Services/MisioFlixCatalogService.cs').read_text();H=(R/'Services/MisioFlixWatchHistoryService.cs').read_text()
class Extra259(unittest.TestCase):
 def test_only_irrelevant_zero_position_candidates_skipped(self):
  block=C.split('private async Task<ResumeResponse> ReadResumeAsync(',1)[1].split('public async Task HideResumeForAuthenticatedUserAsync',1)[0]
  self.assertIn('!actualOnly || x.Position > 0 || nativeResumeRoots!.Contains(x.Catalog)',block)
  self.assertIn('foreach(var (id,t) in titles)',H.split('public ResumeCandidate[] ResumeCandidates',1)[1].split('public void ImportMal',1)[0])
  self.assertIn('parent!=candidate.Catalog',block)
  self.assertIn('if (actualOnly) result.RemoveAll(x => x.next_up || x.position_ticks <= 0)',block)
  # Unique root candidates. Model the merge and final positive-position filter.
  # The candidate is either unauthorized/unresolvable or matches its root.
  def project(native,candidates,actual,optimized):
   rows=dict(native)
   for root,position,authorized in candidates:
    if optimized and actual and position<=0 and root not in native:continue
    if authorized:rows[root]=position
   return {k:v for k,v in rows.items() if not actual or v>0}
  for native in ({},{1:4},{2:0},{1:5,2:7}):
   for a,b,ok1,ok2,actual in itertools.product((0,10),(0,20),(True,False),(True,False),(True,False)):
    candidates=[(1,a,ok1),(2,b,ok2)]
    self.assertEqual(project(native,candidates,actual,False),project(native,candidates,actual,True))
 def test_rail_preserves_loaded_cards_and_focus(self):
  b=(R/'Web/home.js').read_text().split('function shelfWindow(row)',1)[1].split('function connectShelfNavigation',1)[0]
  for text in ('buffer=constrained?1:BUFFER','for(const i of mounted.keys())','e.node?.contains(focused)','clearTimeout(railTimer)','railResumed','hold+30'):
   self.assertIn(text,b)
 def test_owned_scope_keeps_native_and_history_fallbacks(self):
  local=(R/'Web/local-watch.js').read_text();mal=(R/'Web/mal.js').read_text()
  self.assertIn('.mf-home-search-dialog:not(.mf-home-recommendation-dialog)',local)
  self.assertIn('only.scope===ownWatchScope()',local)
  self.assertIn('nativeSelector',local)
  self.assertIn('#mf-home-0412 .mf-home-shelf-scroll',mal)
  self.assertIn('.mf-home-recommendation-dialog:not(.mf-home-history-dialog):not(.mf-viewing-dialog) .mf-home-recommendation-grid',mal)
