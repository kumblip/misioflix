using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MisioFlix.United.Development;

// Actual writer-shaped inputs from the owned source rows, not conversions
// of staged dependencies or receipts. This covers three private domains only.
// In particular an unresolved key is retained, never silently dropped or
// fabricated into a live root. These inputs are NOT publication authority.
internal sealed record OwnedPublicationKey(Domain Domain,Guid Source,Guid Root,string Fingerprint);
internal sealed record OwnedPublicationMaterial(Scope Scope,OwnedSourceObservation Observed,
    IReadOnlyList<OwnedPublicationKey> Keys,IReadOnlyList<FingerprintEdit> Fingerprints,
    IReadOnlyList<DependencyEdit> Dependencies)
{
    internal int Unresolved=>Keys.Count(k=>k.Root==Guid.Empty);
    internal int HistoryKeys=>Keys.Count(k=>k.Domain==Domain.History);
    internal int WatchlistKeys=>Keys.Count(k=>k.Domain==Domain.Watchlist);
}
internal sealed record OwnedPublicationSummary(int Profiles,long Domains,long HistoryKeys,long WatchlistKeys,
    long PreferenceRecords,long Fingerprints,long Dependencies,long Unresolved,bool Authoritative=false);

internal sealed class OwnedPublicationRoots
{
    private readonly Dictionary<Guid,Guid> _roots;
    internal Scope Scope {get;}
    internal OwnedPublicationRoots(SharedFamilyInventory inventory,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var checkedInventory=SharedFamilyInventory.Create(inventory.Scope,inventory.Nodes.Length,inventory.Nodes,cancel);
        if(checkedInventory is null||checkedInventory.Fingerprint!=inventory.Fingerprint)
            throw new InvalidDataException("Invalid owned publication root inventory");
        Scope=inventory.Scope;_roots=new();
        foreach(var node in checkedInventory.Nodes)
        {
            cancel.ThrowIfCancellationRequested();
            _roots.Add(node.Id,node.Root);
        }
    }
    internal Guid Resolve(Guid source)=>_roots.GetValueOrDefault(source);
}

