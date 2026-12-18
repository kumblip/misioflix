from pathlib import Path
import unittest

R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
class DockerMemoryRestart312(unittest.TestCase):
 def setUp(self):
  self.code=(R/'Services/MisioFlixMemoryRestart.cs').read_text()
 def test_safe_deployment_and_graceful_exit(self):
  for token in ('OperatingSystem.IsLinux()', 'Environment.ProcessId == 1', 'GetEnvironmentVariable("MISIOFLIX_DOCKER_RESTART") == "1"', 'if (!DockerRestartAllowed) return;', '_lifetime.StopApplication()', 'ApplicationStopping.IsCancellationRequested', 'File.Move(tmp, _memoryRestartMarker, overwrite: true)'):
   self.assertIn(token,self.code)
  for forbidden in ('GC.Collect(', 'Environment.Exit(', 'Process.Start(', 'Process.Kill(', '/var/run/docker.sock', 'ShouldRestart = true', 'TrimIdleMetadata('):
   self.assertNotIn(forbidden,self.code)
  old=(R/'Services/MisioFlixCatalogService.cs').read_text()
  self.assertNotIn('TrimIdleMetadata',old)
  self.assertNotIn('LastUsed',old)
 def test_activity_and_busy_guards(self):
  for token in ('TimeSpan.FromMinutes(40)', '_library.IsScanRunning', '_nfo.IsBusy', '!Changes.IsReady', 'task.State != TaskState.Idle', 'session.NowPlayingItem is not null', 'session.LastActivityDate', 'session.LastPlaybackCheckIn', 'now - _lastObservedActivity < MinimumIdle'):
   self.assertIn(token,self.code)
  run=self.code.split('private void TryMemoryMaintenance',1)[1]
  self.assertIn('lock (_memoryGate)',run)
  self.assertIn('MemoryBlocker(now, requireIdle: !immediate)',run)
  self.assertIn('MemoryBlocker(DateTimeOffset.UtcNow, requireIdle: !immediate)',run)
  self.assertLess(run.index('MemoryBlocker(DateTimeOffset.UtcNow'),run.index('_lifetime.StopApplication()'))
  self.assertIn('if (!immediate && uptime < MinimumUptime)',run)
  self.assertIn('if (immediate) _memoryRequest = 0;',run)
  self.assertIn('now > _immediateExpiry',run)
 def test_threshold_baseline_and_schedule(self):
  for token in ('/proc/meminfo','MemTotal:', 'WorkingSet64', '100.0 * bytes / total', 'TimeSpan.FromMinutes(5)', 'sample.Percent < threshold', 'if (!_autoArmed)', '_nextAutoCheck = now.AddMinutes(15)', '_armedThreshold != threshold', 'if (HostMemory.Value <= 0)'):
   self.assertIn(token,self.code)
  self.assertIn('TryMemoryMaintenance(stoppingToken)',(R/'Services/MisioFlixCatalogWarmupHostedService.cs').read_text())
  self.assertIn('ProcessStarted.Value > last.ProcessStartedUtc',self.code)
 def test_admin_and_configuration(self):
  ctrl=(R/'Controllers/MisioFlixDiagnosticsController.cs').read_text()
  self.assertIn('Authorize(Policy = Policies.RequiresElevation)',ctrl)
  self.assertIn('[HttpPost("memory-maintenance")]',ctrl)
  self.assertIn('maintenance.RequestMemoryMaintenance(immediate)',ctrl)
  self.assertIn('[FromQuery] bool immediate = false',ctrl)
  config=(R/'Configuration/PluginConfiguration.cs').read_text()
  self.assertIn('AutoRestartIdleMemory { get; set; } = false;',config)
  self.assertIn('MemoryRestartThresholdPercent { get; set; } = 15;',config)
  ui=(R/'Web/configPage.html').read_text()
  for token in ('Wykonaj konserwację teraz','Zleć restart przy 40 min bezczynności','MISIOFLIX_DOCKER_RESTART=1',"'?immediate=true'","request('POST',true)","saveSetting('AutoRestartIdleMemory'","saveSetting('MemoryRestartThresholdPercent'","window.confirm","Authorization:'MediaBrowser",'Token="','fetch(url,{method,headers,cache:'):
   self.assertIn(token,ui)
