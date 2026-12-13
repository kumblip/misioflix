using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace MisioFlix.United.Development;

internal enum NfoDeliveryKind { Changed=1,Created=2,Deleted=3,Renamed=4,CoverageLost=5 }
// StagedMatch is deliberately not authoritative, even if all keys match.
internal enum NfoDeliveryClass { Unmapped=1,StagedMatch=2,Boundary=3,CoverageLost=4 }
internal sealed record NfoDeliveryAudit(long Total,long Classified,long Legacy,long StagedMatches,long Unmapped,long Boundaries,long CoverageLost,string Fingerprint);

internal sealed partial class EngineStore
{
    // Bounded counters for actual callbacks. No raw paths or private data.
    // The counter and conservative server gap are one atomic transaction.
    internal void RecordNfoDelivery(Guid server,NfoDeliveryKind kind,string? key=null,string? oldKey=null,bool boundary=false)
    {
        var scope=new Scope(server,Guid.Empty);Validate(scope);
        if(!Enum.IsDefined(kind))throw new ArgumentException("Invalid NFO delivery kind");
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);Ensure(db,tx,scope);
        Run(db,tx,"CREATE TABLE IF NOT EXISTS united_nfo_delivery(server TEXT NOT NULL,kind INTEGER NOT NULL,deliveries INTEGER NOT NULL CHECK(deliveries>0),PRIMARY KEY(server,kind)) WITHOUT ROWID");
        Run(db,tx,"CREATE TABLE IF NOT EXISTS united_nfo_delivery_evidence(server TEXT NOT NULL,kind INTEGER NOT NULL,class INTEGER NOT NULL,deliveries INTEGER NOT NULL CHECK(deliveries>0),PRIMARY KEY(server,kind,class)) WITHOUT ROWID");
        var classification=ClassifyNfoDelivery(db,tx,scope,kind,key,oldKey,boundary);
        Run(db,tx,"INSERT INTO united_nfo_delivery_evidence(server,kind,class,deliveries) VALUES($s,$k,$c,1) ON CONFLICT(server,kind,class) DO UPDATE SET deliveries=deliveries+1",
            ("$s",scope.S),("$k",(int)kind),("$c",(int)classification));
        Run(db,tx,EngineSql.ServerGap,("$s",scope.S),("$reason",(int)GapReason.Unknown));
        Run(db,tx,"INSERT INTO united_nfo_delivery(server,kind,deliveries) VALUES($s,$k,1) ON CONFLICT(server,kind) DO UPDATE SET deliveries=deliveries+1",
            ("$s",scope.S),("$k",(int)kind));
        tx.Commit();
    }
    private static bool NfoTableExists(SqliteConnection db,SqliteTransaction tx,string table)
    {
        using var c=Command(db,tx,"SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$n",("$n",table));
        return Convert.ToInt64(c.ExecuteScalar())==1;
    }
    private static bool NfoHash(string? value)=>value is {Length:64}&&value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static NfoDeliveryClass ClassifyNfoDelivery(SqliteConnection db,SqliteTransaction tx,Scope scope,NfoDeliveryKind kind,
        string? key,string? oldKey,bool boundary)
    {
        if(kind==NfoDeliveryKind.CoverageLost)return NfoDeliveryClass.CoverageLost;
        if(boundary)return NfoDeliveryClass.Boundary;
        if(!NfoHash(key)||kind==NfoDeliveryKind.Renamed&&!NfoHash(oldKey)||
           !NfoTableExists(db,tx,"united_preparation_external_map"))return NfoDeliveryClass.Unmapped;
        bool Matched(string hash)
        {
            // kind=1 is the staging NFO map; never consult it as an
            // authoritative resolver. Empty/unknown roots are unresolved.
            using var c=Command(db,tx,"SELECT root_id FROM united_preparation_external_map WHERE server=$s AND kind=1 AND source_key=$k LIMIT 4097",
                ("$s",scope.S),("$k",hash));
            using var r=c.ExecuteReader();int count=0;
            while(r.Read())
                if(++count>4096||!Guid.TryParseExact(r.GetString(0),"N",out var root)||root==Guid.Empty)return false;
            return count>0;
        }
        return Matched(key!)&&(kind!=NfoDeliveryKind.Renamed||Matched(oldKey!))?NfoDeliveryClass.StagedMatch:NfoDeliveryClass.Unmapped;
    }
    // A fixed-size accounting snapshot. Legacy counters remain explicitly
    // unclassified, not silently upgraded to verified event evidence.
    internal static NfoDeliveryAudit ReadNfoDeliveryAudit(SqliteConnection db,SqliteTransaction tx,Scope scope)
    {
        Validate(scope);if(!scope.IsShared)throw new ArgumentException("NFO audit requires shared scope");
        var totals=new long[5];var counts=new long[5,4];
        if(NfoTableExists(db,tx,"united_nfo_delivery"))
        {
            using var c=Command(db,tx,"SELECT kind,deliveries FROM united_nfo_delivery WHERE server=$s",("$s",scope.S));
            using var r=c.ExecuteReader();while(r.Read())
            {
                int k=r.GetInt32(0);long n=r.GetInt64(1);
                if(k is <1 or >5||n<=0||totals[k-1]!=0)throw new InvalidDataException("Invalid NFO delivery accounting");
                totals[k-1]=n;
            }
        }
        if(NfoTableExists(db,tx,"united_nfo_delivery_evidence"))
        {
            using var c=Command(db,tx,"SELECT kind,class,deliveries FROM united_nfo_delivery_evidence WHERE server=$s",("$s",scope.S));
            using var r=c.ExecuteReader();while(r.Read())
            {
                int k=r.GetInt32(0),j=r.GetInt32(1);long n=r.GetInt64(2);
                if(k is <1 or >5||j is <1 or >4||n<=0||counts[k-1,j-1]!=0||
                   (k==5)!=(j==4))throw new InvalidDataException("Invalid NFO delivery classification");
                counts[k-1,j-1]=n;
            }
        }
        var flat=new long[20];long total=0,classified=0;var byClass=new long[4];
        checked
        {
            for(int k=0;k<5;k++)
            {
                total+=totals[k];long subtotal=0;
                for(int j=0;j<4;j++){var n=counts[k,j];flat[k*4+j]=n;subtotal+=n;byClass[j]+=n;}
                if(subtotal>totals[k])throw new InvalidDataException("NFO delivery classification exceeds total");
                classified+=subtotal;
            }
        }
        var fingerprint=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{version="mf-nfo-delivery-v1",server=scope.S,totals,counts=flat}))).ToLowerInvariant();
        return new(total,classified,total-classified,byClass[1],byClass[0],byClass[2],byClass[3],fingerprint);
    }
    internal long NfoDeliveryCount(Guid server,NfoDeliveryKind kind)
    {
        var scope=new Scope(server,Guid.Empty);Validate(scope);
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        using(var exists=Command(db,tx,"SELECT count(*) FROM sqlite_master WHERE type='table' AND name='united_nfo_delivery'"))
            if(Convert.ToInt64(exists.ExecuteScalar())==0)return 0;
        using var c=Command(db,tx,"SELECT deliveries FROM united_nfo_delivery WHERE server=$s AND kind=$k",("$s",scope.S),("$k",(int)kind));
        return Convert.ToInt64(c.ExecuteScalar()??0L);
    }

    // One notification can affect several families, especially a rename.
    // Append all, or durably invalidate all scopes on this server. Never acknowledge
    // a prefix of an ambiguous or oversized shared notification.
    internal AppendResult AppendNfo(Guid server,IReadOnlyCollection<ItemAddress> addresses)
    {
        var scope=new Scope(server,Guid.Empty);Validate(scope);
        var items=addresses.Distinct().ToArray();
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);Ensure(db,tx,scope);
        var state=Read(db,tx,scope);
        bool unknown=items.Length==0||items.Any(x=>x.Root==Guid.Empty);
        bool overflow=items.Length>4096||items.Length>_pendingLimit-(state.Head-state.Cursor);
        if(unknown||overflow)
        {
            Run(db,tx,EngineSql.ServerGap,("$s",scope.S),("$reason",(int)(unknown?GapReason.Unknown:GapReason.Overflow)));
            tx.Commit();return AppendResult.Gap;
        }
        long seq=state.Head;
        foreach(var item in items)
        {
            Run(db,tx,EngineSql.Append,Args(scope,("$seq",checked(++seq)),("$id",Guid.NewGuid().ToString("N")),
                ("$domain",(int)Domain.Metadata),("$kind",(int)EventKind.Invalidate),
                ("$root",item.Root.ToString("N")),("$source",item.Id.ToString("N"))));
            Run(db,tx,EngineSql.AdvanceHead,Args(scope));
        }
        tx.Commit();return AppendResult.Added;
    }
}
internal sealed partial class EventIngress
{
    internal IngressResult ObserveNfoDelivery(NfoDeliveryKind kind,string? key=null,string? oldKey=null,bool boundary=false)=>Run(()=>
    {
        store.RecordNfoDelivery(server,kind,key,oldKey,boundary);_gaps++;return IngressResult.Gap;
    });
    internal IngressResult Nfo(IReadOnlyCollection<ItemAddress> addresses)=>Run(()=>
    {
        var result=store.AppendNfo(server,addresses);
        if(result==AppendResult.Added){_recorded++;return IngressResult.Recorded;}
        _gaps++;return IngressResult.Gap;
    });
}