internal sealed partial class EngineStore
{
    // One SQLite snapshot. No reads from preparation_* tables, no writes,
    // no ACL claims. The native inventory is the separately captured global
    // family map; profile authorization is still a later producer obligation.
    internal static OwnedPublicationMaterial? ReadOwnedPublicationMaterial(SqliteConnection db,SqliteTransaction tx,
        Scope scope,OwnedPublicationRoots roots,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.Server==Guid.Empty||scope.IsShared||roots.Scope!=scope.Shared)return null;
        var observed=ObserveOwnedSources(db,tx,scope,cancel);
        if(observed is null||observed.Domains.Any(x=>x.Records>100000))return null;
        var keys=new List<OwnedPublicationKey>();
        void Add(Domain domain,Guid id,string payload)
        {
            cancel.ThrowIfCancellationRequested();
            if(keys.Count>=100000)throw new InvalidDataException("Owned publication key budget exceeded");
            keys.Add(new(domain,id,roots.Resolve(id),
                ReceiptDigest(JsonSerializer.Serialize(new{version="mf-owned-publication-key-v1",server=scope.S,profile=scope.P,domain,id,payload}))));
        }
        using(var c=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain='watch-history' AND owner=$p ORDER BY record_key COLLATE BINARY",("$p",scope.P)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(!Guid.TryParseExact(r.GetString(0),"N",out var id)||id==Guid.Empty)return null;
            Add(Domain.History,id,r.GetString(1));
        }
        if(keys.Count!=observed.Domains.Single(x=>x.Domain==Domain.History).Records)return null;
        using(var c=Command(db,tx,"SELECT json FROM source_records WHERE domain='watchlist' AND owner=$p AND record_key='state'",("$p",scope.P)))
        if(c.ExecuteScalar() is string json)
        {
            // Validate every identity, including dismissed/source-only keys.
            // Hash just that identity's own fields, not another item's state.
            var expected=PrivateWatchlistKeys(json,cancel);
            if(expected.Count>100000-keys.Count)return null;
            using var doc=JsonDocument.Parse(json);
            var fields=expected.ToDictionary(id=>id,_=>new SortedDictionary<string,string>(StringComparer.Ordinal));
            foreach(var name in new[]{"Entries","Dismissed","Sources"})
            {
                if(!doc.RootElement.TryGetProperty(name,out var field))continue;
                if(name=="Dismissed")
                {
                    foreach(var value in field.EnumerateArray())
                    {
                        cancel.ThrowIfCancellationRequested();
                        fields[Guid.Parse(value.GetString()!)].Add(name,"true");
                    }
                }
                else foreach(var value in field.EnumerateObject())
                {
                    cancel.ThrowIfCancellationRequested();
                    fields[Guid.Parse(value.Name)].Add(name,value.Value.GetRawText());
                }
            }
            foreach(var (id,values) in fields.OrderBy(x=>x.Key))
                Add(Domain.Watchlist,id,JsonSerializer.Serialize(values));
        }
        var sorted=keys.OrderBy(x=>x.Domain).ThenBy(x=>x.Source).ToArray();
        var mapped=sorted.Where(x=>x.Root!=Guid.Empty).ToArray();
        // Source dependencies are domain-independent in the existing SQL
        // schema. A history and watchlist key may share the same edge.
        var fingerprints=mapped.Select(x=>new FingerprintEdit(x.Domain,x.Source,x.Root,x.Fingerprint)).ToArray();
        var dependencies=mapped.Select(x=>new DependencyEdit(DependencyKind.Source,x.Source,x.Root,false))
            .Distinct().OrderBy(x=>x.Source).ThenBy(x=>x.Dependent).ToArray();
        cancel.ThrowIfCancellationRequested();
        return new(scope,observed,Array.AsReadOnly(sorted),Array.AsReadOnly(fingerprints),Array.AsReadOnly(dependencies));
    }

    internal static OwnedPublicationSummary ObserveOwnedPublicationInputs(SqliteConnection db,SqliteTransaction tx,
        SharedFamilyInventory inventory,IReadOnlyCollection<PreparationSourceReceipt> receipts,CancellationToken cancel)
    {
        var roots=new OwnedPublicationRoots(inventory,cancel);
        if(receipts.Count==0||receipts.Select(r=>r.Scope.Profile).Distinct().Count()!=receipts.Count)
            throw new InvalidDataException("Owned publication input coverage differs");
        long history=0,watchlist=0,prefs=0,fingerprints=0,deps=0,unresolved=0;
        foreach(var receipt in receipts)
        {
            cancel.ThrowIfCancellationRequested();
            if(!ValidReceipt(receipt)||receipt.Scope.Shared!=inventory.Scope)
                throw new InvalidDataException("Owned publication input scope differs");
            var material=ReadOwnedPublicationMaterial(db,tx,receipt.Scope,roots,cancel)
                ??throw new InvalidDataException("Owned publication input incomplete");
            foreach(var (domain,kind) in new[]{(Domain.History,PreparationSourceKind.History),
                (Domain.Watchlist,PreparationSourceKind.Watchlist),(Domain.Preferences,PreparationSourceKind.Preferences)})
            {
                var source=material.Observed.Domains.Single(x=>x.Domain==domain);
                var consumed=receipt.Sources.Single(x=>x.Kind==kind);
                if(source.Records!=consumed.Records||source.Fingerprint!=consumed.Fingerprint)
                    throw new InvalidDataException("Owned publication source changed");
            }
            history+=material.HistoryKeys;watchlist+=material.WatchlistKeys;
            prefs+=material.Observed.Domains.Single(x=>x.Domain==Domain.Preferences).Records;
            fingerprints+=material.Fingerprints.Count;deps+=material.Dependencies.Count;unresolved+=material.Unresolved;
        }
        return new(receipts.Count,3L*receipts.Count,history,watchlist,prefs,fingerprints,deps,unresolved);
    }
}
