"""Source contracts; live .NET/Jellyfin load testing still needed."""
from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
H=(ROOT/'Web/home.js').read_text()
class RecommendationPerformance156(unittest.TestCase):
 def test_authorized_items_and_shared_library_membership(self):
  b=S.split('public async Task<List<HomeTile>> ReadHomeRecommendationCardsAsync(',1)[1].split('public async Task<List<HomeTile>> ReadOwnLibraryCardsAsync(',1)[0]
  self.assertIn('ReadUnitedCatalogAsync(caller,UnitedCatalogStore.Schema,null,cancel)',b)
  self.assertIn('packet.Changed.Length!=packet.Count',b)
  self.assertLess(b.index('!allowed.Contains(id)'),b.index('JsonDocument.Parse(entry.Json)'))
  self.assertIn('Text(Get(row,"nativeType"))!=type',b)
  self.assertIn('card.Deserialize<HomeTile>()',b)
  self.assertIn('requested.Where(found.ContainsKey)',b)
  self.assertNotIn('GetJsonAsync(',b)
  projection=(ROOT/'Services/MisioFlixUnitedCatalog.cs').read_text()
  self.assertIn('AuthenticatedUserAsync(caller,cancel,',projection)
  self.assertIn('ReadForAuthenticatedUserAsync(caller,ct,carouselFacts:true,united:capture)',projection)
  self.assertIn('AnimeSourceForLibraryMembership(row.library_ids,local.Path)',projection)
  self.assertIn('ManagedLibraryRoleForMembership(libraryIds)',S)
 def test_no_cache_eviction_on_decorating_dom(self):
     self.assertNotIn("window.addEventListener('misioflix-mal-cards-updated',clearRecommendationCardCache)",H)
     block=H.split("window.addEventListener('misioflix-mal-cache-changed',()=>{",1)[1].split('});',1)[0]
     self.assertIn('unitedApplying',block)
     self.assertNotIn('markUnitedDirty()',block)
     self.assertNotIn('RECOMMENDATION_CARD_TTL_MS',H)
     self.assertIn('unified.views.card(id)===entry.item',H)
 def test_count_still_fresh_and_user_scoped(self):
  self.assertIn('GetCollectionsContainingItem(user, itemId)',S)
  self.assertIn('EnableTotalRecordCount=true&EnableUserData=false&EnableImages=false&Limit=1',S)
  self.assertIn('Task.WhenAll(countJobs)',S)
if __name__=='__main__':unittest.main()
