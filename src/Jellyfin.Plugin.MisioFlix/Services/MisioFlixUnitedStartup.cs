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
        return UnitedStartupPolicy(doc.RootElement,profile);
    }
    private static (string Hash,bool Unrestricted,bool Administrator)? UnitedStartupPolicy(JsonElement user,Guid profile)
    {
        var policy=Get(user,"Policy");
        if(!Guid.TryParse(Text(Get(user,"Id")),out var id)||id!=profile||policy.ValueKind!=JsonValueKind.Object||Get(policy,"IsDisabled").ValueKind!=JsonValueKind.False)return null;
        return (UnitedDigest(policy.GetRawText()),UnitedUnrestrictedStartupPolicy(policy),Get(policy,"IsAdministrator").ValueKind==JsonValueKind.True);
    }
    private sealed record UnitedStartupItem(string Type,Guid Root);
    // Only IDs and parent relationships on the unrestricted startup path. No UserData,
    // images, overview, NFO, history, MAL HTTP, collection projection or carousel build.
    private async Task<Dictionary<Guid,UnitedStartupItem>?> ReadUnitedStartupIdsAsync(Uri origin,string auth,string uid,IEnumerable<Guid> ids,CancellationToken cancel,Guid? parent=null,bool allowMissing=false)
    {
        var requested=ids.Distinct().ToArray();if(requested.Length>UnitedCatalogStore.MaxRows)return null;
        var allowed=new Dictionary<Guid,UnitedStartupItem>();
        // 192 GUIDs (about 6.8 KiB escaped) fit the standard 8 KiB loopback request line.
        // Keep the existing concurrency limit; fewer queries and no unused count projection.
        async Task<Dictionary<Guid,UnitedStartupItem>?> ReadBatch(Guid[] batch)
        {
            var path=$"Items?UserId={Uri.EscapeDataString(uid)}&Ids={Uri.EscapeDataString(string.Join(',',batch.Select(x=>x.ToString("N"))))}"+
                (parent.HasValue?$"&ParentId={parent.Value:N}&Recursive=false":"&Recursive=true")+
                "&IncludeItemTypes=Movie,Series,Season,Folder,BoxSet,Episode&CollapseBoxSetItems=false&Fields=ParentId&EnableUserData=false&EnableImages=false&EnableTotalRecordCount=false"+$"&Limit={batch.Length}";
            using var doc=await GetJsonAsync(origin,path,auth,cancel).ConfigureAwait(false);
            var items=Get(doc.RootElement,"Items");if(items.ValueKind!=JsonValueKind.Array)return null;
            var remaining=batch.ToHashSet();var rows=new Dictionary<Guid,UnitedStartupItem>();
            foreach(var item in items.EnumerateArray())
            {
                if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!remaining.Remove(id))return null;
                var type=Text(Get(item,"Type"));
                var root=type is "Season" or "Episode"? (Guid.TryParse(Text(Get(item,"SeriesId")),out var series)?series:Guid.Empty):id;
                if(root==Guid.Empty&&type=="Season")Guid.TryParse(Text(Get(item,"ParentId")),out root);
                if(root==Guid.Empty&&type=="Episode"&&_library.GetItemById(id) is MediaBrowser.Controller.Entities.TV.Episode ep)root=ep.SeriesId;
                rows.Add(id,new(type,root));
            }
            return allowMissing?rows:remaining.Count==0?rows:null;
        }
        async Task<Dictionary<Guid,UnitedStartupItem>?> ReadCompatibleBatch(Guid[] batch)
        {
            try{return await ReadBatch(batch).ConfigureAwait(false);}
            catch(HttpRequestException ex) when(batch.Length>128&&ex.StatusCode is (System.Net.HttpStatusCode.RequestUriTooLong or System.Net.HttpStatusCode.BadRequest))
            {
                // Custom loopback request-size limits: retry using the original 273 size.
                // A missing ID, denied access or malformed successful reply is never retried as success.
                var rows=new Dictionary<Guid,UnitedStartupItem>();
                foreach(var part in batch.Chunk(128))
                {
                    var result=await ReadBatch(part).ConfigureAwait(false);if(result is null)return null;
                    foreach(var (id,row) in result)rows.Add(id,row);
                }
                return rows;
            }
        }
        foreach(var wave in requested.Chunk(192).Chunk(3))
        {
            var results=await Task.WhenAll(wave.Select(ReadCompatibleBatch)).ConfigureAwait(false);
            foreach(var result in results){if(result is null)return null;foreach(var (id,row) in result)allowed.Add(id,row);}
        }
        return allowed;
    }
    // The existing shelf API can opt into a small saved page. No full
    // catalogue, source projection or additional persistent cache is built.
    // Native Jellyfin authorizes the selected IDs and their direct library.
    public async Task<HomeShelfResponse?> ReadUnitedLatestShelfAsync(HttpRequest caller,Guid? library,int limit,CancellationToken cancel)
    {
        JsonElement? authenticated=null;
        var (origin,auth,uid)=await AuthenticatedUserAsync(caller,cancel,me=>authenticated=me.Clone()).ConfigureAwait(false);
        var profile=Guid.Parse(uid);var policy=authenticated is { } me?UnitedStartupPolicy(me,profile):null;
        if(policy is null||!policy.Value.Unrestricted)return null;
        var clock=UnitedSourceClock.Current(profile);var ticket=UnitedSourceClock.Ticket(profile);
        if(!clock.Active||Plugin.Instance?.Configuration.Enabled!=true)return null;
        using var info=await GetJsonAsync(origin,"System/Info/Public",auth,cancel).ConfigureAwait(false);
        if(!Guid.TryParse(Text(Get(info.RootElement,"Id")),out var server)||server==Guid.Empty)return null;
        var scope=new UnitedCatalogScope(server,profile);var store=UnitedStore();
        var page=store.ReadLatestLibraryPage(scope,library,limit,cancel);if(page is null)return null;
        var views=await GetHomeLibrariesAsync(origin,auth,uid,cancel).ConfigureAwait(false);
        var view=library is null?null:views.SingleOrDefault(v=>v.id==library.Value.ToString("N"));
        if(library is not null&&view is null)throw new UnauthorizedAccessException("Library is not accessible to this user");
        if((library is not null&&page.Library.Deserialize<HomeLibrary>()!=view)||page.LanguageRevision!=_languageIndex.Revision||page.MalAccount!=_mal.LinkedMalAccountId(uid))return null;
        var expected=new Dictionary<Guid,string>();var cards=new List<HomeTile>();
        var category=library is null||view?.category=="collections"?"collections":view?.category=="anime"?"anime":"movies";
        foreach(var entry in page.Rows)
        {
            using var json=JsonDocument.Parse(entry.Json);var row=json.RootElement;
            var type=Text(Get(row,"type"));var native=Text(Get(row,"nativeType"));
            // Folder surrogates and collection badges need the normal full
            // relation handling. Do not silently drop them or approximate.
            if(native!=type||(category=="collections"?type!="BoxSet":type is not ("Movie" or "Series"))||Strings(Get(row,"collection_ids")).Count!=0)return null;
            var card=Get(Get(row,"cardVariants"),category);if(card.ValueKind!=JsonValueKind.Object)card=Get(row,"card");
            var tile=card.ValueKind==JsonValueKind.Object?card.Deserialize<HomeTile>():null;
            if(tile is null||tile.id!=entry.Id||tile.type!=type||tile.anime!=(category=="anime")||
                tile.memberCollectionCount.HasValue||!string.IsNullOrEmpty(tile.memberCollectionName))return null;
            expected.Add(Guid.Parse(entry.Id),type);cards.Add(tile);
        }
        var allowed=await ReadUnitedStartupIdsAsync(origin,auth,uid,expected.Keys,cancel,parent:library).ConfigureAwait(false);
        if(allowed is null||expected.Any(x=>!allowed.TryGetValue(x.Key,out var row)||row.Type!=x.Value||row.Root!=x.Key))return null;
        // A BoxSet card exposes a child count. Recheck that value using the
        // caller's native API, without loading or projecting member records.
        if(category=="collections"&&cards.Count!=0)
        {
            var ids=Uri.EscapeDataString(string.Join(',',expected.Keys.Select(x=>x.ToString("N"))));
            using var live=await GetJsonAsync(origin,$"Items?UserId={Uri.EscapeDataString(uid)}&Ids={ids}&Recursive=true&IncludeItemTypes=BoxSet&CollapseBoxSetItems=false&Fields=ChildCount&EnableUserData=false&EnableImages=false&EnableTotalRecordCount=false&Limit={cards.Count}",auth,cancel).ConfigureAwait(false);
            var items=Get(live.RootElement,"Items");if(items.ValueKind!=JsonValueKind.Array)return null;
            var counts=new Dictionary<Guid,int?>();
            foreach(var item in items.EnumerateArray())
            {
                if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!expected.ContainsKey(id)||Text(Get(item,"Type"))!="BoxSet"||!counts.TryAdd(id,PositiveInt(Get(item,"ChildCount"))))return null;
            }
            if(counts.Count!=cards.Count||cards.Any(x=>!counts.TryGetValue(Guid.Parse(x.id),out var count)||count!=x.collectionCount))return null;
        }
        var finalPolicy=await UnitedStartupPolicyAsync(origin,auth,profile,cancel).ConfigureAwait(false);
        if(finalPolicy!=policy||UnitedSourceClock.Current(profile)!=clock||UnitedSourceClock.Ticket(profile)!=ticket||
            caller.Headers.Authorization.ToString()!=auth||page.MalAccount!=_mal.LinkedMalAccountId(uid)||
            page.LanguageRevision!=_languageIndex.Revision||Plugin.Instance?.Configuration.Enabled!=true||!store.IsDurable(scope,page.Revision))return null;
        return new(view?.id??"collections",view?.name??"Kolekcje","latest",0,page.HasMore,cards.Take(limit).ToList(),Math.Min(cards.Count,limit));
    }

    public async Task<HomeShelfResponse?> ReadUnitedProposalPageAsync(HttpRequest caller,string key,string mode,int limit,CancellationToken cancel)
    {
        JsonElement? authenticated=null;
        var (origin,auth,uid)=await AuthenticatedUserAsync(caller,cancel,me=>authenticated=me.Clone()).ConfigureAwait(false);
        var profile=Guid.Parse(uid);var policy=authenticated is { } me?UnitedStartupPolicy(me,profile):null;
        if(policy is null||!policy.Value.Unrestricted)return null;
        var clock=UnitedSourceClock.Current(profile);var ticket=UnitedSourceClock.Ticket(profile);
        if(!clock.Active||Plugin.Instance?.Configuration.Enabled!=true)return null;
        using var info=await GetJsonAsync(origin,"System/Info/Public",auth,cancel).ConfigureAwait(false);
        if(!Guid.TryParse(Text(Get(info.RootElement,"Id")),out var server)||server==Guid.Empty)return null;
        var scope=new UnitedCatalogScope(server,profile);var store=UnitedStore();var rules=ReadUnitedCarouselRules(profile);
        var page=store.ReadProposalPage(scope,key,mode,limit,rules,cancel);if(page is null)return null;
        var views=await GetHomeLibrariesAsync(origin,auth,uid,cancel).ConfigureAwait(false);
        if(page.Libraries.Deserialize<HomeLibrary[]>() is not { } saved||!views.SequenceEqual(saved)||page.LanguageRevision!=_languageIndex.Revision||page.MalAccount!=_mal.LinkedMalAccountId(uid))return null;
        // Reuse the native authorized recommendation-card reader, including
        // live collection badges, NFO and personal rating. No saved card can
        // escape without a fresh native permission check.
        var cards=await ReadHomeRecommendationCardsAsync(caller,string.Join(',',page.Ids),cancel).ConfigureAwait(false);
        if(!cards.Select(x=>x.id).SequenceEqual(page.Ids,StringComparer.Ordinal)||cards.Any(x=>x.type is not ("Movie" or "Series")))return null;
        var finalPolicy=await UnitedStartupPolicyAsync(origin,auth,profile,cancel).ConfigureAwait(false);
        if(finalPolicy!=policy||UnitedSourceClock.Current(profile)!=clock||UnitedSourceClock.Ticket(profile)!=ticket||
            caller.Headers.Authorization.ToString()!=auth||page.MalAccount!=_mal.LinkedMalAccountId(uid)||
            page.LanguageRevision!=_languageIndex.Revision||Plugin.Instance?.Configuration.Enabled!=true||
            !JsonElement.DeepEquals(rules,ReadUnitedCarouselRules(profile))||!store.IsDurable(scope,page.Revision))return null;
        return new(key,"",mode,0,page.HasMore,cards,cards.Count);
    }

    private async Task<bool> VerifyUnitedStartupAccessAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedPatchBaseline baseline,string? evidenceJson,CancellationToken cancel,Action<string,double>? observe=null,JsonElement? authenticatedUser=null,long? diagnostic=null)
    {
        var phase="unitedStartupPolicy";var phaseStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        void Next(string next){observe?.Invoke(phase,System.Diagnostics.Stopwatch.GetElapsedTime(phaseStarted).TotalMilliseconds);phase=next;phaseStarted=System.Diagnostics.Stopwatch.GetTimestamp();}
        try
        {
            var clock=UnitedSourceClock.Current(scope.Profile);var ticket=UnitedSourceClock.Ticket(scope.Profile);
            if(!clock.Active||Plugin.Instance?.Configuration.Enabled!=true)return false;
            // The first Users/Me already authenticated this request. Reuse its policy
            // only here; the final Users/Me and all item access checks remain live.
            var policy=authenticatedUser is { } me?UnitedStartupPolicy(me,scope.Profile):await UnitedStartupPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false);
            if(policy is null)return false;
            // Restricted policies need the original fully verified source path.
            // Missing migration evidence is accepted only for an unrestricted administrator.
            string? oldPolicy=null;
            if(evidenceJson is not null){using var ev=JsonDocument.Parse(evidenceJson);oldPolicy=Text(Get(ev.RootElement,"Policy"));}
            if(!policy.Value.Unrestricted||(oldPolicy!=policy.Value.Hash&&!policy.Value.Administrator))return false;
            using var h=JsonDocument.Parse(baseline.HeaderJson);var header=h.RootElement;
            var account=Get(header,"malAccount");if(!account.TryGetInt32(out var linked)||linked!=_mal.LinkedMalAccountId(uid))return false;
            var oldViews=Get(header,"libraries").Deserialize<HomeLibrary[]>();if(oldViews is null)return false;
            Next("unitedStartupViews");
            var views=await GetHomeLibrariesAsync(origin,auth,uid,cancel).ConfigureAwait(false);
            // The audio index revision is a metadata generation, not a library ACL.
            // Keep the configuration prefix and every other view field identical.
            var oldAudio=Text(Get(header,"languageRevision"));var liveAudio=_languageIndex.Revision;
            static bool SameStartupView(HomeLibrary savedView,HomeLibrary currentView,string savedLanguage,string currentLanguage)
            {
                if(savedView==currentView)return true;
                var oldSuffix=":audio:"+savedLanguage;var liveSuffix=":audio:"+currentLanguage;
                if(string.IsNullOrEmpty(savedLanguage)||string.IsNullOrEmpty(currentLanguage)||
                    savedView.catalogRevision is not { } oldRevision||currentView.catalogRevision is not { } liveRevision||
                    !oldRevision.EndsWith(oldSuffix,StringComparison.Ordinal)||!liveRevision.EndsWith(liveSuffix,StringComparison.Ordinal)||
                    oldRevision[..^oldSuffix.Length]!=liveRevision[..^liveSuffix.Length])return false;
                return (savedView with {catalogRevision=currentView.catalogRevision})==currentView;
            }
            var sortedOld=oldViews.OrderBy(x=>x.id).ToArray();var sortedLive=views.OrderBy(x=>x.id).ToArray();
            if(sortedOld.Length!=sortedLive.Length||!sortedOld.Zip(sortedLive).All(pair=>SameStartupView(pair.First,pair.Second,oldAudio,liveAudio)))return false;
            Next("unitedStartupReferences");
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
            Next("unitedStartupIds");
            var live=await ReadUnitedStartupIdsAsync(origin,auth,uid,references,cancel).ConfigureAwait(false);
            if(live is null)return false;
            foreach(var entry in resumeRows)if(!live.TryGetValue(entry.Id,out var now)||now.Type!=entry.Type||now.Root!=entry.Root)return false;
            Next("unitedStartupRelations");
            var scoped=new Dictionary<Guid,HashSet<Guid>>();
            var memberships=new Dictionary<Guid,(Guid Id,string Name)[]>();
            var oldBadges=new Dictionary<Guid,(int Count,string Name)>();
            var jfUser=_users.GetUserById(scope.Profile);if(jfUser is null)return false;
            // Direct authenticated library membership was already an accepted alternative
            // to physical membership in 274. Batch it for large libraries first; only
            // a positive matching ID/type/root can replace a physical lookup. No
            // negative result grants access, and all unproven edges take the old path.
            var direct=new Dictionary<Guid,HashSet<Guid>>();
            var groups=new Dictionary<Guid,HashSet<Guid>>();
            var viewIds=new HashSet<Guid>();foreach(var view in views){if(!Guid.TryParse(view.id,out var viewId))return false;viewIds.Add(viewId);}
            foreach(var (id,row) in rows)foreach(var library in Strings(Get(row,"library_ids")))
            {
                if(!Guid.TryParse(library,out var lib))return false;
                if(viewIds.Contains(lib)){if(!groups.TryGetValue(lib,out var group))groups[lib]=group=new();group.Add(id);}
            }
            var directStarted=System.Diagnostics.Stopwatch.GetTimestamp();
            foreach(var (lib,ids) in groups.Where(x=>x.Value.Count>=128))
            {
                cancel.ThrowIfCancellationRequested();
                // The hint may fail for a virtual or nested library; use the existing
                // per-row physical/scoped verification in that case.
                Dictionary<Guid,UnitedStartupItem>? found;
                try{found=await ReadUnitedStartupIdsAsync(origin,auth,uid,ids,cancel,parent:lib,allowMissing:true).ConfigureAwait(false);}
                catch(HttpRequestException){found=null;}
                if(found is null)continue;
                direct[lib]=found.Where(x=>live.TryGetValue(x.Key,out var row)&&row==x.Value).Select(x=>x.Key).ToHashSet();
            }
            observe?.Invoke("unitedStartupDirectScope",System.Diagnostics.Stopwatch.GetElapsedTime(directStarted).TotalMilliseconds);
            double localMs=0,physicalMs=0,collectionMs=0;int localCalls=0,physicalCalls=0,collectionCalls=0,directEdges=0,localSkipped=0;
            long Tick()=>System.Diagnostics.Stopwatch.GetTimestamp();
            double Elapsed(long start)=>System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            try
            {
            foreach(var (id,row) in rows)
            {
                cancel.ThrowIfCancellationRequested();var now=live[id];var type=Text(Get(row,"type"));var native=Text(Get(row,"nativeType"));
                if(native!=now.Type)return false;
                var libraryIds=Strings(Get(row,"library_ids"));
                // The live authenticated ID and a positive direct-view check already
                // prove existence/type/scope. A local object is needed only for a
                // folder surrogate, a missing edge or a row without library edges.
                // Never reuse a negative or unverified group result as evidence.
                var needsLocal=native=="Folder"||libraryIds.Count==0||libraryIds.Any(library=>
                    !Guid.TryParse(library,out var lib)||!direct.TryGetValue(lib,out var verified)||!verified.Contains(id));
                BaseItem? local=null;
                if(needsLocal)
                {
                    var localStarted=Tick();local=_library.GetItemById(id);localMs+=Elapsed(localStarted);localCalls++;
                    if(local is null)return false;
                }
                else localSkipped++;
                if(native=="Folder"?AnimeFolderMediaType(local!.Path)!=type:native!=type)return false;
                if(type=="Season"&&(!Guid.TryParse(Text(Get(row,"parent_series_id")),out var parent)||now.Root!=parent))return false;
                HashSet<Guid>? physical=null;
                foreach(var library in libraryIds)
                {
                    if(!Guid.TryParse(library,out var lib))return false;
                    if(direct.TryGetValue(lib,out var verified)&&verified.Contains(id)){directEdges++;continue;}
                    if(local is null)return false;
                    if(physical is null){var at=Tick();physical=_library.GetCollectionFolders(local).Select(f=>f.Id).ToHashSet();physicalMs+=Elapsed(at);physicalCalls++;}
                    if(!physical.Contains(lib)){if(!scoped.TryGetValue(lib,out var group))scoped[lib]=group=new();group.Add(id);}
                }
                var localWatch=Get(row,"localWatch");var next=Text(Get(localWatch,"nextItem"));
                if(next.Length!=0&&(!Guid.TryParse(next,out var nextId)||!live.TryGetValue(nextId,out var n)||n.Root!=now.Root))return false;
                var cards=new List<JsonElement>();var card=Get(row,"card");if(card.ValueKind==JsonValueKind.Object)cards.Add(card);
                var variants=Get(row,"cardVariants");if(variants.ValueKind==JsonValueKind.Object)cards.AddRange(variants.EnumerateObject().Select(x=>x.Value));
                foreach(var c in cards)
                {
                    // This path is restricted to unrestricted policies above. Episode/season
                    // counts are source freshness, not access evidence for this path.
                    // Collection badges still require the authenticated count check below.
                    var badge=PositiveInt(Get(c,"memberCollectionCount"));var name=Text(Get(c,"memberCollectionName"));
                    if(badge.HasValue){if(name.Length==0||oldBadges.TryGetValue(id,out var prior)&&prior!=(badge.Value,name))return false;oldBadges[id]=(badge.Value,name);}
                    else if(name.Length!=0)return false;
                }
                var collections=Strings(Get(row,"collection_ids"));
                if(collections.Count>0||oldBadges.ContainsKey(id))
                {
                    var at=Tick();var actual=_collections.GetCollectionsContainingItem(jfUser,id).Select(x=>(x.Id,x.Name)).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id).ToArray();collectionMs+=Elapsed(at);collectionCalls++;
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
            }
            finally
            {
                observe?.Invoke("unitedStartupLocalLookup",localMs);observe?.Invoke("unitedStartupPhysicalLookup",physicalMs);observe?.Invoke("unitedStartupCollectionLookup",collectionMs);
                if(diagnostic is long gen)
                    MisioFlixDiagnostics.CountWork(gen,("unitedStartupLocalCalls",localCalls),("unitedStartupLocalSkipped",localSkipped),("unitedStartupPhysicalCalls",physicalCalls),("unitedStartupCollectionCalls",collectionCalls),("unitedStartupDirectEdges",directEdges),("unitedStartupRows",rows.Count),("unitedStartupReferencesCount",references.Count));
            }
            Next("unitedStartupScopedIds");
            foreach(var (lib,ids) in scoped)
            {
                if(!views.Any(x=>x.id==lib.ToString("N")))return false;
                var allowed=await ReadUnitedStartupIdsAsync(origin,auth,uid,ids,cancel,parent:lib).ConfigureAwait(false);if(allowed is null)return false;
            }
            Next("unitedStartupBadges");
            if(oldBadges.Count>0)
            {
                var badges=await ReadCollectionMembershipAsync(origin,auth,uid,oldBadges.Keys,cancel,memberships).ConfigureAwait(false);
                if(oldBadges.Any(x=>!badges.TryGetValue(x.Key,out var value)||value.Name!=x.Value.Name||value.Count<=0))return false;
            }
            Next("unitedStartupFinalPolicy");
            var finalPolicy=await UnitedStartupPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false);
            return finalPolicy==policy&&_mal.LinkedMalAccountId(uid)==linked&&UnitedSourceClock.Current(scope.Profile)==clock&&UnitedSourceClock.Ticket(scope.Profile)==ticket&&
                caller.Headers.Authorization.ToString()==auth&&Plugin.Instance?.Configuration.Enabled==true;
        }
        catch(Exception ex) when(ex is HttpRequestException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or IOException)
        {return false;}
        finally{observe?.Invoke(phase,System.Diagnostics.Stopwatch.GetElapsedTime(phaseStarted).TotalMilliseconds);}
    }
}
