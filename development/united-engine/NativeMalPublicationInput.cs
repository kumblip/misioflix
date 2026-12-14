using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace MisioFlix.United.Development;

// Candidate inputs only: descriptive fields do not cover images, NFO,
// collections or native private state; projected MAL mappings do not prove
// remote freshness, visibility or pending-output consumption.
internal sealed record NativePublicationMaterial(Scope Scope,SharedNativeMetadataAudit Observed,
    IReadOnlyList<FingerprintEdit> Fingerprints,IReadOnlyList<DependencyEdit> Dependencies)
{
    internal bool WithinWriterBudget=>Scope.IsShared&&Fingerprints.Count<=EngineStore.SharedFullPublicationIndexLimit&&Dependencies.Count<=EngineStore.SharedFullPublicationIndexLimit;
}
internal sealed record MalPublicationTarget(int Entry,Guid Root);
internal sealed record MalPublicationKey(Guid Source,bool Present,string Fingerprint,IReadOnlyList<Guid> Roots);
internal sealed record MalPublicationMaterial(Scope Scope,MalArchiveObservation Observed,
    IReadOnlyList<MalPublicationKey> Keys,IReadOnlyList<FingerprintEdit> Fingerprints,IReadOnlyList<DependencyEdit> Dependencies)
{
    internal bool WithinWriterBudget=>Fingerprints.Count<=EngineStore.PublicationIndexLimit&&Dependencies.Count<=EngineStore.PublicationIndexLimit;
}
internal sealed record NativeMalPublicationSummary(int NativeRecords,int NativeFingerprints,int NativeDependencies,
    int Profiles,int ConnectedProfiles,long MalRecords,long MalKeys,long MalMissing,long MalUnmapped,long MalFingerprints,
    long MalDependencies,bool WithinWriterBudget);

// A candidate index is deliberately NOT FullSourceObservation. No
// checkpoints, completeness bit, or publication authority can be inferred.
internal sealed record PublicationIndexCandidate(IReadOnlyList<FingerprintEdit> Fingerprints,IReadOnlyList<DependencyEdit> Dependencies)
{
    internal bool WithinWriterBudget=>Fingerprints.Count<=EngineStore.PublicationIndexLimit&&Dependencies.Count<=EngineStore.PublicationIndexLimit;
}
internal sealed record CombinedPublicationSummary(int Profiles,int WriterIndexLimit,int SharedWriterIndexLimit,int SharedFingerprints,int SharedDependencies,
    long PrivateFingerprints,long PrivateDependencies,int MaxPrivateFingerprints,int MaxPrivateDependencies,
    int OverBudgetScopes,bool WithinWriterBudget);
internal sealed record PublicationCandidateSeal(Scope Scope,int Fingerprints,int Dependencies,string Fingerprint);
internal sealed record PublicationMaterialAudit(OwnedPublicationSummary Owned,NativeMalPublicationSummary NativeMal,CombinedPublicationSummary Combined,ExternalPublicationSummary External,
    PublicationCandidateSeal[] Candidates);

internal sealed partial class EngineStore
{
    internal static PublicationIndexCandidate MergePublicationIndices(IEnumerable<FingerprintEdit> fingerprints,
        IEnumerable<DependencyEdit> dependencies,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var keys=new Dictionary<(Domain,Guid),FingerprintEdit>();
        foreach(var f in fingerprints)
        {
            cancel.ThrowIfCancellationRequested();
            if(!Enum.IsDefined(f.Domain)||f.Source==Guid.Empty||f.Root==Guid.Empty||
               !ReceiptHash(f.Fingerprint)||!keys.TryAdd((f.Domain,f.Source),f))
                throw new InvalidDataException("Publication fingerprint identity invalid or duplicated");
        }
        var edges=new HashSet<DependencyEdit>();
        foreach(var e in dependencies)
        {
            cancel.ThrowIfCancellationRequested();
            if(!Enum.IsDefined(e.Kind)||e.Source==Guid.Empty||e.Dependent==Guid.Empty||e.Remove)
                throw new InvalidDataException("Publication dependency invalid");
            // Identical edges may be contributed by independent producers.
            edges.Add(e);
        }
        return new(Array.AsReadOnly(keys.Values.OrderBy(x=>x.Domain).ThenBy(x=>x.Source).ToArray()),
            Array.AsReadOnly(edges.OrderBy(x=>x.Kind).ThenBy(x=>x.Source).ThenBy(x=>x.Dependent).ToArray()));
    }

