from pathlib import Path
import unittest

R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
class IdleMemory294(unittest.TestCase):
 def test_only_expired_detail_cache(self):
  code=(R/'Services/MisioFlixCatalogService.cs').read_text()
  trim=code.split('internal static (int Nfo, int Seasons) TrimIdleMetadata',1)[1].split('public async Task ResetPerformanceCachesAsync',1)[0]
  for token in ('TimeSpan.FromHours(1)','Volatile.Read(ref pair.Value.LastUsed) <= cutoff','ParsedNfoCache.TryRemove(pair)','SeasonProbes.TryRemove(pair)','if (busy()) return','cancel.ThrowIfCancellationRequested()'):
   self.assertIn(token,trim)
  for token in ('Clear(', 'DropMemory', 'GC.Collect', '_startupCatalog', '_sharedHomeCatalog', 'WatchlistMalMappingIndex', 'OwnCatalogFingerprintCache', 'File.', '_history'):
   self.assertNotIn(token,trim)
  self.assertEqual(code.count('Interlocked.Exchange(ref cached.LastUsed'),1)
  self.assertIn('Interlocked.Exchange(ref parsed.LastUsed',code)
  self.assertIn('Interlocked.Exchange(ref probe.LastUsed',code)
 def test_native_idle_guards_and_schedule(self):
  code=(R/'Services/MisioFlixCatalogWarmupHostedService.cs').read_text()
  busy=code.split('private bool MemoryBusy(bool requireIdle)',1)[1].split('internal object RunMemoryMaintenanceNow',1)[0]
  for token in ('AddMinutes(-5)','_library.IsScanRunning','_nfo.IsBusy','!Changes.IsReady','task.State != TaskState.Idle','session.NowPlayingItem is not null','session.LastActivityDate > cutoff','session.LastPlaybackCheckIn > cutoff'):
   self.assertIn(token,busy)
  schedule=code.split('private void TryMemoryMaintenance',1)[1].split('private bool Busy()',1)[0]
  self.assertIn('nextCheck = now.AddMinutes(15)',schedule)
  self.assertIn('RunMemoryMaintenance(requireIdle: true, cancel)',schedule)
  run=code.split('private string RunMemoryMaintenance',1)[1].split('private void TryMemoryMaintenance',1)[0]
  self.assertLess(run.index('if (MemoryBusy(requireIdle))'),run.index('TrimIdleMetadata(CheckBusy, cancel)'))
  self.assertIn('MemoryBusy(requireIdle)',run)
  self.assertIn('Interlocked.CompareExchange(ref _memoryRunning, 1, 0)',run)
  self.assertIn('Volatile.Write(ref _memoryRunning, 0)',run)
  self.assertIn('if (queued && !completed) Interlocked.Exchange(ref _memoryRequested, 1)',run)
  self.assertIn('RunMemoryMaintenance(requireIdle: false, cancel)',code)
  self.assertIn('requireIdle && (session.LastActivityDate > cutoff',busy)
  self.assertNotIn('GC.Collect',run)
  self.assertIn('TryMemoryMaintenance(stoppingToken, ref nextMemoryCheck, ref nextManualMemoryCheck)',code)
 def test_admin_queue_and_configuration(self):
  ctrl=(R/'Controllers/MisioFlixDiagnosticsController.cs').read_text()
  self.assertIn('Authorize(Policy = Policies.RequiresElevation)',ctrl)
  self.assertIn('[HttpPost("memory-maintenance")]',ctrl)
  self.assertIn('RequestMemoryMaintenance()',ctrl)
  self.assertIn('immediate ? maintenance.RunMemoryMaintenanceNow(cancel)',ctrl)
  self.assertIn('[FromQuery] bool immediate = false',ctrl)
  ui=(R/'Web/configPage.html').read_text()
  self.assertIn('Zleć porządkowanie przy bezczynności',ui)
  self.assertIn('Wykonaj konserwację teraz',ui)
  self.assertIn("'?immediate=true'",ui)
  self.assertIn("request('POST',true)",ui)
  self.assertIn('AutoTrimIdleMemory=selected',ui)
  request=ui.split("const memoryMaintenance=",1)[1].split("function show(data)",1)[0]
  self.assertIn("Authorization:'MediaBrowser",request)
  self.assertIn('Token="',request)
  self.assertIn('fetch(url,{method,headers,cache:',request)
  self.assertNotIn("'X-Emby-Token':token",request)
  self.assertIn('AutoTrimIdleMemory { get; set; } = true;', (R/'Configuration/PluginConfiguration.cs').read_text())
