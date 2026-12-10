"""Retention contracts; actual C# compilation/integration is required in CI."""
from pathlib import Path
import unittest
R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
H=(R/'Web/home.js').read_text(); C=(R/'Controllers/MisioFlixController.cs').read_text(); S=(R/'Services/MisioFlixCatalogService.cs').read_text(); START=(R/'Services/MisioFlixStartupCatalog.cs').read_text()
class Retention267(unittest.TestCase):
 def test_no_idle_eviction_of_catalog_or_payload(self):
  retained=H.split('function trimRetainedHome(',1)[1].split('function restoreProposalPages(',1)[0]
  self.assertIn('entry.identity!==identity||entry.scope!==scope',retained);self.assertNotIn('Date.now()',retained)
  self.assertNotIn('HOME_RETAIN_MS',H)
  trim=H.split('function trimSharedCards()',1)[1].split('function saveSharedCard(',1)[0]
  self.assertNotIn('Date.now()',trim)
  self.assertIn('SHARED_CARD_BYTES',trim)
 def test_authorized_shelf_batch_and_collection(self):
  batch=C.split('public async Task<IActionResult> HomeShelvesSync(',1)[1].split('private static readonly JsonSerializerOptions CardSyncJson',1)[0]
  self.assertLess(batch.index('ReadHomeShelvesAsync(Request'),batch.index('ShelfCardSyncPacket('))
  self.assertIn('input.Known.Count > 300',batch)
  self.assertIn('private, no-store',batch)
  coll=C.split('public async Task<IActionResult> HomeCollections(',1)[1].split('[HttpGet(',1)[0]
  self.assertLess(coll.index('ReadHomeCollectionsAsync(Request'),coll.index('ShelfCardSyncResponse('))
  self.assertIn('private, no-store',coll)
 def test_semantic_import_not_export_timestamp(self):
  sig=S.split('private static (Dictionary<int,string> Statuses',1)[1].split('private sealed class WatchlistImportBusyException',1)[0]
  for field in ('Statuses=statuses.OrderBy','Dates=dates.OrderBy','LegacyDates=archive?.PlanDates','Complete=archive?.Complete==true'):self.assertIn(field,sig)
  self.assertNotIn('ExportedAtUtc',sig)
  block=S.split('private async Task ImportMalWatchlistAsync(',1)[1].split('var resultSignature=',1)
  self.assertIn('freshLightCatalog is null && previous is not null',block[0])
  self.assertIn('previous.Input==input.Signature',block[0])
  self.assertIn('previous.Result!=resultSignature',block[1])
  self.assertIn('LegacyNonPlan=legacyNonPlan.OrderBy',block[1])
  self.assertIn('LegacyPlanDates=legacyPlanDates.OrderBy',block[1])
  self.assertIn('_mal.LinkedMalAccountId(userId)!=linked',block[0])
 def test_mal_only_refresh_does_not_require_catalog_projection(self):
  block=START.split("public async Task<object> ReadStartupMalAsync(",1)[1].split("// A view-bound",1)[0]
  self.assertIn("AuthenticatedUserAsync",block);self.assertIn("return StartupMal(userId)",block)
  self.assertNotIn("ReadForAuthenticatedUserAsync",block)
  self.assertNotIn("RefreshStartupCatalogAsync",START)