    internal static PublicationIndexCandidate MergePrivatePublicationMaterial(OwnedPublicationMaterial owned,
        MalPublicationMaterial mal,CancellationToken cancel)
    {
        if(owned.Scope.IsShared||owned.Scope.Server==Guid.Empty||owned.Scope!=mal.Scope||
           owned.Observed.Scope!=owned.Scope||mal.Observed.Scope!=mal.Scope||
           owned.Fingerprints.Any(x=>x.Domain is not (Domain.History or Domain.Watchlist))||
           mal.Fingerprints.Any(x=>x.Domain!=Domain.Mal)||
           owned.Dependencies.Any(x=>x.Kind!=DependencyKind.Source)||mal.Dependencies.Any(x=>x.Kind!=DependencyKind.Mal))
            throw new InvalidDataException("Publication producer scope or domain differs");
        return MergePublicationIndices(owned.Fingerprints.Concat(mal.Fingerprints),owned.Dependencies.Concat(mal.Dependencies),cancel);
    }

    internal static NativePublicationMaterial? BuildNativePublicationMaterial(SharedFamilyInventory inventory,
        IReadOnlyDictionary<Guid,string> first,IReadOnlyDictionary<Guid,string> repeated,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var family=SharedFamilyInventory.Create(inventory.Scope,inventory.Nodes.Length,inventory.Nodes,cancel);
        if(family is null||family.Fingerprint!=inventory.Fingerprint)return null;
        var evidence=SharedNativeMetadataAudit.Compare(family,first,repeated,cancel);
        if(evidence is null)return null;
        var fingerprints=new List<FingerprintEdit>(family.Nodes.Length);
        var dependencies=new List<DependencyEdit>(family.Nodes.Length);
        foreach(var node in family.Nodes)
        {
            cancel.ThrowIfCancellationRequested();
            // Include the identity and family address: a reparented episode
            // changes its source fingerprint even with unchanged metadata.
            var hash=ReceiptDigest(JsonSerializer.Serialize(new{version="mf-native-publication-v1",server=family.Scope.S,
                node.Id,node.Kind,node.Root,node.Season,content=repeated[node.Id]}));
            fingerprints.Add(new(Domain.Metadata,node.Id,node.Root,hash));
            dependencies.Add(new(DependencyKind.Family,node.Id,node.Root,false));
        }
        return new(family.Scope,evidence,fingerprints.AsReadOnly(),dependencies.AsReadOnly());
    }

