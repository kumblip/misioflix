using Microsoft.Data.Sqlite;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MisioFlix.United.Development;

internal sealed record HeaderWriteBase(Batch Batch,string Revision,int Count,string FullHeader,
    string Core,IReadOnlyDictionary<string,(string Entry,string Version)> Mal);
internal sealed record HeaderWriteResult(string Revision,string FullHeader,int Count,long? NextCheck,int MalWrites);

// Only the header component of the future coordinator. Caller must run
// CaptureHeaderWriteBase BEFORE row/view edits, ApplyCoreHeader AFTER them,
// in one transaction. It must still seal NEW source evidence and all indices.
internal sealed partial class EngineStore
{
    private static string HeaderCanonical(JsonNode node)=>CanonicalFamilyRow(JsonSerializer.SerializeToElement(node),CoreHeaderLimit);
    private sealed record HeaderPartition(string Core,
        Dictionary<string,(int Ordinal,string Hash,string Common,string Personal)> Libraries,
        Dictionary<string,(string Entry,string Version)> Mal);
    private static HeaderPartition PartitionHeader(JsonElement header)
    {
        if(header.ValueKind!=JsonValueKind.Object||CGet(header,"libraries").ValueKind!=JsonValueKind.Array||
           CGet(header,"carouselIndex").ValueKind!=JsonValueKind.Undefined)
            throw new InvalidDataException("Invalid header partition");
        var node=JsonNode.Parse(header.GetRawText())!.AsObject();
        var libraries=new Dictionary<string,(int,string,string,string)>(StringComparer.Ordinal);int ordinal=0;
        foreach(var value in node["libraries"]!.AsArray())
        {
            var personal=value!.AsObject();var id=personal["id"]?.GetValue<string>();
            if(!GuidN(id)||libraries.Count>=PlanViewLimit)throw new InvalidDataException("Invalid library identity");
            var common=new JsonObject();
            foreach(var field in new[]{"id","name","category","href","animeRole"})
                if(personal.TryGetPropertyValue(field,out var v)){common[field]=v?.DeepClone();personal.Remove(field);}
            var shared=HeaderCanonical(common);
            libraries.Add(id!,(ordinal++,ProjectionRowCodec.Hash(shared),shared,HeaderCanonical(personal)));
        }
        node["libraries"]=new JsonArray();
        var mal=new Dictionary<string,(string,string)>(StringComparer.Ordinal);
        if(node["mal"] is not JsonObject archive)throw new InvalidDataException("Missing MAL header");
        if(archive["entries"] is JsonObject entries&&archive["versions"] is JsonObject versions)
        {
            foreach(var (id,value) in entries)
            {
                if(value is null||versions[id] is not JsonNode version)throw new InvalidDataException("Missing MAL version");
                mal.Add(id,(HeaderCanonical(value),HeaderCanonical(version)));
            }
            if(mal.Count!=versions.Count)throw new InvalidDataException("MAL partition mismatch");
            archive["entries"]=new JsonObject();archive["versions"]=new JsonObject();
        }
        return new(HeaderCanonical(node),libraries,mal);
    }
    internal static string RevisionFromHashes(SqliteConnection db,SqliteTransaction tx,Scope scope,string header,int count,CancellationToken cancel)
    {
        if(count<0||count>FullProjectionCodec.MaxRows)throw new InvalidDataException("Invalid profile row count");
        var manifest=new StringBuilder(ProjectionRowCodec.Hash(header)).Append('\n');int seen=0;
        using var c=Command(db,tx,"SELECT item,row_hash FROM profile_items WHERE server=$s AND profile=$p ORDER BY item",Args(scope));
        using var r=c.ExecuteReader();while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();var id=r.GetString(0);var hash=r.GetString(1);
            if(++seen>count||!GuidN(id)||hash.Length!=64||hash.Any(x=>x is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
                throw new InvalidDataException("Invalid revision index");
            manifest.Append(id).Append(':').Append(hash).Append('\n');
        }
        if(seen!=count)throw new InvalidDataException("Profile count mismatch");
        return ProjectionRowCodec.Hash(manifest.ToString());
    }
    internal HeaderWriteBase CaptureHeaderWriteBase(SqliteConnection db,SqliteTransaction tx,
        CoreHeaderDraft draft,JsonElement previous,CancellationToken cancel=default)
    {
        var batch=draft.Plan.Batch;var scope=batch.Scope;cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||batch.Reconcile||!SameBatch(db,tx,batch)||!HeaderScope(previous,scope)||
           HeaderBaseHash(previous)!=draft.BaseHeaderHash)
            throw new InvalidDataException("Invalid header baseline");
        RequirePlanCoverage(db,tx,batch);
        var account=PendingInt(previous,"malAccount");CheckMalHeader(CGet(previous,"mal"),account,cancel);
        var full=CanonicalFamilyRow(previous,CoreHeaderLimit);var split=PartitionHeader(previous);
        string revision,core;int count;
        using(var c=Command(db,tx,"SELECT revision,header_json,row_count FROM profiles WHERE server=$s AND profile=$p",Args(scope)))
        using(var r=c.ExecuteReader())
        {
            if(!r.Read())throw new InvalidDataException("Missing profile header");
            revision=r.GetString(0);core=r.GetString(1);count=r.GetInt32(2);
        }
        if(core!=split.Core||revision!=RevisionFromHashes(db,tx,scope,full,count,cancel))
            throw new InvalidDataException("Stored header or revision mismatch");
        int seen=0;
        using(var c=Command(db,tx,"SELECT p.library,p.ordinal,p.shared_hash,s.json,p.personal_json FROM profile_libraries p JOIN shared_libraries s ON s.server=p.server AND s.library=p.library AND s.content_hash=p.shared_hash WHERE p.server=$s AND p.profile=$p",Args(scope)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(!split.Libraries.TryGetValue(r.GetString(0),out var expected)||
               expected!=(r.GetInt32(1),r.GetString(2),r.GetString(3),r.GetString(4)))
                throw new InvalidDataException("Stored library mismatch");
            seen++;
        }
        if(seen!=split.Libraries.Count)throw new InvalidDataException("Missing library");
        seen=0;
        using(var c=Command(db,tx,"SELECT mal_id,entry_json,version_json FROM profile_mal_entries WHERE server=$s AND profile=$p",Args(scope)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(r.IsDBNull(1)||r.IsDBNull(2)||!split.Mal.TryGetValue(r.GetString(0),out var expected)||
               expected!=(r.GetString(1),r.GetString(2)))throw new InvalidDataException("Stored MAL mismatch");
            seen++;
        }
        if(seen!=split.Mal.Count)throw new InvalidDataException("Missing MAL entry");
        return new(batch,revision,count,full,core,new System.Collections.ObjectModel.ReadOnlyDictionary<string,(string,string)>(split.Mal));
    }

    // Global earliest deadline after the proposed bounded edits. Query only
    // enough old deadlines to skip all touched roots. Commit's ApplyTemporal
    // must subsequently apply EXACTLY these same edits in this transaction.
    private static long? NextHeaderDeadline(SqliteConnection db,SqliteTransaction tx,Scope scope,
        IReadOnlyList<DeadlineEdit> deadlines,DateTimeOffset evaluatedAt,CancellationToken cancel)
    {
        var touched=deadlines.Select(x=>x.Root).ToHashSet();
        long? result=null;
        using(var c=Command(db,tx,"SELECT root,due_ms FROM united_temporal_due WHERE server=$s AND scope=$p ORDER BY due_ms,root LIMIT $limit",Args(scope,("$limit",touched.Count+1))))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(!touched.Contains(PlanId(r.GetString(0)))){result=r.GetInt64(1);break;}
        }
        foreach(var d in deadlines)if(d.DueMs is long ms&&(result is null||ms<result.Value))result=ms;
        if(result is long at&&at<=evaluatedAt.ToUnixTimeMilliseconds())throw new InvalidDataException("Deadline already due");
        return result;
    }

    internal HeaderWriteResult ApplyCoreHeader(SqliteConnection db,SqliteTransaction tx,HeaderWriteBase baseline,
        CoreHeaderDraft draft,StoredViewPatch views,RowWriteResult rows,ViewMembershipPatch membership,
        DateTimeOffset now,CancellationToken cancel=default,bool mixedTemporal=false)
    {
        var batch=draft.Plan.Batch;var scope=batch.Scope;cancel.ThrowIfCancellationRequested();
        if(!ReferenceEquals(baseline.Batch,batch)||!ReferenceEquals(views.Batch,batch)||
           !ReferenceEquals(membership.Rows.Plan,draft.Plan)||!SameBatch(db,tx,batch)||
           !TemporalCovered(db,tx,scope,batch.Base)||
           membership.Deadlines.Count!=draft.Plan.Families.Count||
           !membership.Deadlines.Select(d=>d.Root).ToHashSet().SetEquals(draft.Plan.Families))
            throw new InvalidDataException("Unproven header update");
        using var before=JsonDocument.Parse(baseline.FullHeader);using var core=JsonDocument.Parse(draft.Json);
        if(HeaderBaseHash(before.RootElement)!=draft.BaseHeaderHash||!HeaderScope(core.RootElement,scope)||
           CText(before.RootElement,"carouselIndexHash")!=views.PreviousManifest||
           !SameHeaderField(before.RootElement,core.RootElement,"libraries")||
           !SameHeaderField(before.RootElement,core.RootElement,"carouselRules")||
           !SameHeaderField(before.RootElement,core.RootElement,"malConnection")||
           !SameHeaderField(before.RootElement,core.RootElement,"malAccount"))
            throw new InvalidDataException("Header context changed");
        var account=PendingInt(before.RootElement,"malAccount");
        CheckMalHeader(CGet(core.RootElement,"mal"),account,cancel);
        long? oldNext;
        using(var c=Command(db,tx,TemporalFirst,Args(scope)))
            oldNext=c.ExecuteScalar() is long ms?ms:null;
        var oldDue=CGet(before.RootElement,"carouselNextCheck");
        if(oldNext.HasValue?(oldDue.ValueKind!=JsonValueKind.Number||!oldDue.TryGetInt64(out long oldMs)||oldMs!=oldNext.Value||(!mixedTemporal&&oldMs<=now.ToUnixTimeMilliseconds())):
            oldDue.ValueKind!=JsonValueKind.Undefined)
            throw new InvalidDataException("Old deadline baseline mismatch");
        var next=NextHeaderDeadline(db,tx,scope,membership.Deadlines,now,cancel);
        var final=JsonNode.Parse(draft.Json)!.AsObject();
        final["carouselIndexHash"]=views.Manifest;
        final.Remove("carouselNextCheck");
        if(next.HasValue)final["carouselNextCheck"]=next.Value;
        var full=HeaderCanonical(final);
        var partition=PartitionHeader(JsonSerializer.SerializeToElement(final));
        var changes=baseline.Mal.Keys.Concat(partition.Mal.Keys).Distinct(StringComparer.Ordinal)
            .Where(id=>!baseline.Mal.TryGetValue(id,out var old)||!partition.Mal.TryGetValue(id,out var current)||old!=current).ToArray();
        if(!changes.Select(MalKey).ToHashSet().SetEquals(draft.ChangedMalIds)||changes.Length>CalculationRowLimit)
            throw new InvalidDataException("Incomplete MAL delta");
        foreach(var id in changes)
        {
            cancel.ThrowIfCancellationRequested();var args=Args(scope,("$id",id));
            if(partition.Mal.TryGetValue(id,out var entry))
                Run(db,tx,"INSERT INTO profile_mal_entries(server,profile,mal_id,entry_json,version_json) VALUES($s,$p,$id,$entry,$version) ON CONFLICT(server,profile,mal_id) DO UPDATE SET entry_json=excluded.entry_json,version_json=excluded.version_json",
                    [..args,("$entry",entry.Entry),("$version",entry.Version)]);
            else if(Run(db,tx,"DELETE FROM profile_mal_entries WHERE server=$s AND profile=$p AND mal_id=$id",args)!=1)
                throw new InvalidDataException("Missing removed MAL entry");
        }
        int count=checked(baseline.Count+rows.CountDelta);
        string revision=RevisionFromHashes(db,tx,scope,full,count,cancel);
        if(Run(db,tx,"UPDATE profiles SET revision=$new,header_json=$header,row_count=$count WHERE server=$s AND profile=$p AND revision=$old AND header_json=$base AND row_count=$previous",
            Args(scope,("$new",revision),("$header",partition.Core),("$count",count),("$old",baseline.Revision),("$base",baseline.Core),("$previous",baseline.Count)))!=1)
            throw new InvalidDataException("Header compare-and-swap failed");
        // DO NOT copy or relabel profile_validation here. Its old revision
        // cannot validate the new revision. A fresh proof is the next stage.
        cancel.ThrowIfCancellationRequested();
        return new(revision,full,count,next,changes.Length);
    }
}
