using System.Text.Json;
using MediaBrowser.Controller.Entities;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Cold start is an access check, NOT a source-freshness proof. Never make
    // a saved proof current merely because its rows can still be displayed.
    // Migration from 272 has no stored policy: only an unrestricted admin may
    // use that legacy snapshot, after the same live ID/relationship checks.
    private static bool UnitedUnrestrictedStartupPolicy(JsonElement policy)
    {
        bool Empty(string key)=>(Get(policy,key).ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)||Get(policy,key).ValueKind==JsonValueKind.Array&&Get(policy,key).GetArrayLength()==0;
        return Get(policy,"IsDisabled").ValueKind==JsonValueKind.False&&
            Get(policy,"EnableAllFolders").ValueKind==JsonValueKind.True&&(Get(policy,"MaxParentalRating").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)&&
            Empty("BlockedTags")&&Empty("AllowedTags")&&Empty("BlockUnratedItems")&&Empty("AccessSchedules")&&Empty("BlockedMediaFolders")&&Empty("ExcludedFolders");
    }
    private async Task<(string Hash,bool Unrestricted,bool Administrator)?> UnitedStartupPolicyAsync(Uri origin,string auth,Guid profile,CancellationToken cancel)
    {
        using var doc=await GetJsonAsync(origin,"Users/Me",auth,cancel).ConfigureAwait(false);
        var policy=Get(doc.RootElement,"Policy");
        if(!Guid.TryParse(Text(Get(doc.RootElement,"Id")),out var id)||id!=profile||policy.ValueKind!=JsonValueKind.Object||Get(policy,"IsDisabled").ValueKind!=JsonValueKind.False)return null;
        return (UnitedDigest(policy.GetRawText()),UnitedUnrestrictedStartupPolicy(policy),Get(policy,"IsAdministrator").ValueKind==JsonValueKind.True);
    }
    private sealed record UnitedStartupItem(string Type,Guid Root,int? Children,int? Recursive);
    // Only IDs, parent relationships and access-sensitive counts. No UserData,
    // images, overview, NFO, history, MAL HTTP, collection projection or carousel build.
    private async Task<Dictionary<Guid,UnitedStartupItem>?> ReadUnitedStartupIdsAsync(Uri origin,string auth,string uid,IEnumerable<Guid> ids,CancellationToken cancel,Guid? parent=null)
    {
        var requested=ids.Distinct().ToArray();if(requested.Length>UnitedCatalogStore.MaxRows)return null;
        var allowed=new Dictionary<Guid,UnitedStartupItem>();
        foreach(var wave in requested.Chunk(128).Chunk(3))
        {
            var results=await Task.WhenAll(wave.Select(async batch=>{
                var path=$"Items?UserId={Uri.EscapeDataString(uid)}&Ids={Uri.EscapeDataString(string.Join(',',batch.Select(x=>x.ToString("N"))))}"+
                    (parent.HasValue?$"&ParentId={parent.Value:N}&Recursive=false":"&Recursive=true")+
                    "&IncludeItemTypes=Movie,Series,Season,Folder,BoxSet,Episode&CollapseBoxSetItems=false&Fields=ParentId,ChildCount,RecursiveItemCount&EnableUserData=false&EnableImages=false&EnableTotalRecordCount=false"+$"&Limit={batch.Length}";
                using var doc=await GetJsonAsync(origin,path,auth,cancel).ConfigureAwait(false);
                var items=Get(doc.RootElement,"Items");if(items.ValueKind!=JsonValueKind.Array)return (Dictionary<Guid,UnitedStartupItem>?)null;
                var remaining=batch.ToHashSet();var rows=new Dictionary<Guid,UnitedStartupItem>();
                foreach(var item in items.EnumerateArray())
                {
                    if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!remaining.Remove(id))return null;
                    var type=Text(Get(item,"Type"));
                    var root=type is "Season" or "Episode"? (Guid.TryParse(Text(Get(item,"SeriesId")),out var series)?series:Guid.Empty):id;
                    if(root==Guid.Empty&&type=="Season")Guid.TryParse(Text(Get(item,"ParentId")),out root);
                    if(root==Guid.Empty&&type=="Episode"&&_library.GetItemById(id) is MediaBrowser.Controller.Entities.TV.Episode ep)root=ep.SeriesId;
                    rows.Add(id,new(type,root,PositiveInt(Get(item,"ChildCount")),PositiveInt(Get(item,"RecursiveItemCount"))));
                }
                return remaining.Count==0?rows:null;
            })).ConfigureAwait(false);
            foreach(var result in results){if(result is null)return null;foreach(var (id,row) in result)allowed.Add(id,row);}
        }
        return allowed;
    }
    private async Task<bool> VerifyUnitedStartupAccessAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedPatchBaseline baseline,string? evidenceJson,CancellationToken cancel)
    {
        try
        {
            var clock=UnitedSourceClock.Current(scope.Profile);var ticket=UnitedSourceClock.Ticket(scope.Profile);
            if(!clock.Active||Plugin.Instance?.Configuration.Enabled!=true)return false;
            var policy=await UnitedStartupPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false);
            if(policy is null)return false;
            // Restricted policies need the original fully verified source path.
            // Missing migration evidence is accepted only for an unrestricted administrator.
            string? oldPolicy=null;
            if(evidenceJson is not null){using var ev=JsonDocument.Parse(evidenceJson);oldPolicy=Text(Get(ev.RootElement,"Policy"));}
            if(!policy.Value.Unrestricted||(oldPolicy!=policy.Value.Hash&&!policy.Value.Administrator))return false;
            using var h=JsonDocument.Parse(baseline.HeaderJson);var header=h.RootElement;
            var account=Get(header,"malAccount");if(!account.TryGetInt32(out var linked)||linked!=_mal.LinkedMalAccountId(uid))return false;
            var oldViews=Get(header,"libraries").Deserialize<HomeLibrary[]>();if(oldViews is null)return false;
            var views=await GetHomeLibrariesAsync(origin,auth,uid,cancel).ConfigureAwait(false);
            if(!oldViews.OrderBy(x=>x.id).SequenceEqual(views.OrderBy(x=>x.id)))return false;
            var rows=new Dictionary<Guid,JsonElement>();var references=new HashSet<Guid>();
            foreach(var (key,entry) in baseline.Entries)
            {
                cancel.ThrowIfCancellationRequested();if(!Guid.TryParse(key,out var id))return false;
                using var doc=JsonDocument.Parse(entry.Json);rows.Add(id,doc.RootElement.Clone());references.Add(id);
                var local=Get(doc.RootElement,"localWatch");var next=Text(Get(local,"nextItem"));
                if(next.Length!=0){if(!Guid.TryParse(next,out var nextId)||nextId==Guid.Empty)return false;references.Add(nextId);}
            }
            var resume=Get(header,"resume");var resumeRows=new List<(Guid Id,Guid Root,string Type)>();
            foreach(var key in new[]{"items","hidden"})
            {
                var items=Get(resume,key);if(items.ValueKind!=JsonValueKind.Array)return false;
                foreach(var item in items.EnumerateArray())
                {
                    if(!Guid.TryParse(Text(Get(item,"id")),out var id)||!Guid.TryParse(Text(Get(item,"catalog_id")),out var root)||!rows.ContainsKey(root))return false;
                    var type=Text(Get(item,"resume_type"));if(type is not ("Episode" or "Movie"))return false;
                    references.Add(id);resumeRows.Add((id,root,type));
                }
            }
            var pending=Get(Get(header,"pendingMal"),"items");if(pending.ValueKind!=JsonValueKind.Array)return false;
            foreach(var entry in pending.EnumerateArray())
                if(!Guid.TryParse(Text(Get(entry,"id")),out var id)||!rows.ContainsKey(id)||!Guid.TryParse(Text(Get(entry,"scopeId")),out var target)||!rows.ContainsKey(target))return false;
            var live=await ReadUnitedStartupIdsAsync(origin,auth,uid,references,cancel).ConfigureAwait(false);
            if(live is null)return false;
            foreach(var entry in resumeRows)if(!live.TryGetValue(entry.Id,out var now)||now.Type!=entry.Type||now.Root!=entry.Root)return false;
            var scoped=new Dictionary<Guid,HashSet<Guid>>();
            var memberships=new Dictionary<Guid,(Guid Id,string Name)[]>();
            var oldBadges=new Dictionary<Guid,(int Count,string Name)>();
            var jfUser=_users.GetUserById(scope.Profile);if(jfUser is null)return false;
            foreach(var (id,row) in rows)
            {
                cancel.ThrowIfCancellationRequested();var now=live[id];var type=Text(Get(row,"type"));var native=Text(Get(row,"nativeType"));
                if(native!=now.Type||_library.GetItemById(id) is not BaseItem local)return false;
                if(native=="Folder"?AnimeFolderMediaType(local.Path)!=type:native!=type)return false;
                if(type=="Season"&&(!Guid.TryParse(Text(Get(row,"parent_series_id")),out var parent)||now.Root!=parent))return false;
                var physical=_library.GetCollectionFolders(local).Select(f=>f.Id).ToHashSet();
                foreach(var library in Strings(Get(row,"library_ids")))
                {
                    if(!Guid.TryParse(library,out var lib))return false;
                    if(!physical.Contains(lib)){if(!scoped.TryGetValue(lib,out var group))scoped[lib]=group=new();group.Add(id);}
                }
                var localWatch=Get(row,"localWatch");var next=Text(Get(localWatch,"nextItem"));
                if(next.Length!=0&&(!Guid.TryParse(next,out var nextId)||!live.TryGetValue(nextId,out var n)||n.Root!=now.Root))return false;
                var cards=new List<JsonElement>();var card=Get(row,"card");if(card.ValueKind==JsonValueKind.Object)cards.Add(card);
                var variants=Get(row,"cardVariants");if(variants.ValueKind==JsonValueKind.Object)cards.AddRange(variants.EnumerateObject().Select(x=>x.Value));
                foreach(var c in cards)
                {
                    // Restricted profiles must not receive counts from a formerly
                    // broader episode scope. New counts for unrestricted admins
                    // are ordinary stale metadata, repaired by reconciliation.
                    if(!policy.Value.Unrestricted&&type=="Series"&&(PositiveInt(Get(c,"seasons"))!=now.Children||PositiveInt(Get(c,"episodes"))!=now.Recursive))return false;
                    if(!policy.Value.Unrestricted&&type=="BoxSet"&&PositiveInt(Get(c,"collectionCount"))!=now.Children)return false;
                    var badge=PositiveInt(Get(c,"memberCollectionCount"));var name=Text(Get(c,"memberCollectionName"));
                    if(badge.HasValue){if(name.Length==0||oldBadges.TryGetValue(id,out var prior)&&prior!=(badge.Value,name))return false;oldBadges[id]=(badge.Value,name);}
                    else if(name.Length!=0)return false;
                }
                var collections=Strings(Get(row,"collection_ids"));
                if(collections.Count>0||oldBadges.ContainsKey(id))
                {
                    var actual=_collections.GetCollectionsContainingItem(jfUser,id).Select(x=>(x.Id,x.Name)).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id).ToArray();
                    if(collections.Any(x=>!Guid.TryParse(x,out var box)||!rows.ContainsKey(box)||!actual.Any(a=>a.Id==box)))return false;
                    // Badge dependencies may be hidden even though the root is visible.
                    if(oldBadges.ContainsKey(id)&&(actual.Length==0||!rows.ContainsKey(actual[0].Id)))return false;
                    memberships[id]=actual;
                }
            }
            // Every retained collection edge must be supported by the current
            // user-scoped collection manager (both directions on disk).
            foreach(var (id,row) in rows)foreach(var member in Strings(Get(row,"member_ids")))
                if(!Guid.TryParse(member,out var root)||!memberships.TryGetValue(root,out var actual)||!actual.Any(x=>x.Id==id))return false;
            foreach(var (lib,ids) in scoped)
            {
                if(!views.Any(x=>x.id==lib.ToString("N")))return false;
                var allowed=await ReadUnitedStartupIdsAsync(origin,auth,uid,ids,cancel,parent:lib).ConfigureAwait(false);if(allowed is null)return false;
            }
            if(oldBadges.Count>0)
            {
                var badges=await ReadCollectionMembershipAsync(origin,auth,uid,oldBadges.Keys,cancel,memberships).ConfigureAwait(false);
                if(oldBadges.Any(x=>!badges.TryGetValue(x.Key,out var value)||value.Name!=x.Value.Name||!policy.Value.Unrestricted&&value.Count!=x.Value.Count))return false;
            }
            var finalPolicy=await UnitedStartupPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false);
            return finalPolicy==policy&&_mal.LinkedMalAccountId(uid)==linked&&UnitedSourceClock.Current(scope.Profile)==clock&&UnitedSourceClock.Ticket(scope.Profile)==ticket&&
                caller.Headers.Authorization.ToString()==auth&&Plugin.Instance?.Configuration.Enabled==true;
        }
        catch(Exception ex) when(ex is HttpRequestException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or IOException)
        {return false;}
    }
}
