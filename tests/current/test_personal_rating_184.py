from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
SERVICE=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
CONTROLLER=(ROOT/'Controllers/MisioFlixController.cs').read_text()
DETAILS=(ROOT/'Web/details.js').read_text()
CSS=(ROOT/'Web/theme.css').read_text()
class PersonalRating185(unittest.TestCase):
 def test_no_catalog_scan_and_authenticated_exact_item(self):
  section=SERVICE.split('PersonalRatingTargetAsync(',1)[1].split('internal async Task<List<SeasonInfo>>',1)[0]
  self.assertIn('AuthenticatedUserAsync(caller, cancel)',section)
  self.assertIn('id == itemId',section)
  self.assertIn('IncludeItemTypes=Movie,Series,Season,Episode',section)
  self.assertNotIn('ReadForAuthenticatedUserAsync',section)
  self.assertIn('Math.Truncate(score.Value) != score.Value',section)
 def test_library_role_is_checked_on_read_and_write(self):
  section=SERVICE.split('PersonalRatingTargetAsync(',1)[1].split('internal async Task<List<SeasonInfo>>',1)[0]
  self.assertIn('var eligible = AnimeSourceForItem(_library, local).Length == 0',section)
  self.assertNotIn('ReadNfo(',section)
  self.assertNotIn('MalId',section)
  self.assertNotIn('GetItemList(',section)
  self.assertEqual(section.count('await PersonalRatingTargetAsync(caller, itemId, cancel)'),2)
  self.assertIn('if (!eligible) throw new UnauthorizedAccessException',section)
  roles=SERVICE.split('private static string AnimeSourceForLibraryMembership(',1)[1]
  for role, result in [('anime_pl','lektor'),('anime_eng','original'),('anime_both','both')]:
   self.assertIn(f'"{role}" => "{result}"',roles)
  self.assertIn('"other" => string.Empty',roles)
 def test_rating_only_confirmed_by_native_api(self):
  section=SERVICE.split('public async Task<double?> SetPersonalRatingAsync',1)[1].split('internal async Task<List<SeasonInfo>>',1)[0]
  self.assertIn('JsonSerializer.Serialize(new { Rating = score.Value })',section)
  self.assertIn('Get(saved.RootElement, "Rating")',section)
  self.assertNotIn('LastPlayedDate',section)
  self.assertNotIn('PlaybackPositionTicks',section)
  self.assertNotIn('CommunityRating',section)
 def test_controller_and_layout(self):
  self.assertIn('[HttpGet("api/item/{id:guid}/rating")]\n    [Authorize]',CONTROLLER)
  section=CONTROLLER.split('[HttpPost("api/item/{id:guid}/rating")]',1)[1].split('[HttpGet',1)[0]
  self.assertIn('[Authorize]',section)
  self.assertIn('if(request.SeasonId.HasValue)return BadRequest',section)
  mount=DETAILS.split('function mountPersonalRating',1)[1].split('function createPersonalRating',1)[0]
  self.assertIn('row.prepend(ctx.node)',mount)
  self.assertIn("page.querySelector('.itemMiscInfo-primary')",mount)
  self.assertNotIn(".itemMiscInfo'",mount)
  self.assertIn('target?.eligible!==true',DETAILS)
  self.assertIn('mediaInfoItem mf-detail-personal-rating',DETAILS)
  self.assertIn('width:max-content!important',CSS)
  self.assertIn('width:78px!important',CSS)
  self.assertIn('clip-path:inset(50%)',CSS)
