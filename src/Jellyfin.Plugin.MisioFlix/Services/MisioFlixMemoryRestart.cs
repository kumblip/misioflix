using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogWarmupHostedService
{
    // Deployment opt-in: the official image runs Jellyfin as PID 1; Docker
    // must independently have restart: unless-stopped (or always). Never
    // access the Docker socket, spawn commands, kill a process, or drop caches.
    private static readonly bool DockerRestartAllowed = OperatingSystem.IsLinux() &&
        Environment.ProcessId == 1 &&
        Environment.GetEnvironmentVariable("MISIOFLIX_DOCKER_RESTART") == "1";

    private readonly IHostApplicationLifetime _lifetime;
    private readonly string _memoryRestartMarker;
    private readonly object _memoryGate = new();
    private static readonly TimeSpan MinimumIdle = TimeSpan.FromMinutes(40);
    private static readonly TimeSpan MinimumUptime = TimeSpan.FromMinutes(40);
    private static readonly TimeSpan BaselineDelay = TimeSpan.FromMinutes(5);
    private static readonly Lazy<long> HostMemory = new(ReadHostMemory);
    private static readonly Lazy<DateTimeOffset> ProcessStarted = new(() =>
    {
        using var process = Process.GetCurrentProcess();
        return new DateTimeOffset(process.StartTime).ToUniversalTime();
    });
    private sealed record RestartMarker(DateTimeOffset RequestedUtc, DateTimeOffset ProcessStartedUtc,
        long WorkingSetBefore, double PercentBefore, string Mode);
    private RestartMarker? _lastMemoryRestart;
    private bool _markerLoaded;
    private int _memoryRequest; // 0 none, 1 idle, 2 explicit now
    private DateTimeOffset _immediateExpiry, _nextAutoCheck, _nextManualCheck;
    private DateTimeOffset _lastObservedActivity;
    private bool _monitoringMemory, _memoryStopping, _autoArmed;
    private int _armedThreshold;
    private string? _memoryOutcome;

    private static int MemoryThreshold => Math.Clamp(Plugin.Instance?.Configuration.MemoryRestartThresholdPercent ?? 15, 5, 90);

    private static long ReadHostMemory()
    {
        if (!OperatingSystem.IsLinux()) return 0;
        try
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                {
                    var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    return fields.Length == 3 && fields[2] == "kB" &&
                        long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var kib) &&
                        kib > 0 && kib <= long.MaxValue / 1024 ? kib * 1024 : 0;
                }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return 0;
    }

    private static (long Bytes, double Percent) SampleMemory()
    {
        using var process = Process.GetCurrentProcess();
        var bytes = process.WorkingSet64;
        var total = HostMemory.Value;
        return (bytes, total > 0 ? 100.0 * bytes / total : 0);
    }

    // Runs only while monitoring is enabled or an idle request is queued.
    // Remember activity even when the session subsequently disappears.
    private void ObserveMemoryActivity(DateTimeOffset now)
    {
        foreach (var session in _sessions.Sessions)
        {
            if (session.NowPlayingItem is not null)
                _lastObservedActivity = now;
            else
            {
                var activity = session.LastActivityDate > session.LastPlaybackCheckIn
                    ? session.LastActivityDate : session.LastPlaybackCheckIn;
                if (activity > _lastObservedActivity.UtcDateTime)
                    _lastObservedActivity = new DateTimeOffset(DateTime.SpecifyKind(activity, DateTimeKind.Utc));
            }
        }
    }

    private string? MemoryBlocker(DateTimeOffset now, bool requireIdle)
    {
        if (ResetPause || _library.IsScanRunning || _nfo.IsBusy ||
            (Plugin.Instance?.Configuration.WebHomeEnabled == true && !Changes.IsReady))
            return "catalog";
        if (_tasks.ScheduledTasks.Any(task => task.State != TaskState.Idle)) return "tasks";
        if (_sessions.Sessions.Any(session => session.NowPlayingItem is not null)) return "playback";
        if (requireIdle)
        {
            ObserveMemoryActivity(now);
            if (now - _lastObservedActivity < MinimumIdle) return "idle";
        }
        return null;
    }

    private void LoadMemoryMarker()
    {
        if (_markerLoaded) return;
        _markerLoaded = true;
        try
        {
            if (File.Exists(_memoryRestartMarker))
                _lastMemoryRestart = JsonSerializer.Deserialize<RestartMarker>(File.ReadAllText(_memoryRestartMarker));
        }
        catch (Exception ex) { _logger.LogWarning(ex, "MisioFlix could not read previous memory restart marker"); }
    }

    private object MemoryMaintenanceStateLocked(string? outcome)
    {
        LoadMemoryMarker();
        var sample = SampleMemory();
        var now = DateTimeOffset.UtcNow;
        return new
        {
            available = DockerRestartAllowed,
            enabled = Plugin.Instance?.Configuration.Enabled == true,
            automatic = Plugin.Instance?.Configuration.AutoRestartIdleMemory == true,
            thresholdPercent = MemoryThreshold,
            workingSet = sample.Bytes,
            totalMemory = HostMemory.Value,
            percent = sample.Percent,
            uptimeMinutes = Math.Max(0, (now - ProcessStarted.Value).TotalMinutes),
            idleMinutes = _monitoringMemory ? Math.Max(0, (now - _lastObservedActivity).TotalMinutes) : 0,
            armed = _autoArmed && _armedThreshold == MemoryThreshold,
            queued = _memoryRequest != 0,
            stopping = _memoryStopping,
            last = _lastMemoryRestart,
            restarted = _lastMemoryRestart is { } last && ProcessStarted.Value > last.ProcessStartedUtc,
            outcome = outcome ?? _memoryOutcome
        };
    }

    internal object MemoryMaintenanceState()
    {
        lock (_memoryGate) return MemoryMaintenanceStateLocked(null);
    }

    internal object RequestMemoryMaintenance(bool immediate)
    {
        lock (_memoryGate)
        {
            var now = DateTimeOffset.UtcNow;
            string? refusal = !DockerRestartAllowed ? "unavailable" :
                Plugin.Instance?.Configuration.Enabled != true ? "disabled" :
                _memoryStopping ? "stopping" : null;
            if (refusal is null && immediate)
            {
                try
                {
                    // Explicit admin action skips the inactivity/threshold, not busy guards.
                    refusal = MemoryBlocker(now, requireIdle: false);
                    if (refusal is null && now - ProcessStarted.Value < BaselineDelay) refusal = "startup";
                }
                catch (Exception ex) { _logger.LogWarning(ex, "MisioFlix could not check restart safety"); refusal = "failed"; }
            }
            if (refusal is not null) return MemoryMaintenanceStateLocked(refusal);
            // Schedule on the hosted loop, not in the HTTP request. Recheck safety at execution.
            _memoryRequest = immediate ? 2 : 1;
            _immediateExpiry = now.AddSeconds(30);
            _nextManualCheck = now.AddSeconds(5);
            _memoryOutcome = immediate ? "requested" : "queued";
            return MemoryMaintenanceStateLocked(null);
        }
    }

    private void TryMemoryMaintenance(CancellationToken cancel)
    {
        if (!DockerRestartAllowed) return;
        lock (_memoryGate)
        {
            var config = Plugin.Instance?.Configuration;
            if (config?.Enabled != true)
            {
                _memoryRequest = 0;
                _monitoringMemory = false;
                return;
            }
            if (_memoryStopping || cancel.IsCancellationRequested || _lifetime.ApplicationStopping.IsCancellationRequested) return;
            var automatic = config.AutoRestartIdleMemory;
            if (!automatic && _memoryRequest == 0) { _monitoringMemory = false; _autoArmed = false; return; }
            var now = DateTimeOffset.UtcNow;
            try
            {
                if (!_monitoringMemory)
                {
                    // Conservative if enabled while the server is already running.
                    _lastObservedActivity = now;
                    _nextAutoCheck = now;
                    _monitoringMemory = true;
                }
                ObserveMemoryActivity(now);
                if (_memoryRequest == 2 && now > _immediateExpiry)
                {
                    _memoryRequest = 0;
                    _memoryOutcome = "expired";
                    return;
                }
                var manual = _memoryRequest != 0 && now >= _nextManualCheck;
                var auto = automatic && _memoryRequest == 0 && now >= _nextAutoCheck;
                if (!manual && !auto) return;
                if (manual) _nextManualCheck = now.AddSeconds(30);
                // First baseline at or after five minutes, not during the initial cold start.
                var uptime = now - ProcessStarted.Value;
                if (uptime < BaselineDelay)
                {
                    if (auto) _nextAutoCheck = ProcessStarted.Value + BaselineDelay;
                    _memoryOutcome = "startup";
                    return;
                }
                if (auto) _nextAutoCheck = now.AddMinutes(15);
                var sample = SampleMemory();
                var threshold = MemoryThreshold;
                if (_armedThreshold != threshold) { _autoArmed = false; _armedThreshold = threshold; }
                if (HostMemory.Value > 0 && sample.Percent < threshold) _autoArmed = true;
                var immediate = manual && _memoryRequest == 2;
                if (!manual)
                {
                    if (HostMemory.Value <= 0) { _memoryOutcome = "unknownMemory"; return; }
                    if (sample.Percent < threshold) { _memoryOutcome = "below"; return; }
                    // If cold/settled baseline already exceeds the threshold, don't restart forever.
                    if (!_autoArmed) { _memoryOutcome = "unarmed"; return; }
                }
                if (!immediate && uptime < MinimumUptime) { _memoryOutcome = "startup"; return; }
                var blocker = MemoryBlocker(now, requireIdle: !immediate);
                if (blocker is not null)
                {
                    _memoryOutcome = blocker;
                    // A NOW action must not become an unattended delayed restart.
                    if (immediate) _memoryRequest = 0;
                    return;
                }

                cancel.ThrowIfCancellationRequested();
                if (Plugin.Instance?.Configuration.Enabled != true ||
                    (!manual && Plugin.Instance?.Configuration.AutoRestartIdleMemory != true)) return;
                // Recheck immediately before the shutdown request, after all preparation.
                var marker = new RestartMarker(now, ProcessStarted.Value, sample.Bytes, sample.Percent,
                    manual ? immediate ? "manual-now" : "manual-idle" : "automatic");
                Directory.CreateDirectory(Path.GetDirectoryName(_memoryRestartMarker)!);
                var tmp = _memoryRestartMarker + ".tmp";
                try
                {
                    File.WriteAllText(tmp, JsonSerializer.Serialize(marker));
                    blocker = MemoryBlocker(DateTimeOffset.UtcNow, requireIdle: !immediate);
                    if (blocker is not null)
                    {
                        _memoryOutcome = blocker;
                        if (immediate) _memoryRequest = 0;
                        return;
                    }
                    cancel.ThrowIfCancellationRequested();
                    if (_lifetime.ApplicationStopping.IsCancellationRequested ||
                        Plugin.Instance?.Configuration.Enabled != true ||
                        (!manual && Plugin.Instance?.Configuration.AutoRestartIdleMemory != true)) return;
                    File.Move(tmp, _memoryRestartMarker, overwrite: true);
                }
                finally
                {
                    try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
                _lastMemoryRestart = marker;
                _markerLoaded = true;
                _memoryStopping = true;
                _memoryRequest = 0;
                _memoryOutcome = "stopping";
                _logger.LogInformation("MisioFlix requests graceful Docker restart: mode={Mode}, RSS={Bytes} bytes ({Percent:F2}% of host RAM)", marker.Mode, marker.WorkingSetBefore, marker.PercentBefore);
                // Unlike Jellyfin's internal restart, stopping the generic host without
                // setting ShouldRestart lets the process exit; Docker owns the restart.
                _lifetime.StopApplication();
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _memoryOutcome = "failed";
                if (_memoryRequest == 2) _memoryRequest = 0;
                _logger.LogWarning(ex, "MisioFlix Docker restart skipped/failed");
            }
        }
    }
}
