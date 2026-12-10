from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
H=(ROOT/'Web/home.js').read_text()
M=(ROOT/'Web/mal.js').read_text()
class HistoryGroups196(unittest.TestCase):
 def test_role_from_existing_memberships(self):
  b=C.split('public async Task<List<HistoryIndexRow>> ReadHistoryIndexAsync',1)[1].split('public async Task<List<HomeTile>> ReadHomeRecommendationCardsAsync',1)[0]
  self.assertIn('AnimeSourceForLibraryMembership(memberships,local.Path)',b)
  self.assertIn('string name,bool anime);',C)
  self.assertNotIn('ReadNfo(',b)
 def test_history_filter_only_cached_index(self):
  b=H.split('function openHistory(){',1)[1].split('function paintFolderButtons()',1)[0]
  self.assertEqual(b.count('loadHistoryIndex('),1)
  self.assertIn('allRows.filter(row=>historyMatches(row,filter))',b)
  self.assertIn('work!==job',b)
  self.assertIn('historyCardPage(ordered,offset,24)',b)
  self.assertIn('groups.clear()',b)
 def test_popup_single_item_read(self):
  b=M.split('window.MisioFlixMountPopupMal=',1)[1].split('// Stable lookup state',1)[0]
  self.assertIn('Moje MyAnimeList',b)
  self.assertIn('renderEntry(panel,data.entry,ctx,false,false)',b)
  self.assertIn('readMalItem(catalogId,seasonId)',b)
  self.assertNotIn('/status?',b)
  self.assertNotIn('/update',b)
