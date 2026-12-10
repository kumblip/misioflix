using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MisioFlix.United.Development;

internal sealed partial class EngineStore
{
    // Only the completed, identity-checked paginated pull may call this method.
    // Caller holds existing FileGate / account guard through the commit.
    // "absent" is a compare-and-swap for first import, not an unconditional write.
    // Mapping values cover old AND new dependencies of each changed source.
    internal MalResult WriteMalFull(Scope scope,int account,string expectedRevision,
        string metaJson,IReadOnlyDictionary<int,string> entries,
        IReadOnlyDictionary<int,IReadOnlyCollection<Guid>>? completeRoots)
    {
        Validate(scope);
        if(scope.IsShared||account<=0|| (expectedRevision!="absent" &&
            (!Guid.TryParseExact(expectedRevision,"N",out var rev)||rev==Guid.Empty)))
            throw new ArgumentException("Invalid full MAL scope");
        var meta=ParseMeta(metaJson,account);
        if(!meta.Complete||meta.AsOf!=meta.FullReadStarted||meta.AsOf!=meta.BaseAsOf)
            throw new ArgumentException("Full MAL observation must be complete");
        // Make an owned snapshot; the caller must not mutate inputs during capture.
        var desired=entries.ToDictionary(x=>x.Key,x=>x.Value);
        foreach(var (id,json) in desired)
        {
            if(id<=0)throw new ArgumentException("Invalid MAL ID");
            ValidateMalEntry(json,id);
        }
        var domain="mal-archive:"+scope.P+":"+account.ToString(CultureInfo.InvariantCulture);
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);Ensure(db,tx,scope);
        using(var check=Command(db,tx,"SELECT 1 FROM source_migrations WHERE domain=$d",("$d",domain)))
            if(check.ExecuteScalar() is null)throw new InvalidOperationException("MAL archive migration not completed");
        string? oldJson=ReadArchiveRow(db,tx,domain,scope.P,"meta");
        var old=oldJson is null?null:ParseMeta(oldJson,account);
        if((old?.Revision??"absent")!=expectedRevision||
            (old is not null&&old.AsOf>meta.AsOf))return MalResult.Superseded;
        var previous=new Dictionary<int,string>();
        using(var c=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain=$d AND owner=$p AND record_key<>'meta'",("$d",domain),("$p",scope.P)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            var key=r.GetString(0);var json=r.GetString(1);
            if(!int.TryParse(key,NumberStyles.None,CultureInfo.InvariantCulture,out int id)||id<=0||
                key!=id.ToString(CultureInfo.InvariantCulture)||old is null)
                throw new InvalidOperationException("Invalid previous MAL archive");
            ValidateMalEntry(json,id);previous.Add(id,json);
        }
        static bool Equal(string a,string b)
        {
            if(a==b)return true;
            using var x=JsonDocument.Parse(a);using var y=JsonDocument.Parse(b);
            return JsonElement.DeepEquals(x.RootElement,y.RootElement);
        }
        var removed=previous.Keys.Where(id=>!desired.ContainsKey(id)).ToArray();
        var changed=desired.Where(x=>!previous.TryGetValue(x.Key,out var json)||!Equal(json,x.Value)).ToArray();
        bool headerChanged=old is null||!old.Complete||old.Username!=meta.Username;
        // An identical full pull advances only the existing scheduler state (caller).
        // Do not advance the old archive's authoritative observation floor/revision.
        if(!headerChanged&&removed.Length==0&&changed.Length==0){tx.Commit();return MalResult.Unchanged;}
        if(old is not null&&string.Equals(old.Revision,meta.Revision,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Changed full archive requires new revision");
        var state=Read(db,tx,scope);
        var pending=_pendingLimit-(state.Head-state.Cursor);
        var events=new List<(int Id,Guid Root)>();
        bool unknown=headerChanged,overflow=false;
        if(!unknown)
        {
            foreach(int id in removed.Concat(changed.Select(x=>x.Key)))
            {
                if(completeRoots is null||!completeRoots.TryGetValue(id,out var roots)||
                   roots.Count==0||roots.Any(x=>x==Guid.Empty)){unknown=true;break;}
                if(roots.Count>4096){overflow=true;break;}
                foreach(var root in roots.Distinct())
                {
                    if(events.Count>=pending){overflow=true;break;}
                    events.Add((id,root));
                }
                if(overflow)break;
            }
        }
        foreach(int id in removed)
            Run(db,tx,"DELETE FROM source_records WHERE domain=$d AND owner=$p AND record_key=$k",
                ("$d",domain),("$p",scope.P),("$k",id.ToString(CultureInfo.InvariantCulture)));
        foreach(var (id,json) in changed)
            PutArchiveRow(db,tx,domain,scope.P,id.ToString(CultureInfo.InvariantCulture),json);
        PutArchiveRow(db,tx,domain,scope.P,"meta",metaJson);
        if(unknown||overflow)
        {
            MarkGap(db,tx,scope,unknown?GapReason.Unknown:GapReason.Overflow);
            tx.Commit();return MalResult.Gap;
        }
        long seq=state.Head;
        foreach(var (id,root) in events)
        {
            Run(db,tx,EngineSql.Append,Args(scope,("$seq",checked(++seq)),("$id",Guid.NewGuid().ToString("N")),
                ("$domain",(int)Domain.Mal),("$kind",(int)EventKind.Invalidate),("$root",root.ToString("N")),
                ("$source",MalSourceKey.Encode(account,id).ToString("N"))));
            Run(db,tx,EngineSql.AdvanceHead,Args(scope));
        }
        tx.Commit();return MalResult.Recorded;
    }
}
internal sealed partial class EventIngress
{
    internal IngressResult SaveMalFull(Guid profile,int account,string expectedRevision,string metaJson,
        IReadOnlyDictionary<int,string> entries,IReadOnlyDictionary<int,IReadOnlyCollection<Guid>>? completeRoots=null)
    {
        if(profile==Guid.Empty)throw new ArgumentException("MAL requires profile");
        return Run(()=>
        {
            switch(store.WriteMalFull(new Scope(server,profile),account,expectedRevision,metaJson,entries,completeRoots))
            {
                case EngineStore.MalResult.Unchanged:return IngressResult.Unchanged;
                case EngineStore.MalResult.Recorded:_recorded++;return IngressResult.Recorded;
                case EngineStore.MalResult.Gap:_gaps++;return IngressResult.Gap;
                case EngineStore.MalResult.Superseded:return IngressResult.Superseded;
                default:throw new InvalidOperationException("Unknown MAL result");
            }
        });
    }
    // Called after verified account-link change while the account guard excludes readers.
    // No token access, no archive deletion. Host must block on failure and reconcile on restart.
    internal IngressResult MalAccountChanged(Guid profile)
    {
        if(profile==Guid.Empty)throw new ArgumentException("MAL requires profile");
        return Run(()=>Gap(profile));
    }
}
