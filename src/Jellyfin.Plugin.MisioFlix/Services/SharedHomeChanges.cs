using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.MisioFlix.Services;

// Bounded, coalescing change queue. No BaseItem or personal data retained.
// While work is pending/in flight, the shared file is not a ready generation.
internal sealed class SharedHomeChanges
{
    internal sealed record Batch(bool Full, Guid[] Ids);
    private const int MaxPending = 2048;
    private readonly object _gate = new();
    private readonly HashSet<Guid> _ids = new();
    private bool _full = true, _working, _published;
    private long _revision;
    internal long? ReadyRevision { get { lock (_gate) return _published && !_working && !_full && _ids.Count == 0 ? _revision : null; } }
    internal bool IsReady => ReadyRevision.HasValue;
    internal void Add(Guid id)
    {
        if (id == Guid.Empty) { RequestFull(); return; }
        lock (_gate)
        {
            if (_full) return;
            _revision++;
            _ids.Add(id);
            if (_ids.Count > MaxPending) { _full = true; _ids.Clear(); }
        }
    }
    internal void RequestFull()
    { lock (_gate) { _revision++; _full = true; _ids.Clear(); _published = false; } }
    internal Batch? Take()
    {
        lock (_gate)
        {
            if (_working || (!_full && _ids.Count == 0)) return null;
            var batch = new Batch(_full, _ids.ToArray());
            _full = false; _ids.Clear(); _working = true; return batch;
        }
    }
    internal void Finish(Batch batch, bool success)
    {
        lock (_gate)
        {
            _working = false;
            if (success) { _revision++; _published = true; return; }
            _published = false;
            if (batch.Full) { _full = true; _ids.Clear(); }
            else if (!_full)
            {
                _ids.UnionWith(batch.Ids);
                if (_ids.Count > MaxPending) { _full = true; _ids.Clear(); }
            }
        }
    }
}
