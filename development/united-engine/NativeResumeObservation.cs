using System.Security.Cryptography;
using System.Text.Json;

namespace MisioFlix.United.Development;

internal enum NativeResumeKind { Resume, ResumableFallback, NextUp }
internal sealed record ResumeHistoryInput(Guid Catalog,Guid Item,long Position,DateTimeOffset LastPlayback);
internal sealed record RemovedResumeInput(Guid ResumeId,DateTimeOffset RemovedAtUtc);
internal sealed record ResumeVisibilityInput(IReadOnlyCollection<Guid> Hidden,IReadOnlyDictionary<Guid,RemovedResumeInput> Removed)
{
    // Null means the file was positively observed absent, not a read error.
    // Only the requested profile's values are interpreted or retained.
    internal static ResumeVisibilityInput? Parse(Guid profile,string? hiddenDocument,string? removedDocument)
    {
        if(profile==Guid.Empty)return null;
        try
        {
            JsonElement Select(string? raw)
            {
                if(raw is null)return default;
                using var doc=JsonDocument.Parse(raw);
                if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new JsonException();
                var seen=new HashSet<Guid>();JsonElement selected=default;
                foreach(var field in doc.RootElement.EnumerateObject())
                {
                    if(!Guid.TryParse(field.Name,out var id)||id==Guid.Empty||!seen.Add(id))throw new JsonException();
                    if(id==profile)selected=field.Value.Clone();
                }
                return selected;
            }
            var hidden=Select(hiddenDocument);var removed=Select(removedDocument);
            var ids=new HashSet<Guid>();var entries=new Dictionary<Guid,RemovedResumeInput>();
            if(hidden.ValueKind!=JsonValueKind.Undefined)
            {
                if(hidden.ValueKind!=JsonValueKind.Array||hidden.GetArrayLength()>100000)return null;
                foreach(var item in hidden.EnumerateArray())
                    if(item.ValueKind!=JsonValueKind.String||!Guid.TryParse(item.GetString(),out var id)||id==Guid.Empty||!ids.Add(id))return null;
            }
            if(removed.ValueKind!=JsonValueKind.Undefined)
            {
                if(removed.ValueKind!=JsonValueKind.Object)return null;
                foreach(var field in removed.EnumerateObject())
                {
                    if(entries.Count>=100000||!Guid.TryParse(field.Name,out var id)||id==Guid.Empty||
                       field.Value.ValueKind!=JsonValueKind.Object||
                       field.Value.EnumerateObject().Select(x=>x.Name).Distinct().Count()!=field.Value.EnumerateObject().Count()||
                       !field.Value.TryGetProperty("resumeId",out var resume)||resume.ValueKind!=JsonValueKind.String||
                       !Guid.TryParse(resume.GetString(),out var resumeId)||resumeId==Guid.Empty||
                       !field.Value.TryGetProperty("removedAtUtc",out var date)||date.ValueKind!=JsonValueKind.String||
                       !date.TryGetDateTimeOffset(out var at)||at==DateTimeOffset.MinValue||
                       !entries.TryAdd(id,new(resumeId,at)))return null;
                }
            }
            return new(ids,entries);
        }
        catch(JsonException){return null;}
    }
}

internal sealed record NativeResumeEvidence(Scope Scope,int ResumeRows,int FallbackRows,int NextUpRows,int HistoryCandidates,
    int HistoryAuthorized,int HiddenRoots,int RemovedRoots,string Fingerprint);

