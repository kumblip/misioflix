namespace MisioFlix.United.Development;

internal enum ItemAddressKind { Unknown, Movie, Series, Season, Episode }
internal readonly record struct ItemAddress(ItemAddressKind Kind,Guid Id,Guid SeriesId)
{
    // The producer rereads the family. Deleting a child is never deleting its root.
    internal Guid Root => Id==Guid.Empty ? Guid.Empty : Kind switch
    {
        ItemAddressKind.Movie or ItemAddressKind.Series => Id,
        ItemAddressKind.Season or ItemAddressKind.Episode => SeriesId,
        _ => Guid.Empty
    };
}
internal enum IngressState { New, Capturing, Faulted, Stopped }
internal enum IngressResult { Recorded, Duplicate, Gap, Offline, Faulted, Unchanged, Superseded }

/// <summary>Durable notification intake only. Capturing is not a completeness or ACL proof.</summary>
internal sealed partial class EventIngress(EngineStore store,Guid server)
{
    private readonly object _gate=new();
    private volatile IngressState _state=IngressState.New;
    // Invalidate before acquiring _gate or waiting for the SQLite writer.
    // The guard itself must never acquire either lock. A global per-ingress
    // epoch is deliberately conservative across profiles and on no-op events.
    private object _observationEpoch=new();
    private int _operations;
    internal Guid Server=>server;
    private void BeginOperation()
    {
        Interlocked.Increment(ref _operations);
        Interlocked.Exchange(ref _observationEpoch,new object());
    }
    private void EndOperation()=>Interlocked.Decrement(ref _operations);
    internal Func<bool>? CaptureObservationGuard()
    {
        var epoch=Volatile.Read(ref _observationEpoch);
        bool Current()=>_state==IngressState.Capturing&&Volatile.Read(ref _operations)==0&&
            ReferenceEquals(Volatile.Read(ref _observationEpoch),epoch);
        return Current()?Current:null;
    }
    private long _recorded,_duplicates,_gaps,_failures;
    internal IngressState Status { get { lock(_gate)return _state; } }
    internal (long Recorded,long Duplicates,long Gaps,long Failures) Counters
    { get { lock(_gate)return (_recorded,_duplicates,_gaps,_failures); } }
    internal void Start()
    {
        BeginOperation();
        try
        {
            lock(_gate)
            {
                if(_state!=IngressState.New)throw new InvalidOperationException("Ingress is single use");
                try{store.Initialize();store.MarkServerRestart(server);_state=IngressState.Capturing;}
                catch{_state=IngressState.Faulted;_failures++;throw;}
            }
        }
        finally{EndOperation();}
    }
    // Used only by a future host which will check Status at its processing/publication boundary.
    // A failed append can never be treated as an acknowledged event, even if marking the gap fails.
    private IngressResult Fail()
    {
        _state=IngressState.Faulted;_failures++;
        try{store.MarkServerGap(server,GapReason.Unknown);_gaps++;}catch{_failures++;}
        return IngressResult.Faulted;
    }
    private IngressResult Run(Func<IngressResult> action)
    {
        BeginOperation();
        try
        {
            lock(_gate)
            {
                if(_state==IngressState.Faulted)return IngressResult.Faulted;
                if(_state!=IngressState.Capturing)return IngressResult.Offline;
                try{return action();}catch(Exception){return Fail();}
            }
        }
        finally{EndOperation();}
    }
    private IngressResult Append(Scope scope,Domain domain,ItemAddress item,Guid? stableEventId)
    {
        // Jellyfin notifications do not supply a durable event ID in the existing adapter.
        // Never deduplicate by root alone: repeated progress updates are separate changes.
        var id=stableEventId??Guid.NewGuid();
        var result=store.Append(scope,new Change(id,domain,EventKind.Invalidate,item.Root,item.Id));
        switch(result)
        {
            case AppendResult.Added:_recorded++;return IngressResult.Recorded;
            case AppendResult.Duplicate:_duplicates++;return IngressResult.Duplicate;
            case AppendResult.Gap:
                _gaps++;
                return IngressResult.Gap;
            default:throw new InvalidOperationException("Unknown append result");
        }
    }
    private IngressResult Gap(Guid? profile)
    {
        if(profile is Guid p&&p!=Guid.Empty)store.MarkGap(new Scope(server,p),GapReason.Unknown);
        else store.MarkServerGap(server,GapReason.Unknown);
        _gaps++;return IngressResult.Gap;
    }
    internal IngressResult Library(ItemAddress item,Guid? stableEventId=null)=>Run(()=>
        item.Root==Guid.Empty?Gap(null):Append(new Scope(server,Guid.Empty),Domain.Metadata,item,stableEventId));
    internal IngressResult Native(Guid profile,ItemAddress item,Guid? stableEventId=null)=>Run(()=>
        profile==Guid.Empty?Gap(null):item.Root==Guid.Empty?Gap(profile):Append(new Scope(server,profile),Domain.NativeUser,item,stableEventId));
    // Unknown collection identity, account/policy changes or source coverage loss.
    internal IngressResult Uncertain(Guid? profile=null)=>Run(()=>Gap(profile));
    internal void Stop()
    {
        BeginOperation();
        try
        {
            lock(_gate)
            {
                if(_state==IngressState.Stopped)return;
                if(_state==IngressState.New){_state=IngressState.Stopped;return;}
                bool faulted=_state==IngressState.Faulted;
                _state=IngressState.Stopped;
                try{store.MarkServerRestart(server);}
                catch{_state=IngressState.Faulted;_failures++;throw;}
                if(faulted)_state=IngressState.Faulted;
            }
        }
        finally{EndOperation();}
    }
}
