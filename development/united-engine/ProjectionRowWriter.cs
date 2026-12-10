using Microsoft.Data.Sqlite;
using System.Text.Json;
using static MisioFlix.United.Development.ProjectionRowCodec;
namespace MisioFlix.United.Development;

internal sealed record RowWriteResult(int Upserts,int Removed,int CountDelta);
internal sealed partial class EngineStore
{
    // One indexed row lookup, not a full profile read. Used only in the
    // transaction owned by the eventual projection coordinator.
    internal const string StoredRowSql="SELECT p.row_hash,p.shared_hash,p.personal_json,s.json FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=$s AND p.profile=$p AND p.item=$id";
    private static (string Json,string Hash,List<DatabaseRelation> Links)? ReadStoredRow(
        SqliteConnection db,SqliteTransaction tx,Scope scope,Guid id)
    {
        var args=Args(scope,("$id",id.ToString("N")));
        string rowHash,sharedHash,personal,common;
        using(var c=Command(db,tx,StoredRowSql,args))
        using(var r=c.ExecuteReader())
        {
            if(!r.Read())return null;
            rowHash=r.GetString(0);sharedHash=r.GetString(1);personal=r.GetString(2);common=r.GetString(3);
        }
        if(Hash(common)!=sharedHash)throw new InvalidDataException("Shared row checksum mismatch");
        var links=new List<DatabaseRelation>();
        using(var c=Command(db,tx,"SELECT kind,ordinal,target FROM profile_relations WHERE server=$s AND profile=$p AND item=$id ORDER BY kind,ordinal",args))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            if(links.Count>=CalculationRowLimit*4)throw new InvalidDataException("Relation limit exceeded");
            links.Add(new(r.GetString(0),r.GetInt32(1),r.GetString(2)));
        }
        var json=JoinRow(common,RestoreRelations(personal,links));
        if(Hash(json)!=rowHash)throw new InvalidDataException("Profile row checksum mismatch");
        return (json,rowHash,links);
    }

    // Only the row component of a future complete commit. Never opens or
    // commits a transaction, updates profiles.revision/row_count, publishes,
    // advances the journal or grants access. Outer coordinator must atomically
    // complete all of those obligations (C.3). Existing production tables only.
    // Caller attests complete family coverage and absence of external writers.
    internal RowWriteResult ApplyFamilyRows(SqliteConnection db,SqliteTransaction tx,
        FamilyRowPatch patch,CancellationToken cancel=default)
    {
        var batch=patch.Plan.Batch;Validate(batch.Scope);cancel.ThrowIfCancellationRequested();
        if(batch.Scope.IsShared||batch.Reconcile||!SameBatch(db,tx,batch))
            throw new InvalidDataException("Stale or ineligible row patch");
        RequirePlanCoverage(db,tx,batch);
        var scope=batch.Scope;
        var old=patch.PreviousRows.ToDictionary(x=>x.Id);
        var next=patch.CurrentRows.ToDictionary(x=>x.Id);
        if(old.Count!=patch.PreviousCount||next.Count!=patch.CurrentCount||
           old.Count>CalculationRowLimit||next.Count>CalculationRowLimit||
           old.Values.Concat(next.Values).Any(r=>!patch.Plan.Families.Contains(r.Root)||r.Id==Guid.Empty))
            throw new InvalidDataException("Invalid family patch coverage");
        var upserts=next.Values.Where(r=>!old.TryGetValue(r.Id,out var prior)||prior.Json!=r.Json).OrderBy(r=>r.Id).ToArray();
        var removed=old.Keys.Where(id=>!next.ContainsKey(id)).Order().ToArray();
        var expected=upserts.Select(r=>new Delta(DeltaKind.Upsert,r.Id)).Concat(removed.Select(id=>new Delta(DeltaKind.Remove,id))).ToHashSet();
        if(upserts.Length+removed.Length>CalculationRowLimit||!upserts.SequenceEqual(patch.Upserts.OrderBy(x=>x.Id))||
           !removed.SequenceEqual(patch.Removed.Order())||patch.Delta.Count!=expected.Count||!expected.SetEquals(patch.Delta))
            throw new InvalidDataException("Incomplete row delta");
        var stored=new Dictionary<Guid,List<DatabaseRelation>>();
        // Verify even unchanged rows in these bounded families against the
        // actual committed partition; never overwrite mismatched baseline.
        foreach(var id in old.Keys.Concat(next.Keys).Distinct())
        {
            cancel.ThrowIfCancellationRequested();
            var actual=ReadStoredRow(db,tx,scope,id);
            if(old.TryGetValue(id,out var prior))
            {
                if(actual is null||actual.Value.Hash!=prior.Hash||actual.Value.Json!=prior.Json)
                    throw new InvalidDataException("Row baseline mismatch");
                stored.Add(id,actual.Value.Links);
            }
            else if(actual is not null)throw new InvalidDataException("Unexpected existing row");
        }
        foreach(var row in upserts)
        {
            cancel.ThrowIfCancellationRequested();
            using var doc=JsonDocument.Parse(row.Json);
            if(RowId(doc.RootElement,"id")!=row.Id||CanonicalFamilyRow(doc.RootElement)!=row.Json||Hash(row.Json)!=row.Hash)
                throw new InvalidDataException("Invalid projected row");
            var (common,personal)=SplitRow(row.Json);var sharedHash=Hash(common);
            var (state,links)=SplitRelations(personal);
            if(JoinRow(common,RestoreRelations(state,links.OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Ordinal).ToList()))!=row.Json)
                throw new InvalidDataException("Row codec roundtrip failed");
            var args=Args(scope,("$id",row.Id.ToString("N")));
            Run(db,tx,"INSERT INTO shared_items(server,item,content_hash,json) VALUES($s,$id,$hash,$json) ON CONFLICT DO NOTHING",
                [..args,("$hash",sharedHash),("$json",common)]);
            using(var c=Command(db,tx,"SELECT json FROM shared_items WHERE server=$s AND item=$id AND content_hash=$hash",
                [..args,("$hash",sharedHash)]))
                if(c.ExecuteScalar() is not string saved||saved!=common)throw new InvalidDataException("Shared hash collision or corruption");
            Run(db,tx,"INSERT INTO profile_items(server,profile,item,row_hash,shared_hash,personal_json) VALUES($s,$p,$id,$row,$hash,$json) ON CONFLICT(server,profile,item) DO UPDATE SET row_hash=excluded.row_hash,shared_hash=excluded.shared_hash,personal_json=excluded.personal_json",
                [..args,("$row",row.Hash),("$hash",sharedHash),("$json",state)]);
            var before=(stored.GetValueOrDefault(row.Id)??[]).ToDictionary(x=>(x.Kind,x.Ordinal));
            var after=links.ToDictionary(x=>(x.Kind,x.Ordinal));
            foreach(var (key,link) in before)
                if(!after.ContainsKey(key))Run(db,tx,"DELETE FROM profile_relations WHERE server=$s AND profile=$p AND item=$id AND kind=$kind AND ordinal=$ordinal",
                    [..args,("$kind",link.Kind),("$ordinal",link.Ordinal)]);
            foreach(var (key,link) in after)
            {
                if(before.TryGetValue(key,out var previous)&&previous==link)continue;
                Run(db,tx,"INSERT OR IGNORE INTO shared_relations(server,item,kind,target) VALUES($s,$id,$kind,$target)",
                    [..args,("$kind",link.Kind),("$target",link.Target)]);
                Run(db,tx,"INSERT INTO profile_relations(server,profile,item,kind,ordinal,target) VALUES($s,$p,$id,$kind,$ordinal,$target) ON CONFLICT(server,profile,item,kind,ordinal) DO UPDATE SET target=excluded.target",
                    [..args,("$kind",link.Kind),("$ordinal",link.Ordinal),("$target",link.Target)]);
            }
        }
        foreach(var id in removed)
        {
            cancel.ThrowIfCancellationRequested();
            if(Run(db,tx,"DELETE FROM profile_items WHERE server=$s AND profile=$p AND item=$id",
                Args(scope,("$id",id.ToString("N"))))!=1)throw new InvalidDataException("Missing removed row");
        }
        cancel.ThrowIfCancellationRequested();
        return new(upserts.Length,removed.Length,next.Count-old.Count);
    }
}
