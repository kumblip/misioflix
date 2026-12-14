using System.Security.Cryptography;
using System.Text.Json;

namespace MisioFlix.United.Development;

internal enum NativeResumeKind { Resume, ResumableFallback, NextUp }
internal sealed record ResumeHistoryInput(Guid Catalog,Guid Item,long Position,DateTimeOffset LastPlayback);
internal sealed record ResumeNativeIdentity(Guid Item,Guid Root,string Type,int Season,int Episode);
internal sealed record ResumeHistoryLookup(Guid Catalog,Guid Item,ResumeNativeIdentity? Native);
internal sealed record ResumeWatchedDecision(Guid Item,ResumeNativeIdentity? Native,bool Watched);
internal sealed record StoredResumeEntry(Guid Item,string State,long Position,DateTimeOffset? LastStarted);
internal sealed record StoredResumeTitle(DateTimeOffset? LastPlayback,StoredResumeEntry[] Entries);
internal sealed record ResumeHistoryProof(ResumeHistoryInput[] Candidates,ResumeHistoryLookup[] Lookups,ResumeWatchedDecision[] Watched,
    Func<Guid,string,StoredResumeTitle> ReadStored);
internal sealed record ResumeHistoryAudit(int HistoryRecords,int Candidates,int Lookups,int WatchedDecisions,string Fingerprint);
internal sealed record RemovedResumeInput(Guid ResumeId,DateTimeOffset RemovedAtUtc);
internal sealed record ResumeVisibilityEvidence(Scope Scope,int HiddenRoots,int RemovedRoots,string Fingerprint)
{
    internal static ResumeVisibilityEvidence Capture(Scope scope,ResumeVisibilityInput input)
    {
        if(scope.Server==Guid.Empty||scope.IsShared||input.Hidden.Count>100000||input.Removed.Count>100000||
           input.Hidden.Any(x=>x==Guid.Empty)||input.Hidden.Distinct().Count()!=input.Hidden.Count||
           input.Removed.Any(x=>x.Key==Guid.Empty||x.Value.ResumeId==Guid.Empty||x.Value.RemovedAtUtc==DateTimeOffset.MinValue))
            throw new InvalidDataException("Invalid United resume visibility evidence");
        // DateTimeOffset equality compares instants. Normalize offsets to UTC
        // before hashing so equivalent document formats are not a change.
        var hash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
            version="mf-resume-visibility-v1",server=scope.S,profile=scope.P,hidden=input.Hidden.Order(),
            removed=input.Removed.OrderBy(x=>x.Key).Select(x=>new{root=x.Key,resume=x.Value.ResumeId,at=x.Value.RemovedAtUtc.ToUniversalTime()})
        }))).ToLowerInvariant();
        return new(scope,input.Hidden.Count,input.Removed.Count,hash);
    }
    internal static void Verify(Scope scope,ResumeVisibilityEvidence? consumed,ResumeVisibilityEvidence? repeated)
    {
        if(consumed is null||repeated is null||consumed.Scope!=scope||scope.IsShared||consumed!=repeated||
           consumed.HiddenRoots is <0 or >100000||consumed.RemovedRoots is <0 or >100000||
           !SharedExternalInventory.Hash(consumed.Fingerprint))
            throw new InvalidDataException("United resume visibility source differs or incomplete");
    }
}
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
    int HistoryAuthorized,int HiddenRoots,int RemovedRoots,string Fingerprint,bool ReplayVerified=false,
    ResumeVisibilityEvidence? Visibility=null,string? OutputFingerprint=null,string? DecisionFingerprint=null)
{
    internal int Records=>checked(ResumeRows+FallbackRows+NextUpRows+HistoryCandidates);
    internal bool CompleteForRecheck(Scope scope)
        =>Scope==scope&&scope.Server!=Guid.Empty&&!scope.IsShared&&ReplayVerified&&
          ResumeRows is >=0 and <=100000&&FallbackRows is >=0 and <=100000&&NextUpRows is >=0 and <=100000&&
          HistoryCandidates is >=0 and <=100000&&HistoryAuthorized>=0&&HistoryAuthorized<=HistoryCandidates&&
          HiddenRoots is >=0 and <=100000&&RemovedRoots is >=0 and <=100000&&
          Visibility is { } visibility&&visibility.Scope==scope&&visibility.HiddenRoots==HiddenRoots&&visibility.RemovedRoots==RemovedRoots&&
          SharedExternalInventory.Hash(visibility.Fingerprint)&&SharedExternalInventory.Hash(Fingerprint)&&
          SharedExternalInventory.Hash(OutputFingerprint)&&SharedExternalInventory.Hash(DecisionFingerprint);
    internal static void VerifyRepeated(Scope scope,NativeResumeEvidence? consumed,NativeResumeEvidence? repeated)
    {
        if(consumed is null||repeated is null||!consumed.CompleteForRecheck(scope)||!repeated.CompleteForRecheck(scope)||consumed!=repeated)
            throw new InvalidDataException("United native resume source or output changed after profile preparation");
    }
}

