using System.Globalization;
using System.Text.Json;
using Jellyfin.Plugin.MisioFlix.Services;

namespace MisioFlix.United.Development;

internal sealed record ViewMembershipEdit(string Key,Guid Root,bool Remove);
internal sealed record ViewMembershipPatch(FamilyRowPatch Rows,IReadOnlyList<ViewMembershipEdit> Edits,
    IReadOnlyList<string> ChangedKeys,long? AffectedNextCheck,int EvaluatedFamilies,IReadOnlyList<DeadlineEdit> Deadlines);
internal sealed record ViewCalculationResult(PlanStatus Status,ViewMembershipPatch? Patch=null);

// Prototype predicate reuse. CI checks the copied predicate blocks against
// the unmodified production source; eventual integration must share the code.
internal sealed partial class EngineStore
{
    private static bool GuidN(string? id)=>id is {Length:32}&&Guid.TryParseExact(id,"N",out var g)&&g!=Guid.Empty&&g.ToString("N")==id;
    private static JsonElement CGet(JsonElement e,string key)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var v)?v:default;
    private static string CText(JsonElement e,string key)=>CGet(e,key).ValueKind==JsonValueKind.String?CGet(e,key).GetString()!:"";
    private static bool CTrue(JsonElement e,string key)=>CGet(e,key).ValueKind==JsonValueKind.True;
    private static string[] CStrings(JsonElement e,string key)=>CGet(e,key).ValueKind==JsonValueKind.Array?CGet(e,key).EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()!).ToArray():Array.Empty<string>();
    private static double? CNumber(JsonElement value)
    {
        double n;
        if(value.ValueKind==JsonValueKind.Number&&value.TryGetDouble(out n)&&double.IsFinite(n))return n;
        if(value.ValueKind==JsonValueKind.String&&value.GetString() is {Length:>0} s)
        {
            if(string.IsNullOrWhiteSpace(s))return 0;
            if(double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out n)&&double.IsFinite(n))return n;
        }
        return null;
    }
    private static string CGenre(string s)=>UnitedCarouselText.Normalize(s);
    private static bool CTrack(JsonElement row,string key)=>key switch
    {
        "pl_audio"=>CTrue(row,"pl_audio"),
        "other_audio"=>CTrue(row,"other_audio")||(CGet(row,"other_audio").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)&&CGet(row,"pl_audio").ValueKind==JsonValueKind.False,
        "pl_subtitles"=>CTrue(row,"pl_subtitles"),
        "other_subtitles" or "en_subtitles"=>CTrue(row,"en_subtitles"),
        _=>false
    };
    private static bool CLanguage(JsonElement row,string group,string mode)
    {
        var pl=group=="audio"?"pl_audio":"pl_subtitles";var other=group=="audio"?"other_audio":"en_subtitles";
        return mode switch {"pl"=>CTrack(row,pl),"other" or "original"=>CTrack(row,other),"both"=>CTrack(row,pl)&&CTrack(row,other),_=>true};
    }
    private static bool SameCarouselPredicate(JsonElement a,JsonElement b)
    {
        if(a.ValueKind!=JsonValueKind.Object||b.ValueKind!=JsonValueKind.Object)return false;
        var keys=a.EnumerateObject().Select(x=>x.Name).Concat(b.EnumerateObject().Select(x=>x.Name)).Distinct(StringComparer.Ordinal);
        return keys.Where(k=>k is not ("name" or "sort" or "hidden")).All(k=>SameField(a,b,k));
    }
    private static bool SameField(JsonElement a,JsonElement b,string key){var x=CGet(a,key);var y=CGet(b,key);return x.ValueKind==y.ValueKind&&(x.ValueKind==JsonValueKind.Undefined||x.GetRawText()==y.GetRawText());}
    private static TimeZoneInfo CarouselZone()
    {
        try{return TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");}
        catch(TimeZoneNotFoundException){return TimeZoneInfo.Local;}
        catch(InvalidTimeZoneException){return TimeZoneInfo.Local;}
    }
    private static DateTimeOffset? CPlayed(JsonElement fact)
    {
        var value=CText(fact,"last_played");
        return DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var parsed)?DateTimeOffset.FromUnixTimeMilliseconds(parsed.ToUnixTimeMilliseconds()):null;
    }
    private static bool CTemporal(JsonElement def)=>CGet(CGet(def,"ranges"),"days").ValueKind==JsonValueKind.Array;
    private static double? CDays(DateTimeOffset? played,DateTimeOffset now)=>played.HasValue?Math.Max(0,Math.Floor((now-played.Value).TotalDays)):null;
    private static long? CNextBoundary(JsonElement def,JsonElement row,DateTimeOffset now)
    {
        var range=CGet(CGet(def,"ranges"),"days");if(range.ValueKind!=JsonValueKind.Array||range.GetArrayLength()!=2)return null;
        var played=CPlayed(CGet(row,"facts"));if(!played.HasValue)return null;
        long? next=null;
        void Add(double day)
        {
            if(day<=0||!double.IsFinite(day)||day>3_652_058)return;
            try{var at=played.Value.AddDays(day);if(at>now){var ms=at.ToUnixTimeMilliseconds();if(next is null||ms<next.Value)next=ms;}}catch(ArgumentOutOfRangeException){}
        }
        if(CNumber(range[0]) is double min)Add(Math.Ceiling(min));
        if(CNumber(range[1]) is double max)Add(Math.Floor(max)+1);
        return next;
    }
    private static bool CCustom(JsonElement def,JsonElement row,bool anime,HashSet<string> genres,JsonElement[] seasons,HashSet<string> pending,DateTimeOffset now)
    {
        var fact=CGet(row,"facts");if(fact.ValueKind!=JsonValueKind.Object)return false;
        var type=CText(row,"type");var kind=anime?"anime":type=="Movie"?"movie":type=="Series"?"series":"";
        if(CGet(def,"kinds").ValueKind==JsonValueKind.Array?!CStrings(def,"kinds").Contains(kind):CText(def,"kind") is not ("" or "all")&&CText(def,"kind")!=kind)return false;
        var libraries=CStrings(def,"libraries");if(libraries.Length>0&&!CStrings(row,"library_ids").Any(libraries.Contains))return false;
        var g=CGet(def,"genres");var any=CStrings(g,"or");if(!CStrings(g,"and").All(genres.Contains)||CStrings(g,"not").Any(genres.Contains)||any.Length>0&&!any.Any(genres.Contains))return false;
        var status=CText(def,"status");var state=CText(fact,"watch_status");if(state=="watched")state="completed";
        var count=CNumber(CGet(fact,"completed_count"));if(status=="rewatch"?state!="started"||count is null||count<1:status is not ("" or "all")&&state!=status)return false;
        if(!CLanguage(row,"audio",CText(def,"audio"))||!CLanguage(row,"subtitles",CText(def,"subtitles")))return false;
        var planned=CGet(row,"plannedAt").ValueKind==JsonValueKind.String;
        if(CText(def,"planned")=="yes"&&!planned||CText(def,"planned")=="no"&&planned)return false;
        var favorite=CGet(fact,"favorite").ValueKind;if(CText(def,"favorite")=="yes"&&favorite!=JsonValueKind.True||CText(def,"favorite")=="no"&&favorite!=JsonValueKind.False)return false;
        if(CText(def,"pending")=="yes"&&!pending.Contains(CText(row,"id")))return false;
        if(CTrue(def,"unrated")&&(!CTrue(fact,"rating_known")||CGet(fact,"rating").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)))return false;
        var played=CPlayed(fact);
        var from=CText(def,"dateFrom");var to=CText(def,"dateTo");
        if(from!=""||to!="")
        {
            if(!played.HasValue)return false;
            var local=TimeZoneInfo.ConvertTime(played.Value,CarouselZone()).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            if(from!=""&&string.CompareOrdinal(local,from)<0||to!=""&&string.CompareOrdinal(local,to)>0)return false;
        }
        if(CGet(def,"ranges") is {ValueKind:JsonValueKind.Object} ranges)foreach(var range in ranges.EnumerateObject())
        {
            if(range.Value.ValueKind!=JsonValueKind.Array||range.Value.GetArrayLength()!=2)continue;
            var min=CNumber(range.Value[0]);var max=CNumber(range.Value[1]);if(min is null&&max is null)continue;
            bool In(double? v)=>v.HasValue&&(!min.HasValue||v.Value>=min.Value)&&(!max.HasValue||v.Value<=max.Value);
            if(range.Name=="episode_count"&&CText(def,"episodeScope")=="season"&&type=="Series")
            {if(!seasons.Any(s=>In(CNumber(CGet(CGet(s,"facts"),"episode_count")))))return false;continue;}
            if(range.Name=="duration_minutes"&&type!="Movie"||(range.Name is "episode_count" or "season_count")&&type!="Series")return false;
            if(!In(range.Name=="rewatches"?(count.HasValue?Math.Max(0,count.Value-1):null):range.Name=="days"?CDays(played,now):CNumber(CGet(fact,range.Name))))return false;
        }
        return true;
    }

    private const int ViewEvaluationLimit=1_048_576;
    private const int MembershipLimit=100_000;
    private static HashSet<(string Key,Guid Root)> EvaluateFamilyMembership(JsonElement h,
        IReadOnlyList<ProjectedRow> records,DateTimeOffset now,CancellationToken cancel,out long? nextCheck,Dictionary<Guid,long>? deadlines=null)
    {
        if(CGet(h,"libraries").ValueKind!=JsonValueKind.Array||CGet(h,"carouselRules").ValueKind!=JsonValueKind.Object)
            throw new PlanCoverageException();
        var documents=new List<JsonDocument>();
        try
        {
        var rows=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
        foreach(var record in records)
        {
            cancel.ThrowIfCancellationRequested();
            var doc=JsonDocument.Parse(record.Json);documents.Add(doc);
            if(!rows.TryAdd(record.Id.ToString("N"),doc.RootElement))throw new PlanCoverageException();
        }
        var rules=CGet(h,"carouselRules");var libraries=CGet(h,"libraries").EnumerateArray().ToArray();
        if(libraries.Length>PlanViewLimit||libraries.Any(l=>!GuidN(CText(l,"id")))||
            libraries.Select(l=>CText(l,"id")).Distinct().Count()!=libraries.Length)throw new PlanCoverageException();
        var animeLibs=libraries.Where(l=>CText(l,"category")=="anime").Select(l=>CText(l,"id")).ToHashSet(StringComparer.Ordinal);
        var legacy=CStrings(h,"legacyLibraries").ToHashSet(StringComparer.Ordinal);
        bool Anime(JsonElement r)=>CTrue(r,"anime")||CStrings(r,"library_ids").Any(animeLibs.Contains);
        bool Root(JsonElement r)=>CText(r,"type") is "Movie" or "Series";
        bool Candidate(JsonElement r)=>Root(r)&&CText(r,"nativeType")!="Folder";
        var seasons=rows.Values.Where(r=>CText(r,"type")=="Season"&&CGet(r,"facts").ValueKind==JsonValueKind.Object).GroupBy(r=>CText(r,"parent_series_id")).ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var animeSeasons=rows.Values.Where(r=>CText(r,"type")=="Season"&&Anime(r)).GroupBy(r=>CText(r,"parent_series_id")).ToDictionary(g=>g.Key,g=>g.SelectMany(r=>CStrings(r,"genres")).ToArray(),StringComparer.Ordinal);
        var genres=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
        HashSet<string> Genres(JsonElement r)
        {
            var id=CText(r,"id");if(!genres.TryGetValue(id,out var set))genres[id]=set=CStrings(r,"genres").Concat(Anime(r)&&CText(r,"type")=="Series"?animeSeasons.GetValueOrDefault(id)??Array.Empty<string>():Array.Empty<string>()).Select(CGenre).ToHashSet(StringComparer.Ordinal);
            return set;
        }
        var pending=new HashSet<string>(StringComparer.Ordinal);var report=CGet(h,"pendingMal");
        if(CTrue(report,"connected")&&CGet(report,"items").ValueKind==JsonValueKind.Array)foreach(var p in CGet(report,"items").EnumerateArray())foreach(var key in new[]{"id","scopeId"})
        {var id=CText(p,key).Replace("-","").ToLowerInvariant();if(rows.TryGetValue(id,out var row)){pending.Add(id);var parent=CText(row,"parent_series_id");if(GuidN(parent))pending.Add(parent);}}

        var index=new Dictionary<string,HashSet<Guid>>(StringComparer.Ordinal);long edgeCount=0;long evaluations=0;long? next=null;
        var roots=rows.Values.Where(Root).ToArray();
        void Add(string key,Func<JsonElement,bool> matches)
        {
            cancel.ThrowIfCancellationRequested();
            if(key.Length is 0 or >20064||(!index.ContainsKey(key)&&index.Count>=PlanViewLimit))
                throw new PlanCoverageException();
            evaluations+=roots.Length;
            if(evaluations>ViewEvaluationLimit)throw new PlanCoverageException();
            var members=new HashSet<Guid>();
            foreach(var row in roots)
            {
                if(matches(row))members.Add(RowId(row,"id"));
            }
            if(index.TryGetValue(key,out var old))edgeCount-=old.Count;
            edgeCount+=members.Count;if(edgeCount>MembershipLimit)throw new PlanCoverageException();
            index[key]=members;
        }
        // Precompute native library eligibility once. The existing card variant
        // guard and sort/shuffle semantics are still applied to these IDs.
        foreach(var lib in libraries)
        {
            var id=CText(lib,"id");if(legacy.Contains(id))continue;
            var collection=CText(lib,"category")=="collections";
            Add("library:"+id,r=>CStrings(r,"shelf_ids").Contains(id)&&(collection?CText(r,"type")=="BoxSet":Root(r)));
        }
        Add("library:collections",r=>CText(r,"type")=="BoxSet");
        // Saved genre keys have the exact client grammar, including AND/OR.
        var savedOrder=CStrings(rules,"genreOrder");
        var genreKeys=savedOrder.Where(k=>k.StartsWith("genre:",StringComparison.Ordinal)).ToList();
        string SingleGenre(string genre)=>UnitedCarouselText.SingleGenreKey(genre);
        if(savedOrder.Length==0)genreKeys.AddRange(CStrings(rules,"genres").Select(g=>SingleGenre(CGenre(g))));
        foreach(var key in genreKeys.Distinct(StringComparer.Ordinal))
        {
            try
            {
                using var parsed=JsonDocument.Parse(key[6..]);var a=parsed.RootElement;
                if(a.ValueKind!=JsonValueKind.Array||a.GetArrayLength()!=5||a[0].ValueKind!=JsonValueKind.Array||a[1].ValueKind is not (JsonValueKind.True or JsonValueKind.False)||a[2].ValueKind is not (JsonValueKind.True or JsonValueKind.False)||a[3].ValueKind!=JsonValueKind.Array||a[4].ValueKind!=JsonValueKind.Array)continue;
                var selected=a[0].EnumerateArray().Select(x=>x.GetString()!).ToArray();if(selected.Length==0||selected.Length>64)continue;
                var included=a[3].EnumerateArray().Select(x=>x.GetString()!).ToHashSet(StringComparer.Ordinal);
                var excluded=a[4].EnumerateArray().Select(x=>x.GetString()!).ToHashSet(StringComparer.Ordinal);
                if(!included.Concat(excluded).All(GuidN))continue;
                bool GenreMatch(JsonElement r)=>Candidate(r)&&(a[2].GetBoolean()?CStrings(r,"library_ids").Length==0||!CStrings(r,"library_ids").All(excluded.Contains):CStrings(r,"library_ids").Any(included.Contains))&&(a[1].GetBoolean()?selected.All(Genres(r).Contains):selected.Any(Genres(r).Contains));
                // The client canonicalizes single genres to its default preset.
                var canonicalKey=selected.Length==1&&a[2].GetBoolean()&&included.Count==0&&excluded.Count==0?SingleGenre(selected[0]):key;
                Add(canonicalKey,GenreMatch);
                var languages=CStrings(CGet(rules,"genreLanguages"),canonicalKey);
                if(languages.Length is >0 and <4)
                {
                    Add("genre-lang:"+canonicalKey,r=>GenreMatch(r)&&languages.Any(language=>CTrack(r,language)));
                }
            }
            catch(Exception ex) when(ex is JsonException or InvalidOperationException){/* malformed legacy preference remains local */}
        }

        if(CGet(rules,"customCarousels").ValueKind==JsonValueKind.Array)
        foreach(var def in CGet(rules,"customCarousels").EnumerateArray())
        {
            var key=CText(def,"key");if(!key.StartsWith("custom:",StringComparison.Ordinal)||!GuidN(key[7..]))continue;
            Add(key,r=>Candidate(r)&&CCustom(def,r,Anime(r),Genres(r),seasons.GetValueOrDefault(CText(r,"id"))??Array.Empty<JsonElement>(),pending,now));
            if(CTemporal(def))foreach(var row in roots.Where(Candidate))
            {
                var boundary=CNextBoundary(def,row,now);
                if(boundary.HasValue)
                {
                    if(next is null||boundary.Value<next.Value)next=boundary;
                    var root=RowId(row,"id");
                    if(deadlines is not null&&(!deadlines.TryGetValue(root,out var oldDue)||boundary.Value<oldDue))deadlines[root]=boundary.Value;
                }
            }
        }
        nextCheck=next;
        return index.SelectMany(x=>x.Value.Select(id=>(x.Key,id))).ToHashSet();
        }
        finally{foreach(var doc in documents)doc.Dispose();}
    }

    // A composed header is canonical even when the previous observation was
    // serialized in another object-key order. Arrays remain order-sensitive.
    private static bool SameHeaderField(JsonElement a,JsonElement b,string key)
    {
        var x=CGet(a,key);var y=CGet(b,key);
        return x.ValueKind==y.ValueKind&&(x.ValueKind==JsonValueKind.Undefined||JsonElement.DeepEquals(x,y));
    }
    private static HashSet<Guid> PendingIds(JsonElement header)
    {
        var report=CGet(header,"pendingMal");var ids=new HashSet<Guid>();
        if(!CTrue(report,"connected"))return ids;
        var items=CGet(report,"items");
        if(items.ValueKind!=JsonValueKind.Array||items.GetArrayLength()>100_000)throw new PlanCoverageException();
        foreach(var item in items.EnumerateArray())foreach(var key in new[]{"id","scopeId"})
        {
            if(!Guid.TryParse(CText(item,key),out var id)||id==Guid.Empty)throw new PlanCoverageException();
            ids.Add(id);
        }
        return ids;
    }
    private static bool HeaderScope(JsonElement h,Scope s)=>CText(h,"server")==s.S&&CText(h,"profile")==s.P;
    internal ViewCalculationResult CalculateFamilyViews(FamilyRowPatch patch,JsonElement oldHeader,
        JsonElement currentHeader,DateTimeOffset now,CancellationToken cancel=default,bool mixedTemporal=false)
    {
        var batch=patch.Plan.Batch;
        Validate(batch.Scope);cancel.ThrowIfCancellationRequested();
        if(batch.Scope.IsShared||batch.Reconcile)return new(PlanStatus.Reconcile);
        try
        {
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
            }
            // Global rule changes and expired deadlines cannot be inferred
            // from a local family set. Dedicated producer is still required.
            var due=CGet(oldHeader,"carouselNextCheck");
            if(patch.Plan.TemporalDue!=mixedTemporal||!HeaderScope(oldHeader,batch.Scope)||!HeaderScope(currentHeader,batch.Scope)||
                !SameHeaderField(oldHeader,currentHeader,"libraries")||!SameHeaderField(oldHeader,currentHeader,"legacyLibraries")||
                !SameHeaderField(oldHeader,currentHeader,"carouselRules")||
                (!mixedTemporal&&due.ValueKind!=JsonValueKind.Undefined&&(due.ValueKind!=JsonValueKind.Number||!due.TryGetInt64(out long ms)||ms<=now.ToUnixTimeMilliseconds())))
                throw new PlanCoverageException();
            var covered=patch.PreviousRows.Select(r=>r.Id).Concat(patch.CurrentRows.Select(r=>r.Id)).ToHashSet();
            // The old/new full pending report may change membership without
            // changing the row. Reject changes beyond the affected families.
            var pending=PendingIds(oldHeader);pending.SymmetricExceptWith(PendingIds(currentHeader));
            if(!pending.IsSubsetOf(covered))throw new PlanCoverageException();
            var oldTime=now;var oldDeadlines=new Dictionary<Guid,long>();
            if(mixedTemporal)
            {
                using var db=Open();using var tx=db.BeginTransaction(deferred:true);
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                oldTime=DateTimeOffset.FromUnixTimeMilliseconds(MixedFirst(db,tx,patch.Plan,oldHeader,now,cancel)-1);
            }
            var before=EvaluateFamilyMembership(oldHeader,patch.PreviousRows,oldTime,cancel,out _,oldDeadlines);
            if(mixedTemporal)
            {
                using var db=Open();using var tx=db.BeginTransaction(deferred:true);
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                VerifyMixedOldDeadlines(db,tx,patch.Plan,oldDeadlines,cancel);
            }
            var deadlines=new Dictionary<Guid,long>();
            var after=EvaluateFamilyMembership(currentHeader,patch.CurrentRows,now,cancel,out var next,deadlines);
            var edits=before.Except(after).Select(x=>new ViewMembershipEdit(x.Key,x.Root,true))
                .Concat(after.Except(before).Select(x=>new ViewMembershipEdit(x.Key,x.Root,false)))
                .OrderBy(x=>x.Key,StringComparer.Ordinal).ThenBy(x=>x.Root).ToArray();
            if(edits.Length>CalculationRowLimit)throw new PlanCoverageException();
            var keys=edits.Select(x=>x.Key).Distinct(StringComparer.Ordinal).ToArray();
            using(var db=Open())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                if(!SameBatch(db,tx,batch))return new(PlanStatus.Superseded);
                RequirePlanCoverage(db,tx,batch);
            }
            cancel.ThrowIfCancellationRequested();
            // AffectedNextCheck is NOT the global deadline. C.2 must maintain
            // a complete temporal index before commit is enabled.
            return new(PlanStatus.Ready,new(patch,Array.AsReadOnly(edits),Array.AsReadOnly(keys),next,patch.Plan.Families.Count,Array.AsReadOnly(patch.Plan.Families.Select(id=>new DeadlineEdit(id,deadlines.TryGetValue(id,out var ms)?ms:null)).ToArray())));
        }
        catch(PlanCoverageException)
        {
            cancel.ThrowIfCancellationRequested();
            return new(EscalatePlan(batch).Status);
        }
    }
}
