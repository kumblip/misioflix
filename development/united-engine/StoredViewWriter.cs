using Microsoft.Data.Sqlite;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace MisioFlix.United.Development;

internal sealed record StoredViewPatch(Batch Batch,string PreviousManifest,string Manifest,
    IReadOnlyList<string> ChangedKeys,int ReencodedViews);

internal sealed partial class EngineStore
{
    private const int StoredViewBytes=32*1024*1024;
    private const int StoredViewLimit=16384;
    private const int StoredIdLimit=100_000;
    private static string ViewDigest(string text)=>ProjectionRowCodec.Hash(text);
    internal static string StoredViewManifest(IReadOnlyDictionary<string,string> views)
        =>ViewDigest(string.Concat(views.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>ViewDigest(x.Key)+":"+ViewDigest(x.Value)+"\n")));
    private static string[]? CarouselMembers(JsonElement value,string[] orderedIds)
    {
        if(value.ValueKind==JsonValueKind.Array)
        {
            if(value.EnumerateArray().Any(v=>v.ValueKind!=JsonValueKind.String))return null;
            return value.EnumerateArray().Select(v=>v.GetString()!).ToArray();
        }
        if(value.ValueKind!=JsonValueKind.String||value.GetString() is not { } text||!text.StartsWith("b1:",StringComparison.Ordinal))return null;
        var ids=orderedIds;var encoded=text[3..];
        if(encoded.Any(c=>!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))return null;
        try
        {
            var standard=encoded.Replace('-','+').Replace('_','/');var bits=Convert.FromBase64String(standard.PadRight((standard.Length+3)/4*4,'='));
            if(bits.Length!=(ids.Length+7)/8||Base64Url(bits)!=encoded||ids.Length%8!=0&&(bits[^1]>> (ids.Length%8))!=0)return null;
            return ids.Where((_,i)=>(bits[i/8]&(1<<(i%8)))!=0).ToArray();
        }
        catch(FormatException){return null;}
    }
    private static string Base64Url(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');

    private static string[] StoredIds(SqliteConnection db,SqliteTransaction tx,Scope scope,CancellationToken cancel)
    {
        var ids=new List<string>();
        using var c=Command(db,tx,"SELECT item FROM profile_items WHERE server=$s AND profile=$p ORDER BY item LIMIT $limit",Args(scope,("$limit",StoredIdLimit+1)));
        using var r=c.ExecuteReader();
        while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();var id=r.GetString(0);
            if(!GuidN(id)||ids.Count>=StoredIdLimit)throw new InvalidDataException("Invalid view identity index");
            ids.Add(id);
        }
        return ids.ToArray();
    }
    private static string EncodeStoredView(HashSet<string> members,string[] orderedIds,
        IReadOnlyDictionary<string,int> positions)
    {
        var array=JsonSerializer.Serialize(members.OrderBy(x=>x,StringComparer.Ordinal).ToArray());
        var bits=new byte[(orderedIds.Length+7)/8];
        foreach(var id in members)
        {
            if(!positions.TryGetValue(id,out int pos))throw new InvalidDataException("View references absent row");
            bits[pos/8]|=(byte)(1<<(pos%8));
        }
        var packed=JsonSerializer.Serialize("b1:"+Base64Url(bits));
        return packed.Length<array.Length?packed:array;
    }

    // Component of an outer transaction: call BEFORE ApplyFamilyRows so
    // old bitsets are decoded against the actual old ordered ID universe.
    // The returned manifest MUST be written with the rows and header, or
    // the whole transaction rolled back. No standalone publication.
    internal StoredViewPatch ApplyStoredViews(SqliteConnection db,SqliteTransaction tx,
        ViewMembershipPatch patch,string expectedManifest,CancellationToken cancel=default)
    {
        var rows=patch.Rows;var batch=rows.Plan.Batch;var scope=batch.Scope;
        Validate(scope);cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||batch.Reconcile||!SameBatch(db,tx,batch))
            throw new InvalidDataException("Stale view patch");
        RequirePlanCoverage(db,tx,batch);
        string header;
        using(var c=Command(db,tx,"SELECT header_json FROM profiles WHERE server=$s AND profile=$p",Args(scope)))
            header=c.ExecuteScalar() as string??throw new InvalidDataException("Missing profile");
        using(var doc=JsonDocument.Parse(header))
            if(CText(doc.RootElement,"carouselIndexHash")!=expectedManifest||
               CGet(doc.RootElement,"carouselIndex").ValueKind!=JsonValueKind.Undefined)
                throw new InvalidDataException("Unproven external view baseline");
        var old=new Dictionary<string,string>(StringComparer.Ordinal);long bytes=0;
        using(var c=Command(db,tx,"SELECT view_key,members_json FROM profile_carousel_views WHERE server=$s AND profile=$p ORDER BY view_key",Args(scope)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();var key=r.GetString(0);var value=r.GetString(1);
            bytes+=128L+Encoding.UTF8.GetByteCount(key)+Encoding.UTF8.GetByteCount(value);
            if(key.Length is 0 or >20064||bytes>StoredViewBytes||old.Count>=StoredViewLimit)
                throw new InvalidDataException("View capacity exceeded");
            old.Add(key,value);
        }
        if(StoredViewManifest(old)!=expectedManifest)throw new InvalidDataException("View manifest mismatch");
        if(patch.Edits.Count>CalculationRowLimit||patch.Edits.Any(e=>!old.ContainsKey(e.Key)||e.Root==Guid.Empty||!rows.Plan.Families.Contains(e.Root))||
           patch.Edits.Select(e=>(e.Key,e.Root)).Distinct().Count()!=patch.Edits.Count||
           !patch.ChangedKeys.ToHashSet(StringComparer.Ordinal).SetEquals(patch.Edits.Select(e=>e.Key)))
            throw new InvalidDataException("Unknown or incomplete view edit");
        var previousIds=rows.PreviousRows.Select(r=>r.Id.ToString("N")).ToHashSet(StringComparer.Ordinal);
        var currentIds=rows.CurrentRows.Select(r=>r.Id.ToString("N")).ToHashSet(StringComparer.Ordinal);
        var removed=previousIds.Except(currentIds).ToHashSet(StringComparer.Ordinal);
        var added=currentIds.Except(previousIds).ToHashSet(StringComparer.Ordinal);
        if(!removed.SetEquals(rows.Removed.Select(id=>id.ToString("N"))))throw new InvalidDataException("Row universe mismatch");
        var oldIds=StoredIds(db,tx,scope,cancel);var oldSet=oldIds.ToHashSet(StringComparer.Ordinal);
        if(!previousIds.IsSubsetOf(oldSet)||added.Overlaps(oldSet))throw new InvalidDataException("View row baseline mismatch");
        var newIds=oldIds.Where(id=>!removed.Contains(id)).Concat(added).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
        if(newIds.Length>StoredIdLimit)throw new InvalidDataException("Row universe capacity exceeded");
        var positions=newIds.Select((id,pos)=>(id,pos)).ToDictionary(x=>x.id,x=>x.pos,StringComparer.Ordinal);
        bool rebase=removed.Count!=0||added.Count!=0;
        var edits=patch.Edits.GroupBy(e=>e.Key).ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var next=new Dictionary<string,string>(old,StringComparer.Ordinal);var changed=new List<string>();int reencoded=0;
        bytes=0;
        foreach(var (key,value) in old)
        {
            cancel.ThrowIfCancellationRequested();
            using var doc=JsonDocument.Parse(value);
            var decoded=CarouselMembers(doc.RootElement,oldIds);
            if(decoded is null||decoded.Any(id=>!oldSet.Contains(id))||decoded.Distinct(StringComparer.Ordinal).Count()!=decoded.Length)
                throw new InvalidDataException("Invalid persisted view members");
            var members=decoded.ToHashSet(StringComparer.Ordinal);
            if(edits.TryGetValue(key,out var changes))
                foreach(var edit in changes)
                {
                    var id=edit.Root.ToString("N");
                    if(edit.Remove?!members.Remove(id):!members.Add(id))
                        throw new InvalidDataException("View edit disagrees with baseline");
                }
            // Never silently remove a missing membership edit. A deleted
            // row cannot remain in any view, including unrelated bitsets.
            if(members.Any(id=>!positions.ContainsKey(id)))throw new InvalidDataException("Dangling view member");
            if(changes is not null||rebase&&doc.RootElement.ValueKind==JsonValueKind.String)
            {
                var encoded=EncodeStoredView(members,newIds,positions);
                if(rebase&&doc.RootElement.ValueKind==JsonValueKind.String)reencoded++;
                if(encoded!=value){next[key]=encoded;changed.Add(key);}
            }
            bytes+=128L+Encoding.UTF8.GetByteCount(key)+Encoding.UTF8.GetByteCount(next[key]);
            if(bytes>StoredViewBytes)throw new InvalidDataException("View capacity exceeded");
        }
        foreach(var key in changed)
        {
            cancel.ThrowIfCancellationRequested();
            if(Run(db,tx,"UPDATE profile_carousel_views SET members_json=$json WHERE server=$s AND profile=$p AND view_key=$key",
                Args(scope,("$json",next[key]),("$key",key)))!=1)throw new InvalidDataException("Missing view");
        }
        return new(batch,expectedManifest,StoredViewManifest(next),changed.AsReadOnly(),reencoded);
    }
}
