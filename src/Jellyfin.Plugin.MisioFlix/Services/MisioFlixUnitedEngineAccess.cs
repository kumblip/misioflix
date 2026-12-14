#if UNITED_ENGINE_DEVELOPMENT
using System.Text.Json;
using Jellyfin.Data;
using Microsoft.AspNetCore.Http;
using MisioFlix.United.Development;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Native server-local schedule, re-evaluated at the read guard including
    // after asynchronous authorization. No client time or cached decision.
    private bool UnitedEngineScheduleCurrent(Guid profile)
        =>_users.GetUserById(profile) is { } user&&user.IsParentalScheduleAllowed();

    // Opt-in compile only on the test branch. No route, no production switch,
    // no initialization or writes to the existing store. The host must keep
    // the old authorized route for null and guard actual HTTP publication.
    internal async Task<ProjectionStartup?> ReadUnitedEngineStartupAsync(HttpRequest caller,
        string? revision,CancellationToken cancel,Action<Func<bool>>? captureGuard=null)
    {
        try
        {
            JsonElement me=default;
            var (origin,auth,uid)=await AuthenticatedUserAsync(caller,cancel,user=>me=user.Clone()).ConfigureAwait(false);
            if(!Guid.TryParse(uid,out var profile)||profile==Guid.Empty)return null;
            var policy=UnitedStartupPolicy(me,profile);if(policy is null)return null;
            var restricted=StartupAccessInput.RestrictedFolders(me,profile);
            var content=StartupAccessInput.RestrictedContentPolicy(me,profile);
            if(content is not null)
            {
                var views=await GetHomeLibrariesAsync(origin,auth,uid,cancel).ConfigureAwait(false);
                restricted=content.GrantedFolders(views.Select(v=>v.id));
                if(restricted is null)return null;
            }
            else if(policy.Value.Unrestricted)
            {
                if(!StartupAccessInput.EligibleUnrestrictedUser(me,profile))return null;
            }
            else if(restricted is null)return null;
            using var info=await GetJsonAsync(origin,"System/Info/Public",auth,cancel).ConfigureAwait(false);
            if(!Guid.TryParse(Text(Get(info.RootElement,"Id")),out var server)||server==Guid.Empty)return null;
            var scope=new UnitedCatalogScope(server,profile);
            var clock=UnitedSourceClock.Current(profile);var ticket=UnitedSourceClock.Ticket(profile);
            var account=_mal.LinkedMalAccountId(uid);
            var loopback=Plugin.Instance?.Configuration.JellyfinLoopbackUrl;
            bool Current()=>MisioFlixUnitedChanges.ExperimentalIngressActive&&clock.Active&&UnitedEngineScheduleCurrent(profile)&&Plugin.Instance?.Configuration.Enabled==true&&
                Plugin.Instance?.Configuration.JellyfinLoopbackUrl==loopback&&
                caller.Headers.Authorization.ToString()==auth&&
                UnitedSourceClock.Current(profile)==clock&&UnitedSourceClock.Ticket(profile)==ticket&&
                _mal.LinkedMalAccountId(uid)==account;
            if(!Current())return null;
            var store=new EngineStore(Path.Combine(Path.GetDirectoryName(_homePreferencesPath)!,
                "united-database-v1",UnitedCatalogStore.DatabaseName));
            async Task<bool> Verify(ProjectionStartup candidate,CancellationToken ct)
            {
                if(!Current()||candidate.Scope!=new Scope(server,profile)||candidate.MalAccount!=account)return false;
                var header=candidate.PreviewOnly?
                    (restricted is null&&candidate.ResumeDeferred?StartupAccessInput.PageVerificationHeader(candidate.Scope,candidate.MalAccount,candidate.MetadataJson,[],null,[]):null):
                    restricted is null?StartupAccessInput.VerificationHeader(candidate):StartupAccessInput.RestrictedStartupHeader(candidate,restricted);
                if(header is null||!StartupAccessInput.VisibleLibraryReferences(candidate))return false;
                using var metadata=JsonDocument.Parse(candidate.MetadataJson);
                async Task<bool> HeaderCurrent()
                {
                    if(!Current()||!JsonElement.DeepEquals(Get(metadata.RootElement,"carouselRules"),ReadUnitedCarouselRules(profile)))return false;
                    var connection=await _mal.ReadLocalConnectionAsync(uid,ct).ConfigureAwait(false);
                    var live=JsonSerializer.SerializeToElement(new{connected=connection.Connected,username=connection.Username,malUserId=connection.MalUserId});
                    return Current()&&JsonElement.DeepEquals(Get(metadata.RootElement,"malConnection"),live);
                }
                if(!await HeaderCurrent().ConfigureAwait(false))return false;
                var rows=candidate.ResumeRows.ToDictionary(row=>row.Id.ToString("N"),
                    row=>new UnitedCatalogEntry(row.Id.ToString("N"),UnitedDigest(row.Json),row.Json),StringComparer.Ordinal);
                // Reuse the production live ID, type, episode/root, library,
                // collection and final Users/Me verifier. Explicit experimental
                // live-only mode, not fabricated historical policy evidence.
                // Restricted profiles must still use the fully verified route.
                if(!await VerifyUnitedStartupAccessAsync(caller,origin,auth,uid,scope,
                    new UnitedPatchBaseline(rows,header),null,ct,authenticatedUser:me,allowUnrestrictedEngineUser:restricted is null,
                    verifyEngineRelations:true,allowRestrictedEngineMetadata:restricted is not null).ConfigureAwait(false))return false;
                if(!await HeaderCurrent().ConfigureAwait(false))return false;
                // Final live policy, including playback rights, after every
                // async dependency and before returning to the read stamp CAS.
                var last=await UnitedStartupPolicyAsync(origin,auth,profile,ct).ConfigureAwait(false);
                return last==policy&&Current();
            }
            var result=await store.ReadAuthorizedStartupAsync(new StartupAuthorization(new Scope(server,profile),Verify,Current,MetadataOnly:restricted is not null,AllowStagedPreview:restricted is null),
                revision,()=>DateTimeOffset.UtcNow,cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if(result is null||!Current())return null;
            captureGuard?.Invoke(Current);return result;
        }
        catch(Exception ex) when(ex is HttpRequestException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or IOException)
        {cancel.ThrowIfCancellationRequested();return null;}
    }
    // Separate bounded reads; no route, no client-provided profile, no full
    // startup/resume read. Both share the same live policy and scope checks.
    internal Task<ProjectionSlice?> ReadUnitedEngineSliceAsync(HttpRequest caller,IReadOnlyList<Guid> ids,
        string? revision,CancellationToken cancel,Action<Func<bool>>? captureGuard=null,bool includeMalFrames=false)
        =>ReadUnitedEnginePageAsync<ProjectionSlice>(caller,revision,null,ids,0,0,cancel,captureGuard,false,false,null,null,includeMalFrames);

    internal Task<ProjectionViewPage?> ReadUnitedEngineViewAsync(HttpRequest caller,string key,int offset,int limit,
        string? revision,CancellationToken cancel,Action<Func<bool>>? captureGuard=null,bool wholeView=false,bool latestPreview=false,string? randomSeed=null,string? historyMode=null,bool includeMalFrames=false)
        =>ReadUnitedEnginePageAsync<ProjectionViewPage>(caller,revision,key,null,offset,limit,cancel,captureGuard,wholeView,latestPreview,randomSeed,historyMode,includeMalFrames);

    private async Task<T?> ReadUnitedEnginePageAsync<T>(HttpRequest caller,string? revision,string? key,
        IReadOnlyList<Guid>? ids,int offset,int limit,CancellationToken cancel,Action<Func<bool>>? captureGuard,bool wholeView,bool latestPreview,string? randomSeed,string? historyMode,bool includeMalFrames) where T:class
    {
        try
        {
            cancel.ThrowIfCancellationRequested();
            if(typeof(T)==typeof(ProjectionViewPage)&&string.IsNullOrEmpty(key))return null;
            JsonElement me=default;
            var (origin,auth,uid)=await AuthenticatedUserAsync(caller,cancel,user=>me=user.Clone()).ConfigureAwait(false);
            if(!Guid.TryParse(uid,out var profile)||profile==Guid.Empty)return null;
            var policy=UnitedStartupPolicy(me,profile);if(policy is null)return null;
            var restricted=StartupAccessInput.RestrictedFolders(me,profile);
            var content=StartupAccessInput.RestrictedContentPolicy(me,profile);
            if(content is not null)
            {
                if(!UnitedEngineScheduleCurrent(profile))return null;
                var views=await GetHomeLibrariesAsync(origin,auth,uid,cancel).ConfigureAwait(false);
                restricted=content.GrantedFolders(views.Select(v=>v.id));
                if(restricted is null)return null;
            }
            else if(policy.Value.Unrestricted)
            {
                if(!StartupAccessInput.EligibleUnrestrictedUser(me,profile))return null;
                restricted=null;
            }
            else if(restricted is null)return null;
            if((latestPreview||randomSeed is not null||historyMode is not null||includeMalFrames)&&restricted is not null)return null;
            using var info=await GetJsonAsync(origin,"System/Info/Public",auth,cancel).ConfigureAwait(false);
            if(!Guid.TryParse(Text(Get(info.RootElement,"Id")),out var server)||server==Guid.Empty)return null;
            var scope=new Scope(server,profile);var nativeScope=new UnitedCatalogScope(server,profile);
            var clock=UnitedSourceClock.Current(profile);var ticket=UnitedSourceClock.Ticket(profile);
            var account=_mal.LinkedMalAccountId(uid);var loopback=Plugin.Instance?.Configuration.JellyfinLoopbackUrl;
            bool Current()=>MisioFlixUnitedChanges.ExperimentalIngressActive&&clock.Active&&UnitedEngineScheduleCurrent(profile)&&Plugin.Instance?.Configuration.Enabled==true&&
                Plugin.Instance?.Configuration.JellyfinLoopbackUrl==loopback&&caller.Headers.Authorization.ToString()==auth&&
                UnitedSourceClock.Current(profile)==clock&&UnitedSourceClock.Ticket(profile)==ticket&&_mal.LinkedMalAccountId(uid)==account;
            if(!Current())return null;
            var store=new EngineStore(Path.Combine(Path.GetDirectoryName(_homePreferencesPath)!,
                "united-database-v1",UnitedCatalogStore.DatabaseName));
            bool restrictedFamily=false;
            Func<bool>? malGuard=null;
            bool PublishCurrent()=>Current()&&(!includeMalFrames||malGuard?.Invoke()==true)&&Current();
            bool VerifyMalFrames(IReadOnlyList<ReadProjectionRow> rows,IReadOnlyDictionary<int,string>? frames)
            {
                if(!includeMalFrames)return true;
                if(frames is null||!Current())return false;
                var ids=EngineStore.MalFrameIds(rows);
                if(ids is null||!ids.SetEquals(frames.Keys))return false;
                // The selected native root was already live-authorized.
                // Re-read the same independent NFO MAL binding as the
                // normal recommendation watch frame, not a localStorage ID.
                foreach(var row in rows)
                {
                    using var doc=JsonDocument.Parse(row.Json);var watch=Get(doc.RootElement,"watch");
                    if(Get(watch,"anime").ValueKind!=JsonValueKind.True||Text(Get(watch,"localState")) is "unwatched" or "started" or "watched")continue;
                    var type=Text(Get(doc.RootElement,"type"));var local=_library.GetItemById(row.Id);
                    if(local is null||type is not ("Movie" or "Series")||Plugin.Instance?.Configuration.WebMalEnabled==false||
                        AnimeSourceForItem(_library,local).Length==0||
                        !Get(watch,"malId").TryGetInt32(out var id)||ReadNfo(local.Path,type,copyGenres:false)?.MalId!=id)return false;
                }
                malGuard=_mal.VerifyUnitedMalFrames(uid,account,frames);
                return PublishCurrent();
            }
            async Task<bool> Verify(Scope actual,int linked,string? context,IReadOnlyList<ReadProjectionRow> rows,IReadOnlyList<ReadProjectionRow>? closure,string? viewKey,bool pending,CancellationToken ct,IReadOnlyList<ReadProjectionRow>? whole=null)
            {
                if(!Current()||actual!=scope||linked!=account)return false;
                if(closure is null)return false;
                bool restrictedView=restricted is not null&&viewKey is not null;
                string? header;
                if(restrictedView)
                {
                    header=StartupAccessInput.RestrictedViewHeader(actual,linked,context,viewKey!,whole,closure,restricted!,content is not null,pending);
                    restrictedFamily=content is null&&closure.Count!=0;
                }
                else
                {
                    if(content is not null&&!StartupAccessInput.ContentRestrictedMovieRows(rows,closure,restricted!,viewKey,pending))return false;
                    restrictedFamily=content is null&&restricted is not null&&!StartupAccessInput.RestrictedMovieRows(rows,closure,restricted,viewKey);
                    if(restrictedFamily&&(pending||!StartupAccessInput.RestrictedFamilyRows(rows,closure,restricted!,viewKey)))return false;
                    header=StartupAccessInput.PageVerificationHeader(actual,linked,context,rows,viewKey,closure);
                }
                if(header is null)return false;
                using var meta=JsonDocument.Parse(header);
                async Task<bool> HeaderCurrent()
                {
                    if(!Current()||!JsonElement.DeepEquals(Get(meta.RootElement,"carouselRules"),ReadUnitedCarouselRules(profile)))return false;
                    var connection=await _mal.ReadLocalConnectionAsync(uid,ct).ConfigureAwait(false);
                    var live=JsonSerializer.SerializeToElement(new{connected=connection.Connected,username=connection.Username,malUserId=connection.MalUserId});
                    return Current()&&JsonElement.DeepEquals(Get(meta.RootElement,"malConnection"),live);
                }
                if(!await HeaderCurrent().ConfigureAwait(false))return false;
                var entries=closure.ToDictionary(row=>row.Id.ToString("N"),row=>new UnitedCatalogEntry(row.Id.ToString("N"),UnitedDigest(row.Json),row.Json),StringComparer.Ordinal);
                if(!await VerifyUnitedStartupAccessAsync(caller,origin,auth,uid,nativeScope,new UnitedPatchBaseline(entries,header),
                    null,ct,authenticatedUser:me,allowUnrestrictedEngineUser:restricted is null,
                    verifyEngineRelations:true,allowRestrictedEngineMovies:restricted is not null&&!restrictedFamily&&content is null&&closure.Count!=0,
                    allowRestrictedEngineFamily:restrictedFamily,allowContentRestrictedEngineMovies:content is not null&&closure.Count!=0,
                    allowRestrictedEngineMetadata:restrictedView&&closure.Count==0).ConfigureAwait(false))return false;
                // The saved shelf is not itself proof of a current native
                // direct-child edge. Validate the requested library page live.
                var shelfRows=restrictedView?whole!:rows;
                if(viewKey is not null&&viewKey.StartsWith("library:",StringComparison.Ordinal)&&viewKey!="library:collections"&&shelfRows.Count!=0)
                {
                    var allowed=await ReadUnitedStartupIdsAsync(origin,auth,uid,shelfRows.Select(r=>r.Id),ct,parent:Guid.ParseExact(viewKey[8..],"N")).ConfigureAwait(false);
                    if(allowed is null)return false;
                }
                if(!await HeaderCurrent().ConfigureAwait(false))return false;
                var last=await UnitedStartupPolicyAsync(origin,auth,profile,ct).ConfigureAwait(false);
                return last==policy&&Current();
            }
            object? result;
            if(ids is not null)
                result=await store.ReadAuthorizedSliceAsync(new SliceAuthorization(scope,
                    async(p,ct)=>await Verify(p.Scope,p.MalAccount,p.AccessContext,p.Rows,p.AccessRows,null,p.ReconciliationPending,ct).ConfigureAwait(false)&&
                        VerifyMalFrames(p.Rows,p.MalFrames),Current,true,true,IncludeMalFrames:includeMalFrames),
                    ids,revision,()=>DateTimeOffset.UtcNow,cancel).ConfigureAwait(false);
            else if(key is not null)
                result=await store.ReadAuthorizedViewPageAsync(new ViewAuthorization(scope,
                    async(p,ct)=>await Verify(p.Scope,p.MalAccount,p.AccessContext,p.Rows,p.AccessRows,p.Key,p.ReconciliationPending,ct,p.AccessViewRows).ConfigureAwait(false)&&
                        VerifyMalFrames(p.Rows,p.MalFrames),Current,true,true,RequireWholeView:restricted is not null||wholeView,LatestPreview:latestPreview,RandomSeed:randomSeed,HistoryMode:historyMode,IncludeMalFrames:includeMalFrames,AllowStagedPreview:restricted is null),
                    key,offset,limit,revision,()=>DateTimeOffset.UtcNow,cancel).ConfigureAwait(false);
            else return null;
            cancel.ThrowIfCancellationRequested();
            if((restrictedFamily||content is not null)&&result is ProjectionSlice {ReconciliationPending:true})return null;
            if(restricted is not null&&result is ProjectionViewPage {ReconciliationPending:true})return null;
            if(result is not T typed||!PublishCurrent())return null;
            captureGuard?.Invoke(PublishCurrent);return typed;
        }
        catch(Exception ex) when(ex is HttpRequestException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or IOException)
        {cancel.ThrowIfCancellationRequested();return null;}
    }
}
#endif
