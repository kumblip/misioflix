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
   self.assertLess(body.index(reader),body.index('return Ok(cards)'))
   self.assertIn('private, no-store',body)
 def test_retired_protocol_absent(self):
  for token in ('CardSyncResponse','CardSyncPacket','CardSyncJson','ShelfSyncRequest','api/home/shelves/sync','bool cardSync'):
   self.assertNotIn(token,C)
 def test_no_optimistic_display(self):
  self.assertNotIn('SHARED_CARD_LIMIT',H)
  self.assertNotIn('sharedCardGeneration',H)
  self.assertNotIn('requestCardPayloads(',H)
  self.assertIn('const unified=await unitedRead(path,method,payload,signal)',H)
  self.assertIn('if(value===undefined)throw Error',H)
  for method,reader in [('HomeShelf','ReadHomeShelfAsync'),('HomeShelves','ReadHomeShelvesAsync')]:
   b=C.split('public async Task<IActionResult> '+method+'(',1)[1].split('catch (UnauthorizedAccessException)',1)[0]
   self.assertLess(b.index(reader),b.index('return Ok(shelf)' if method=='HomeShelf' else 'return Ok(shelves)'))
   self.assertIn('private, no-store',b)
