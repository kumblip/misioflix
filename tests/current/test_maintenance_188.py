from pathlib import Path
import unittest
R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=(R/'Services/MisioFlixMaintenanceSchedule.cs').read_text()
L=(R/'Services/MisioFlixCatalogService.cs').read_text()
N=(R/'Services/MisioFlixNfoCollectionsService.cs').read_text()
I=(R/'Services/ScriptInjection.cs').read_text()
P=(R/'Web/configPage.html').read_text()
class Maintenance188(unittest.TestCase):
 def test_schedule_persisted_success_and_manual(self):
  self.assertIn('TimeSpan.FromDays(3)',S)
  self.assertIn('TimeSpan.FromHours(6)',S)
  self.assertIn('RetryAllowed(_lastLanguageAutomaticAttemptUtc',L)
  self.assertIn('RetryAllowed(_lastAutomaticAttemptUtc',N)
  self.assertIn('IsDue(status.updatedUtc',S)
  self.assertIn('onlyIfDue: true',S)
  self.assertIn('ledger.LastSuccessfulSyncUtc ?? ledger.LastFullParseUtc',N)
  self.assertIn('if (canRemove && invalidNfo == 0) ledger.LastSuccessfulSyncUtc',N)
  self.assertIn('onlyIfDue = false',L)
  self.assertIn('onlyIfDue = false',N)
 def test_language_native_readonly_and_atomic(self):
  scan=L.split('internal async Task<LanguageFlagIndexStatus> RefreshLanguageFlagsNativeAsync',1)[1].split('private sealed class TrackAvailability',1)[0]
  self.assertIn('GetStaticMediaSources(item, false)',scan)
  self.assertNotIn('GetJsonAsync(',scan)
  self.assertIn('LanguageFlagsGate.WaitAsync(0, cancel)',scan)
  self.assertLess(scan.index('SaveLanguageIndexUnderGateAsync'),scan.index('_languageIndex = new LanguageIndexSnapshot(fresh, refreshedUtc)'))
  self.assertIn('incomplete.Contains(key)',scan)
  self.assertIn('Limit = 50001',scan)
 def test_admin_and_compatibility(self):
  for k in ('mf-language-index-auto','mf-nfo-collections-auto','mf-language-index-refresh','mf-nfo-collections-sync','WebLocalWatchEnabled','WebDiagnosticsEnabled'):
   self.assertIn(k,P)
  self.assertIn('config.WebDiagnosticsEnabled',I)
  self.assertIn('config.WebLocalWatchEnabled',I)
  self.assertIn('if (hadEncoding) ctx.Request.Headers["Accept-Encoding"] = encoding;',I)
  self.assertIn('grid-template-columns:repeat(2,minmax(0,1fr))',P)
  self.assertIn('mf-config-collapse[open]',P)