// Receipts of the actual consumed native pages and local visibility inputs.
// No credential, raw media DTO, checkpoint, or authorization grant is retained.
internal sealed class NativeResumeObservation(Scope scope)
{
    private sealed class Traversal(int total)
    {
        internal readonly int Total=total;
        internal readonly HashSet<Guid> Seen=new();
        internal readonly List<string> Pages=new();
        internal int Offset;
        internal bool Ended;
    }
    private readonly Dictionary<NativeResumeKind,Traversal> _queries=new();
    private readonly Dictionary<Guid,ResumeHistoryInput> _history=new();
    private readonly HashSet<Guid> _checkedHistory=new();
    private readonly List<string> _historyPages=new();
    private bool? _fallbackRequired;
    private bool _historySet,_failed,_sealed;
    private int _pages,_authorized;
    private string? _visibility;
    private int _hidden,_removed;
    private static string Digest<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value))).ToLowerInvariant();
    private bool Refuse(){_failed=true;return false;}
    private bool Current(Guid profile)=>!_failed&&!_sealed&&!scope.IsShared&&scope.Server!=Guid.Empty&&profile==scope.Profile;
    private static JsonElement Field(JsonElement row,string name)
    {
        if(row.ValueKind!=JsonValueKind.Object)return default;
        if(row.TryGetProperty(name,out var v))return v;
        return row.TryGetProperty(char.ToLowerInvariant(name[0])+name[1..],out v)?v:default;
    }
    private static bool ValidRow(JsonElement row,bool nextUp,out Guid id)
    {
        id=Guid.Empty;var raw=Field(row,"Id");var type=Field(row,"Type");
        return raw.ValueKind==JsonValueKind.String&&Guid.TryParse(raw.GetString(),out id)&&id!=Guid.Empty&&
            type.ValueKind==JsonValueKind.String&&(nextUp?type.GetString()=="Episode":type.GetString() is "Movie" or "Episode")&&
            Field(row,"UserData").ValueKind==JsonValueKind.Object;
    }
    internal bool Page(Guid profile,NativeResumeKind kind,int offset,JsonElement items,JsonElement total,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(!Current(profile)||!Enum.IsDefined(kind)||offset<0||items.ValueKind!=JsonValueKind.Array||
           total.ValueKind!=JsonValueKind.Number||!total.TryGetInt32(out int count)||count<0||count>100000||
           ++_pages>4096||kind==NativeResumeKind.ResumableFallback&&_fallbackRequired!=true)return Refuse();
        if(!_queries.TryGetValue(kind,out var query))
        {
            if(offset!=0)return Refuse();
            _queries.Add(kind,query=new(count));
        }
        int length=items.GetArrayLength();
        if(query.Ended||query.Total!=count||offset!=query.Offset||length>200||length>count-offset||
           length==0&&offset!=count)return Refuse();
        foreach(var row in items.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            if(!ValidRow(row,kind==NativeResumeKind.NextUp,out var id)||!query.Seen.Add(id))return Refuse();
        }
        query.Pages.Add(Digest(new{offset,count,items}));query.Offset+=length;
        if(length==0){query.Ended=true;query.Seen.Clear();}
        return true;
    }
    internal bool RequireFallback(Guid profile,bool required)
    {
        if(!Current(profile)||_fallbackRequired.HasValue||!_queries.TryGetValue(NativeResumeKind.Resume,out var query)||!query.Ended)
            return Refuse();
        _fallbackRequired=required;return true;
    }
    internal bool SetHistory(Guid profile,IReadOnlyCollection<ResumeHistoryInput> candidates,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(!Current(profile)||_historySet||candidates.Count>100000)return Refuse();
        var roots=new HashSet<Guid>();
        foreach(var entry in candidates)
        {
            cancel.ThrowIfCancellationRequested();
            if(entry.Catalog==Guid.Empty||entry.Item==Guid.Empty||entry.Position<0||entry.LastPlayback==DateTimeOffset.MinValue||
               !roots.Add(entry.Catalog)||!_history.TryAdd(entry.Item,entry))return Refuse();
        }
        _historySet=true;return true;
    }
    internal bool HistoryBatch(Guid profile,IReadOnlyCollection<Guid> requested,JsonElement items,JsonElement total,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(!Current(profile)||!_historySet||requested.Count is <1 or >80||items.ValueKind!=JsonValueKind.Array||
           total.ValueKind!=JsonValueKind.Number||!total.TryGetInt32(out int count)||count!=items.GetArrayLength()||count>requested.Count)
            return Refuse();
        var wanted=requested.ToHashSet();var seen=new HashSet<Guid>();
        if(wanted.Count!=requested.Count||wanted.Any(id=>!_history.ContainsKey(id)||!_checkedHistory.Add(id)))return Refuse();
        foreach(var row in items.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            if(!ValidRow(row,false,out var id)||!wanted.Contains(id)||!seen.Add(id))return Refuse();
        }
        // Missing IDs are a positively counted, authorized absence, not a
        // synthetic native row for a deleted or inaccessible history item.
        _authorized+=count;
        _historyPages.Add(Digest(new{requested=requested.ToArray(),items}));
        return true;
    }
    internal bool Visibility(Guid profile,ResumeVisibilityInput value)
    {
        if(!Current(profile)||_visibility is not null||value.Hidden.Count>100000||value.Removed.Count>100000||
           value.Hidden.Any(id=>id==Guid.Empty)||value.Hidden.Distinct().Count()!=value.Hidden.Count||
           value.Removed.Any(x=>x.Key==Guid.Empty||x.Value.ResumeId==Guid.Empty||x.Value.RemovedAtUtc==DateTimeOffset.MinValue))return Refuse();
        _hidden=value.Hidden.Count;_removed=value.Removed.Count;
        _visibility=Digest(new{hidden=value.Hidden.Order(),removed=value.Removed.OrderBy(x=>x.Key)});
        return true;
    }
    internal NativeResumeEvidence? Seal()
    {
        if(!Current(scope.Profile)||!_fallbackRequired.HasValue||!_historySet||_visibility is null||
           !_queries.ContainsKey(NativeResumeKind.Resume)||!_queries.ContainsKey(NativeResumeKind.NextUp)||
           _queries.ContainsKey(NativeResumeKind.ResumableFallback)!=_fallbackRequired.Value||
           _queries.Values.Any(q=>!q.Ended)||!_checkedHistory.SetEquals(_history.Keys))return null;
        _sealed=true;
        return new(scope,_queries[NativeResumeKind.Resume].Total,_queries.GetValueOrDefault(NativeResumeKind.ResumableFallback)?.Total??0,
            _queries[NativeResumeKind.NextUp].Total,_history.Count,_authorized,_hidden,_removed,
            Digest(new{version="mf-native-resume-v1",server=scope.S,profile=scope.P,fallback=_fallbackRequired,
                queries=_queries.OrderBy(x=>x.Key).Select(x=>new{kind=(int)x.Key,x.Value.Total,x.Value.Pages}),
                history=_history.Values.OrderBy(x=>x.Item),historyPages=_historyPages,visibility=_visibility}));
    }
}
