from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
H=(ROOT/'Services/MisioFlixWatchHistoryService.cs').read_text()
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
A=(ROOT/'Services/MisioFlixMalArchiveService.cs').read_text()
K=(ROOT/'Controllers/MisioFlixController.cs').read_text()
J=(ROOT/'Web/home.js').read_text()
M=(ROOT/'Web/mal.js').read_text()
class Watchlist193(unittest.TestCase):
 def test_reconcile_only_remote_sources(self):
  for x in ('list.Sources[root]=0','source!=account','reconciled?.Contains(root)!=true','candidates.ContainsKey(root)','list.Entries.Remove(root);list.Sources.Remove(root)','list.Sources[root]=account','legacyNonPlan?.Contains(root)!=true','legacyPlanDates?.TryGetValue'):
   self.assertIn(x,H)
 def test_explicit_mal_status_overrides_old_archive(self):
  for x in ('ReadWatchlistObservations','statuses[id]=observation.Status','archive?.ReadStartedAtUtc','ids.All(statuses.ContainsKey)','_history.ImportWatchlist(uid,candidates,account,reconciled,legacyNonPlan,legacyPlanDates)'):
   self.assertIn(x,C)
  self.assertIn('readStartedAtUtc = readStarted.ToString',A)
  self.assertIn('if(refresh)RememberWatchlistStatus',K)
  self.assertIn('RememberWatchlistStatus(user,account,malId,entry.status)',K)
  self.assertEqual(M.count("new Event('misioflix-watchlist-mal-changed')"),2)
 def test_collapsed_lazy_shelf(self):
  for x in ('expanded:false','controls.hidden=true','scroll.hidden=true','!row.expanded','row.job++','if(row.expanded)void paintWatchlistShelf(true)','aria-expanded'):
   self.assertIn(x,J)
 def test_no_placeholder_and_scoped_landscape(self):
  css=(ROOT/'Web/theme.css').read_text()
  for x in ('section.hidden=true','hideEmptyWatchlist(row)','if(!ids.length)','if(!page.items.length)','page.items.map(makeWatchlistCard)',"card.querySelector('.mf-home-card-desc')?.remove()"):
   self.assertIn(x,J)
  for x in ('.mf-home-watchlist-shelf[hidden]','.mf-home-watchlist-shelf > .mf-home-shelf-scroll.mf-native-play-container[hidden]','aspect-ratio:16/9!important','min-height:0!important;height:auto!important;align-items:flex-start!important'):
   self.assertIn(x,css)
