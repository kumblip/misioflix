using System.Text.Json;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace MisioFlix.United.Development;

// Storage evidence for three migrated, plugin-owned domains only. Deliberately
// a different type from Checkpoint / FullSourceObservation: a digest of SQLite
// rows does not establish that a derived catalog consumed them, that native
// data is complete, or that an authorized reader may publish it.
internal sealed record OwnedSourceDigest(Domain Domain,int Records,string Fingerprint);
internal sealed record OwnedSourceObservation(Scope Scope,IReadOnlyList<OwnedSourceDigest> Domains)
{
    internal bool Matches(OwnedSourceObservation? other)
        =>other is not null&&Scope==other.Scope&&Domains.SequenceEqual(other.Domains);
}

// Prototype for the existing source_records/source_migrations tables.
// Must replace, not follow, the old WriteSource transaction at integration.
internal sealed partial class EngineStore
{
    // The caller supplies one SQLite snapshot for all domains. Read only:
    // never import, initialize, acknowledge events or write checkpoints here.
    internal static OwnedSourceObservation? ObserveOwnedSources(SqliteConnection db,SqliteTransaction tx,
        Scope scope,CancellationToken cancel=default)
    {
        Validate(scope);cancel.ThrowIfCancellationRequested();
        if(scope.IsShared)return null;
        var result=new List<OwnedSourceDigest>(3);
        foreach(var (domain,storage) in new[]{(Domain.History,"watch-history"),(Domain.Watchlist,"watchlist"),(Domain.Preferences,"home-preferences")})
        {
            cancel.ThrowIfCancellationRequested();
            using(var marker=Command(db,tx,"SELECT 1 FROM source_migrations WHERE domain=$d",("$d",storage)))
                if(marker.ExecuteScalar() is null)return null;
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Field(string value)
            {
                var bytes=Encoding.UTF8.GetBytes(value);
                Span<byte> size=stackalloc byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(size,bytes.Length);
                hash.AppendData(size);hash.AppendData(bytes);
            }
            Field("mf-owned-source-v1");Field(scope.S);Field(scope.P);Field(storage);
            int count=0;
            using(var cmd=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain=$d AND owner=$p ORDER BY record_key COLLATE BINARY",("$d",storage),("$p",scope.P)))
            using(var r=cmd.ExecuteReader())while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();
                var key=r.GetString(0);var json=r.GetString(1);
                if(domain==Domain.History)
                {
                    if(!Guid.TryParseExact(key,"N",out var id)||id==Guid.Empty||key!=id.ToString("N"))return null;
                }
                else if(key!="state")return null;
                try
                {
                    using var document=JsonDocument.Parse(json);
                    if(document.RootElement.ValueKind!=JsonValueKind.Object)return null;
                }
                catch(JsonException){return null;}
                Field(key);Field(json);count=checked(count+1);
            }
            result.Add(new(domain,count,Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()));
        }
        cancel.ThrowIfCancellationRequested();
        return new(scope,result.AsReadOnly());
    }

    internal enum OwnResult { Unchanged, Recorded, Gap }
    internal OwnResult WriteOwned(Scope scope,Domain domain,Guid historyRoot,string json,
        IReadOnlyCollection<Guid>? completeWatchlistRoots=null)
    {
        Validate(scope);
        if(scope.IsShared)throw new ArgumentException("Owned source requires profile");
        string sourceDomain,key;
        Guid[] roots;
        switch(domain)
        {
            case Domain.History when historyRoot!=Guid.Empty:
                sourceDomain="watch-history";key=historyRoot.ToString("N");roots=[historyRoot];break;
            case Domain.Watchlist when historyRoot==Guid.Empty:
                sourceDomain="watchlist";key="state";
                roots=completeWatchlistRoots is {Count:>0 and <=4096}
                    ?completeWatchlistRoots.Distinct().ToArray():[];
                // The caller must attest that all changed root dependencies are covered.
                // Unknown/empty/invalid coverage never becomes an arbitrary item event.
                if(roots.Any(x=>x==Guid.Empty))roots=[];
                break;
            case Domain.Preferences when historyRoot==Guid.Empty:
                sourceDomain="home-preferences";key="state";
                // Profile-wide invalidation, not an item ID. Until a view-specific
                // producer exists, require explicit reconciliation of the profile.
                roots=[];break;
            default:throw new ArgumentException("Unsupported owned source");
        }
        using(var parsed=JsonDocument.Parse(json))
            if(parsed.RootElement.ValueKind!=JsonValueKind.Object)
                throw new ArgumentException("Expected source object");
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);Ensure(db,tx,scope);
        using(var check=Command(db,tx,"SELECT 1 FROM source_migrations WHERE domain=$domain",("$domain",sourceDomain)))
            if(check.ExecuteScalar() is null)throw new InvalidOperationException("Owned source migration not completed");
        int changed=Run(db,tx,
            "INSERT INTO source_records(domain,owner,record_key,json) VALUES($domain,$owner,$key,$json) ON CONFLICT(domain,owner,record_key) DO UPDATE SET json=excluded.json WHERE json<>excluded.json",
            ("$domain",sourceDomain),("$owner",scope.P),("$key",key),("$json",json));
        if(changed==0){tx.Commit();return OwnResult.Unchanged;}
        var state=Read(db,tx,scope);
        if(roots.Length==0 || roots.Length>_pendingLimit-(state.Head-state.Cursor))
        {
            MarkGap(db,tx,scope,roots.Length==0?GapReason.Unknown:GapReason.Overflow);
            tx.Commit();return OwnResult.Gap;
        }
        long seq=state.Head;
        foreach(var root in roots)
        {
            Run(db,tx,EngineSql.Append,Args(scope,("$seq",checked(++seq)),("$id",Guid.NewGuid().ToString("N")),
                ("$domain",(int)domain),("$kind",(int)EventKind.Invalidate),("$root",root.ToString("N")),("$source",root.ToString("N"))));
            Run(db,tx,EngineSql.AdvanceHead,Args(scope));
        }
        tx.Commit();return OwnResult.Recorded;
    }
}

internal sealed partial class EventIngress
{
    // One lifecycle/fault gate for native notifications and owned writes.
    // Offline/Faulted are not successful mutations. Gap means data committed,
    // with an explicit barrier instead of a partial or guessed event batch.
    private IngressResult Owned(Guid profile,Domain domain,Guid root,string json,IReadOnlyCollection<Guid>? roots=null)
    {
        if(profile==Guid.Empty)throw new ArgumentException("Owned source requires profile");
        return Run(()=>
        {
            switch(store.WriteOwned(new Scope(server,profile),domain,root,json,roots))
            {
                case EngineStore.OwnResult.Unchanged:return IngressResult.Unchanged;
                case EngineStore.OwnResult.Recorded:_recorded++;return IngressResult.Recorded;
                case EngineStore.OwnResult.Gap:_gaps++;return IngressResult.Gap;
                default:throw new InvalidOperationException("Unknown owned mutation result");
            }
        });
    }
    internal IngressResult SaveHistory(Guid profile,Guid root,string json)
    {
        if(root==Guid.Empty)throw new ArgumentException("History requires family root");
        return Owned(profile,Domain.History,root,json);
    }
    internal IngressResult SaveWatchlist(Guid profile,string json,IReadOnlyCollection<Guid>? completeRoots=null)
        =>Owned(profile,Domain.Watchlist,Guid.Empty,json,completeRoots);
    internal IngressResult SavePreferences(Guid profile,string json)
        =>Owned(profile,Domain.Preferences,Guid.Empty,json);
}
