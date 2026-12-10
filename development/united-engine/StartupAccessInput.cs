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
