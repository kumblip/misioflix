using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MisioFlix.United.Development;

// Only a trusted source adapter can attest complete old/new identities and
// a current fingerprint of a metadata source. No private values or media copies.
internal sealed record SharedMetadataObservation(IReadOnlyCollection<Guid> CurrentRoots,string? Fingerprint);
internal delegate SharedMetadataObservation? ObserveSharedMetadata(Guid server,Guid source,
    IReadOnlyList<Guid> hints,CancellationToken cancel);
internal sealed record SharedChangeSet(PlanStatus Status,State Private,State Shared,IReadOnlyList<Guid> Roots);

internal sealed partial class EngineStore
{
    private static string SharedRootHash(IEnumerable<Guid> roots)
        =>ProjectionRowCodec.Hash(string.Join("\n",roots.Select(x=>x.ToString("N")).Order(StringComparer.Ordinal)));
    // A conservative shared metadata commit: even unchanged observations emit
    // invalidated families. Do not equate metadata identity with authorization.
    // The revision log's View kind means ROOT INVALIDATION in the shared
    // scope only; it is not a private wire delta or a deletion.
    internal CommitResult CommitSharedMetadata(Batch batch,ObserveSharedMetadata observe,string metadataCheckpoint,
        CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(observe);cancel.ThrowIfCancellationRequested();
        if(!batch.Scope.IsShared||batch.Reconcile||metadataCheckpoint.Length!=64||!metadataCheckpoint.All(Uri.IsHexDigit))
            return CommitResult.Ineligible;
        var observed=new Dictionary<Guid,SharedMetadataObservation>();
        var planned=PlanIncremental(batch,(scope,domain,source,hints,ct)=>{
            var result=observe(scope.Server,source,hints,ct);
            if(result is null||result.CurrentRoots is null||result.CurrentRoots.Count>PlanFamilyLimit)return null;
            var roots=result.CurrentRoots.Distinct().Order().ToArray();
            if(roots.Any(x=>x==Guid.Empty)||(roots.Length==0?result.Fingerprint is not null:
                result.Fingerprint is not {Length:64} hash||!hash.All(Uri.IsHexDigit)))return null;
            observed.Add(source,new(Array.AsReadOnly(roots),result.Fingerprint));
            return roots;
        },cancel);
        if(planned.Status!=PlanStatus.Ready)return planned.Status==PlanStatus.Superseded?CommitResult.Superseded:CommitResult.Ineligible;
        var plan=planned.Plan!;
        if(plan.Families.Count==0||plan.TemporalDue||plan.Domains.Count!=1||plan.Domains[0]!=Domain.Metadata)
            return CommitResult.Ineligible;
        var fingerprint=new List<FingerprintEdit>();var deps=new List<DependencyEdit>();
        foreach(var work in plan.Sources)
        {
            cancel.ThrowIfCancellationRequested();var source=observed[work.Source];
            fingerprint.Add(new(Domain.Metadata,work.Source,work.CurrentRoots.FirstOrDefault()==Guid.Empty?work.Source:work.CurrentRoots[0],source.Fingerprint));
            foreach(var root in work.PreviousRoots.Except(work.CurrentRoots))
                deps.Add(new(DependencyKind.Family,work.Source,root,true));
            foreach(var root in work.CurrentRoots.Except(work.PreviousRoots))
                deps.Add(new(DependencyKind.Family,work.Source,root,false));
            // A previous fingerprint alone is not proof of an existing
            // Family edge; idempotently ensure every current edge.
            foreach(var root in work.CurrentRoots.Intersect(work.PreviousRoots))
                deps.Add(new(DependencyKind.Family,work.Source,root,false));
        }
        var roots=plan.Families.Order().ToArray();
        var prepared=new Prepared(roots.Select(root=>new Delta(DeltaKind.View,root)).ToArray(),
            [new(Domain.Metadata,metadataCheckpoint)],fingerprint,deps);
        return Commit(batch,prepared,(db,tx)=>cancel.ThrowIfCancellationRequested(),(db,tx)=>{
            cancel.ThrowIfCancellationRequested();
            var state=Read(db,tx,batch.Scope);
            if(state.Generation!=batch.Base.Generation+1||state.Cursor!=batch.Base.Head||
                state.Head!=state.Cursor||state.Gap||!state.Prepared)
                throw new InvalidDataException("Shared revision receipt mismatch");
            Run(db,tx,"INSERT INTO united_shared_receipt(server,scope,generation,root_count,root_hash) VALUES($s,$p,$g,$count,$hash)",
                Args(batch.Scope,("$g",state.Generation),("$count",roots.Length),("$hash",SharedRootHash(roots))));
            cancel.ThrowIfCancellationRequested();
        });
    }

