using System.Text.Json;
#if UNITED_ENGINE_DEVELOPMENT
using Jellyfin.Data;
#endif
using MediaBrowser.Controller.Entities;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities.TV;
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
    private async Task<Dictionary<Guid,UnitedStartupItem>?> ReadUnitedStartupIdsAsync(Uri origin,string auth,string uid,IEnumerable<Guid> ids,CancellationToken cancel,Guid? parent=null,bool allowMissing=false,bool recursiveParent=false)
    {
        var requested=ids.Distinct().ToArray();if(requested.Length>UnitedCatalogStore.MaxRows)return null;
        var allowed=new Dictionary<Guid,UnitedStartupItem>();
        // 192 GUIDs (about 6.8 KiB escaped) fit the standard 8 KiB loopback request line.
        // Keep the existing concurrency limit; fewer queries and no unused count projection.
        async Task<Dictionary<Guid,UnitedStartupItem>?> ReadBatch(Guid[] batch)
        {
            var path=$"Items?UserId={Uri.EscapeDataString(uid)}&Ids={Uri.EscapeDataString(string.Join(',',batch.Select(x=>x.ToString("N"))))}"+
                (parent.HasValue?$"&ParentId={parent.Value:N}&Recursive={(recursiveParent?"true":"false")}":"&Recursive=true")+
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
#if UNITED_ENGINE_DEVELOPMENT
    // Local inventory is only a comparison set, NOT an authorization grant.
    // Every child must also be present in authenticated, recursively scoped
    // Jellyfin results. No full-library reads or global catalog rebuild.
    private async Task<bool> VerifyRestrictedUnitedFamiliesAsync(Uri origin,string auth,string uid,
        IReadOnlyDictionary<Guid,JsonElement> rows,IReadOnlySet<string> allowedFolders,CancellationToken cancel)
    {
        const int cap=global::MisioFlix.United.Development.StartupAccessInput.RestrictedFamilyMemberLimit;
        var allChildren=new HashSet<Guid>();
        var counts=new Dictionary<Guid,(int Seasons,int Episodes)>();
        var childGroups=new Dictionary<Guid,HashSet<Guid>>();
        foreach(var (root,row) in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(Text(Get(row,"type"))!="Series")continue;
            var children=_library.GetItemList(new InternalItemsQuery{ParentId=root,Recursive=true,
                IncludeItemTypes=new[]{BaseItemKind.Season,BaseItemKind.Episode},Limit=cap+1,EnableTotalRecordCount=false}).ToArray();
            if(children.Length>cap||allChildren.Count+children.Length>cap||
                !global::MisioFlix.United.Development.StartupAccessInput.SameFamilyMembers(children.Select(x=>x.Id),children.Select(x=>x.Id)))return false;
            var seasons=children.OfType<Season>().ToDictionary(x=>x.Id);
            var episodes=children.OfType<Episode>().ToArray();
            if(seasons.Count+episodes.Length!=children.Length||seasons.Values.Any(s=>s.SeriesId!=root)||
                episodes.Any(e=>e.SeriesId!=root||!seasons.ContainsKey(e.SeasonId)))return false;
            // Inventory query uses the exact family, but require every child
            // to be independently accessible in a granted physical library.
            foreach(var child in children)
            {
                if(!allChildren.Add(child.Id))return false;
                var libs=_library.GetCollectionFolders(child).Select(f=>f.Id).Distinct().ToArray();
                if(libs.Length==0||libs.Any(l=>!allowedFolders.Contains(l.ToString("N"))))return false;
                foreach(var lib in libs)
                {
                    if(!childGroups.TryGetValue(lib,out var group))childGroups[lib]=group=new();
                    group.Add(child.Id);
                }
            }
            counts[root]=(seasons.Count,episodes.Length);
            foreach(var season in seasons.Keys)counts[season]=(0,episodes.Count(e=>e.SeasonId==season));
            // Check the whole family in the user's native parent scope.
            var path=$"Items?UserId={Uri.EscapeDataString(uid)}&ParentId={root:N}&Recursive=true"+
                "&IncludeItemTypes=Season,Episode&CollapseBoxSetItems=false&Fields=ParentId&EnableUserData=false&EnableImages=false"+
                $"&EnableTotalRecordCount=true&Limit={cap+1}";
            using var doc=await GetJsonAsync(origin,path,auth,cancel).ConfigureAwait(false);
            var items=Get(doc.RootElement,"Items");var total=Get(doc.RootElement,"TotalRecordCount");
            if(items.ValueKind!=JsonValueKind.Array||items.GetArrayLength()>cap||
                total.ValueKind!=JsonValueKind.Number||!total.TryGetInt32(out int size)||size!=children.Length)return false;
            var ids=new List<Guid>();
            foreach(var item in items.EnumerateArray())
            {
                if(!Guid.TryParse(Text(Get(item,"Id")),out var id))return false;
                var type=Text(Get(item,"Type"));
                if(type=="Season"?!seasons.ContainsKey(id):type!="Episode"||!episodes.Any(e=>e.Id==id))return false;
                ids.Add(id);
            }
            if(!global::MisioFlix.United.Development.StartupAccessInput.SameFamilyMembers(children.Select(x=>x.Id),ids))return false;
        }
        foreach(var (lib,ids) in childGroups)
        {
            var found=await ReadUnitedStartupIdsAsync(origin,auth,uid,ids,cancel,parent:lib,recursiveParent:true).ConfigureAwait(false);
            if(found is null||!global::MisioFlix.United.Development.StartupAccessInput.SameFamilyMembers(ids,found.Keys))return false;
        }
        foreach(var (id,row) in rows)
        {
            cancel.ThrowIfCancellationRequested();
            var type=Text(Get(row,"type"));int seasons=0,episodes=0,members=0;
            if(type is "Series" or "Season")
            {
                if(!counts.TryGetValue(id,out var count))return false;
                (seasons,episodes)=count;
            }
            if(type=="BoxSet")
            {
                var memberIds=Strings(Get(row,"member_ids")).Select(Guid.Parse).ToArray();
                members=memberIds.Length;
                // Counts alone cannot prove membership. Compare the entire
                // native child set, including the empty-collection case.
                var path=$"Items?UserId={Uri.EscapeDataString(uid)}&ParentId={id:N}&Recursive=false&CollapseBoxSetItems=false"+
                    $"&EnableUserData=false&EnableImages=false&EnableTotalRecordCount=true&Limit={cap+1}";
                using var doc=await GetJsonAsync(origin,path,auth,cancel).ConfigureAwait(false);
                var items=Get(doc.RootElement,"Items");var total=Get(doc.RootElement,"TotalRecordCount");
                if(items.ValueKind!=JsonValueKind.Array||items.GetArrayLength()>cap||
                    total.ValueKind!=JsonValueKind.Number||!total.TryGetInt32(out int count)||count!=members)return false;
                var found=new List<Guid>();
                foreach(var item in items.EnumerateArray())
                {
                    if(!Guid.TryParse(Text(Get(item,"Id")),out var member)||!rows.TryGetValue(member,out var saved)||
                        Text(Get(item,"Type"))!=Text(Get(saved,"nativeType")))return false;
                    found.Add(member);
                }
                if(!global::MisioFlix.United.Development.StartupAccessInput.SameFamilyMembers(memberIds,found))return false;
            }
            if(!global::MisioFlix.United.Development.StartupAccessInput.RestrictedCounts(row,seasons,episodes,members))return false;
        }
        return true;
    }
#endif
    private async Task<bool> VerifyUnitedStartupAccessAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedPatchBaseline baseline,string? evidenceJson,CancellationToken cancel,Action<string,double>? observe=null,JsonElement? authenticatedUser=null,long? diagnostic=null,bool allowUnrestrictedEngineUser=false,bool verifyEngineRelations=false,bool allowRestrictedEngineMovies=false,bool allowRestrictedEngineFamily=false,bool allowContentRestrictedEngineMovies=false,bool allowRestrictedEngineMetadata=false,Guid? requiredShelf=null,IReadOnlyCollection<Guid>? requiredShelfIds=null,Func<Task<bool>>? beforeFinalPolicy=null)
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
            // The engine-only opt-in is a separate live access decision, never
            // a claim that the saved policy or source freshness was proven.
            // Legacy callers retain the original policy-evidence requirement.
            bool engineUser=false,engineRestricted=false,engineFamily=false,engineContent=false,engineMetadata=false;
#if UNITED_ENGINE_DEVELOPMENT
            engineUser=allowUnrestrictedEngineUser&&authenticatedUser is { } currentUser&&
                global::MisioFlix.United.Development.StartupAccessInput.EligibleUnrestrictedUser(currentUser,scope.Profile);
            engineRestricted=(allowRestrictedEngineMovies||allowRestrictedEngineFamily)&&authenticatedUser is { } restrictedUser&&
                global::MisioFlix.United.Development.StartupAccessInput.RestrictedFolders(restrictedUser,scope.Profile) is not null;
            engineFamily=engineRestricted&&allowRestrictedEngineFamily&&!allowRestrictedEngineMovies;
            engineContent=allowContentRestrictedEngineMovies&&!allowRestrictedEngineMovies&&!allowRestrictedEngineFamily&&
                authenticatedUser is { } contentUser&&
                global::MisioFlix.United.Development.StartupAccessInput.RestrictedContentPolicy(contentUser,scope.Profile) is not null;
            engineMetadata=allowRestrictedEngineMetadata&&baseline.Entries.Count==0&&authenticatedUser is { } metadataUser&&
                (global::MisioFlix.United.Development.StartupAccessInput.RestrictedFolders(metadataUser,scope.Profile) is not null||
                 global::MisioFlix.United.Development.StartupAccessInput.RestrictedContentPolicy(metadataUser,scope.Profile) is not null);
            engineRestricted|=engineContent||engineMetadata;
            if((engineUser||engineRestricted)&&!UnitedEngineScheduleCurrent(scope.Profile))return false;
#endif
            if(!engineRestricted&&(!policy.Value.Unrestricted||(oldPolicy!=policy.Value.Hash&&!policy.Value.Administrator&&!engineUser)))return false;
            if(allowUnrestrictedEngineUser&&!engineUser||allowRestrictedEngineMovies&&!engineRestricted||allowRestrictedEngineFamily&&!engineFamily||
                allowContentRestrictedEngineMovies&&!engineContent||allowRestrictedEngineMetadata&&!engineMetadata||verifyEngineRelations&&!engineUser&&!engineRestricted)return false;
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
#if UNITED_ENGINE_DEVELOPMENT
            if(engineRestricted)
            {
                // Defense in depth: no alternate caller can pass a full header
                // or complex aggregate through the limited restricted path.
                var contentPolicy=global::MisioFlix.United.Development.StartupAccessInput.RestrictedContentPolicy(authenticatedUser!.Value,scope.Profile);
                var allowed=engineContent||engineMetadata&&contentPolicy is not null?
                    contentPolicy?.GrantedFolders(views.Select(v=>v.id)):
                    global::MisioFlix.United.Development.StartupAccessInput.RestrictedFolders(authenticatedUser!.Value,scope.Profile);
                var bounded=baseline.Entries.Select(x=>new global::MisioFlix.United.Development.ReadProjectionRow(Guid.Parse(x.Key),x.Value.Json)).ToArray();
                if(allowed is null)return false;
                if(engineMetadata)
                {
                    if(bounded.Length!=0||views.Any(v=>!allowed.Contains(v.id)))return false;
                }
                else if(engineFamily)
                {
                    if(!global::MisioFlix.United.Development.StartupAccessInput.RestrictedFamilyRows(bounded,bounded,allowed,null)||
                        global::MisioFlix.United.Development.StartupAccessInput.PageVerificationHeader(
                            new global::MisioFlix.United.Development.Scope(scope.Server,scope.Profile),linked,baseline.HeaderJson,bounded,null,bounded) is null)return false;
                 }
                else if(engineContent)
                {
                    if(!global::MisioFlix.United.Development.StartupAccessInput.ContentRestrictedMovieRows(bounded,bounded,allowed,null,false)||
                        global::MisioFlix.United.Development.StartupAccessInput.PageVerificationHeader(
                            new global::MisioFlix.United.Development.Scope(scope.Server,scope.Profile),linked,baseline.HeaderJson,bounded,null,bounded) is null)return false;
                }
                else if(!global::MisioFlix.United.Development.StartupAccessInput.RestrictedMovieRows(bounded,bounded,allowed,null))return false;
            }
#endif
            var resume=Get(header,"resume");var resumeRows=new List<(Guid Id,Guid Root,string Type)>();
            foreach(var key in new[]{"items","hidden"})
            {
                var items=Get(resume,key);if(items.ValueKind!=JsonValueKind.Array||engineRestricted&&items.GetArrayLength()!=0)return false;
                foreach(var item in items.EnumerateArray())
                {
                    if(!Guid.TryParse(Text(Get(item,"id")),out var id)||!Guid.TryParse(Text(Get(item,"catalog_id")),out var root)||!rows.ContainsKey(root))return false;
                    var type=Text(Get(item,"resume_type"));if(type is not ("Episode" or "Movie"))return false;
                    references.Add(id);resumeRows.Add((id,root,type));
                }
            }
            var pending=Get(Get(header,"pendingMal"),"items");if(pending.ValueKind!=JsonValueKind.Array||engineRestricted&&pending.GetArrayLength()!=0)return false;
            foreach(var entry in pending.EnumerateArray())
                if(!Guid.TryParse(Text(Get(entry,"id")),out var id)||!rows.ContainsKey(id)||!Guid.TryParse(Text(Get(entry,"scopeId")),out var target)||!rows.ContainsKey(target))return false;
            Next("unitedStartupIds");
            // A native direct-library Items response proves the same ID/type/root
            // as the unscoped query, plus the required shelf edge. Reuse that
            // positive result; query only the remaining dependency IDs globally.
            // Restricted and legacy callers retain their existing checks.
            var direct=new Dictionary<Guid,HashSet<Guid>>();
            var live=new Dictionary<Guid,UnitedStartupItem>();
            if(requiredShelf is Guid requestedLibrary)
            {
                if(!engineUser||requiredShelfIds is null||requiredShelfIds.Count==0||
                    !views.Any(v=>v.id==requestedLibrary.ToString("N"))||
                    requiredShelfIds.Any(id=>!rows.TryGetValue(id,out var row)||!Strings(Get(row,"shelf_ids")).Contains(requestedLibrary.ToString("N"))))return false;
                var found=await ReadUnitedStartupIdsAsync(origin,auth,uid,requiredShelfIds,cancel,parent:requestedLibrary).ConfigureAwait(false);
                if(found is null)return false;
                direct.Add(requestedLibrary,found.Keys.ToHashSet());
                foreach(var (id,item) in found)live.Add(id,item);
            }
            else if(requiredShelfIds is not null)return false;
            var remaining=await ReadUnitedStartupIdsAsync(origin,auth,uid,references.Where(id=>!live.ContainsKey(id)),cancel).ConfigureAwait(false);
            if(remaining is null)return false;
            foreach(var (id,item) in remaining)live.Add(id,item);
#if UNITED_ENGINE_DEVELOPMENT
            if(engineFamily)
            {
                // Check identities first, then inspect the local family inventory.
                if(rows.Any(x=>Text(Get(x.Value,"nativeType"))!=live[x.Key].Type))return false;
                var allowed=global::MisioFlix.United.Development.StartupAccessInput.RestrictedFolders(authenticatedUser!.Value,scope.Profile);
                if(allowed is null||!await VerifyRestrictedUnitedFamiliesAsync(origin,auth,uid,rows,allowed,cancel).ConfigureAwait(false))return false;
            }
#endif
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
            var groups=new Dictionary<Guid,HashSet<Guid>>();
            var viewIds=new HashSet<Guid>();foreach(var view in views){if(!Guid.TryParse(view.id,out var viewId))return false;viewIds.Add(viewId);}
            foreach(var (id,row) in rows)foreach(var library in Strings(Get(row,"library_ids")))
            {
                if(!Guid.TryParse(library,out var lib))return false;
                if(viewIds.Contains(lib)){if(!groups.TryGetValue(lib,out var group))groups[lib]=group=new();group.Add(id);}
            }
            var directStarted=System.Diagnostics.Stopwatch.GetTimestamp();
            foreach(var (lib,ids) in groups.Where(x=>engineRestricted||x.Value.Count>=128))
            {
                cancel.ThrowIfCancellationRequested();
                // The hint may fail for a virtual or nested library; use the existing
                // per-row physical/scoped verification in that case.
                Dictionary<Guid,UnitedStartupItem>? found;
                var unverified=ids.Where(id=>!direct.TryGetValue(lib,out var prior)||!prior.Contains(id));
                try{found=await ReadUnitedStartupIdsAsync(origin,auth,uid,unverified,cancel,parent:lib,allowMissing:!engineRestricted,recursiveParent:engineFamily).ConfigureAwait(false);}
                catch(HttpRequestException){found=null;}
                if(found is null){if(engineRestricted)return false;continue;}
                if(!direct.TryGetValue(lib,out var verified))direct[lib]=verified=new();
                verified.UnionWith(found.Where(x=>live.TryGetValue(x.Key,out var row)&&row==x.Value).Select(x=>x.Key));
                if(engineRestricted&&!verified.SetEquals(ids))return false;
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
                // For restricted users a physical/global lookup is never
                // evidence of an allowed library edge. No fallback here.
                if(engineRestricted&&(needsLocal||!engineFamily&&(type!="Movie"||native!="Movie")))return false;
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
                if(next.Length!=0)
                {
                    if(!Guid.TryParse(next,out var nextId)||!live.TryGetValue(nextId,out var n)||n.Root!=now.Root)return false;
                    if(verifyEngineRelations&&(type=="Movie"?nextId!=id:
                        n.Type!="Episode"||type=="Season"&&(_library.GetItemById(nextId) is not MediaBrowser.Controller.Entities.TV.Episode ep||ep.SeasonId!=id)))return false;
                }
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
            if(engineFamily)
            {
                // A recursive membership proof cannot prove a direct shelf.
                var shelves=new Dictionary<Guid,HashSet<Guid>>();
                foreach(var (id,row) in rows)foreach(var shelf in Strings(Get(row,"shelf_ids")))
                {
                    if(!Guid.TryParse(shelf,out var lib)||!viewIds.Contains(lib))return false;
                    if(!shelves.TryGetValue(lib,out var group))shelves[lib]=group=new();
                    group.Add(id);
                }
                foreach(var (lib,ids) in shelves)
                {
                    var scopedShelf=await ReadUnitedStartupIdsAsync(origin,auth,uid,ids,cancel,parent:lib).ConfigureAwait(false);
                    if(scopedShelf is null||scopedShelf.Any(x=>!live.TryGetValue(x.Key,out var item)||item!=x.Value))return false;
                }
            }
            Next("unitedStartupBadges");
            if(oldBadges.Count>0)
            {
                var badges=await ReadCollectionMembershipAsync(origin,auth,uid,oldBadges.Keys,cancel,memberships).ConfigureAwait(false);
                if(oldBadges.Any(x=>!badges.TryGetValue(x.Key,out var value)||value.Name!=x.Value.Name||value.Count<=0||verifyEngineRelations&&value.Count!=x.Value.Count))return false;
            }
            if(verifyEngineRelations)
            {
                // Stored native collection count is a separate field from the
                // projected member list. Verify positive counts live; do not
                // assume that the catalog contains all native child types.
                foreach(var (id,row) in rows)
                {
                    if(Text(Get(row,"type"))!="BoxSet")continue;
                    var count=PositiveInt(Get(Get(row,"card"),"collectionCount"));
                    if(count.HasValue&&await ReadCollectionCountAsync(origin,auth,uid,id,cancel).ConfigureAwait(false)!=count.Value)return false;
                }
            }
            if(engineRestricted)
            {
                // A library permission change must invalidate the bounded read
                // even if the cached revision itself did not change.
                var finalViews=await GetHomeLibrariesAsync(origin,auth,uid,cancel).ConfigureAwait(false);
                var finalSorted=finalViews.OrderBy(x=>x.id).ToArray();
                if(!sortedLive.SequenceEqual(finalSorted))return false;
            }
#if UNITED_ENGINE_DEVELOPMENT
            if(engineContent)
            {
                // Independent native check AFTER positive authenticated ID and
                // scoped-library reads. Do not reproduce Jellyfin rating/tag logic.
                var rules=global::MisioFlix.United.Development.StartupAccessInput.RestrictedContentPolicy(authenticatedUser!.Value,scope.Profile);
                var grants=rules?.GrantedFolders(views.Select(v=>v.id));
                var nativeContentUser=_users.GetUserById(scope.Profile);
                if(rules is null||grants is null||nativeContentUser is null||!nativeContentUser.IsParentalScheduleAllowed())return false;
                foreach(var (id,row) in rows)
                {
                    cancel.ThrowIfCancellationRequested();
                    if(_library.GetItemById(id) is not MediaBrowser.Controller.Entities.Movies.Movie movie||
                        !movie.IsVisible(nativeContentUser))return false;
                    // Physical inventory can only DENY, never grant access.
                    var physical=_library.GetCollectionFolders(movie).Select(f=>f.Id.ToString("N")).Distinct().ToArray();
                    var saved=Strings(Get(row,"library_ids")).ToHashSet(StringComparer.Ordinal);
                    if(physical.Length==0||physical.Any(p=>!grants.Contains(p))||!saved.SetEquals(physical))return false;
                    // Additional exclusions can identify a nested folder, not
                    // just a top-level user view. Walk only this movie's chain.
                    var seen=new HashSet<Guid>();
                    for(BaseItem? item=movie;item is not null;item=item.GetParent())
                    {
                        if(seen.Count>=64||!seen.Add(item.Id)||rules.Excluded.Contains(item.Id.ToString("N")))return false;
                    }
                }
            }
#endif
            // Finish all header and caller-specific checks BEFORE the one
            // final native policy query. No second Users/Me is needed outside.
            if(beforeFinalPolicy is not null&&!await beforeFinalPolicy().ConfigureAwait(false))return false;
            Next("unitedStartupFinalPolicy");
            var finalPolicy=await UnitedStartupPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false);
#if UNITED_ENGINE_DEVELOPMENT
            if((engineUser||engineRestricted)&&!UnitedEngineScheduleCurrent(scope.Profile))return false;
#endif
            return finalPolicy==policy&&_mal.LinkedMalAccountId(uid)==linked&&UnitedSourceClock.Current(scope.Profile)==clock&&UnitedSourceClock.Ticket(scope.Profile)==ticket&&
                caller.Headers.Authorization.ToString()==auth&&Plugin.Instance?.Configuration.Enabled==true;
        }
        catch(Exception ex) when(ex is HttpRequestException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or IOException)
        {return false;}
        finally{observe?.Invoke(phase,System.Diagnostics.Stopwatch.GetElapsedTime(phaseStarted).TotalMilliseconds);}
    }
}
