"""Static source contracts; executable backend tests are in UnitedCatalogFixtures."""
from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=ROOT/'Services';W=ROOT/'Web'
class UnitedIncrementalReview(unittest.TestCase):
 def test_details_do_not_scan_two_catalogues(self):
  source=(S/'MisioFlixCatalogService.cs').read_text();controller=(ROOT/'Controllers/MisioFlixController.cs').read_text()
  self.assertIn('targetItem.HasValue ? $"&Ids={targetItem.Value:N}&CollapseBoxSetItems=false"',source)
  self.assertIn('targetItem.HasValue && guid != targetItem.Value',source)
  self.assertIn('targetItem.HasValue ? 1 : pageSize',source)
  detail=controller.split('[HttpGet("api/item/{id:guid}")]',1)[1].split('catch (UnauthorizedAccessException)',1)[0]
  self.assertIn('ReadForAuthenticatedUserAsync(Request, cancellationToken, targetItem:id)',detail)
  self.assertIn('ReadSeasonsAsync(Request,id,cancellationToken,item)',detail)
  season=source.split('internal async Task<List<SeasonInfo>> ReadSeasonsAsync',1)[1].split('public async Task<List<EpisodeInfo>>',1)[0]
  self.assertIn('SameGuid(authorizedSeries.id, seriesId)',season)
  self.assertIn('targetItem:seriesId',season)
  self.assertNotIn('ReadForAuthenticatedUserAsync(caller, cancel)',season)
  self.assertIn('Shows/{seriesId}/Seasons?UserId=',season)
 def test_native_rating_patch_requires_independent_proof(self):
  proof=(S/'MisioFlixUnitedProof.cs').read_text();store=(S/'UnitedCatalogStore.cs').read_text();clock=(S/'UnitedSourceClock.cs').read_text()
  for term in ('PageDigest(path,items,true)!=check.RatingIndependentHash','p.Name!="Rating"','ResumeDigest(resume)!=previous.Resume','UnitedExternalStamp(uid,exceptNativeRatings:true)!=previous.NativeIndependent','UnitedSourceClock.Current(scope.Profile)!=clock','clock.Native==previous.NativeRevision','clock.History','NativeRatings=allRatings'):
   self.assertIn(term,proof)
  self.assertIn('Profiles[id]=NonManualProfiles[id]=HistoryProfiles[id]=++sequence',clock)
  for term in ('if(!entries.TryGetValue(id,out var old))continue','row["anime"]?.GetValue<bool>()!=false','card["userRating"]','facts["rating"]','rating_known','patch.NativeRatings','patch.Scope==scope'):
   self.assertIn(term,store)
  self.assertIn('if(!same)input.Clear();return same;',proof)
 def test_native_home_decorations_join_united(self):
  local=(W/'local-watch.js').read_text();flags=(W/'language-flags.js').read_text()
  self.assertIn('if(owned.length||homeNative.length)',local)
  self.assertIn('[...owned,...homeNative].map(r=>r.id)',local)
  self.assertIn("r.kind==='native'&&source.has(r.id)",local)
  self.assertIn('picked.some(([,targets])=>isOwned(targets))||/^#\\/(?:home)?',flags)
  self.assertIn('!found.has(id)&&!isOwned(targets)',flags)