    // Work description only. Never advances a private profile's shared
    // generation or authorizes any root. A future private coordinator must
    // capture the same states, project each root under current profile ACL,
    // verify its full source observations, and atomically consume this set.
    internal SharedChangeSet ReadSharedChanges(Scope scope,CancellationToken cancel=default)
    {
        Validate(scope);if(scope.IsShared)throw new ArgumentException("Profile required");
        cancel.ThrowIfCancellationRequested();
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        return ReadSharedChanges(db,tx,scope,cancel);
    }
    private static SharedChangeSet ReadSharedChanges(SqliteConnection db,SqliteTransaction tx,Scope scope,CancellationToken cancel)
    {
        var state=Read(db,tx,scope);var shared=Read(db,tx,scope.Shared);
        SharedChangeSet Reconcile()=>new(PlanStatus.Reconcile,state,shared,[]);
        if(!state.Prepared||state.Gap||!shared.Prepared||shared.Gap||shared.Head!=shared.Cursor||
           !HasCheckpointCoverage(db,tx,scope,state)||!HasCheckpointCoverage(db,tx,scope.Shared,shared)||
           state.SharedGeneration>shared.Generation||shared.Generation-state.SharedGeneration>256)
            return Reconcile();
        if(state.SharedGeneration==shared.Generation)return new(PlanStatus.Ready,state,shared,[]);
        var roots=new HashSet<Guid>();var sharedScope=scope.Shared;
        for(long g=state.SharedGeneration+1;;g++)
        {
            cancel.ThrowIfCancellationRequested();
            int count;string hash;
            using(var c=Command(db,tx,"SELECT root_count,root_hash FROM united_shared_receipt WHERE server=$s AND scope=$p AND generation=$g",
                Args(sharedScope,("$g",g))))
            using(var r=c.ExecuteReader())
            {
                if(!r.Read())return Reconcile();count=r.GetInt32(0);hash=r.GetString(1);
            }
            if(count<=0||count>PlanFamilyLimit)return Reconcile();
            var revisionRoots=new HashSet<Guid>();int ordinal=0;
            using(var c=Command(db,tx,"SELECT ordinal,kind,item_id FROM united_revision_log WHERE server=$s AND scope=$p AND generation=$g ORDER BY ordinal LIMIT $limit",
                Args(sharedScope,("$g",g),("$limit",PlanFamilyLimit+1))))
            using(var r=c.ExecuteReader())while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();
                if(r.GetInt32(0)!=ordinal++||r.GetInt32(1)!=(int)DeltaKind.View||
                   !Guid.TryParseExact(r.GetString(2),"N",out var id)||id==Guid.Empty||
                   id.ToString("N")!=r.GetString(2)||!revisionRoots.Add(id)||revisionRoots.Count>count)
                    return Reconcile();
                roots.Add(id);if(roots.Count>PlanFamilyLimit)return Reconcile();
            }
            if(revisionRoots.Count!=count||SharedRootHash(revisionRoots)!=hash)return Reconcile();
            if(g==shared.Generation)break;
        }
        cancel.ThrowIfCancellationRequested();
        return new(PlanStatus.Ready,state,shared,Array.AsReadOnly(roots.Order().ToArray()));
    }
}
