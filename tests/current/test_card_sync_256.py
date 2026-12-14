"""Server source contracts; no .NET runtime integration in this environment."""
from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(ROOT/'Controllers/MisioFlixController.cs').read_text()
H=(ROOT/'Web/home.js').read_text()
class CardSync256(unittest.TestCase):
 def test_fresh_permission_checks(self):
  for method,reader in [('HomeRecommendationCards','ReadHomeRecommendationCardsAsync'),('HomeLibraryCards','ReadOwnLibraryCardsAsync')]:
   body=C.split('public async Task<IActionResult> '+method+'(',1)[1].split('catch (UnauthorizedAccessException)',1)[0]
   self.assertLess(body.index(reader),body.index('CardSyncResponse(cards, known, cancel)'))
   self.assertIn('private, no-store',body);self.assertIn('known?.Length > 2600',body)
 def test_complete_tile_fingerprint(self):
  body=C.split('private static object CardSyncResponse(',1)[1].split('[HttpGet(',1)[0]
  self.assertIn('SerializeToUtf8Bytes(tile, CardSyncJson)',body)
  self.assertIn('foreach (var tile in cards)',body)
  self.assertIn('SHA256.HashData',body)
  self.assertIn('unchanged.Add(tile.id)',body)
  self.assertIn('changed.Add(new { hash, item = tile })',body)
 def test_no_optimistic_display(self):
  self.assertNotIn('SHARED_CARD_LIMIT',H)
  self.assertNotIn('sharedCardGeneration',H)
  self.assertNotIn('requestCardPayloads(',H)
  self.assertIn('const unified=await unitedRead(path,method,payload,signal)',H)
  self.assertIn('if(value===undefined)throw Error',H)
  for method,reader in [('HomeShelf','ReadHomeShelfAsync'),('HomeShelves','ReadHomeShelvesAsync')]:
   b=C.split('public async Task<IActionResult> '+method+'(',1)[1].split('catch (UnauthorizedAccessException)',1)[0]
   self.assertLess(b.index(reader),b.index('ShelfCardSyncResponse('))
   self.assertIn('private, no-store',b)
