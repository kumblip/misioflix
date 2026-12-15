"""Current home carousel configuration and mixed-folder compatibility."""
import re, unittest
from pathlib import Path
from html.parser import HTMLParser
ROOT=Path(__file__).resolve().parents[2]
SRC=ROOT/'src/Jellyfin.Plugin.MisioFlix'
SERVICE=(SRC/'Services/MisioFlixCatalogService.cs').read_text()
CONTROLLER=(SRC/'Controllers/MisioFlixController.cs').read_text()
WEB=(SRC/'Web/home.js').read_text()
CONFIG=(SRC/'Configuration/PluginConfiguration.cs').read_text()
ADMIN=(SRC/'Web/configPage.html').read_text()
class CarouselLibrarySettings(unittest.TestCase):
  def test_layout_saved_server_side_not_browser_only(self):
    self.assertIn('public List<string> HomeCarouselOrder',CONFIG)
    self.assertIn('public List<string> HiddenHomeCarousels',CONFIG)
    self.assertNotIn('api/home/carousel-layout',CONTROLLER)
    public=CONTROLLER.split('[HttpGet("api/home/preferences")]',1)[1].split('[HttpGet("api/home/watchlist")]',1)[0]
    self.assertEqual(public.count('[Authorize]'),2)
    self.assertIn('Response.Headers.CacheControl = "private, no-store"',public)
    self.assertNotIn('MalClientSecret',public)
    self.assertIn("_catalog.HomePreferencesAsync(Request, edit, cancel)",public)
    self.assertIn("request('/home/preferences','POST',edit)",WEB)
    self.assertNotIn('config.HomeCarouselOrder=',ADMIN)
    self.assertNotIn('config.HiddenHomeCarousels=',ADMIN)
  def test_live_library_list_does_not_read_global_order_or_hidden(self):
    self.assertIn("request('/home/libraries')",WEB)
    self.assertNotIn("request('/home/carousel-layout')",WEB)
    self.assertIn('const defaultOrder=[...animeViews,collectionsShelf,...otherViews]',WEB)
    self.assertIn('libraryChoices=defaultOrder',WEB)
    self.assertIn('homePreferences.libraries??entries.map(x=>x.key)',WEB)
    self.assertIn('layoutOrderList(entries,value=>{order=value;},selected)',WEB)
  def test_common_library_scoped_shelf_and_folder_safety(self):
    home=SERVICE.split('public async Task<HomeShelfResponse> ReadHomeShelfAsync(',1)[1].split('private HomeTile? MakeHomeTile',1)[0]
    self.assertIn('GetHomeLibrariesAsync(origin, auth, userId, cancel)',home)
    self.assertIn('if (view is null) throw new UnauthorizedAccessException',home)
    self.assertIn('ParentId={libraryId:N}&Recursive=false',home)
    self.assertIn('MakeHomeTile(item, view.category)',home)
    self.assertIn('MakeLibraryFolderTile(item, view.category)',home)
    self.assertNotIn('view.category == "anime" && list.Count == 0',home)
    self.assertIn('Users/{Uri.EscapeDataString(userId)}/Items?',home)
    folder=SERVICE.split('private HomeTile? MakeLibraryFolderTile(',1)[1].split('Only returns item IDs',1)[0]
    self.assertIn('AnimeFolderMediaType(local.Path)',folder)
    self.assertIn('if (type.Length == 0) return null',folder)
    self.assertNotIn('AnimeSource(local.Path).Length == 0',folder)
    self.assertIn('tvshow.nfo',SERVICE)
    self.assertIn('movie.nfo',SERVICE)
  def test_generic_catalog_does_not_pull_all_folders(self):
    self.assertIn('includeAnimeFolders = selected.category == "anime"',SERVICE)
    self.assertIn('(includeAnimeFolders ? ",Folder" : string.Empty)',SERVICE)
    self.assertIn('if (!isAnime) continue;',SERVICE)
if __name__=='__main__': unittest.main()
