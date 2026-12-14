using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MisioFlix.United.Development;

// Evidence of the actual authorized native listing traversal. Not a complete
// source checkpoint: episode state, collection edges, policy, and consumption
// of these inputs by the projection still require their own attestations.
internal enum NativeListingKind { Main, Direct, Target }
internal readonly record struct NativeListingKey(NativeListingKind Kind,Guid View=default,Guid Target=default);
internal sealed record NativeListingEvidence(Scope Scope,int Queries,int Records,string Fingerprint);
internal sealed class NativeListingObservation
{
    private sealed class Traversal(int total)
    {
        internal readonly int Total=total;
        internal int Offset;
        internal HashSet<Guid>? Seen=new();
        internal readonly List<string> Pages=new();
        internal bool Ended=>Seen is null;
    }
    private readonly Scope _scope;
    private readonly Dictionary<NativeListingKey,Traversal> _queries=new();
    private int _pages,_records;
    private bool _failed,_sealed;
    internal NativeListingObservation(Scope scope)
    {
        if(scope.Server==Guid.Empty||scope.IsShared)throw new ArgumentException("Native observation requires a private server scope");
        _scope=scope;
    }
    private static string Digest(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private bool Refuse(){_failed=true;return false;}
    private static JsonElement Field(JsonElement row,string name)
    {
        if(row.ValueKind!=JsonValueKind.Object)return default;
        if(row.TryGetProperty(name,out var value))return value;
        return row.TryGetProperty(char.ToLowerInvariant(name[0])+name[1..],out value)?value:default;
    }
    private static bool ValidKey(NativeListingKey key)=>key.Kind switch
    {
        NativeListingKind.Main=>key.View==Guid.Empty&&key.Target==Guid.Empty,
        NativeListingKind.Direct=>key.View!=Guid.Empty&&key.Target==Guid.Empty,
        NativeListingKind.Target=>key.View!=Guid.Empty&&key.Target!=Guid.Empty,
        _=>false
    };
    // The replay uses the same query constructor as the first observation.
    // No caller-supplied URLs, credentials or arbitrary query fragments.
    internal static string QueryPath(Guid profile,NativeListingKey key,int offset)
    {
        if(profile==Guid.Empty||!ValidKey(key)||offset<0)throw new ArgumentException("Invalid native listing query");
        var user=$"Items?UserId={profile:N}";
        if(key.Kind==NativeListingKind.Direct)
            return user+$"&ParentId={key.View:N}&Recursive=false&CollapseBoxSetItems=false&EnableImages=false&EnableUserData=false&EnableTotalRecordCount=true&SortBy=SortName&SortOrder=Ascending&StartIndex={offset}&Limit=400";
        return user+(key.Kind==NativeListingKind.Target?$"&ParentId={key.View:N}&Ids={key.Target:N}&CollapseBoxSetItems=false":"")+
            "&Recursive=true&IncludeItemTypes=Movie,Series,Season,Folder,BoxSet&CollapseBoxSetItems=false"+
            "&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount,ParentId&EnableUserData=true&EnableTotalRecordCount=true"+
            $"&SortBy=SortName&SortOrder=Ascending&StartIndex={offset}&Limit={(key.Kind==NativeListingKind.Target?1:400)}";
    }
    internal NativeListingKey[] ReplayKeys()
        =>_sealed&&!_failed?_queries.Keys.OrderBy(k=>k.Kind).ThenBy(k=>k.View).ThenBy(k=>k.Target).ToArray()
            :throw new InvalidOperationException("Native listing has not been sealed");

    // Shared optional metadata may be appended to a light DTO in a different
    // property order. Compare actual content, not JSON object property order.
    // Array order, page order, nulls and scalar values remain significant.
    private static void Canonical(Utf8JsonWriter writer,JsonElement value,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        switch(value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach(var field in value.EnumerateObject().OrderBy(x=>x.Name,StringComparer.Ordinal))
                {writer.WritePropertyName(field.Name);Canonical(writer,field.Value,cancel);}
                writer.WriteEndObject();break;
            case JsonValueKind.Array:
                writer.WriteStartArray();foreach(var child in value.EnumerateArray())Canonical(writer,child,cancel);
                writer.WriteEndArray();break;
            default:value.WriteTo(writer);break;
        }
    }
    private static string PageDigest(int offset,int count,JsonElement items,CancellationToken cancel)
    {
        using var buffer=new MemoryStream();
        using(var writer=new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();writer.WriteNumber("offset",offset);writer.WriteNumber("count",count);
            writer.WritePropertyName("items");Canonical(writer,items,cancel);writer.WriteEndObject();
        }
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0,checked((int)buffer.Length)))).ToLowerInvariant();
    }
    internal bool Page(Guid profile,NativeListingKey key,int offset,JsonElement items,JsonElement total,
        CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(_failed||_sealed||profile!=_scope.Profile||!ValidKey(key)||offset<0||
           items.ValueKind!=JsonValueKind.Array||total.ValueKind!=JsonValueKind.Number||
           !total.TryGetInt32(out int count)||count<0||count>100000||
           key.Kind==NativeListingKind.Target&&count>1||++_pages>32768)return Refuse();
        if(!_queries.TryGetValue(key,out var query))
        {
            if(offset!=0||_queries.Count>=8192)return Refuse();
            _queries.Add(key,query=new(count));
        }
        int length=items.GetArrayLength();
        if(query.Ended||query.Total!=count||query.Offset!=offset||length>400||
           length>count-offset||_records+length>2000000)return Refuse();
        if(length==0&&offset!=count)return Refuse();
        foreach(var row in items.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            var id=Field(row,"Id");var type=Field(row,"Type");
            if(id.ValueKind!=JsonValueKind.String||!Guid.TryParse(id.GetString(),out var parsed)||parsed==Guid.Empty||
               type.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(type.GetString())||
               key.Kind==NativeListingKind.Target&&parsed!=key.Target||!query.Seen!.Add(parsed))return Refuse();
        }
        // Hash one page at a time; keep only digests and in-flight IDs. Do
        // not retain copies of native personal data or request credentials.
        query.Pages.Add(PageDigest(offset,count,items,cancel));
        query.Offset+=length;_records+=length;
        if(length==0)query.Seen=null;
        return true;
    }
    internal NativeListingEvidence? Seal(IReadOnlyCollection<Guid> views)
    {
        if(_failed||_sealed||views.Any(v=>v==Guid.Empty)||views.Distinct().Count()!=views.Count||
           !_queries.ContainsKey(new(NativeListingKind.Main))||_queries.Values.Any(q=>!q.Ended))return null;
        var expected=views.ToHashSet();
        if(!_queries.Keys.Where(k=>k.Kind==NativeListingKind.Direct).Select(k=>k.View).ToHashSet().SetEquals(expected)||
           _queries.Keys.Any(k=>k.Kind==NativeListingKind.Target&&!expected.Contains(k.View)))return null;
        _sealed=true;
        var fingerprint=Digest(JsonSerializer.Serialize(new{version="mf-native-listings-v2",server=_scope.S,profile=_scope.P,
            queries=_queries.OrderBy(x=>x.Key.Kind).ThenBy(x=>x.Key.View).ThenBy(x=>x.Key.Target)
                .Select(x=>new{kind=(int)x.Key.Kind,view=x.Key.View,target=x.Key.Target,total=x.Value.Total,pages=x.Value.Pages})}));
        return new(_scope,_queries.Count,_records,fingerprint);
    }
}