// Request-local, sealed replay output. Keep the actual ordered rows, not
// just their digest, until the durable header has been independently checked.
internal sealed record NativeResumeReplayOutput(NativeResumeEvidence Evidence,JsonElement Output)
{
    internal const int MaxBytes=4*1024*1024;
    internal void VerifyAgainst(Scope scope,NativeResumeEvidence? consumed,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        NativeResumeEvidence.VerifyRepeated(scope,consumed,Evidence);
        if(Output.ValueKind!=JsonValueKind.Object||
           System.Text.Encoding.UTF8.GetByteCount(Output.GetRawText())>MaxBytes||
           Fingerprint(Output)!=Evidence.OutputFingerprint)
            throw new InvalidDataException("United final resume replay output differs");
    }
    internal static string Fingerprint(JsonElement value)
        =>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value))).ToLowerInvariant();
}

// Receipts of the actual consumed native pages and local visibility inputs.
// No credential, raw media DTO, checkpoint, or authorization grant is retained.
internal sealed class NativeResumeObservation(Scope scope,Func<Guid,Guid?>? resolveSeries=null)
{
    private sealed class Traversal(int total)
    {
        internal readonly int Total=total;
        internal readonly HashSet<Guid> Seen=new();
        internal readonly List<string> Pages=new();
        internal int Offset;
        internal bool Ended;
    }
    // Only the administrative producer enables replay. Keep a bounded, typed
    // request-local projection of the native fields, never raw DTOs or tokens.
    private sealed record ReplayRow(string id,string catalog_id,double progress_percent,int? season,int? episode,
        bool next_up,long position_ticks,string resume_type,string last_played);
    private readonly List<ReplayRow> _replay=new();
    private readonly HashSet<Guid> _replayRoots=new();
    private ResumeVisibilityInput? _replayVisibility;
    private bool _replayVerified;
    private string? _outputFingerprint,_decisionFingerprint;
    private JsonElement _verifiedOutput;
    private NativeResumeEvidence? _sealedEvidence;
    private readonly Dictionary<(Guid Catalog,Guid Item),ResumeHistoryLookup> _historyLookups=new();
    private readonly Dictionary<Guid,ResumeWatchedDecision> _watchedDecisions=new();
    internal void RecordHistoryLookup(Guid catalog,Guid item,ResumeNativeIdentity? native)
    {
        if(!Current(scope.Profile)||catalog==Guid.Empty||item==Guid.Empty||_historyLookups.Count>=1000000||
           native is not null&&native.Item!=item||!_historyLookups.TryAdd((catalog,item),new(catalog,item,native)))
            throw new InvalidDataException("United resume history lookup invalid");
    }
    internal void RecordWatchedDecision(Guid item,ResumeNativeIdentity? native,bool watched)
    {
        if(!Current(scope.Profile)||item==Guid.Empty||_watchedDecisions.Count>=300000||
           native is not null&&native.Item!=item||native is null&&watched||!_watchedDecisions.TryAdd(item,new(item,native,watched)))
            throw new InvalidDataException("United resume watched identity invalid");
    }
    internal ResumeHistoryProof HistoryProof(Func<Guid,string,StoredResumeTitle> readStored)
    {
        if(!_sealed||!_replayVerified||_failed||!_watchedDecisions.Keys.ToHashSet().SetEquals(_replay.Select(r=>Guid.Parse(r.id))))
            throw new InvalidDataException("United resume history proof incomplete");
        foreach(var row in _replay)
        {
            var decision=_watchedDecisions[Guid.Parse(row.id)];
            if(decision.Native is { } native&&(native.Root!=Guid.Parse(row.catalog_id)||native.Type!=row.resume_type))
                throw new InvalidDataException("United resume watched root differs");
        }
        return new(_history.Values.ToArray(),_historyLookups.Values.ToArray(),_watchedDecisions.Values.ToArray(),readStored);
    }
    private static double Numeric(JsonElement v)=>v.ValueKind==JsonValueKind.Number&&v.TryGetDouble(out var n)?n:0;
    private static string TextValue(JsonElement v)=>v.ValueKind==JsonValueKind.String?v.GetString()??"":v.ValueKind==JsonValueKind.Number?v.ToString():"";
    private static int? Positive(JsonElement v)=>v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out var n)&&n>0?n:null;
    private ReplayRow? ReplayNative(JsonElement row,bool next)
    {
        var id=TextValue(Field(row,"Id"));var type=TextValue(Field(row,"Type"));
        var root=type=="Movie"?id:TextValue(Field(row,"SeriesId"));
        if(type=="Episode"&&!Guid.TryParse(root,out _))
            root=resolveSeries!(Guid.Parse(id))?.ToString("N")??"";
        if(!Guid.TryParse(root,out var parent)||parent==Guid.Empty)return null;
        var data=Field(row,"UserData");
        var position=Numeric(Field(data,"PlaybackPositionTicks"));var duration=Numeric(Field(row,"RunTimeTicks"));
        var percent=Numeric(Field(data,"PlayedPercentage"));
        if(percent<=0&&duration>0)percent=100.0*position/duration;
        if(percent<=0&&position>0)percent=1;
        if(!next&&(percent<=0||percent>=100))return null;
        return new(id,root,Math.Round(Math.Clamp(percent,0,100),1),Positive(Field(row,"ParentIndexNumber")),
            Positive(Field(row,"IndexNumber")),next,(long)position,type,TextValue(Field(data,"LastPlayedDate")));
    }
    private void AddReplay(ReplayRow? row)
    {
        if(row is not null&&_replayRoots.Add(Guid.Parse(row.catalog_id)))_replay.Add(row);
    }
    internal bool VerifyReplay(Guid profile,IReadOnlyDictionary<Guid,bool> locallyWatched,JsonElement output,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(resolveSeries is null||!Current(profile)||_replayVerified||_replayVisibility is null||
           !_historySet||!_checkedHistory.SetEquals(_history.Keys)||!_fallbackRequired.HasValue||
           _queries.Values.Any(q=>!q.Ended)||!_queries.ContainsKey(NativeResumeKind.NextUp)||
           !locallyWatched.Keys.ToHashSet().SetEquals(_replay.Select(x=>Guid.Parse(x.id))))return Refuse();
        var hidden=_replayVisibility.Hidden.ToHashSet();
        var items=new List<ReplayRow>();var invisible=new List<ReplayRow>();
        foreach(var row in _replay)
        {
            cancel.ThrowIfCancellationRequested();
            if(locallyWatched[Guid.Parse(row.id)])continue;
            var root=Guid.Parse(row.catalog_id);
            if(_replayVisibility.Removed.TryGetValue(root,out var removed)&&
                (!DateTimeOffset.TryParse(row.last_played,out var last)||last<=removed.RemovedAtUtc))continue;
            (hidden.Contains(root)?invisible:items).Add(row);
        }
        if(!JsonElement.DeepEquals(output,JsonSerializer.SerializeToElement(new{items,hidden=invisible})))return Refuse();
        if(_watchedDecisions.Count!=0&&(_watchedDecisions.Count!=locallyWatched.Count||
            _watchedDecisions.Any(x=>!locallyWatched.TryGetValue(x.Key,out var value)||value!=x.Value.Watched)))return Refuse();
        // Bind the actual ordered output, plus every lookup and local
        // watched decision (including rows which the output excluded).
        _verifiedOutput=JsonSerializer.SerializeToElement(new{items,hidden=invisible});
        _outputFingerprint=NativeResumeReplayOutput.Fingerprint(_verifiedOutput);
        _decisionFingerprint=Digest(new{
            replay=_replay,locallyWatched=locallyWatched.OrderBy(x=>x.Key),
            lookups=_historyLookups.Values.OrderBy(x=>x.Catalog).ThenBy(x=>x.Item),
            watched=_watchedDecisions.Values.OrderBy(x=>x.Item)
        });
        _replayVerified=true;return true;
    }
    private readonly Dictionary<NativeResumeKind,Traversal> _queries=new();
    private readonly Dictionary<Guid,ResumeHistoryInput> _history=new();
    private readonly HashSet<Guid> _checkedHistory=new();
    private readonly List<string> _historyPages=new();
    private bool? _fallbackRequired;
    private bool _historySet,_failed,_sealed;
    private int _pages,_authorized;
    private string? _visibility;
    private ResumeVisibilityEvidence? _visibilityEvidence;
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
            if(resolveSeries is not null)AddReplay(ReplayNative(row,kind==NativeResumeKind.NextUp));
        }
        query.Pages.Add(Digest(new{offset,count,items}));query.Offset+=length;
        if(length==0){query.Ended=true;query.Seen.Clear();}
        return true;
    }
    internal bool RequireFallback(Guid profile,bool required)
    {
        if(!Current(profile)||_fallbackRequired.HasValue||!_queries.TryGetValue(NativeResumeKind.Resume,out var query)||!query.Ended)
            return Refuse();
        if(resolveSeries is not null&&required!=(_replay.Count==0))return Refuse();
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
            if(resolveSeries is not null&&ReplayNative(row,true) is { } entry&&_history[id] is { } candidate&&Guid.Parse(entry.catalog_id)==candidate.Catalog)
            {
                var duration=Numeric(Field(row,"RunTimeTicks"));
                var position=candidate.Position;
                var replacement=entry with{position_ticks=position,next_up=position<=0,
                    progress_percent=position>0?(duration>0?Math.Round(Math.Clamp(100*position/duration,0,99.9),1):1):0,
                    last_played=candidate.LastPlayback.ToString("O",System.Globalization.CultureInfo.InvariantCulture)};
                _replay.RemoveAll(x=>Guid.Parse(x.catalog_id)==candidate.Catalog);
                _replayRoots.Remove(candidate.Catalog);AddReplay(replacement);
            }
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
        if(resolveSeries is not null)_replayVisibility=new(value.Hidden.ToArray(),value.Removed.ToDictionary(x=>x.Key,x=>x.Value));
        _visibilityEvidence=ResumeVisibilityEvidence.Capture(scope,value);
        _visibility=_visibilityEvidence.Fingerprint;
        return true;
    }
    internal NativeResumeEvidence? Seal()
    {
        if(!Current(scope.Profile)||!_fallbackRequired.HasValue||!_historySet||_visibility is null||
           resolveSeries is not null&&!_replayVerified||
           !_queries.ContainsKey(NativeResumeKind.Resume)||!_queries.ContainsKey(NativeResumeKind.NextUp)||
           _queries.ContainsKey(NativeResumeKind.ResumableFallback)!=_fallbackRequired.Value||
           _queries.Values.Any(q=>!q.Ended)||!_checkedHistory.SetEquals(_history.Keys))return null;
        _sealed=true;
        return _sealedEvidence=new(scope,_queries[NativeResumeKind.Resume].Total,_queries.GetValueOrDefault(NativeResumeKind.ResumableFallback)?.Total??0,
            _queries[NativeResumeKind.NextUp].Total,_history.Count,_authorized,_hidden,_removed,
            Digest(new{version="mf-native-resume-v2",server=scope.S,profile=scope.P,fallback=_fallbackRequired,
                queries=_queries.OrderBy(x=>x.Key).Select(x=>new{kind=(int)x.Key,x.Value.Total,x.Value.Pages}),
                history=_history.Values.OrderBy(x=>x.Item),historyPages=_historyPages,visibility=_visibility,replay=_replayVerified,
                output=_outputFingerprint,decisions=_decisionFingerprint}),_replayVerified,_visibilityEvidence,_outputFingerprint,_decisionFingerprint);
    }
    internal NativeResumeReplayOutput CaptureVerifiedOutput(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(!_sealed||_failed||!_replayVerified||_sealedEvidence is null)
            throw new InvalidDataException("United final resume replay output differs");
        var result=new NativeResumeReplayOutput(_sealedEvidence,_verifiedOutput);
        result.VerifyAgainst(scope,_sealedEvidence,cancel);
        return result;
    }
}
