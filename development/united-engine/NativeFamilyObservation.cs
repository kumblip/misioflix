using System.Security.Cryptography;
using System.Text.Json;

namespace MisioFlix.United.Development;

// Actual authorized episode DTOs plus the local native identities used to
// resolve them. Kept apart from projected watch summaries and from checkpoints.
internal sealed record NativeEpisodeAddress(Guid Id,Guid Series,Guid Season,int? Number,int? SeasonNumber);
internal sealed record NativeFamilyEvidence(Scope Scope,int Episodes,int CollectionRoots,int CollectionEdges,string Fingerprint);
internal sealed class NativeFamilyObservation(Scope scope,IReadOnlyDictionary<Guid,bool> roots,IReadOnlyDictionary<Guid,Guid> seasons)
{
    private readonly Dictionary<Guid,bool> _roots=new(roots);
    private readonly Dictionary<Guid,Guid> _seasons=new(seasons);
    private readonly HashSet<Guid> _seen=new();
    private readonly List<string> _pages=new();
    private readonly Dictionary<Guid,string> _collections=new();
    private readonly HashSet<Guid> _selectedCollections=new();
    private Dictionary<Guid,int>? _collectionCounts;
    private int? _total;
    private int _offset,_edges;
    private bool _ended,_failed,_sealed;
    private static string Digest<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value))).ToLowerInvariant();
    private bool Refuse(){_failed=true;return false;}
    private static JsonElement Field(JsonElement row,string name)
    {
        if(row.ValueKind!=JsonValueKind.Object)return default;
        if(row.TryGetProperty(name,out var value))return value;
        return row.TryGetProperty(char.ToLowerInvariant(name[0])+name[1..],out value)?value:default;
    }
    private static bool IdMatches(JsonElement row,string name,Guid id,bool optional=false)
    {
        var field=Field(row,name);
        if(optional&&field.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)return true;
        return field.ValueKind==JsonValueKind.String&&Guid.TryParse(field.GetString(),out var parsed)&&parsed==id;
    }
    private bool ValidScope(Guid profile)=>scope.Server!=Guid.Empty&&!scope.IsShared&&profile==scope.Profile;
    internal bool Page(Guid profile,int offset,JsonElement items,JsonElement total,IReadOnlyList<NativeEpisodeAddress> addresses,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(_failed||_sealed||_ended||!ValidScope(profile)||offset!=_offset||items.ValueKind!=JsonValueKind.Array||
           total.ValueKind!=JsonValueKind.Number||!total.TryGetInt32(out int count)||count<0||count>1000000||
           _total.HasValue&&_total.Value!=count||_pages.Count>=32768)return Refuse();
        _total=count;
        int length=items.GetArrayLength();
        if(length!=addresses.Count||length>400||length>count-offset||length==0&&offset!=count)return Refuse();
        int index=0;
        foreach(var row in items.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            var address=addresses[index++];
            var type=Field(row,"Type");
            if(address.Id==Guid.Empty||address.Series==Guid.Empty||!_roots.TryGetValue(address.Series,out var series)||!series||
               address.Season!=Guid.Empty&&(!_seasons.TryGetValue(address.Season,out var parent)||parent!=address.Series)||
               !IdMatches(row,"Id",address.Id)||!IdMatches(row,"SeriesId",address.Series,true)||!IdMatches(row,"SeasonId",address.Season,true)||
               type.ValueKind!=JsonValueKind.String||type.GetString()!="Episode"||Field(row,"UserData").ValueKind!=JsonValueKind.Object||
               !_seen.Add(address.Id))return Refuse();
        }
        // Retain digests only, not a second copy of the complete episode DTOs.
        _pages.Add(Digest(new{offset,count,items,addresses}));
        _offset+=length;
        if(length==0){_ended=true;_seen.Clear();}
        return true;
    }
    internal bool CollectionMembership(Guid profile,Guid root,IReadOnlyCollection<(Guid Id,string Name)> memberships,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(_failed||_sealed||_collectionCounts is not null||!ValidScope(profile)||!_roots.ContainsKey(root)||_collections.ContainsKey(root)||
           memberships.Count>1000000-_edges||memberships.Any(x=>x.Id==Guid.Empty||x.Name is null)||
           memberships.Select(x=>x.Id).Distinct().Count()!=memberships.Count)return Refuse();
        _edges+=memberships.Count;
        if(memberships.Count!=0)
            _selectedCollections.Add(memberships.OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id).First().Id);
        _collections.Add(root,Digest(memberships.OrderBy(x=>x.Id).Select(x=>new{id=x.Id,name=x.Name})));
        return true;
    }
    // The badge consumes the native count of the first alphabetical
    // collection per root, not the number of projected members. Require an
    // explicit count (including observed zero) for exactly those identities.
    internal bool CollectionCounts(Guid profile,IReadOnlyDictionary<Guid,int> counts,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(_failed||_sealed||_collectionCounts is not null||!ValidScope(profile)||
           !_roots.Keys.ToHashSet().SetEquals(_collections.Keys)||counts.Count>60000||
           !_selectedCollections.SetEquals(counts.Keys)||counts.Any(x=>x.Key==Guid.Empty||x.Value<0))
            return Refuse();
        _collectionCounts=new(counts);
        return true;
    }
    internal NativeFamilyEvidence? Seal()
    {
        if(_failed||_sealed||!ValidScope(scope.Profile)||!_ended||_collectionCounts is null||_roots.Count>60000||_seasons.Count>60000||
           _roots.Keys.Any(x=>x==Guid.Empty)||_seasons.Any(x=>x.Key==Guid.Empty||_roots.ContainsKey(x.Key)||
             !_roots.TryGetValue(x.Value,out var series)||!series)||
           !_roots.Keys.ToHashSet().SetEquals(_collections.Keys))return null;
        _sealed=true;
        return new(scope,_offset,_collections.Count,_edges,Digest(new{version="mf-native-family-v2",server=scope.S,profile=scope.P,
            roots=_roots.OrderBy(x=>x.Key),seasons=_seasons.OrderBy(x=>x.Key),pages=_pages,collections=_collections.OrderBy(x=>x.Key),counts=_collectionCounts.OrderBy(x=>x.Key)}));
    }
}
