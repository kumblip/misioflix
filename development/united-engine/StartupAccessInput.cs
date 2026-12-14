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
            NoAgeRestriction(policy)&&
            Empty("BlockedTags")&&Empty("AllowedTags")&&Empty("BlockUnratedItems")&&
            Empty("AccessSchedules")&&Empty("BlockedMediaFolders")&&Empty("ExcludedFolders");
    }

    // Jellyfin versions expose additional age/subrating fields. Never
    // classify a policy with one of these populated as unrestricted.
    private static readonly string[] AgeFields=["MaxParentalRating","MaxParentalSubRating","MaxParentalAgeRating"];
    private static bool NoAgeRestriction(JsonElement policy)=>AgeFields.All(k=>
        Get(policy,k).ValueKind is JsonValueKind.Undefined or JsonValueKind.Null);

    // D.3b.3c: content-restricted policy classification only. Native Jellyfin
    // decides ratings, inherited tags, unrated rules and server-local schedules.
    // These parsed grants are a conservative additional intersection, not ACL.
    internal sealed record ContentRestrictions(bool AllFolders,HashSet<string> Enabled,HashSet<string> Excluded)
    {
        internal HashSet<string>? GrantedFolders(IEnumerable<string> liveViews)
        {
            var views=liveViews.ToArray();
            if(views.Length>1024||views.Any(v=>!CanonicalGuid(v))||
                views.Distinct(StringComparer.Ordinal).Count()!=views.Length)return null;
            var grants=views.Where(v=>(AllFolders||Enabled.Contains(v))&&!Excluded.Contains(v)).ToHashSet(StringComparer.Ordinal);
            return grants.Count==0?null:grants;
        }
    }

    internal static ContentRestrictions? RestrictedContentPolicy(JsonElement user,Guid profile)
    {
        var policy=Get(user,"Policy");
        if(!Id(user,"Id",profile)||Get(policy,"IsAdministrator").ValueKind!=JsonValueKind.False||
            Get(policy,"IsDisabled").ValueKind!=JsonValueKind.False||
            Get(policy,"EnableMediaPlayback").ValueKind!=JsonValueKind.True||
            Get(policy,"EnableAllFolders").ValueKind is not (JsonValueKind.True or JsonValueKind.False))return null;
        bool active=false;
        foreach(var key in AgeFields)
        {
            var v=Get(policy,key);
            if(v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
            if(v.ValueKind!=JsonValueKind.Number||!v.TryGetInt32(out int rating)||rating<0)return null;
            active=true;
        }
        foreach(var key in new[]{"BlockedTags","AllowedTags","BlockUnratedItems","AccessSchedules"})
        {
            var v=Get(policy,key);
            if(v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
            if(v.ValueKind!=JsonValueKind.Array||v.GetArrayLength()>1024)return null;
            foreach(var item in v.EnumerateArray())
            {
                bool valid=key switch
                {
                    "AccessSchedules"=>ScheduleShape(item),
                    "BlockUnratedItems"=>StringValue(item)||item.ValueKind==JsonValueKind.Number&&item.TryGetInt32(out int n)&&n>=0,
                    _=>StringValue(item)
                };
                if(!valid)return null;
                active=true;
            }
        }
        var enabled=GuidSet(Get(policy,"EnabledFolders"));
        var blocked=GuidSet(Get(policy,"BlockedMediaFolders"));
        var excluded=GuidSet(Get(policy,"ExcludedFolders"));
        if(enabled is null||blocked is null||excluded is null)return null;
        active|=blocked.Count!=0||excluded.Count!=0;
        blocked.UnionWith(excluded);
        bool all=Get(policy,"EnableAllFolders").ValueKind==JsonValueKind.True;
        if(!active||!all&&enabled.Count==0)return null;
        return new(all,enabled,blocked);

        static bool StringValue(JsonElement v)=>v.ValueKind==JsonValueKind.String&&
            v.GetString() is {Length:>0 and <=1024} s&&!string.IsNullOrWhiteSpace(s);
        static bool ScheduleShape(JsonElement v)
        {
            if(v.ValueKind!=JsonValueKind.Object)return false;
            var day=Get(v,"DayOfWeek");
            bool Hour(string key)=>Get(v,key).ValueKind==JsonValueKind.Number&&Get(v,key).TryGetDouble(out double n)&&
                double.IsFinite(n)&&n>=0&&n<=24;
            return (StringValue(day)||day.ValueKind==JsonValueKind.Number&&day.TryGetInt32(out int d)&&d>=0)&&
                Hour("StartHour")&&Hour("EndHour");
        }
        static HashSet<string>? GuidSet(JsonElement v)
        {
            var result=new HashSet<string>(StringComparer.Ordinal);
            if(v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)return result;
            if(v.ValueKind!=JsonValueKind.Array||v.GetArrayLength()>1024)return null;
            foreach(var item in v.EnumerateArray())
                if(item.ValueKind!=JsonValueKind.String||!Guid.TryParse(item.GetString(),out var id)||id==Guid.Empty||
                    !result.Add(id.ToString("N")))return null;
            return result;
        }
    }

    internal static bool ContentRestrictedMovieRows(IReadOnlyList<ReadProjectionRow> rows,
        IReadOnlyList<ReadProjectionRow>? closure,IReadOnlySet<string> grants,string? key,bool pending)
    {
        if(pending||!RestrictedMovieRows(rows,closure,grants,key))return false;
        foreach(var row in rows)
        {
            using var doc=JsonDocument.Parse(row.Json);
            if(!RestrictedCounts(doc.RootElement,0,0,0))return false;
        }
        return true;
    }

    // D.3b.3a: folder-only restriction, explicitly listed native folders.
    // Age/tag/time/other restrictions remain on the existing source route.
    // Unknown or malformed fields must not be interpreted as permission.
    internal static HashSet<string>? RestrictedFolders(JsonElement user,Guid profile)
    {
        var policy=Get(user,"Policy");
        bool Empty(string key)=>Get(policy,key).ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ||
            Get(policy,key).ValueKind==JsonValueKind.Array&&Get(policy,key).GetArrayLength()==0;
        if(!Id(user,"Id",profile)||Get(policy,"IsAdministrator").ValueKind!=JsonValueKind.False||
            Get(policy,"IsDisabled").ValueKind!=JsonValueKind.False||
            Get(policy,"EnableMediaPlayback").ValueKind!=JsonValueKind.True||
            Get(policy,"EnableAllFolders").ValueKind!=JsonValueKind.False||
            !NoAgeRestriction(policy)||
            !Empty("BlockedTags")||!Empty("AllowedTags")||!Empty("BlockUnratedItems")||
            !Empty("AccessSchedules")||!Empty("BlockedMediaFolders")||!Empty("ExcludedFolders"))return null;
        var folders=Get(policy,"EnabledFolders");
        if(folders.ValueKind!=JsonValueKind.Array||folders.GetArrayLength() is <1 or >1024)return null;
        var allowed=new HashSet<string>(StringComparer.Ordinal);
        foreach(var f in folders.EnumerateArray())
            if(f.ValueKind!=JsonValueKind.String||!Guid.TryParse(f.GetString(),out var id)||id==Guid.Empty||
                !allowed.Add(id.ToString("N")))return null;
        return allowed;
    }

    // Only explicit native, non-anime movie reads for the first restricted
    // mode. No collection counts, series/season aggregates, arbitrary view
    // keys or pagination metadata derived from unseen rows. This shape gate
    // does NOT grant access: the host must verify ALL folder edges and IDs live.
    internal static bool RestrictedMovieRows(IReadOnlyList<ReadProjectionRow> rows,
        IReadOnlyList<ReadProjectionRow>? closure,IReadOnlySet<string> allowedFolders,string? key)
    {
        if(key is not null||rows.Count is <1 or >EngineStore.SliceRowLimit||closure is null||
            !rows.SequenceEqual(closure)||rows.Select(r=>r.Id).Distinct().Count()!=rows.Count)return false;
        foreach(var row in rows)
        {
            using var doc=JsonDocument.Parse(row.Json);var r=doc.RootElement;
            if(!Id(r,"id",row.Id)||Text(r,"type")!="Movie"||Text(r,"nativeType")!="Movie"||
                !NoAnime(r)||!NoAggregate(r)||!EmptyText(Get(r,"parent_series_id"))||
                !EmptyArray(Get(r,"collection_ids"),false)||!EmptyArray(Get(r,"member_ids"),true))return false;
            var libs=Get(r,"library_ids");var shelves=Get(r,"shelf_ids");
            if(!Known(libs,allowedFolders,true)||!Known(shelves,libs.EnumerateArray().Select(x=>x.GetString()!),false))return false;
            var card=Get(r,"card");
            // PageVerificationHeader independently checks server identity.
            if(card.ValueKind!=JsonValueKind.Object||!Id(card,"id",row.Id)||HasBadge(card))return false;
            if(Text(card,"type")!="Movie"||!NoAnime(card)||!NoAggregate(card))return false;
            var variants=Get(r,"cardVariants");
            if(variants.ValueKind!=JsonValueKind.Undefined&&
                (variants.ValueKind!=JsonValueKind.Object||variants.EnumerateObject().Any()))return false;
            var facts=Get(r,"facts");
            if(facts.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (facts.ValueKind!=JsonValueKind.Object||!Id(facts,"id",row.Id)||Text(facts,"type")!="Movie"||
                !NoAnime(facts)||!NoAggregate(facts)||!EmptyText(Get(facts,"parent_series_id"))||
                Get(facts,"library_ids").ValueKind!=JsonValueKind.Undefined&&
                !Known(Get(facts,"library_ids"),libs.EnumerateArray().Select(x=>x.GetString()!),false)))return false;
            var history=Get(r,"history");
            if(history.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (history.ValueKind!=JsonValueKind.Object||!Id(history,"id",row.Id)||Text(history,"type")!="Movie"||!NoAnime(history)))return false;
            var watch=Get(r,"watch");
            if(watch.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (watch.ValueKind!=JsonValueKind.Object||!NoAnime(watch)))return false;
            var local=Get(r,"localWatch");
            if(local.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (local.ValueKind!=JsonValueKind.Object||!OptionalId(local,"id",row.Id)||
                !OptionalId(local,"rootId",row.Id)||!EmptyText(Get(local,"nextItem"))&&!Id(local,"nextItem",row.Id)))return false;
        }
        return true;
        static bool AbsentOrZero(JsonElement v)=>v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||
            v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)&&n==0;
        static bool NoAnime(JsonElement e)=>Get(e,"anime").ValueKind is (JsonValueKind.Undefined or JsonValueKind.False)&&
            EmptyText(Get(e,"anime_source"))&&AbsentOrZero(Get(e,"malId"))&&AbsentOrZero(Get(e,"mal_id"))&&
            EmptyText(Get(e,"malSeriesId"))&&AbsentOrZero(Get(e,"malSeasonNumber"));
        static bool NoAggregate(JsonElement e)=>new[]{"seasons","episodes","season_count","episode_count","season_number","collectionCount",
            "memberCollectionCount"}.All(k=>AbsentOrZero(Get(e,k)))&&EmptyText(Get(e,"memberCollectionName"));
    }

    // D.3b.3b: explicit native family/collection slices, no view or startup
    // pagination. The page shape checker already validates the reciprocal
    // closure. This gate adds folder grants and exact aggregate input shapes.
    internal const int RestrictedFamilyRootLimit=16;
    internal const int RestrictedFamilyMemberLimit=512;
    internal static bool RestrictedFamilyRows(IReadOnlyList<ReadProjectionRow> rows,
        IReadOnlyList<ReadProjectionRow>? closure,IReadOnlySet<string> allowedFolders,string? key)
    {
        if(key is not null||rows.Count is <1 or >EngineStore.SliceRowLimit||closure is null||
            closure.Count>EngineStore.AccessClosureLimit||rows.Any(r=>!closure.Contains(r))||
            closure.Select(r=>r.Id).Distinct().Count()!=closure.Count)return false;
        int roots=0;
        foreach(var row in closure)
        {
            using var doc=JsonDocument.Parse(row.Json);var r=doc.RootElement;
            var type=Text(r,"type");
            if(!Id(r,"id",row.Id)||type is not ("Movie" or "Series" or "Season" or "BoxSet")||
                Text(r,"nativeType")!=type)return false;
            if(type is "Series" or "BoxSet" && ++roots>RestrictedFamilyRootLimit)return false;
            var libs=Get(r,"library_ids");var shelves=Get(r,"shelf_ids");
            if(!Known(libs,allowedFolders,true)||!Known(shelves,libs.EnumerateArray().Select(x=>x.GetString()!),false))return false;
            var facts=Get(r,"facts");
            if(facts.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (facts.ValueKind!=JsonValueKind.Object||!Id(facts,"id",row.Id)||Text(facts,"type")!=type||
                Get(facts,"library_ids").ValueKind!=JsonValueKind.Undefined&&
                !Known(Get(facts,"library_ids"),libs.EnumerateArray().Select(x=>x.GetString()!),false)))return false;
            var card=Get(r,"card");var variants=Get(r,"cardVariants");
            if(type!="Season"&&(card.ValueKind!=JsonValueKind.Object||Text(card,"type")!=type))return false;
            if(variants.ValueKind==JsonValueKind.Object&&variants.EnumerateObject().Any(x=>Text(x.Value,"type")!=type))return false;
            var history=Get(r,"history");
            if(history.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (history.ValueKind!=JsonValueKind.Object||!Id(history,"id",row.Id)||Text(history,"type")!=type))return false;
            var local=Get(r,"localWatch");
            if(local.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (local.ValueKind!=JsonValueKind.Object||!OptionalId(local,"id",row.Id)||
                type=="BoxSet"&&!EmptyText(Get(local,"nextItem"))))return false;
        }
        return true;
    }

    // Exact current visible counts; unknown saved count is not an assertion.
    // Remaining is historical/profile-owned, but may not exceed visible episodes.
    // A native family proof must separately establish ALL live child IDs.
    internal static bool RestrictedCounts(JsonElement row,int seasons,int episodes,int members)
    {
        if(seasons<0||episodes<0||members<0)return false;
        var type=Text(row,"type");
        if(type is not ("Movie" or "Series" or "Season" or "BoxSet")||
            type!="Series"&&seasons!=0||type is not ("Series" or "Season")&&episodes!=0||
            type!="BoxSet"&&members!=0)return false;
        bool Match(JsonElement e,string key,int expected)
        {
            var v=Get(e,key);
            return v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||
                v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)&&n==expected;
        }
        bool Remaining(JsonElement e)
        {
            var v=Get(e,"remaining");
            return v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||
                v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)&&n>=0&&n<=episodes;
        }
        bool Fields(JsonElement e)=>Match(e,"season_count",seasons)&&Match(e,"episode_count",episodes)&&Remaining(e);
        bool Card(JsonElement e)=>Match(e,"seasons",seasons)&&Match(e,"episodes",episodes)&&Match(e,"collectionCount",members);
        if(!Fields(row)||!Fields(Get(row,"facts"))||!Card(Get(row,"card")))return false;
        var variants=Get(row,"cardVariants");
        return variants.ValueKind!=JsonValueKind.Object||variants.EnumerateObject().All(x=>Card(x.Value));
    }

    // Compare exact identities, not just totals (same-count substitution must fail).
    internal static bool SameFamilyMembers(IEnumerable<Guid> expected,IEnumerable<Guid> actual)
    {
        var a=expected.ToArray();var b=actual.ToArray();
        return a.Length<=RestrictedFamilyMemberLimit&&a.Length==b.Length&&
            !a.Contains(Guid.Empty)&&!b.Contains(Guid.Empty)&&a.Distinct().Count()==a.Length&&
            b.Distinct().Count()==b.Length&&a.ToHashSet().SetEquals(b);
    }

    // Restricted metadata can expose only the authenticated view registry
    // and saved preferences, never resume existence or a count of hidden rows.
    internal static string? RestrictedStartupHeader(ProjectionStartup candidate,IReadOnlySet<string> grants)
    {
        if(!candidate.ResumeDeferred||candidate.ResumeRows.Count!=0)return null;
        using var doc=JsonDocument.Parse(candidate.MetadataJson);var h=doc.RootElement;
        if(Get(h,"resumeItems").ValueKind!=JsonValueKind.Undefined||
            Get(h,"resumeHasMore").ValueKind!=JsonValueKind.Undefined||
            Get(h,"resume").ValueKind!=JsonValueKind.Undefined||
            Get(h,"pendingMal").ValueKind!=JsonValueKind.Undefined||
            Get(h,"mal").ValueKind!=JsonValueKind.Undefined)return null;
        if(!RestrictedHeaderGrants(h,grants))return null;
        return PageVerificationHeader(candidate.Scope,candidate.MalAccount,candidate.MetadataJson,[],null,[]);
    }

    private static bool RestrictedHeaderGrants(JsonElement h,IReadOnlySet<string> grants)
    {
        var libs=Get(h,"libraries");
        if(libs.ValueKind!=JsonValueKind.Array||libs.GetArrayLength()>1024)return false;
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var lib in libs.EnumerateArray())
        {
            var id=Text(lib,"id");
            if(id is null||!grants.Contains(id)||!ids.Add(id))return false;
        }
        // Preferences are user-owned but may still contain IDs from a
        // revoked library; refuse rather than expose those references.
        var rules=Get(h,"carouselRules");
        if(rules.ValueKind!=JsonValueKind.Object)return false;
        var custom=Get(rules,"customCarousels");
        if(custom.ValueKind!=JsonValueKind.Undefined)
        {
            if(custom.ValueKind!=JsonValueKind.Array)return false;
            foreach(var d in custom.EnumerateArray())
            {
                var filter=Get(d,"libraries");
                if(filter.ValueKind!=JsonValueKind.Undefined&&!Known(filter,ids,false))return false;
            }
        }
        var order=Get(rules,"genreOrder");
        if(order.ValueKind!=JsonValueKind.Undefined)
        {
            if(order.ValueKind!=JsonValueKind.Array)return false;
            foreach(var g in order.EnumerateArray())
                if(g.ValueKind!=JsonValueKind.String||!ConfiguredView(g.GetString()!,rules,ids))return false;
        }
        return true;
    }

    internal static string? RestrictedViewHeader(Scope scope,int account,string? context,string key,
        IReadOnlyList<ReadProjectionRow>? all,IReadOnlyList<ReadProjectionRow>? closure,
        IReadOnlySet<string> grants,bool content,bool pending)
    {
        if(pending||context is null||all is null||closure is null||all.Count>EngineStore.SliceRowLimit)return null;
        using var doc=JsonDocument.Parse(context);
        if(!RestrictedHeaderGrants(doc.RootElement,grants))return null;
        if(all.Count==0)
        {
            if(closure.Count!=0)return null;
        }
        else if(content)
        {
            if(!ContentRestrictedMovieRows(all,closure,grants,null,false))return null;
        }
        else if(!RestrictedFamilyRows(all,closure,grants,null))return null;
        // Check the view key and ALL saved members, not just the page.
        // View existence and continuation are not returned on denial.
        return PageVerificationHeader(scope,account,context,all,key,closure);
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
    // D.3b.2b: the optional closure is internal, same-revision and bounded.
    // Without it preserve the conservative roots-only behavior.
    internal static string? PageVerificationHeader(Scope scope,int account,string? context,
        IReadOnlyList<ReadProjectionRow> rows,string? key,IReadOnlyList<ReadProjectionRow>? closure=null)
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
        var rules=Get(h,"carouselRules");string? library=null;bool collectionView=false;
        if(key is not null)
        {
            if(key.StartsWith("library:",StringComparison.Ordinal))
            {
                library=key[8..];
                collectionView=library=="collections";
                if(collectionView)
                {
                    if(closure is null||!visible.Values.Contains("collections"))return null;
                    library=null;
                }
                else
                {
                    if(!visible.TryGetValue(library,out var cat)||
                        legacy.EnumerateArray().Any(x=>x.GetString()==library))return null;
                    collectionView=cat=="collections";
                    if(collectionView&&closure is null)return null;
                }
            }
            else if(!ConfiguredView(key,rules,visible.Keys))return null;
        }
        var requested=rows.Select(r=>r.Id).ToHashSet();
        if(requested.Count!=rows.Count)return null;
        var all=closure??rows;
        if(all.Count>EngineStore.AccessClosureLimit||all.Select(r=>r.Id).Distinct().Count()!=all.Count||
            rows.Any(r=>!all.Contains(r)))return null;
        var types=new Dictionary<Guid,string>();
        var graph=new Dictionary<Guid,Guid[]>();
        var boxes=new Dictionary<Guid,Guid[]>();
        var members=new Dictionary<Guid,Guid[]>();
        var ids=new HashSet<Guid>();
        foreach(var row in all)
        {
            if(row.Id==Guid.Empty||!ids.Add(row.Id))return null;
            using var media=JsonDocument.Parse(row.Json);var r=media.RootElement;
            var type=Text(r,"type");var native=Text(r,"nativeType");
            if(!Id(r,"id",row.Id)||type is not ("Movie" or "Series" or "Season" or "BoxSet")||
                closure is null&&type is not ("Movie" or "Series")||
                native!=type&&(native!="Folder"||type is not ("Movie" or "Series")))return null;
            bool selected=requested.Contains(row.Id);
            if(selected&&key is not null&&
                (collectionView?type!="BoxSet":type is not ("Movie" or "Series")||library is null&&native=="Folder"))return null;
            types.Add(row.Id,type);
            var refs=RelationIds(r);if(refs is null)return null;graph.Add(row.Id,refs);
            var collectionIds=ReadIds(Get(r,"collection_ids"),type is "Season" or "BoxSet");
            var memberIds=ReadIds(Get(r,"member_ids"),type!="BoxSet");
            if(collectionIds is null||memberIds is null||type is ("Season" or "BoxSet")&&collectionIds.Length!=0||
                type!="BoxSet"&&memberIds.Length!=0)return null;
            boxes.Add(row.Id,collectionIds);members.Add(row.Id,memberIds);
            Guid parent=Guid.Empty;
            if(type=="Season")
            {
                if(!CanonicalGuid(Text(r,"parent_series_id"))||!Guid.TryParse(Text(r,"parent_series_id"),out parent)||parent==row.Id)return null;
            }
            else if(!EmptyText(Get(r,"parent_series_id")))return null;
            var memberships=Get(r,"library_ids");var shelves=Get(r,"shelf_ids");
            if(!Known(memberships,visible.Keys,true)||
                !Known(shelves,memberships.EnumerateArray().Select(x=>x.GetString()!),false))return null;
            if(selected&&library is not null&&(!shelves.EnumerateArray().Any(x=>x.GetString()==library)||
                (visible[library]=="movies"&&type!="Movie")||(visible[library]=="series"&&type!="Series")))return null;
            if(selected&&collectionView&&!memberships.EnumerateArray().Any(x=>visible[x.GetString()!]=="collections"))return null;
            if(closure is null&&(collectionIds.Length!=0||memberIds.Length!=0))return null;
            var card=Get(r,"card");var variants=Get(r,"cardVariants");
            if(type=="Season")
            {
                if(card.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)||
                    variants.ValueKind!=JsonValueKind.Undefined)return null;
            }
            else if(!SafeCard(card,row.Id,scope.Server,type,closure is not null&&collectionIds.Length>0)||
                variants.ValueKind!=JsonValueKind.Undefined&&(type=="BoxSet"||variants.ValueKind!=JsonValueKind.Object||
                variants.EnumerateObject().Any(x=>x.Name is not ("anime" or "movies")||
                    !SafeCard(x.Value,row.Id,scope.Server,type,closure is not null&&collectionIds.Length>0))))return null;
            var history=Get(r,"history");
            if(history.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (history.ValueKind!=JsonValueKind.Object||!OptionalId(history,"id",row.Id)||
                !Known(Get(history,"libraryIds"),memberships.EnumerateArray().Select(x=>x.GetString()!),false)))return null;
            var localWatch=Get(r,"localWatch");
            if(localWatch.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (localWatch.ValueKind!=JsonValueKind.Object||!OptionalId(localWatch,"id",row.Id)||
                !OptionalId(localWatch,"rootId",type=="Season"?parent:row.Id)))return null;
            var flags=Get(r,"flags");
            if(flags.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (flags.ValueKind!=JsonValueKind.Object||!OptionalId(flags,"id",row.Id)))return null;
            var facts=Get(r,"facts");
            if(facts.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                (facts.ValueKind!=JsonValueKind.Object||!OptionalId(facts,"id",row.Id)||!(type=="Season"?OptionalId(facts,"parent_series_id",parent):EmptyText(Get(facts,"parent_series_id")))))return null;
        }
        if(closure is not null)
        {
            // Validate types, reciprocal edges and exact reachable closure.
            foreach(var (id,targets) in graph)
            {
                if(targets.Any(t=>!types.ContainsKey(t)))return null;
                if(types[id]=="Season"&&(targets.Length!=1||types[targets[0]]!="Series"))return null;
                if(boxes[id].Any(b=>types[b]!="BoxSet"||!members[b].Contains(id)))return null;
                if(members[id].Any(m=>types[m] is not ("Movie" or "Series")||!boxes[m].Contains(id)))return null;
            }
            var reached=new HashSet<Guid>(requested);var queue=new Queue<Guid>(requested);
            while(queue.TryDequeue(out var id))foreach(var target in graph[id])if(reached.Add(target))queue.Enqueue(target);
            if(reached.Count!=all.Count)return null;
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
    internal static Guid[]? RelationIds(JsonElement row)
    {
        var type=Text(row,"type");
        var boxes=ReadIds(Get(row,"collection_ids"),true);var members=ReadIds(Get(row,"member_ids"),true);
        if(boxes is null||members is null)return null;
        var refs=boxes.Concat(members).ToList();
        if(type=="Season")
        {
            var parent=Text(row,"parent_series_id");
            if(!CanonicalGuid(parent))return null;
            refs.Add(Guid.ParseExact(parent!,"N"));
        }
        return refs.Distinct().ToArray();
    }
    private static Guid[]? ReadIds(JsonElement v,bool optional)
    {
        if(optional&&v.ValueKind is (JsonValueKind.Undefined or JsonValueKind.Null))return [];
        if(v.ValueKind!=JsonValueKind.Array||v.GetArrayLength()>EngineStore.AccessClosureLimit)return null;
        var ids=new HashSet<Guid>();
        foreach(var e in v.EnumerateArray())
            if(e.ValueKind!=JsonValueKind.String||!CanonicalGuid(e.GetString())||!ids.Add(Guid.ParseExact(e.GetString()!,"N")))return null;
        return ids.ToArray();
    }
    private static bool SafeCard(JsonElement c,Guid id,Guid server,string type,bool allowBadge)
    {
        if(c.ValueKind!=JsonValueKind.Object||!Id(c,"id",id)||
            !EmptyText(Get(c,"serverId"))&&!Id(c,"serverId",server))return false;
        var count=Get(c,"collectionCount");
        if(count.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
            (count.ValueKind!=JsonValueKind.Number||!count.TryGetInt32(out int n)||n<0||type!="BoxSet"&&n!=0))return false;
        if(!HasBadge(c))return true;
        var badge=Get(c,"memberCollectionCount");var name=Text(c,"memberCollectionName");
        return allowBadge&&badge.ValueKind==JsonValueKind.Number&&badge.TryGetInt32(out int size)&&size>0&&!string.IsNullOrWhiteSpace(name);
    }
    private static bool Known(JsonElement values,IEnumerable<string> allowed,bool requireOne)
    {
        if(values.ValueKind!=JsonValueKind.Array||requireOne&&values.GetArrayLength()==0)return false;
        var visible=allowed.ToHashSet(StringComparer.Ordinal);var seen=new HashSet<string>(StringComparer.Ordinal);
        return values.EnumerateArray().All(v=>v.ValueKind==JsonValueKind.String&&v.GetString() is string id&&visible.Contains(id)&&seen.Add(id));
    }
    internal static bool ConfiguredView(string key,JsonElement rules,IEnumerable<string> libraries)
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
