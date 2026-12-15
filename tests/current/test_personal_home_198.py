from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
A=(ROOT/'Controllers/MisioFlixController.cs').read_text()
B=(ROOT/'Services/MisioFlixBackupService.cs').read_text()
H=(ROOT/'Web/home.js').read_text()
class PersonalHome198(unittest.TestCase):
 def test_api_is_authenticated_and_per_user(self):
  part=A.split('[HttpGet("api/home/preferences")]',1)[1].split('[HttpGet("api/home/watchlist")]',1)[0]
  self.assertEqual(part.count('[Authorize]'),2)
  self.assertIn('private, no-store',part)
  self.assertIn('_catalog.HomePreferencesAsync(Request, edit, cancel)',part)
  store=C.split('public async Task<HomePreferences> HomePreferencesAsync',1)[1].split('public async Task<CatalogResponse>',1)[0]
  self.assertIn('Guid.Parse(await GetAuthenticatedUserIdAsync(caller, cancel)',store)
  self.assertIn('all.GetValueOrDefault(user)',store)
  self.assertIn('all[user] = state',store)
  self.assertNotIn('_library.',store)
 def test_retired_community_rules_are_only_migrated(self):
  store=C.split('public async Task<HomePreferences> HomePreferencesAsync',1)[1].split('public async Task<CatalogResponse>',1)[0]
  self.assertIn('if (edit is null) return state with { CustomCarousels = CustomCarouselCompatibility.Normalize(state.CustomCarousels) };',store)
  self.assertLess(store.index('CustomCarouselCompatibility.Normalize(edit.CustomCarousels ?? state.CustomCarousels)'),store.index('ValidateCustomCarousels(custom)'))
  custom=(ROOT/'Services/MisioFlixCustomCarousels.cs').read_text()
  self.assertNotIn('community_rating',C+custom+H)
  self.assertNotIn('CommunityRating',C)
  self.assertIn('PersonalRating(json)',C)
 def test_atomic_storage_and_backup(self):
  self.assertIn('"misioflix", "home-preferences.json"',C)
  self.assertIn('static readonly SemaphoreSlim HomePreferencesGate',C)
  self.assertIn('File.Move(temporary, _homePreferencesPath, overwrite: true)',C)
  self.assertIn('HomePreferencesGate.Release()',C)
  self.assertIn('"home-preferences.json"',B.split('RootFiles =',1)[1].split(';',1)[0])
 def test_layout_and_genres_use_existing_catalog(self):
  self.assertIn('setShelfKey(section,libraryPinKey(lib))',H)
  self.assertIn('preferenceOrder(Array.from(nextRows.values()',H)
  part=H.split('function personalGenrePresets(genres,order=homePreferences.genreOrder){',1)[1].split('function closeGenrePicker()',1)[0]
  self.assertIn('defaultRecommendationPresets',part)
  self.assertIn('defaultRecommendationPresets.filter',part)
  self.assertNotIn('request(',part)
  self.assertIn('if(!Array.isArray(genres)||!genres.length)return []',part)
  self.assertIn('if(!isCurrent(serial))return false',H.split('async function editHomePreferences(edit)',1)[1].split('function setShelfKey',1)[0])
 def test_new_layout_actions_and_mode_controls(self):
  self.assertIn('case "library-layout":',C)
  self.assertIn('case "genre-layout":',C)
  self.assertIn('Libraries = edit.Order?.Distinct',C)
  self.assertIn('GenreOrder = edit.Order.Distinct',C)
  self.assertIn("libraryFilterToggle('watch'),genrePickerToggle(),libraryPickerToggle()",H)
  self.assertIn('control.hidden=!showProposals',H)
  self.assertIn('control.hidden=showProposals',H)
  self.assertIn('list.setPointerCapture(pointer)',H)
  self.assertNotIn('function addShelfPin(',H)

 def test_admin_layout_moved_to_home_with_dynamic_defaults(self):
  admin=(ROOT/'Web/configPage.html').read_text()
  self.assertNotIn('id="mf-carousel-layout-panel"',admin)
  self.assertNotIn('id="mf-recommendation-config"',admin)
  self.assertIn('id="mf-library-paths-panel"',admin)
  self.assertIn('id="mf-library-save"',admin)
  self.assertIn('libraryChoices=defaultOrder',H)
  self.assertNotIn('defaultVisible:!hidden.has',H)
  self.assertIn('const selected=selectedLibraryChoices(libraryChoices,homePreferences.libraries)',H)
  self.assertNotIn('section.hidden=selection!==null',H)
  self.assertIn('homePreferences.libraries??entries.map(x=>x.key)',H)