    // One snapshot of the explicitly linked local archive. Include entries
    // absent from the projection and mapped IDs absent from the archive.
    // Exactly one fingerprint per source, with ALL fan-out edges retained.
    internal static MalPublicationMaterial? ReadMalPublicationMaterial(SqliteConnection db,SqliteTransaction tx,
        Scope scope,MalLinkObservation link,IReadOnlyCollection<MalPublicationTarget> targets,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.Server==Guid.Empty||scope.IsShared||link.Account<0||
           link.Account==0&&(link.Username is not null||targets.Count!=0)||targets.Count>1000000)return null;
        var archive=ObserveMalArchive(db,tx,scope,link.Account,cancel);
        if(archive is null||archive.Records>1000000)return null;
        var mapped=new Dictionary<int,HashSet<Guid>>();
        foreach(var target in targets)
        {
            cancel.ThrowIfCancellationRequested();
            if(target.Entry<=0||target.Root==Guid.Empty)return null;
            if(!mapped.TryGetValue(target.Entry,out var roots))mapped.Add(target.Entry,roots=new());
            roots.Add(target.Root);
        }
        var entries=new Dictionary<int,string>();
        if(link.Account>0)
        {
            var domain="mal-archive:"+scope.P+":"+link.Account.ToString(CultureInfo.InvariantCulture);
            using var c=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain=$d AND owner=$p AND record_key<>'meta' ORDER BY record_key COLLATE BINARY",("$d",domain),("$p",scope.P));
            using var r=c.ExecuteReader();
            while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();
                if(!int.TryParse(r.GetString(0),NumberStyles.None,CultureInfo.InvariantCulture,out var id)||id<=0||
                   r.GetString(0)!=id.ToString(CultureInfo.InvariantCulture)||entries.Count>=archive.Records)return null;
                var json=r.GetString(1);ValidateMalEntry(json,id);
                entries.Add(id,ReceiptDigest(json));
            }
        }
        if(entries.Count!=archive.Records)return null;
        var keys=new List<MalPublicationKey>();var fingerprints=new List<FingerprintEdit>();var deps=new List<DependencyEdit>();
        foreach(var id in entries.Keys.Union(mapped.Keys).Order())
        {
            cancel.ThrowIfCancellationRequested();
            if(keys.Count>=1000000)return null;
            var source=MalSourceKey.Encode(link.Account,id);
            var roots=mapped.TryGetValue(id,out var found)?found.Order().ToArray():Array.Empty<Guid>();
            bool present=entries.TryGetValue(id,out var content);
            var hash=ReceiptDigest(JsonSerializer.Serialize(new{version="mf-mal-publication-v1",server=scope.S,profile=scope.P,
                link.Account,source,present,content,roots}));
            keys.Add(new(source,present,hash,Array.AsReadOnly(roots)));
            if(roots.Length==0)continue;
            fingerprints.Add(new(Domain.Mal,source,roots[0],hash));
            foreach(var root in roots)deps.Add(new(DependencyKind.Mal,source,root,false));
        }
        return new(scope,archive,keys.AsReadOnly(),fingerprints.AsReadOnly(),deps.AsReadOnly());
    }

    // Reconstruct mappings from this profile's normalized rows, never from
    // united_preparation_dependency_map. Existing output validation and
    // independent linked-account recheck are required by the staging caller.
    private static MalPublicationTarget[] ReadMalPublicationTargets(SqliteConnection db,SqliteTransaction tx,
        PreparationSourceReceipt receipt,MalLinkObservation link,CancellationToken cancel)
    {
        if(link.Account==0)return [];
        var rows=new Dictionary<Guid,(string Type,Guid Parent,int? Direct,int? Frame)>();
        using(var c=Command(db,tx,"SELECT p.item,s.json,p.personal_json FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=$s AND p.profile=$p",Args(receipt.Scope)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(rows.Count>=receipt.Rows)throw new InvalidDataException("MAL publication rows differ");
            using var common=JsonDocument.Parse(r.GetString(1));using var personal=JsonDocument.Parse(r.GetString(2));
            var a=common.RootElement;var b=personal.RootElement;var frame=CGet(b,"watch");
            var type=CText(a,"type");
            var parent=type=="Season"?PrivateDependencyId(CText(a,"parent_series_id")):Guid.Empty;
            rows.Add(PrivateDependencyId(r.GetString(0)),(type,parent,
                CGet(b,"anime").ValueKind==JsonValueKind.True?PrivateDependencyMalId(CGet(a,"mal_id")):null,
                CGet(frame,"anime").ValueKind==JsonValueKind.True?PrivateDependencyMalId(CGet(frame,"malId")):null));
        }
        if(rows.Count!=receipt.Rows)throw new InvalidDataException("MAL publication rows differ");
        var targets=new HashSet<MalPublicationTarget>();
        foreach(var (id,row) in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(row.Type=="BoxSet")continue;
            var root=row.Type switch
            {
                "Movie" or "Series"=>id,
                "Season" when rows.TryGetValue(row.Parent,out var parent)&&parent.Type=="Series"=>row.Parent,
                _=>throw new InvalidDataException("MAL publication family differs")
            };
            if(row.Direct is int direct)targets.Add(new(direct,root));
            if(row.Frame is int frame)targets.Add(new(frame,root));
        }
        return targets.OrderBy(x=>x.Entry).ThenBy(x=>x.Root).ToArray();
    }

    // Exact, ordered candidate evidence, not a checkpoint or a claim that
    // the producer covers all source semantics. Include unresolved keys and
    // observed absence before they could be lost in writer-shaped indices.
    internal static PublicationCandidateSeal SealPublicationCandidate(Scope scope,PublicationIndexCandidate candidate,
        IEnumerable<object> unresolvedAndSourceKeys,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.Server==Guid.Empty)throw new InvalidDataException("United publication candidate scope invalid");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long bytes=0,records=0;
        void Add(object value)
        {
            cancel.ThrowIfCancellationRequested();
            var raw=JsonSerializer.SerializeToUtf8Bytes(value);
            bytes+=raw.Length+1;
            if(++records>4000000||bytes>512L*1024*1024)
                throw new InvalidDataException("United publication candidate seal budget exceeded");
            hash.AppendData(raw);hash.AppendData(new byte[]{10});
        }
        Add(new{version="mf-publication-candidate-v1",server=scope.S,profile=scope.P});
        Add("fingerprints");
        foreach(var value in candidate.Fingerprints.OrderBy(x=>x.Domain).ThenBy(x=>x.Source))Add(value);
        Add("dependencies");
        foreach(var value in candidate.Dependencies.OrderBy(x=>x.Kind).ThenBy(x=>x.Source).ThenBy(x=>x.Dependent))Add(value);
        Add("source-keys");
        foreach(var value in unresolvedAndSourceKeys)Add(value);
        return new(scope,candidate.Fingerprints.Count,candidate.Dependencies.Count,Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }

    internal static PublicationMaterialAudit ObservePublicationMaterials(SqliteConnection db,SqliteTransaction tx,
        SharedFamilyInventory family,IReadOnlyDictionary<Guid,string> first,IReadOnlyDictionary<Guid,string> repeated,
        IReadOnlyCollection<PreparationSourceReceipt> receipts,IReadOnlyDictionary<Guid,MalLinkObservation> links,
        ExternalPublicationMaterial external,CancellationToken cancel)
    {
        if(external.Scope!=family.Scope)throw new InvalidDataException("United external publication scope differs");
        // Verify all producer observations against the receipts in the
        // current snapshot. Never infer that a matching index count proves
        // a complete local domain (e.g. empty preferences or MAL archive).
        if(receipts.Any(r=>r.Consumption?.HistoryPreferences is null))
            throw new InvalidDataException("United owned publication consumption evidence missing");
        var native=BuildNativePublicationMaterial(family,first,repeated,cancel)
            ??throw new InvalidDataException("Native publication input incomplete");
        if(receipts.Count==0||receipts.Count!=links.Count||receipts.Select(r=>r.Scope.Profile).Distinct().Count()!=receipts.Count)
            throw new InvalidDataException("MAL publication input coverage differs");
        var roots=new OwnedPublicationRoots(family,cancel);
        var shared=MergePublicationIndices(native.Fingerprints.Concat(external.Fingerprints),native.Dependencies.Concat(external.Dependencies),cancel);
        var candidateSeals=new List<PublicationCandidateSeal>{
            SealPublicationCandidate(family.Scope,shared,
                external.Nfo.OrderBy(x=>x.Source,StringComparer.Ordinal).Cast<object>()
                    .Concat(external.LanguageKeys.OrderBy(x=>x.Source).Cast<object>()),cancel)};
        int connected=0;long records=0,keys=0,missing=0,unmapped=0,fingerprints=0,deps=0;
        long history=0,watchlist=0,prefs=0,ownedFingerprints=0,ownedDeps=0,unresolved=0;
        long privateFingerprints=0,privateDeps=0;
        int maxFingerprints=0,maxDeps=0,overBudget=shared.Fingerprints.Count<=SharedFullPublicationIndexLimit&&shared.Dependencies.Count<=SharedFullPublicationIndexLimit?0:1;
        bool withinBudget=native.WithinWriterBudget;
        foreach(var receipt in receipts)
        {
            cancel.ThrowIfCancellationRequested();
            if(!ValidReceipt(receipt)||receipt.Scope.Shared!=family.Scope||
               !links.TryGetValue(receipt.Scope.Profile,out var link)||link is null)
                throw new InvalidDataException("MAL publication input scope differs");
            var material=ReadMalPublicationMaterial(db,tx,receipt.Scope,link,ReadMalPublicationTargets(db,tx,receipt,link,cancel),cancel)
                ??throw new InvalidDataException("MAL publication input incomplete");
            var consumed=receipt.Sources.Single(x=>x.Kind==PreparationSourceKind.MalArchive);
            if(consumed.Records!=material.Observed.Records||
               consumed.Fingerprint!=ReceiptDigest(JsonSerializer.Serialize(new{link.Account,link.Username,material.Observed.Fingerprint})))
                throw new InvalidDataException("MAL publication source changed");
            var owned=ReadOwnedPublicationMaterial(db,tx,receipt.Scope,roots,cancel)
                ??throw new InvalidDataException("Owned publication input incomplete");
            VerifyOwnedPublicationMaterial(receipt,owned);
            var audit=receipt.Consumption!.HistoryPreferences!;
            if(audit.HistoryRecords!=owned.Observed.Domains.Single(x=>x.Domain==Domain.History).Records||
               audit.PreferenceRecords!=owned.Observed.Domains.Single(x=>x.Domain==Domain.Preferences).Records)
                throw new InvalidDataException("United owned publication consumption counts differ");
            var combined=MergePrivatePublicationMaterial(owned,material,cancel);
            candidateSeals.Add(SealPublicationCandidate(receipt.Scope,combined,
                owned.Keys.OrderBy(x=>x.Domain).ThenBy(x=>x.Source).Cast<object>()
                    .Concat(material.Keys.OrderBy(x=>x.Source).Cast<object>()),cancel));
            history+=owned.HistoryKeys;watchlist+=owned.WatchlistKeys;
            prefs+=owned.Observed.Domains.Single(x=>x.Domain==Domain.Preferences).Records;
            ownedFingerprints+=owned.Fingerprints.Count;ownedDeps+=owned.Dependencies.Count;unresolved+=owned.Unresolved;
            privateFingerprints+=combined.Fingerprints.Count;privateDeps+=combined.Dependencies.Count;
            maxFingerprints=Math.Max(maxFingerprints,combined.Fingerprints.Count);
            maxDeps=Math.Max(maxDeps,combined.Dependencies.Count);
            if(!combined.WithinWriterBudget)overBudget++;
            if(link.Account>0)connected++;
            records+=material.Observed.Records;keys+=material.Keys.Count;
            missing+=material.Keys.Count(x=>!x.Present);unmapped+=material.Keys.Count(x=>x.Roots.Count==0);
            fingerprints+=material.Fingerprints.Count;deps+=material.Dependencies.Count;
            withinBudget&=material.WithinWriterBudget;
        }
        return new(new(receipts.Count,3L*receipts.Count,history,watchlist,prefs,ownedFingerprints,ownedDeps,unresolved),
            new(native.Observed.Records,native.Fingerprints.Count,native.Dependencies.Count,receipts.Count,
                connected,records,keys,missing,unmapped,fingerprints,deps,withinBudget),
            new(receipts.Count,PublicationIndexLimit,SharedFullPublicationIndexLimit,shared.Fingerprints.Count,shared.Dependencies.Count,
                privateFingerprints,privateDeps,maxFingerprints,maxDeps,overBudget,overBudget==0),
            new(external.Nfo.Count,external.Nfo.Count(x=>x.Content is not null),external.Nfo.Count(x=>x.Unresolved),external.Nfo.Sum(x=>x.Roots.Count),
                external.LanguageKeys.Count,external.LanguageKeys.Count(x=>x.Content is not null),external.LanguageKeys.Count(x=>x.Content is null),
                external.LanguageKeys.Count(x=>x.Root==Guid.Empty),external.Fingerprints.Count,external.Dependencies.Count),
            candidateSeals.OrderBy(x=>x.Scope.Profile).ToArray());
    }
}
