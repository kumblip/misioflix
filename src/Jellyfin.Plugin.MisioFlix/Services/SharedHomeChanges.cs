using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.MisioFlix.Services;

// Bounded, coalescing change queue. No BaseItem or personal data retained.
// While a scan/change/quiet period is active, the shared file is not a ready generation.
internal sealed class SharedHomeChanges
{
    internal sealed record Batch(bool Full, bool Reconcile, Guid[] Ids, long Revision, string FullReason);
    internal static readonly TimeSpan LibraryQuietPeriod = TimeSpan.FromMinutes(5);
    private const int MaxPending = 2048;
    private readonly object _gate = new();
    private readonly HashSet<Guid> _ids = new();
    private readonly TimeProvider _clock;
    private bool _full = true, _reconcile, _working, _published, _scanRunning;
    private string _fullReason = "startup";
    private long _revision;
    private long? _lastLibraryChange;
    internal SharedHomeChanges(TimeProvider? clock = null) { _clock = clock ?? TimeProvider.System; }

    private bool QuietLocked => !_scanRunning &&
        (!_lastLibraryChange.HasValue || _clock.GetElapsedTime(_lastLibraryChange.Value) >= LibraryQuietPeriod);
    internal long? ReadyRevision { get { lock (_gate) return QuietLocked && _published && !_working && !_full && !_reconcile && _ids.Count == 0 ? _revision : null; } }
    internal bool IsReady => ReadyRevision.HasValue;

    private void NoteLibraryChangeLocked()
    {
        _lastLibraryChange = _clock.GetTimestamp();
        _revision++;
    }
    // A scan may run without emitting a relevant item event (or start between
    // polls). Both transitions invalidate readers and restart the quiet period.
    internal void ObserveScan(bool running)
    {
        lock (_gate)
        {
            if (_scanRunning == running) return;
            _scanRunning = running;
            NoteLibraryChangeLocked();
            // Even a scan without item events must verify the lightweight inventory.
            if (!_full) _reconcile = true;
        }
    }
    internal void NoteLibraryChange() { lock (_gate) NoteLibraryChangeLocked(); }
    internal void ReconcileLibrary()
    {
        lock (_gate)
        {
            NoteLibraryChangeLocked();
            if (!_full) _reconcile = true;
        }
    }
    internal void Add(Guid id)
    {
        lock (_gate)
        {
            // Duplicate IDs and events during a pending full rebuild must
            // still restart the five-minute quiet period.
            NoteLibraryChangeLocked();
            if (_full) return;
            if (id == Guid.Empty) { _full = true; _fullReason = "unknown item ID"; _reconcile = false; _ids.Clear(); return; }
            _ids.Add(id);
            if (_ids.Count > MaxPending) { _full = true; _fullReason = "change queue limit"; _reconcile = false; _ids.Clear(); }
        }
    }
    // Startup/config/reset invalidation is not a library event. Repeated polls
    // must not postpone work indefinitely while a full rebuild is pending.
    internal void RequestFull(bool libraryChange = false, string reason = "explicit invalidation")
    {
        lock (_gate)
        {
            if (libraryChange) NoteLibraryChangeLocked();
            else _revision++;
            _full = true; _fullReason = reason; _reconcile = false; _ids.Clear(); _published = false;
        }
    }
    internal Batch? Take()
    {
        lock (_gate)
        {
            if (!QuietLocked || _working || (!_full && !_reconcile && _ids.Count == 0)) return null;
            var batch = new Batch(_full, _reconcile, _ids.ToArray(), _revision, _fullReason);
            _full = false; _reconcile = false; _ids.Clear(); _working = true; return batch;
        }
    }
    // The global native inventory supplies identifiers/revisions, not catalog rows.
    // Always include explicit events (NFO changes may not update native dates).
    internal static HashSet<Guid> ReconcileIds(IReadOnlyDictionary<Guid, StartupCatalogRow> previous,
        IReadOnlyDictionary<Guid, string> current, IEnumerable<Guid> explicitIds)
    {
        var changed = explicitIds.ToHashSet();
        foreach (var (id, revision) in current)
            if (!previous.TryGetValue(id, out var row) || row.SharedNativeRevision != revision) changed.Add(id);
        foreach (var id in previous.Keys)
            if (!current.ContainsKey(id)) changed.Add(id);
        return changed;
    }
    private bool CanContinueLocked(Batch batch) => _working && batch.Revision == _revision && QuietLocked;
    internal bool CanContinue(Batch batch) { lock (_gate) return CanContinueLocked(batch); }

    // The expensive projection and temp-file serialization happen outside this
    // gate. Serialize the final atomic move against event invalidation only.
    internal bool TryCommit(Batch batch, Action commit)
    {
        lock (_gate)
        {
            if (!CanContinueLocked(batch)) return false;
            commit();
            return true;
        }
    }
    internal void Finish(Batch batch, bool success)
    {
        lock (_gate)
        {
            _working = false;
            if (success) { _revision++; _published = true; return; }
            _published = false;
            if (batch.Full) { if (!_full) _fullReason = batch.FullReason; _full = true; _reconcile = false; _ids.Clear(); }
            else if (!_full)
            {
                _reconcile |= batch.Reconcile;
                _ids.UnionWith(batch.Ids);
                if (_ids.Count > MaxPending) { _full = true; _fullReason = "change queue limit"; _reconcile = false; _ids.Clear(); }
            }
        }
    }
}