// A resolver must prove complete old AND current dependencies, not merely guess
// a movie from the file name. Null/empty = unknown; no paths enter SQLite.
internal sealed class NfoNotifications(EventIngress ingress,Func<string,IReadOnlyCollection<ItemAddress>?> resolve)
{
    internal IngressResult Changed(string path,string? oldPath=null)
    {
        IReadOnlyCollection<ItemAddress>? Resolve(string p)
        {
            if(string.IsNullOrWhiteSpace(p)||!Path.IsPathFullyQualified(p)||
               !Path.GetExtension(p).Equals(".nfo",StringComparison.OrdinalIgnoreCase))return null;
            return resolve(p);
        }
        ItemAddress[] items;
        try
        {
            var current=Resolve(path);
            if(current is null||current.Count==0||current.Count>4096)return ingress.Uncertain();
            var previous=oldPath is null?null:Resolve(oldPath);
            if(oldPath is not null&&(previous is null||previous.Count==0||previous.Count>4096))
                return ingress.Uncertain();
            items=current.Concat(previous??Array.Empty<ItemAddress>()).Distinct().ToArray();
        }
        catch(Exception){return ingress.Uncertain();}
        return ingress.Nfo(items);
    }
    internal IngressResult CoverageLost()=>ingress.Uncertain();
}

