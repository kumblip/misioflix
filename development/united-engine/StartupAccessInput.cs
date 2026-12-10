using System.Text.Json;
using System.Text.Json.Nodes;

namespace MisioFlix.United.Development;

// Build only the private verification input for the existing live startup
// verifier. Never expose this deliberately incomplete baseline as a full
// catalog header. Omitted hidden/pending entries are not returned to clients.
internal static class StartupAccessInput
{
    private static JsonElement Get(JsonElement e,string key)
        =>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var v)?v:default;
    private static string? Text(JsonElement e,string key)
        =>Get(e,key).ValueKind==JsonValueKind.String?Get(e,key).GetString():null;
    private static bool Id(JsonElement e,string key,Guid expected)
        =>expected!=Guid.Empty&&Guid.TryParse(Text(e,key),out var id)&&id==expected;

    // Extra conservative gate for this first integration. The production
    // unrestricted policy check is ALSO mandatory, not replaced by this.
    internal static bool EligibleAdministrator(JsonElement user,Guid profile)
    {
        var policy=Get(user,"Policy");
        return Id(user,"Id",profile)&&Get(policy,"IsAdministrator").ValueKind==JsonValueKind.True&&
            Get(policy,"IsDisabled").ValueKind==JsonValueKind.False&&
            Get(policy,"EnableMediaPlayback").ValueKind==JsonValueKind.True;
    }

    // Ordinary users can enter the experimental path only if their live
    // policy explicitly grants playback and all folders with no restrictions.
    // The existing production policy check remains mandatory as well.
    internal static bool EligibleUnrestrictedUser(JsonElement user,Guid profile)
    {
        var policy=Get(user,"Policy");
        bool Empty(string key)=>Get(policy,key).ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ||
            Get(policy,key).ValueKind==JsonValueKind.Array&&Get(policy,key).GetArrayLength()==0;
        return Id(user,"Id",profile)&&Get(policy,"IsAdministrator").ValueKind is (JsonValueKind.True or JsonValueKind.False)&&
            Get(policy,"IsDisabled").ValueKind==JsonValueKind.False&&
            Get(policy,"EnableMediaPlayback").ValueKind==JsonValueKind.True&&
            Get(policy,"EnableAllFolders").ValueKind==JsonValueKind.True&&
            Get(policy,"MaxParentalRating").ValueKind is (JsonValueKind.Null or JsonValueKind.Undefined)&&
            Empty("BlockedTags")&&Empty("AllowedTags")&&Empty("BlockUnratedItems")&&
            Empty("AccessSchedules")&&Empty("BlockedMediaFolders")&&Empty("ExcludedFolders");
    }

    // Only IDs present in the saved library list may appear in the bounded
    // payload. The live verifier separately compares this list with the
    // authenticated user's current views. No physical membership bypass.
    internal static bool VisibleLibraryReferences(ProjectionStartup candidate)
    {
        using var doc=JsonDocument.Parse(candidate.MetadataJson);
        var h=doc.RootElement;
        var libraries=Get(h,"libraries");
        if(libraries.ValueKind!=JsonValueKind.Array)return false;
        var visible=new HashSet<Guid>();
        foreach(var library in libraries.EnumerateArray())
            if(!Guid.TryParse(Text(library,"id"),out var id)||id==Guid.Empty||!visible.Add(id))return false;
        var legacy=Get(h,"legacyLibraries");
        if(legacy.ValueKind!=JsonValueKind.Array||!Known(legacy,false))return false;
        foreach(var row in candidate.ResumeRows)
        {
            using var media=JsonDocument.Parse(row.Json);
            if(!Known(Get(media.RootElement,"library_ids"),true))return false;
            var members=Get(media.RootElement,"member_ids");
            if(members.ValueKind!=JsonValueKind.Undefined&&
                (members.ValueKind!=JsonValueKind.Array||members.GetArrayLength()!=0))return false;
        }
        return true;
        bool Known(JsonElement values,bool requireOne)
        {
            if(values.ValueKind!=JsonValueKind.Array||requireOne&&values.GetArrayLength()==0)return false;
            var seen=new HashSet<Guid>();
            foreach(var value in values.EnumerateArray())
                if(value.ValueKind!=JsonValueKind.String||!Guid.TryParse(value.GetString(),out var id)||
                    !visible.Contains(id)||!seen.Add(id))return false;
            return true;
        }
    }

    internal static string? VerificationHeader(ProjectionStartup candidate)
    {
        using var doc=JsonDocument.Parse(candidate.MetadataJson);
        var h=doc.RootElement;
        if(!Id(h,"server",candidate.Scope.Server)||!Id(h,"profile",candidate.Scope.Profile)||
           !Get(h,"malAccount").TryGetInt32(out int account)||account!=candidate.MalAccount||
           Get(h,"libraries").ValueKind!=JsonValueKind.Array||
           Get(h,"carouselRules").ValueKind!=JsonValueKind.Object||
           Get(h,"malConnection").ValueKind!=JsonValueKind.Object||
           Get(h,"languageRevision").ValueKind!=JsonValueKind.String)
            return null;
        var entries=Get(h,"resumeItems");
        if(entries.ValueKind!=JsonValueKind.Array||entries.GetArrayLength()!=candidate.ResumeRows.Count||
            candidate.ResumeRows.Count>EngineStore.StartupResumeLimit)return null;
        var ids=new HashSet<Guid>();int index=0;
        foreach(var entry in entries.EnumerateArray())
        {
            var row=candidate.ResumeRows[index++];
            if(!ids.Add(row.Id)||!Id(entry,"catalog_id",row.Id))return null;
            using var media=JsonDocument.Parse(row.Json);
            var value=media.RootElement;
            if(!Id(value,"id",row.Id)||Text(value,"type") is not ("Movie" or "Series")||
                string.IsNullOrEmpty(Text(value,"nativeType")))return null;
            // Keep the existing verifier's relationship checks. A collection
            // outside this bounded slice is NOT considered accessible.
            var collections=Get(value,"collection_ids");
            if(collections.ValueKind!=JsonValueKind.Array||collections.GetArrayLength()!=0)return null;
            var card=Get(value,"card");
            if(card.ValueKind!=JsonValueKind.Object||HasBadge(card))return null;
            var variants=Get(value,"cardVariants");
            if(variants.ValueKind!=JsonValueKind.Undefined&&
                (variants.ValueKind!=JsonValueKind.Object||variants.EnumerateObject().Any(x=>HasBadge(x.Value))))return null;
        }
        var result=JsonNode.Parse(candidate.MetadataJson)!.AsObject();
        result.Remove("resumeItems");result.Remove("resumeHasMore");
        result["resume"]=JsonSerializer.SerializeToNode(new{items=entries,hidden=Array.Empty<object>()});
        result["pendingMal"]=JsonSerializer.SerializeToNode(new{items=Array.Empty<object>()});
        return result.ToJsonString();
    }
    // D.3b.2a: bounded roots, native library and configured genre/custom views.
    // Collection badges/edges and seasons need an additional verified closure;
    // decline the complete page rather than leaking or silently dropping rows.
    internal static string? PageVerificationHeader(Scope scope,int account,string? context,
        IReadOnlyList<ReadProjectionRow> rows,string? key)
    {
        if(context is null||rows.Count>EngineStore.SliceRowLimit||account<0)return null;
        using var doc=JsonDocument.Parse(context);var h=doc.RootElement;
        if(!Id(h,"server",scope.Server)||!Id(h,"profile",scope.Profile)||
            Get(h,"malAccount").ValueKind!=JsonValueKind.Number||
            !Get(h,"malAccount").TryGetInt32(out int linked)||linked!=account||
            Get(h,"languageRevision").ValueKind!=JsonValueKind.String||
            Get(h,"malConnection").ValueKind!=JsonValueKind.Object||
            Get(h,"carouselRules").ValueKind!=JsonValueKind.Object)return null;
        var libs=Get(h,"libraries");if(libs.ValueKind!=JsonValueKind.Array)return null;
        var visible=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var lib in libs.EnumerateArray())
        {
            var id=Text(lib,"id");var cat=Text(lib,"category");
            if(!CanonicalGuid(id)||string.IsNullOrEmpty(cat)||!visible.TryAdd(id!,cat!))return null;
        }
        var legacy=Get(h,"legacyLibraries");
        if(!Known(legacy,visible.Keys,false))return null;
        var rules=Get(h,"carouselRules");string? library=null;
        if(key is not null)
        {
            if(key.StartsWith("library:",StringComparison.Ordinal))
            {
                library=key[8..];
                if(!visible.TryGetValue(library,out var cat)||cat=="collections"||
                    legacy.EnumerateArray().Any(x=>x.GetString()==library))return null;
            }
            else if(!ConfiguredView(key,rules,visible.Keys))return null;
        }
        var ids=new HashSet<Guid>();
        foreach(var row in rows)
        {
            if(row.Id==Guid.Empty||!ids.Add(row.Id))return null;
            using var media=JsonDocument.Parse(row.Json);var r=media.RootElement;
            var type=Text(r,"type");var native=Text(r,"nativeType");
            if(!Id(r,"id",row.Id)||type is not ("Movie" or "Series")||
                native!=type&&native!="Folder"||key is not null&&library is null&&native=="Folder")return null;
            var memberships=Get(r,"library_ids");var shelves=Get(r,"shelf_ids");
            if(!Known(memberships,visible.Keys,true)||
                !Known(shelves,memberships.EnumerateArray().Select(x=>x.GetString()!),false))return null;
            if(library is not null&&(!shelves.EnumerateArray().Any(x=>x.GetString()==library)||
                (visible[library]=="movies"&&type!="Movie")||(visible[library]=="series"&&type!="Series")))return null;
            if(!EmptyArray(Get(r,"collection_ids"),false)||!EmptyArray(Get(r,"member_ids"),true)||
                !EmptyText(Get(r,"parent_series_id")))return null;
            var card=Get(r,"card");if(!SafeCard(card,row.Id,scope.Server))return null;
            var variants=Get(r,"cardVariants");
            if(variants.ValueKind!=JsonValueKind.Undefined&&(variants.ValueKind!=JsonValueKind.Object||
                variants.EnumerateObject().Any(x=>x.Name is not ("anime" or "movies")||!SafeCard(x.Value,row.Id,scope.Server))))return null;
            var history=Get(r,"history");
            if(history.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (history.ValueKind!=JsonValueKind.Object||!OptionalId(history,"id",row.Id)||
                !Known(Get(history,"libraryIds"),memberships.EnumerateArray().Select(x=>x.GetString()!),false)))return null;
            var localWatch=Get(r,"localWatch");
            if(localWatch.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (localWatch.ValueKind!=JsonValueKind.Object||!OptionalId(localWatch,"id",row.Id)||
                !OptionalId(localWatch,"rootId",row.Id)))return null;
            var flags=Get(r,"flags");
            if(flags.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (flags.ValueKind!=JsonValueKind.Object||!OptionalId(flags,"id",row.Id)))return null;
            var facts=Get(r,"facts");
            if(facts.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (facts.ValueKind!=JsonValueKind.Object||!OptionalId(facts,"id",row.Id)||!EmptyText(Get(facts,"parent_series_id"))))return null;
        }
        // Only a private verification baseline, NOT a response. Resume is
        // unrelated to this request; never forward its data or claim coverage.
        var result=JsonNode.Parse(context)!.AsObject();
        result.Remove("resumeItems");result.Remove("resumeHasMore");
        result["resume"]=JsonSerializer.SerializeToNode(new{items=Array.Empty<object>(),hidden=Array.Empty<object>()});
        result["pendingMal"]=JsonSerializer.SerializeToNode(new{items=Array.Empty<object>()});
        return result.ToJsonString();
    }
    private static bool CanonicalGuid(string? id)=>id is {Length:32}&&Guid.TryParseExact(id,"N",out var g)&&g!=Guid.Empty&&g.ToString("N")==id;
    private static bool EmptyArray(JsonElement v,bool optional)=>optional&&v.ValueKind==JsonValueKind.Undefined||
        v.ValueKind==JsonValueKind.Array&&v.GetArrayLength()==0;
    private static bool EmptyText(JsonElement v)=>v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||
        v.ValueKind==JsonValueKind.String&&string.IsNullOrEmpty(v.GetString());
    private static bool OptionalId(JsonElement e,string key,Guid id)=>Get(e,key).ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||Id(e,key,id);
    private static bool SafeCard(JsonElement c,Guid id,Guid server)=>!HasBadge(c)&&Id(c,"id",id)&&
        (EmptyText(Get(c,"serverId"))||Id(c,"serverId",server))&&
        (Get(c,"collectionCount").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||
            Get(c,"collectionCount").ValueKind==JsonValueKind.Number&&Get(c,"collectionCount").TryGetInt32(out int count)&&count==0);
    private static bool Known(JsonElement values,IEnumerable<string> allowed,bool requireOne)
    {
        if(values.ValueKind!=JsonValueKind.Array||requireOne&&values.GetArrayLength()==0)return false;
        var visible=allowed.ToHashSet(StringComparer.Ordinal);var seen=new HashSet<string>(StringComparer.Ordinal);
        return values.EnumerateArray().All(v=>v.ValueKind==JsonValueKind.String&&v.GetString() is string id&&visible.Contains(id)&&seen.Add(id));
    }
    private static bool ConfiguredView(string key,JsonElement rules,IEnumerable<string> libraries)
    {
        if(key.StartsWith("custom:",StringComparison.Ordinal)&&CanonicalGuid(key[7..]))
        {
            var defs=Get(rules,"customCarousels");if(defs.ValueKind!=JsonValueKind.Array)return false;
            var matches=defs.EnumerateArray().Where(d=>Text(d,"key")==key).ToArray();
            if(matches.Length!=1)return false;
            var filter=Get(matches[0],"libraries");
            return filter.ValueKind==JsonValueKind.Undefined||Known(filter,libraries,false);
        }
        bool language=key.StartsWith("genre-lang:",StringComparison.Ordinal);
        var genre=language?key[11..]:key;
        if(!genre.StartsWith("genre:",StringComparison.Ordinal))return false;
        var order=Get(rules,"genreOrder");
        if(order.ValueKind!=JsonValueKind.Array)return false;
        var options=order.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()!).ToList();
        if(order.GetArrayLength()==0)
        {
            var genres=Get(rules,"genres");if(genres.ValueKind!=JsonValueKind.Array)return false;
            options.AddRange(genres.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>
                global::Jellyfin.Plugin.MisioFlix.Services.UnitedCarouselText.SingleGenreKey(
                    global::Jellyfin.Plugin.MisioFlix.Services.UnitedCarouselText.Normalize(x.GetString()!))));
        }
        using var parsed=JsonDocument.Parse(genre[6..]);var a=parsed.RootElement;
        if(a.ValueKind!=JsonValueKind.Array||a.GetArrayLength()!=5||a[0].ValueKind!=JsonValueKind.Array||
            a[0].GetArrayLength() is <1 or >64||a[0].EnumerateArray().Any(x=>x.ValueKind!=JsonValueKind.String)||
            a[1].ValueKind is not (JsonValueKind.True or JsonValueKind.False)||a[2].ValueKind is not (JsonValueKind.True or JsonValueKind.False)||
            !Known(a[3],libraries,false)||!Known(a[4],libraries,false))return false;
        // Exact saved canonical key only. Noncanonical older preferences fall
        // back rather than accepting an arbitrary client-authored predicate.
        if(!options.Contains(genre,StringComparer.Ordinal))return false;
        if(!language)return true;
        var tracks=Get(Get(rules,"genreLanguages"),genre);
        return tracks.ValueKind==JsonValueKind.Array&&tracks.GetArrayLength() is >0 and <4&&
            tracks.EnumerateArray().All(x=>x.ValueKind==JsonValueKind.String&&x.GetString() is ("pl_audio" or "other_audio" or "pl_subtitles" or "other_subtitles" or "en_subtitles"));
    }

    private static bool HasBadge(JsonElement card)
    {
        if(card.ValueKind!=JsonValueKind.Object)return true;
        var count=Get(card,"memberCollectionCount");var name=Get(card,"memberCollectionName");
        return (count.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
            (count.ValueKind!=JsonValueKind.Number||!count.TryGetInt32(out int n)||n!=0))||
            (name.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (name.ValueKind!=JsonValueKind.String||!string.IsNullOrEmpty(name.GetString())));
    }
}
