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
 def test_atomic_storage_and_backup(self):
  self.assertIn('"misioflix", "home-preferences.json"',C)
  self.assertIn('static readonly SemaphoreSlim HomePreferencesGate',C)
  self.assertIn('File.Move(temporary, _homePreferencesPath, overwrite: true)',C)
  self.assertIn('HomePreferencesGate.Release()',C)
  self.assertIn('"home-preferences.json"',B.split('RootFiles =',1)[1].split(';',1)[0])
 def test_pins_and_genres_use_existing_catalog(self):
  self.assertIn('addShelfPin(section,head,libraryPinKey(lib),shelfTitle)',H)
  self.assertIn('addShelfPin(section,heading,pinKey,genre)',H)
  part=H.split('function applyPersonalGenres(){',1)[1].split('function closeGenrePicker()',1)[0]
  self.assertIn('defaultRecommendationPresets',part)
  self.assertIn('recommendationGenreOptions',part)
  self.assertNotIn('request(',part)
  self.assertIn('homePreferences.genres===null',part)
  self.assertIn('if(!isCurrent(serial))return false',H.split('async function editHomePreferences(edit)',1)[1].split('function addShelfPin',1)[0])