// The host supplies the exact configured roots and a verified dependency resolver.
// No startup/DI wiring here. Watchers are hints: directory changes, missed events,
// silent filesystem failures and startup/reconfiguration require source reconciliation.
internal sealed class NfoWatchAdapter(NfoNotifications notifications) : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers=new();
    private bool _used,_disposed;
    internal void Start(IEnumerable<string> roots)
    {
        if(_used||_disposed)throw new InvalidOperationException("Watcher is single use");
        _used=true;
        // A watch set change is never evidence that the new coverage is complete.
        var barrier=notifications.CoverageLost();
        if(barrier!=IngressResult.Gap)throw new InvalidOperationException("NFO capture unavailable");
        try
        {
            var paths=roots.Select(p=>Path.GetFullPath(p)).Distinct(
                OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal).ToArray();
            if(paths.Length==0)throw new ArgumentException("Missing NFO roots");
            foreach(var path in paths)
            {
                if(!Directory.Exists(path))throw new DirectoryNotFoundException("NFO root unavailable");
                // Match all file names to observe renames from/to .nfo.
                var watcher=new FileSystemWatcher(path,"*"){IncludeSubdirectories=true,
                    NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size};
                _watchers.Add(watcher);
                watcher.Changed+=Changed;watcher.Created+=CreatedOrDeleted;watcher.Deleted+=CreatedOrDeleted;
                watcher.Renamed+=Renamed;watcher.Error+=Error;watcher.EnableRaisingEvents=true;
            }
        }
        catch{Dispose();throw;}
    }
    private static bool IsNfo(string path)=>Path.GetExtension(path).Equals(".nfo",StringComparison.OrdinalIgnoreCase);
    private void Changed(object sender,FileSystemEventArgs args)
    {if(IsNfo(args.FullPath))notifications.Changed(args.FullPath);}
    private void CreatedOrDeleted(object sender,FileSystemEventArgs args)
    {
        if(IsNfo(args.FullPath))notifications.Changed(args.FullPath);
        // A non-NFO create/delete might be a directory change. There is no
        // reliable deleted-directory type in FileSystemWatcher notifications.
        else notifications.CoverageLost();
    }
    private void Renamed(object sender,RenamedEventArgs args)
    {
        if(IsNfo(args.FullPath)&&IsNfo(args.OldFullPath))notifications.Changed(args.FullPath,args.OldFullPath);
        else notifications.CoverageLost();
    }
    private void Error(object sender,ErrorEventArgs args)=>notifications.CoverageLost();
    public void Dispose()
    {
        if(_disposed)return;_disposed=true;
        foreach(var watcher in _watchers)watcher.Dispose();
        _watchers.Clear();
        if(_used)notifications.CoverageLost();
    }
}
