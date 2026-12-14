using System.Text.Json;
using System.Text.Json.Nodes;
using MediaBrowser.Controller.Entities;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Request-local only. Nothing here authorizes a later request or another user.
    public sealed class UnitedCapture
    {
        internal Guid Profile;
        internal (Uri origin,string auth,string userId)? Authenticated;
        internal HttpRequest? Caller;
        internal (Uri origin,string auth,string userId) Session(HttpRequest caller)
        {
            if(!ReferenceEquals(Caller,caller)||Authenticated is not { } session||caller.Headers.Authorization.ToString()!=session.auth)
                throw new UnauthorizedAccessException("United request scope changed");
            return session;
        }
        private bool _archiveRead;
        private MisioFlixMalArchiveService.ArchivedWatchStatuses? _archive;
        internal MisioFlixMalArchiveService.ArchivedWatchStatuses? Archive(MisioFlixMalArchiveService service,string userId)
        {
            if(Guid.Parse(userId)!=Profile)throw new UnauthorizedAccessException("United archive profile changed");
            if(!_archiveRead){_archive=service.ReadWatchStatuses(userId
#if UNITED_ENGINE_DEVELOPMENT
                ,observeUnitedSource:Input?.NativeObservation is not null
#endif
                );_archiveRead=true;}
            return _archive;
        }
        internal void UseArchive(MisioFlixMalArchiveService.ArchivedWatchStatuses? archive)
        { _archive=archive;_archiveRead=true; }
        internal UnitedInputPages? Input;
        internal readonly Dictionary<Guid,BaseItem[]> Seasons = new();
        private readonly Dictionary<Guid,MisioFlixWatchHistoryService.ViewingSummary?> summaries = new();
        private readonly Dictionary<(Guid Id,MisioFlixWatchHistoryService.MalProgress Remote),MisioFlixWatchHistoryService.ViewingReconciliation?> comparisons = new();
        private long? historyStamp;
        private void CheckHistoryStamp()
        {
            var stamp=UnitedSourceClock.Current(Profile).Profile;
            if(historyStamp!=stamp){summaries.Clear();comparisons.Clear();historyStamp=stamp;}
        }
        internal MisioFlixWatchHistoryService.ViewingSummary? Summary(MisioFlixWatchHistoryService history,Guid user,BaseItem item)
        {
            if(user!=Profile)throw new UnauthorizedAccessException("United summary scope changed");
            CheckHistoryStamp();
            if(!summaries.TryGetValue(item.Id,out var value))summaries[item.Id]=value=history.ReadViewingHistory(user,item,false)?.summary;
            return value;
        }
        internal MisioFlixWatchHistoryService.ViewingReconciliation? Compare(MisioFlixWatchHistoryService history,Guid user,BaseItem item,MisioFlixWatchHistoryService.MalProgress remote)
        {
            if(user!=Profile)throw new UnauthorizedAccessException("United comparison scope changed");
            CheckHistoryStamp();
            var key=(item.Id,remote);
            if(!comparisons.TryGetValue(key,out var value))comparisons[key]=value=history.ReadViewingReconciliation(user,item,remote);
            return value;
        }
        internal List<HomeLibrary> Views = new();
        internal readonly Dictionary<Guid,int> PendingUnknowns=new();
#if UNITED_ENGINE_DEVELOPMENT
        internal readonly Dictionary<Guid,global::MisioFlix.United.Development.RecommendationFrameSource> RecommendationInputs=new();
        internal readonly Dictionary<Guid,global::MisioFlix.United.Development.ViewingFactSource> ViewingFactInputs=new();
        internal List<global::MisioFlix.United.Development.PendingCandidateInput>? PendingCandidates;
        internal Guid[]? PendingHistoryCandidates;
        internal readonly Dictionary<Guid,global::MisioFlix.United.Development.LocalWatchSource> LocalWatchInputs=new();
        internal global::MisioFlix.United.Development.ViewingMalArchiveInput? ObserveViewingArchive(MisioFlixMalArchiveService service,string uid)
        {
            var a=Archive(service,uid);
            return a is null?null:new(a.MalUserId,a.Complete,a.Scores,
                a.Progress.ToDictionary(x=>x.Key,x=>new global::MisioFlix.United.Development.MalViewingProgress(
                    x.Value.Count,x.Value.Episodes,x.Value.Rewatching,x.Value.Status)));
        }
#endif
        internal Dictionary<Guid,JsonElement> Native = new();
        private long bytes;
        internal void AddNative(Guid id,JsonElement json)
        {
            bytes+=2L*json.GetRawText().Length+128;
            if(Native.Count>=UnitedCatalogStore.MaxRows||bytes>UnitedCatalogStore.MaxSnapshotBytes)throw new InvalidOperationException("United native input budget exceeded");
            Native.Add(id,json.Clone());
        }
    }
    private UnitedCatalogStore UnitedStore() => new(Path.Combine(Path.GetDirectoryName(_homePreferencesPath)!,"united-database-v1"));
    private void DropUnitedMemory() => UnitedStore().ClearBaselines();
    private Task ClearUnitedSnapshotsAsync(CancellationToken cancel) => UnitedStore().ClearAsync(cancel);

    private sealed class UnitedProjectionSupersededException : InvalidOperationException { }

    public async Task<UnitedCatalogPacket> ReadUnitedCatalogAsync(HttpRequest caller,int schemaVersion,string? revision,CancellationToken cancel,bool fresh=false,bool fullCheck=false,bool compactHeader=false,bool headerDelta=false,bool startup=false)
    {
        // Retry only an exchange abandoned BEFORE projection because the source
        // generation moved. Reauthenticate and capture a fresh ticket, never reuse
        // an authorization result or loop indefinitely on active playback writes.
        try{return await ReadUnitedCatalogCoreAsync(caller,schemaVersion,revision,cancel,fresh,fullCheck,compactHeader,headerDelta,startup).ConfigureAwait(false);}
        catch(UnitedProjectionSupersededException)
        {
            cancel.ThrowIfCancellationRequested();
            return await ReadUnitedCatalogCoreAsync(caller,schemaVersion,revision,cancel,fresh,fullCheck,compactHeader,headerDelta,startup).ConfigureAwait(false);
        }
    }
    private async Task<UnitedCatalogPacket> ReadUnitedCatalogCoreAsync(HttpRequest caller,int schemaVersion,string? revision,CancellationToken cancel,bool fresh,bool fullCheck,bool compactHeader,bool headerDelta,bool startup)
    {
        var diagnostic=MisioFlixDiagnostics.Begin("unitedSync");
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        void Observe(string operation,double ms){if(diagnostic is long gen)MisioFlixDiagnostics.Complete(operation,gen,ms,false);}
        Observe(revision is null?"unitedRequestNoRevision":"unitedRequestWithRevision",0);
        if(startup)Observe("unitedRequestStartup",0);if(fresh)Observe("unitedRequestFresh",0);if(fullCheck)Observe("unitedRequestFullCheck",0);
        void CountPacket(UnitedCatalogPacket packet)
        {
            if(diagnostic is long gen)MisioFlixDiagnostics.CountWork(gen,("unitedResponseRows",packet.Count),("unitedResponseChangedRows",packet.Changed.Length),("unitedResponseRemovedRows",packet.Removed.Length),("unitedResponseHeaderEdits",packet.HeaderEdits?.Length??0),("unitedResponseCarouselViews",packet.CarouselViews?.Length??0));
        }
        var authStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        JsonElement? startupUser=null;
        var (origin,auth,uid)=await AuthenticatedUserAsync(caller,cancel,
            startup&&revision is null&&!fresh&&!fullCheck?me=>startupUser=me.Clone():null).ConfigureAwait(false);
        Observe("unitedAuth",System.Diagnostics.Stopwatch.GetElapsedTime(authStarted).TotalMilliseconds);
        var identityStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        using var info=await GetJsonAsync(origin,"System/Info/Public",auth,cancel).ConfigureAwait(false);
        if(!Guid.TryParse(Text(Get(info.RootElement,"Id")),out var server)||server==Guid.Empty)
            throw new InvalidOperationException("Unknown server identity");
        Observe("unitedIdentity",System.Diagnostics.Stopwatch.GetElapsedTime(identityStarted).TotalMilliseconds);
        var storageStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        await EnsureUnitedDatabaseStorageAsync(cancel).ConfigureAwait(false);
        await EnsureLanguageIndexAsync(cancel).ConfigureAwait(false);
        Observe("unitedStorage",System.Diagnostics.Stopwatch.GetElapsedTime(storageStarted).TotalMilliseconds);
        var user=Guid.Parse(uid);var scope=new UnitedCatalogScope(server,user);
        var backgroundTicket=UnitedSourceClock.BackgroundTicket(user);var accessClock=UnitedSourceClock.Current(user);var initialTicket=UnitedSourceClock.Ticket(user);var publishedTicket=initialTicket;
        // This is negotiated by a new device only, never by existing API
        // consumers, manual refreshes, mutation reads or a saved IndexedDB tab.
        if(startup&&revision is null&&!fresh&&!fullCheck&&accessClock.Active)
        {
            var fast=await UnitedStore().TryReadStartupAsync(scope,schemaVersion,
                (baseline,evidence,ct)=>VerifyUnitedStartupAccessAsync(caller,origin,auth,uid,scope,baseline,evidence,ct,Observe,startupUser,diagnostic),
                ()=>UnitedSourceClock.Current(user)==accessClock&&UnitedSourceClock.Ticket(user)==initialTicket&&Plugin.Instance?.Configuration.Enabled==true,cancel,Observe).ConfigureAwait(false);
            Observe(fast is null?"unitedStartupRejected":"unitedStartupServed",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if(fast is not null)
            {
                if(UnitedSourceClock.Current(user)!=accessClock||UnitedSourceClock.Ticket(user)!=initialTicket)throw new InvalidOperationException("United startup access changed");
                Observe("unitedSync",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                // Do NOT mark background freshness: this packet has live
                // access but its source metadata has not yet been reconciled.
                Observe("unitedResponseFull",0);
                CountPacket(fast);
                return fast with {SourceRevision=initialTicket.Revision,AccessRevision=initialTicket.AccessRevision,DiskPersisted=true};
            }
        }
        var externalStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        var external=UnitedExternalStamp(uid);
        Observe("unitedExternalStamp",System.Diagnostics.Stopwatch.GetElapsedTime(externalStarted).TotalMilliseconds);
        // A foreground request may share another foreground proof only when
        // the authenticated generation and external stamps are identical.
        // A deliberate full check never joins a proof-only flight, but
        // concurrent full checks of the same authenticated generation coalesce.
        var credential=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{auth}\n{accessClock.Active}:{accessClock.Shared}:{accessClock.Profile}:{external}:{fresh}:{fullCheck}"))).ToLowerInvariant();
        var input=new UnitedInputPages{Observe=Observe,Count=(name,count)=>{if(diagnostic is long gen)MisioFlixDiagnostics.CountWork(gen,(name,count));}};
        var packet = await UnitedStore().ExchangeAsync(scope,schemaVersion,revision,ct=>{
            if(accessClock.Active&&(UnitedSourceClock.Current(user)!=accessClock||external is not null&&UnitedExternalStamp(uid)!=external))
            {
                Observe("unitedProjectionSuperseded",0);throw new UnitedProjectionSupersededException();
            }
            return BuildUnitedProjectionAsync(caller,origin,auth,uid,scope,input,ct);
        },cancel,credential,external is null,async ct=>{
            var (liveOrigin,liveAuth,liveUser)=await AuthenticatedUserAsync(caller,ct).ConfigureAwait(false);
            if(liveOrigin!=origin||liveAuth!=auth||Guid.Parse(liveUser)!=user)throw new UnauthorizedAccessException("United joined profile changed");
        },fullCheck?null:(proof,ct)=>VerifyUnitedProofAsync(caller,origin,auth,uid,scope,input,proof,ct,firstLoad:revision is null),compactHeader,
            patchPrivateRows:fullCheck?null:(proof,baseline,ct)=>TryUnitedPrivatePatchAsync(caller,origin,auth,uid,scope,input,proof,baseline,ct),
            verifyPublication:proof=>{
                if(proof is not UnitedProof saved)return true;
                var ticket=UnitedSourceClock.Ticket(user);
                if(UnitedSourceClock.Current(user).Profile!=saved.ProfileRevision||UnitedExternalStamp(uid)!=saved.External||UnitedSourceClock.Ticket(user)!=ticket)return false;
                publishedTicket=ticket;return true;
            },headerDelta:headerDelta,
            recoverColdProof:fullCheck?null:(evidence,ct)=>RecoverUnitedColdProofAsync(caller,origin,auth,uid,scope,input,evidence,ct),observe:Observe,
            patchColdRows:fullCheck?null:(evidence,baseline,ct)=>TryUnitedColdMetadataPatchAsync(caller,origin,auth,uid,scope,input,evidence,baseline,ct)).ConfigureAwait(false);
        // A joined or queued response is not a permission lease: a policy or
        // library change during this request invalidates publication even if
        // another worker prepared the packet before that change.
        var endClock=UnitedSourceClock.Current(user);
        if(accessClock.Active&&(!endClock.Active||accessClock.Shared!=endClock.Shared||accessClock.Native!=endClock.Native||accessClock.ManualWatchlist!=endClock.ManualWatchlist))throw new InvalidOperationException("United access generation changed during exchange");
        // All normal United reads use the durable MAL database. The hosted
        // seven-day scheduler and explicit refresh are the only pull triggers.
        var durable=UnitedStore().IsDurable(scope,packet.Revision);
        if(durable)UnitedBackgroundState.Mark(scope,backgroundTicket);
        Observe("unitedSync",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        Observe(packet.Mode=="full"?"unitedResponseFull":packet.Mode=="delta"?"unitedResponseDelta":"unitedResponseUnchanged",0);
        CountPacket(packet);
        return packet with {SourceRevision=publishedTicket.Revision,AccessRevision=publishedTicket.AccessRevision,DiskPersisted=durable};
    }

    public async Task StreamUnitedChangesAsync(HttpRequest caller,HttpResponse response,CancellationToken cancel)
    {
        var (origin,auth,uid)=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);var profile=Guid.Parse(uid);
        response.ContentType="text/event-stream";response.Headers.CacheControl="private, no-store";response.Headers["X-Accel-Buffering"]="no";
        string? last=null;var checkedAt=DateTimeOffset.UtcNow;
        // The stream contains only opaque generation counters for this authenticated
        // profile, no catalogue records, credentials, or other users' item IDs.
        while(!cancel.IsCancellationRequested)
        {
            if(DateTimeOffset.UtcNow-checkedAt>=TimeSpan.FromMinutes(5)||last is not null&&UnitedSourceClock.Ticket(profile).Revision!=last)
            {
                var live=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
                if(live.origin!=origin||live.auth!=auth||Guid.Parse(live.userId)!=profile||Plugin.Instance?.Configuration.Enabled!=true)
                    throw new UnauthorizedAccessException("United stream session changed");
                checkedAt=DateTimeOffset.UtcNow;
            }
            var current=UnitedSourceClock.Ticket(profile);
            if(current.Revision!=last)
            {
                await response.WriteAsync("data: "+JsonSerializer.Serialize(new{revision=current.Revision,accessRevision=current.AccessRevision})+"\n\n",cancel).ConfigureAwait(false);
                await response.Body.FlushAsync(cancel).ConfigureAwait(false);last=current.Revision;
            }
            if(!await UnitedSourceClock.WaitForNotificationAsync(profile,last,TimeSpan.FromSeconds(25),cancel).ConfigureAwait(false))
            {
                await response.WriteAsync(": keepalive\n\n",cancel).ConfigureAwait(false);await response.Body.FlushAsync(cancel).ConfigureAwait(false);
            }
        }
    }

    public async Task<object> RefreshUnitedMalAsync(HttpRequest caller,CancellationToken cancel)
    {
        var (_,_,uid)=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
        var changed=await _malArchive.RefreshNowAsync(uid,cancel).ConfigureAwait(false);
        return new {changed};
    }

#if UNITED_ENGINE_DEVELOPMENT
    internal sealed record UnitedNativeListingShape(HomeLibrary[] Views,global::MisioFlix.United.Development.NativeListingKey[] Queries);
    private async Task<(global::MisioFlix.United.Development.NativeListingEvidence Evidence,global::MisioFlix.United.Development.SharedMetadataReplay Metadata)> ReadUnitedNativeListingAsync(
        Uri origin,string auth,global::MisioFlix.United.Development.Scope scope,UnitedNativeListingShape shape,UnitedSharedInput replayShared,CancellationToken ct)
    {
        var views=await GetHomeLibrariesAsync(origin,auth,scope.Profile.ToString("N"),ct).ConfigureAwait(false);
        if(!views.OrderBy(v=>v.id,StringComparer.Ordinal).SequenceEqual(shape.Views.OrderBy(v=>v.id,StringComparer.Ordinal)))
            throw new IOException("United final native listing changed");
        var observation=new global::MisioFlix.United.Development.NativeListingObservation(scope);
        var metadata=new Dictionary<Guid,string>();
        foreach(var key in shape.Queries)
        {
            int offset=0;
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                var path=global::MisioFlix.United.Development.NativeListingObservation.QueryPath(scope.Profile,key,offset);
                // Reproduce the actual full/light/targeted transport contract
                // with a NEW pool populated only by final-phase native reads.
                // Never compare a hydrated light DTO with a different full DTO
                // shape or reuse any first-pass pages, metadata or credentials.
                using var page=await replayShared.ReadAsync(path,p=>GetJsonAsync(origin,p,auth,ct)).ConfigureAwait(false);
                var items=Get(page.RootElement,"Items");
                if(!observation.Page(scope.Profile,key,offset,items,Get(page.RootElement,"TotalRecordCount"),ct))
                    throw new IOException("United final native listing changed");
                if(key.Kind!=global::MisioFlix.United.Development.NativeListingKind.Direct)
                    global::MisioFlix.United.Development.NativeProjectionConsumption.ObserveListingMetadata(metadata,items,ct);
                int count=items.GetArrayLength();if(count==0)break;
                offset=checked(offset+count);
            }
        }
        var finalViews=await GetHomeLibrariesAsync(origin,auth,scope.Profile.ToString("N"),ct).ConfigureAwait(false);
        if(!views.OrderBy(v=>v.id,StringComparer.Ordinal).SequenceEqual(finalViews.OrderBy(v=>v.id,StringComparer.Ordinal)))
            throw new IOException("United final native listing changed");
        var evidence=observation.Seal(views.Select(v=>Guid.Parse(v.id)).ToArray())
            ??throw new IOException("United final native listing changed");
        return (evidence,new(scope,new System.Collections.ObjectModel.ReadOnlyDictionary<Guid,string>(metadata)));
    }
    internal sealed record UnitedNativeFamilyShape(IReadOnlyDictionary<Guid,bool> Roots,IReadOnlyDictionary<Guid,Guid> Seasons);
    private async Task<global::MisioFlix.United.Development.NativeFamilyEvidence> ReadUnitedNativeFamilyAsync(
        Uri origin,string auth,global::MisioFlix.United.Development.Scope scope,UnitedNativeFamilyShape shape,
        CancellationToken ct,IReadOnlyDictionary<Guid,(Guid Id,string Name)[]>? consumedMemberships=null,
        IReadOnlyDictionary<Guid,int>? consumedCounts=null)
    {
        var family=new global::MisioFlix.United.Development.NativeFamilyObservation(scope,shape.Roots,shape.Seasons);
        var uid=scope.Profile.ToString("N");
        var user=_users.GetUserById(scope.Profile)??throw new UnauthorizedAccessException("United user missing");
        if((consumedMemberships is null)!=(consumedCounts is null))
            throw new InvalidOperationException("United collection count observation incomplete");
        var memberships=new Dictionary<Guid,(Guid Id,string Name)[]>();
        foreach(var root in shape.Roots.Keys)
        {
            ct.ThrowIfCancellationRequested();
            // The first pass hashes the actual consumed memberships. The
            // final pass reads Jellyfin again, without using that cache.
            var found=consumedMemberships is null
                ?_collections.GetCollectionsContainingItem(user,root).Select(x=>(x.Id,x.Name)).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id).ToArray()
                :consumedMemberships.TryGetValue(root,out var cached)?cached:throw new InvalidOperationException("United collection observation incomplete");
            if(!family.CollectionMembership(scope.Profile,root,found,ct))
                throw new InvalidOperationException("United collection observation incomplete");
            memberships.Add(root,found);
        }
        // On replay, use the same strict, user-scoped count reader as the
        // original projection. It deduplicates selected collections, bounds
        // concurrency to three, and never joins a previous count read.
        if(consumedCounts is null)
        {
            var freshCounts=new Dictionary<Guid,int>();
            await ReadCollectionMembershipAsync(origin,auth,uid,shape.Roots.Keys,ct,memberships,freshCounts).ConfigureAwait(false);
            consumedCounts=freshCounts;
        }
        if(!family.CollectionCounts(scope.Profile,consumedCounts,ct))
            throw new InvalidOperationException("United collection count observation incomplete");
        int offset=0;
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            using var episodePage=await GetJsonAsync(origin,
                $"Items?UserId={Uri.EscapeDataString(uid)}&Recursive=true&IncludeItemTypes=Episode&EnableUserData=true&EnableImages=false&EnableTotalRecordCount=true&SortBy=SortName&SortOrder=Ascending&StartIndex={offset}&Limit=400",auth,ct).ConfigureAwait(false);
            var items=Get(episodePage.RootElement,"Items");
            if(items.ValueKind!=JsonValueKind.Array)throw new HttpRequestException("Invalid United episode observation");
            var addresses=new List<global::MisioFlix.United.Development.NativeEpisodeAddress>();
            foreach(var item in items.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||
                   _library.GetItemById(id) is not MediaBrowser.Controller.Entities.TV.Episode ep)
                    throw new InvalidOperationException("United episode identity unavailable");
                addresses.Add(new(ep.Id,ep.SeriesId,ep.SeasonId,ep.IndexNumber,ep.ParentIndexNumber));
            }
            if(!family.Page(scope.Profile,offset,items,Get(episodePage.RootElement,"TotalRecordCount"),addresses,ct))
                throw new HttpRequestException("Incomplete United episode observation");
            if(addresses.Count==0)break;
            offset=checked(offset+addresses.Count);
        }

        return family.Seal()??throw new InvalidOperationException("Incomplete United family observation");
    }
#endif

    private async Task<UnitedCatalogProjection> BuildUnitedProjectionAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedInputPages input,CancellationToken ct,Guid? preparingAdministrator=null,bool background=false)
    {
        await EnsureLanguageIndexAsync(ct).ConfigureAwait(false);
        using var trace=new UnitedSourceTrace();
#if UNITED_ENGINE_DEVELOPMENT
        var observedLanguageSnapshot=_languageIndex;
        global::MisioFlix.United.Development.LanguageContentEvidence? languageBefore=null;
        string? configurationBefore=null;
        if(input.NativeObservation is not null)
        {
            trace.NfoObservation=new(ct);
            configurationBefore=UnitedCatalogConfigurationDigest();
            languageBefore=await ReadUnitedLanguageEvidenceAsync(observedLanguageSnapshot,ct).ConfigureAwait(false);
            if(configurationBefore is null||languageBefore is null)throw new IOException("United external source observation incomplete");
        }
#endif
        var sourceEpoch=UnitedSourceClock.Current(scope.Profile);
        var carouselRules=ReadUnitedCarouselRules(scope.Profile);
        var beforeSources=CaptureUnitedExternal(uid);
        var before=beforeSources?.Stamp();input.Prepare(before);
        var coldBefore=UnitedColdStamp(uid,beforeSources);
        var coldPolicyBefore=await UnitedColdPolicyAsync(origin,auth,scope.Profile,ct).ConfigureAwait(false);
        var capture=new UnitedCapture { Caller=caller,Authenticated=(origin,auth,uid),Profile=scope.Profile,Input=input };
        var connection=await _mal.ReadLocalConnectionAsync(uid,ct).ConfigureAwait(false);var linked=connection.MalUserId??0;
        // Exactly one full media projection. Other queries below obtain only
        // memberships/resume facts; they do not fetch another media catalogue.
        var catalog=await ReadForAuthenticatedUserAsync(caller,ct,carouselFacts:true,united:capture).ConfigureAwait(false);
        if(capture.Profile!=scope.Profile||catalog.items.Count>UnitedCatalogStore.MaxRows)throw new UnauthorizedAccessException("United scope changed");
        var views=capture.Views;var byView=views.ToDictionary(v=>v.id,StringComparer.OrdinalIgnoreCase);
        var source=new Dictionary<string,CatalogItem>(StringComparer.Ordinal);
        foreach(var row in catalog.items)
        {
            if(!Guid.TryParse(row.id,out var id)||!capture.Native.ContainsKey(id))continue;
            row.id=id.ToString("N");row.library_ids=row.library_ids.Where(byView.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.Ordinal).ToList();
            if(row.type=="Season")row.parent_series_id=Guid.TryParse(row.parent_series_id,out var parent)?parent.ToString("N"):"";
            source.Add(row.id,row);
        }
        foreach(var id in source.Values.Where(x=>x.type=="Season"&&(!source.TryGetValue(x.parent_series_id,out var parent)||parent.type!="Series")).Select(x=>x.id).ToArray())source.Remove(id);
        // The global recursive query cannot define direct-view membership.
        // Read a lightweight ID-only listing once per view at synchronization,
        // rather than fetching its cards again on every navigation.
        var shelfScopes=new Dictionary<string,List<string>>(StringComparer.Ordinal);
        var legacyLibraries=new HashSet<string>(StringComparer.Ordinal);
        foreach(var view in views)
        {
            ct.ThrowIfCancellationRequested();var direct=new HashSet<string>(StringComparer.Ordinal);var seen=new HashSet<Guid>();var offset=0;var incompatible=false;
            while(true)
            {
                var path=$"Items?UserId={Uri.EscapeDataString(uid)}&ParentId={view.id}&Recursive=false&CollapseBoxSetItems=false&EnableImages=false&EnableUserData=false&EnableTotalRecordCount=false&SortBy=SortName&SortOrder=Ascending&StartIndex={offset}&Limit=400";
#if UNITED_ENGINE_DEVELOPMENT
                if(input.NativeObservation is not null)path=global::MisioFlix.United.Development.NativeListingObservation.QueryPath(scope.Profile,
                    new(global::MisioFlix.United.Development.NativeListingKind.Direct,Guid.Parse(view.id)),offset);
#endif
                using var page=await ReadUnitedPageAsync(origin,path,auth,ct,input).ConfigureAwait(false);
                var items=Get(page.RootElement,"Items");if(items.ValueKind!=JsonValueKind.Array)throw new HttpRequestException("Invalid United view membership");
#if UNITED_ENGINE_DEVELOPMENT
                if(input.NativeObservation is { } observation&&!observation.Page(scope.Profile,
                    new(global::MisioFlix.United.Development.NativeListingKind.Direct,Guid.Parse(view.id)),offset,items,Get(page.RootElement,"TotalRecordCount"),ct))
                    throw new HttpRequestException("Incomplete United direct view observation");
#endif
                var count=items.GetArrayLength();if(count==0)break;var seenBefore=seen.Count;
                foreach(var item in items.EnumerateArray())
                {
                    if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!seen.Add(id))continue;
                    var type=Text(Get(item,"Type"));var key=id.ToString("N");
                    if(type=="Folder")type=AnimeFolderMediaType(_library.GetItemById(id)?.Path,id);
                    if(view.category=="collections"?type!="BoxSet":type is not ("Movie" or "Series"))continue;
                    if(!source.TryGetValue(key,out var row)||row.type!=type||view.category=="anime"&&!row.anime)
                    {
                        var extra=new UnitedCapture {Caller=caller,Authenticated=(origin,auth,uid),Profile=scope.Profile,Input=input};
#if UNITED_ENGINE_DEVELOPMENT
                        // All targeted replacements must consume the exact same
                        // private archive as the main observation.
                        if(input.NativeObservation is not null)extra.UseArchive(capture.Archive(_malArchive,uid));
#endif
                        var scoped=await ReadForAuthenticatedUserAsync(caller,ct,libraryId:Guid.Parse(view.id),carouselFacts:true,united:extra,targetItem:id).ConfigureAwait(false);
                        var replacement=scoped.items.FirstOrDefault(x=>SameGuid(x.id,id)&&x.type==type);
                        if(replacement is null||!extra.Native.TryGetValue(id,out var native)||view.category=="anime"&&!replacement.anime){incompatible=true;continue;}
                        replacement.id=key;replacement.library_ids=replacement.library_ids.Concat(row?.library_ids??new List<string>()).Append(view.id).Where(byView.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.Ordinal).ToList();
                        if(capture.Native.ContainsKey(id))capture.Native[id]=native;else capture.AddNative(id,native);
                        source[key]=row=replacement;trace.Invalidate();
                    }
                    // BoxSets may have no physical CollectionFolder mapping.
                    if(row.type=="BoxSet"&&!row.library_ids.Contains(view.id))row.library_ids.Add(view.id);
                    if(!row.library_ids.Contains(view.id,StringComparer.OrdinalIgnoreCase))
                    {
                        // The ID comes from the same authorized direct view. Avoid
                        // reclassification of a non-anime row into anime without its NFO.
                        if(view.category=="anime"&&!row.anime){incompatible=true;continue;}
                        row.library_ids.Add(view.id);row.library_ids.Sort(StringComparer.Ordinal);
                        trace.Invalidate(); // do not reuse a physical-membership proof for this extra direct scope
                    }
                    direct.Add(key);
                }
                if(seen.Count==seenBefore)throw new HttpRequestException("Repeated United membership page");offset=checked(offset+count);
            }
            if(incompatible){legacyLibraries.Add(view.id);continue;}
            if(direct.Count==0&&view.category!="collections")
            {
                // Match the native recursive fallback for an empty direct shelf.
                foreach(var row in source.Values.Where(x=>x.type is "Movie" or "Series").Where(x=>Text(Get(capture.Native[Guid.Parse(x.id)],"Type")) is "Movie" or "Series").Where(x=>x.library_ids.Contains(view.id)&& (view.category=="movies"?x.type=="Movie":view.category=="series"?x.type=="Series":true)))direct.Add(row.id);
            }
            foreach(var id in direct){if(!shelfScopes.TryGetValue(id,out var list))shelfScopes[id]=list=new();list.Add(view.id);}
        }
        var roots=source.Values.Where(x=>x.type is "Movie" or "Series").ToArray();
        // Reconcile MAL plans using the exact same freshly authorized media pool.
        // A failed import must not publish a supposedly complete watchlist.
        try { await ImportMalWatchlistAsync(caller,uid,scope.Profile,ct,catalog with {items=source.Values.Where(x=>x.type!="BoxSet"&&Text(Get(capture.Native[Guid.Parse(x.id)],"Type"))!="Folder").ToList()},capture).ConfigureAwait(false); }
        catch(WatchlistImportBusyException) { throw new InvalidOperationException("United watchlist reconciliation busy"); }
        // The authorized full build may itself import MAL plans. Rebase only
        // that known watchlist transaction, so the first successful import
        // does not force a second full projection on the next action.
        var afterImport=CaptureUnitedExternal(uid);
        if(beforeSources?.Stamp(exceptImportedPlans:true) is { } importGuard&&afterImport?.Stamp(exceptImportedPlans:true)==importGuard)
        {
            beforeSources=afterImport;before=afterImport.Stamp();coldBefore=UnitedColdStamp(uid,afterImport);
        }
        var historyEpoch=UnitedSourceClock.Current(scope.Profile);
        var watchlist=_history.ReadWatchlist(scope.Profile);
        var historyRoots=_history.ReadPlaybackRoots(scope.Profile);
        var factsCatalog=catalog with { items=source.Values.Where(x=>x.type!="BoxSet"&&Text(Get(capture.Native[Guid.Parse(x.id)],"Type"))!="Folder").Select(x=>x.CopyForFacts()).ToList() };
        var factsResponse=JsonSerializer.SerializeToElement(await ReadCarouselFactsAsync(caller,ct,factsCatalog,capture,watchlist,historyRoots).ConfigureAwait(false));
        var facts=Get(factsResponse,"items").EnumerateArray().ToDictionary(x=>Text(Get(x,"id")),x=>x,StringComparer.Ordinal);
#if UNITED_ENGINE_DEVELOPMENT
        global::MisioFlix.United.Development.NativeResumeObservation? resumeObservation=input.NativeObservation is null?null:new(new(scope.Server,scope.Profile),
            id=>_library.GetItemById(id) is MediaBrowser.Controller.Entities.TV.Episode ep?ep.SeriesId:null);
        var resume=resumeObservation is null
            ?input.Resume??await ReadResumeAsync(origin,auth,uid,ct).ConfigureAwait(false)
            :await ReadResumeAsync(origin,auth,uid,ct,observation:resumeObservation).ConfigureAwait(false);
        if(resumeObservation is not null)
            input.NativeResumeEvidence=resumeObservation.Seal()??throw new InvalidOperationException("Incomplete United resume observation");
        input.Resume=null;
#else
        var resume=input.Resume??await ReadResumeAsync(origin,auth,uid,ct).ConfigureAwait(false);input.Resume=null;
#endif
        var watch=await ReadRecommendationWatchStatusesAsync(caller,ct,united:capture,sharedResume:resume).ConfigureAwait(false);
        var localWatch=(await ReadLocalWatchStatusesAsync(caller,"",ct,includeNative:true,summaryOnly:true,united:capture).ConfigureAwait(false)).ToDictionary(x=>x.id,StringComparer.Ordinal);
        if(historyEpoch!=UnitedSourceClock.Current(scope.Profile))throw new InvalidOperationException("United private generation changed during projection");
        var flags=_languageIndex;
        // Existing exact badge calculation, once for the authorized roots. Keep
        // collection relationships separate from native collection item counts.
        var memberships=new Dictionary<Guid,(Guid Id,string Name)[]>();
        var collectionMembers=new Dictionary<string,List<string>>(StringComparer.Ordinal);
        var containing=new Dictionary<string,List<string>>(StringComparer.Ordinal);
        var jfUser=_users.GetUserById(scope.Profile)??throw new UnauthorizedAccessException("United user missing");
        foreach(var row in roots)
        {
            ct.ThrowIfCancellationRequested();
            var found=_collections.GetCollectionsContainingItem(jfUser,Guid.Parse(row.id)).Select(x=>(x.Id,x.Name)).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id).ToArray();
            memberships[Guid.Parse(row.id)]=found;
            var ids=found.Select(x=>x.Id.ToString("N")).Where(id=>source.TryGetValue(id,out var box)&&box.type=="BoxSet").Distinct().OrderBy(x=>x,StringComparer.Ordinal).ToList();
            containing[row.id]=ids;
            foreach(var id in ids){if(!collectionMembers.TryGetValue(id,out var list))collectionMembers[id]=list=new();list.Add(row.id);}
        }
        Dictionary<Guid,int>? observedCollectionCounts=null;
#if UNITED_ENGINE_DEVELOPMENT
        if(input.NativeObservation is not null)observedCollectionCounts=new();
#endif
        var badges=await ReadCollectionMembershipAsync(origin,auth,uid,roots.Select(x=>Guid.Parse(x.id)),ct,memberships,observedCollectionCounts).ConfigureAwait(false);
#if UNITED_ENGINE_DEVELOPMENT
        if(input.NativeObservation is not null){capture.PendingCandidates=new();capture.PendingHistoryCandidates=Array.Empty<Guid>();}
#endif
        var pending=await ReadPendingMalAsync(caller,false,ct,capture).ConfigureAwait(false);
        var pendingRows=pending.items.Where(r=>source.ContainsKey(r.id.ToString("N"))&&source.ContainsKey(r.scopeId.ToString("N"))).ToArray();
        pending=pending with {items=pendingRows,count=pendingRows.Length};
        // Reuse the already loaded resume set for parent card status (no separate episode scan).
        foreach(var entry in resume.items.Concat(resume.hidden).Where(x=>!x.next_up&&x.position_ticks>0))
        {
            if(localWatch.TryGetValue(entry.catalog_id,out var rootState)&&rootState.round==0)localWatch[entry.catalog_id]=rootState with {watchStatus="started"};
            if(entry.season.HasValue)foreach(var season in source.Values.Where(x=>x.type=="Season"&&x.parent_series_id==entry.catalog_id&&x.season_number==entry.season))
                if(localWatch.TryGetValue(season.id,out var seasonState)&&seasonState.round==0)localWatch[season.id]=seasonState with {watchStatus="started"};
        }
        var rows=new List<JsonElement>(source.Count);
        foreach(var row in source.Values)
        {
            ct.ThrowIfCancellationRequested();var id=Guid.Parse(row.id);var json=capture.Native[id];var rawType=Text(Get(json,"Type"));
            var node=JsonSerializer.SerializeToNode(row)!.AsObject();node["nativeType"]=rawType;
            node["shelf_ids"]=JsonSerializer.SerializeToNode(shelfScopes.GetValueOrDefault(row.id)??new List<string>());
            if(row.type is "Movie" or "Series" or "BoxSet")
            {
                var local=_library.GetItemById(id);if(local is null)throw new InvalidOperationException("United item removed during sync");
                var anime=AnimeSourceForLibraryMembership(row.library_ids,local.Path).Length!=0;
                var category=row.type=="BoxSet"?"collections":anime?"anime":"movies";
                HomeTile? Card(string cat)
                {
                    var tile=MakeHomeTile(json,cat,local)??MakeLibraryFolderTile(json,cat);
                    if(tile is not null&&badges.TryGetValue(id,out var badge)){tile.memberCollectionCount=badge.Count;tile.memberCollectionName=badge.Name;}
                    return tile;
                }
                var card=Card(category);if(card is null)throw new InvalidOperationException("Missing United card");
                node["card"]=JsonSerializer.SerializeToNode(card);
                // Only retain a second category projection when a real authorized
                // library needs a different NFO/native presentation.
                if(row.type!="BoxSet")
                {
                    var variants=new JsonObject();
                    foreach(var cat in row.library_ids.Select(lib=>byView[lib].category=="anime"?"anime":"movies").Distinct())
                        if(cat!=category)variants[cat]=JsonSerializer.SerializeToNode(Card(cat));
                    if(variants.Count!=0)node["cardVariants"]=variants;
                    node["collection_ids"]=JsonSerializer.SerializeToNode(containing.GetValueOrDefault(row.id)??new List<string>());
                }
                else node["member_ids"]=JsonSerializer.SerializeToNode((collectionMembers.GetValueOrDefault(row.id)??new List<string>()).OrderBy(x=>x,StringComparer.Ordinal).ToArray());
            }
            if(facts.TryGetValue(row.id,out var fact))node["facts"]=JsonSerializer.SerializeToNode(fact);
            if(watch.TryGetValue(row.id,out var frame))node["watch"]=JsonSerializer.SerializeToNode(frame);
            if(localWatch.TryGetValue(row.id,out var localState))node["localWatch"]=JsonSerializer.SerializeToNode(localState);
            if(rawType is "Movie" or "Series" or "Season")node["flags"]=JsonSerializer.SerializeToNode(flags.Items.GetValueOrDefault(row.id)??new LanguageFlagInfo(row.id,null,null,true));
            if(watchlist.TryGetValue(id,out var plannedAt))node["plannedAt"]=JsonSerializer.SerializeToNode(plannedAt);
            if((rawType is "Movie" or "Series")&&historyRoots.TryGetValue(id,out var h)&&h.LastPlayed is DateTimeOffset played)
            {
                var hrow=new HistoryIndexRow(row.id,row.type,h.Summary.State,h.Summary.Count,h.Summary.Round,h.Summary.MalPending,h.Summary.MalStatus,played,row.library_ids.ToArray(),Text(Get(json,"Name")),row.anime);
                node["history"]=JsonSerializer.SerializeToNode(hrow);
            }
            rows.Add(JsonSerializer.SerializeToElement(node));
        }
#if UNITED_ENGINE_DEVELOPMENT
        if(input.NativeObservation is not null)
        {
            // Retain only the exact root/season identities for a fresh final
            // native read; no duplicate DTOs, cached memberships or credentials.
            var shape=new UnitedNativeFamilyShape(
                roots.ToDictionary(x=>Guid.Parse(x.id),x=>x.type=="Series"),
                source.Values.Where(x=>x.type=="Season").ToDictionary(x=>Guid.Parse(x.id),x=>Guid.Parse(x.parent_series_id)));
            input.NativeFamilyShape=shape;
            input.NativeFamilyEvidence=await ReadUnitedNativeFamilyAsync(origin,auth,new(scope.Server,scope.Profile),shape,ct,memberships,observedCollectionCounts??throw new IOException("United collection count observation missing")).ConfigureAwait(false);
        }
#endif
        var finalViews=await GetHomeLibrariesAsync(origin,auth,uid,ct).ConfigureAwait(false);
        if(!views.OrderBy(x=>x.id).SequenceEqual(finalViews.OrderBy(x=>x.id))||_mal.LinkedMalAccountId(uid)!=linked||flags.Revision!=catalog.languageRevision||_languageIndex.Revision!=flags.Revision)
            throw new InvalidOperationException("United source generation changed");
        // Final session identity verification before publishing any private data.
        if(background)await VerifyUnitedBackgroundAccessAsync(origin,auth,scope,ct).ConfigureAwait(false);
        else
        {
            var (finalOrigin,finalAuth,finalUid)=await AuthenticatedUserAsync(caller,ct).ConfigureAwait(false);
            if(finalOrigin!=origin||finalAuth!=auth||Guid.Parse(finalUid)!=(preparingAdministrator??scope.Profile))throw new UnauthorizedAccessException("United profile changed");
            if(preparingAdministrator.HasValue)await VerifyUnitedAdministratorAsync(origin,auth,preparingAdministrator.Value,ct).ConfigureAwait(false);
        }
        bool ResumeAllowed(ResumeItem x)=>Guid.TryParse(x.catalog_id,out var id)&&source.TryGetValue(id.ToString("N"),out var row)&&(row.type is "Movie" or "Series");
        var header=JsonSerializer.SerializeToElement(new {schemaVersion=1,server=scope.Server.ToString("N"),profile=scope.Profile.ToString("N"),malAccount=linked,
            languageRevision=catalog.languageRevision,coverage=new[]{"media","cards","collections","search","watch","history","finish","flags","mal","watchlist","resume","localWatchSummary"},
            malConnection=new {connected=connection.Connected,username=connection.Username,malUserId=connection.MalUserId},
            libraries=views,legacyLibraries=legacyLibraries.OrderBy(x=>x,StringComparer.Ordinal).ToArray(),
            carouselRules,
            resume=new {items=resume.items.Where(ResumeAllowed).ToArray(),hidden=resume.hidden.Where(ResumeAllowed).ToArray()},mal=StartupMal(uid,united:capture),pendingMal=JsonSerializer.SerializeToElement(pending,new JsonSerializerOptions(JsonSerializerDefaults.Web))});
        var malProof=BuildUnitedMalProof(uid,capture.Archive(_malArchive,uid));
        var malIds=source.Values.Where(x=>x.anime&&x.mal_id is >0).ToDictionary(x=>Guid.Parse(x.id),x=>x.mal_id!.Value);
        var afterSources=CaptureUnitedExternal(uid);
        var coldAfter=UnitedColdStamp(uid,afterSources);
        var coldPolicyAfter=await UnitedColdPolicyAsync(origin,auth,scope.Profile,ct).ConfigureAwait(false);
        var proof=trace.Seal(before,afterSources?.Stamp(),views,resume,beforeSources?.Stamp(true),afterSources?.Stamp(true),historyEpoch.ManualWatchlist,watchlist,beforeSources?.Stamp(exceptNativeRatings:true),afterSources?.Stamp(exceptNativeRatings:true),historyEpoch.Native,beforeSources?.Stamp(exceptFamily:true),afterSources?.Stamp(exceptFamily:true),historyEpoch.Profile,capture.PendingUnknowns,beforeSources?.Stamp(exceptLanguage:true),afterSources?.Stamp(exceptLanguage:true),flags,source.Values.Where(x=>x.type!="BoxSet").Select(x=>x.id));
        if(proof is not null)proof=proof with {DiagnosticInputs=afterSources};
        if(proof is not null&&beforeSources?.Stamp(exceptMal:true) is { } malIndependent&&malIndependent==afterSources?.Stamp(exceptMal:true))
        {
            var malBytes=(malProof?.Bytes??0)+96L*malIds.Count;
            if(malProof is not null&&proof.EstimatedBytes+malBytes<=8L*1024*1024)
                proof=proof with {MalIndependent=malIndependent,MalProof=malProof,MalIds=malIds,EstimatedBytes=proof.EstimatedBytes+malBytes};
        }
        if(proof is not null&&beforeSources?.Stamp(exceptSharedMetadata:true) is { } nfoIndependent&&nfoIndependent==afterSources?.Stamp(exceptSharedMetadata:true))
            proof=proof with {SharedRevision=sourceEpoch.Shared,NfoIndependent=nfoIndependent,NfoMalIndependent=afterSources?.Stamp(exceptMal:true,exceptSharedMetadata:true)};
        if(ReadUnitedCarouselRules(scope.Profile).GetRawText()!=carouselRules.GetRawText())throw new InvalidOperationException("United carousel preferences changed during projection");
#if UNITED_ENGINE_DEVELOPMENT
        if(trace.NfoObservation is { } nfoObservation)
        {
            var nfoEvidence=nfoObservation.Seal();
            var languageAfter=await ReadUnitedLanguageEvidenceAsync(observedLanguageSnapshot,ct).ConfigureAwait(false);
            if(nfoEvidence is null||languageBefore is null||languageBefore!=languageAfter||
               !ReferenceEquals(flags,observedLanguageSnapshot)||configurationBefore is null||configurationBefore!=UnitedCatalogConfigurationDigest())
                throw new IOException("United external source observation changed");
            input.ExternalEvidence=new(new(scope.Server,scope.Profile),nfoEvidence,languageBefore,configurationBefore);
            input.NfoDependencies=new(new(scope.Server,scope.Profile),nfoEvidence,nfoObservation.VerifiedFiles(),nfoObservation.VerifiedFolders());
            input.NfoPaths=nfoObservation.VerifiedPaths();
            // Resolve the exact ordinary parser result already consumed by
            // search/cards in this request, not a second file read or a
            // reconstructed metadata guess. Missing cache keys fail closed.
            input.NfoConsumption=global::MisioFlix.United.Development.NfoProjectionConsumption.Check(rows,(id,type)=>
            {
                var item=_library.GetItemById(id);
                if(item is null||!trace.Nfos.TryGetValue((item.Path??string.Empty,type,false),out var nfo))return (false,null);
                return (true,nfo is null?null:new global::MisioFlix.United.Development.NfoProjectionFields(
                    nfo.OriginalTitle,nfo.DisplayTitle,nfo.Year,nfo.Plot,nfo.Kind,nfo.Genres.ToArray(),nfo.MalId,nfo.SeasonNumber,nfo.AirYear,nfo.AirSeason));
            },ct,capture.Archive(_malArchive,uid)?.PremiereDates)??throw new IOException("United projected NFO values differ from observed source");
            input.NativeConsumption=global::MisioFlix.United.Development.NativeProjectionConsumption.Check(rows,capture.Native,ct,new(scope.Server,scope.Profile))
                ??throw new IOException("United projected native values differ from observed source");
            foreach(var (id,local) in capture.LocalWatchInputs)
            {
                ct.ThrowIfCancellationRequested();
                if(!capture.Native.TryGetValue(id,out var native)||_library.GetItemById(id) is not BaseItem item||
                   local.NativePlayed!=(Get(Get(native,"UserData"),"Played").ValueKind==JsonValueKind.True)||
                   local.Anime!=(AnimeSourceForItem(_library,item).Length!=0))
                    throw new IOException("United consumed local watch native values differ from observed source");
                foreach(var m in local.Mappings)
                {
                    ct.ThrowIfCancellationRequested();
                    var target=_library.GetItemById(m.Target);
                    if(target is null||!trace.Nfos.TryGetValue((target.Path??string.Empty,m.Type,true),out var nfo)||nfo?.MalId!=m.MalId||
                       (m.Type=="Season"&&(target is not MediaBrowser.Controller.Entities.TV.Season season||season.SeriesId!=local.Root)))
                        throw new IOException("United consumed viewing MAL mapping differs from observed source");
                }
            }
            var sourceFlags=observedLanguageSnapshot.Items.ToDictionary(x=>Guid.Parse(x.Key),x=>
                new global::MisioFlix.United.Development.LanguageSourceRow(Guid.Parse(x.Key),x.Value.pl,x.Value.en,x.Value.partial,x.Value.other_audio,x.Value.other_subtitles));
            input.LanguageConsumption=global::MisioFlix.United.Development.LanguageProjectionConsumption.Check(rows,sourceFlags,ct)
                ??throw new IOException("United projected language values differ from observed source");
        }
#endif
        var finalEpoch=UnitedSourceClock.Current(scope.Profile);
        if(sourceEpoch.Active&&(!finalEpoch.Active||sourceEpoch.Shared!=finalEpoch.Shared||sourceEpoch.Native!=finalEpoch.Native||historyEpoch.Profile!=finalEpoch.Profile))throw new InvalidOperationException("United access or private generation changed during projection");
#if UNITED_ENGINE_DEVELOPMENT
        if(input.NativeObservation is { } nativeObservation)
        {
            if(!preparingAdministrator.HasValue||coldPolicyBefore is null||coldPolicyBefore!=coldPolicyAfter)
                throw new InvalidOperationException("United native observation policy changed or unavailable");
            input.NativeEvidence=nativeObservation.Seal(views.Select(v=>Guid.Parse(v.id)).ToArray())
                ??throw new InvalidOperationException("Incomplete United native listing traversal");
            input.NativeListingShape=new(views.ToArray(),nativeObservation.ReplayKeys());
        }
#endif
        // An administrator's preparation must NEVER become an authorization proof for the target user's token.
        return new(scope,header,rows,preparingAdministrator.HasValue||background?null:proof)
        {
            // A preparation can supply comparison evidence, but only a real
            // user-scoped live verification can promote it to a RAM proof.
            ColdEvidence=SealUnitedColdEvidence(proof,trace,coldBefore,coldAfter,coldPolicyBefore,coldPolicyAfter,memberships,badges,source,capture)
#if UNITED_ENGINE_DEVELOPMENT
            ,ObservedSources=input.NativeObservation is not null
                ?new global::MisioFlix.United.Development.ProducerSourceObservation(new(scope.Server,scope.Profile),
                    input.NativeEvidence??throw new InvalidOperationException("United listing evidence missing"),
                    input.NativeFamilyEvidence??throw new InvalidOperationException("United family evidence missing"),
                    input.NativeResumeEvidence??throw new InvalidOperationException("United resume evidence missing"),
                    input.ExternalEvidence??throw new InvalidOperationException("United external evidence missing"),
                    coldPolicyBefore??throw new InvalidOperationException("United access evidence missing"),
                    new(watchlist,capture.Archive(_malArchive,uid)?.ConsumedArchive,
                        new(historyRoots.Where(x=>x.Value.LastPlayed.HasValue).ToDictionary(x=>x.Key,x=>
                            new global::MisioFlix.United.Development.PlaybackHistoryInput(x.Value.LastPlayed!.Value,
                                x.Value.Summary.State,x.Value.Summary.Count,x.Value.Summary.Round,x.Value.Summary.MalPending,x.Value.Summary.MalStatus)),
                            carouselRules,MisioFlixWatchHistoryService.ObserveStoredPlayback,ObserveStoredCarouselPreferences),
                        capture.Archive(_malArchive,uid)?.PremiereDates??new Dictionary<int,string>(),
                        new(memberships,observedCollectionCounts??throw new IOException("United collection count observation missing")),
                        new(capture.RecommendationInputs,MisioFlixWatchHistoryService.ObserveStoredRecommendation),
                        new(capture.ViewingFactInputs,capture.LocalWatchInputs,capture.ObserveViewingArchive(_malArchive,uid),
                            MisioFlixWatchHistoryService.ObserveStoredViewing,
                            new(capture.PendingCandidates??throw new IOException("United pending MAL candidates missing"),capture.PendingUnknowns,
                                capture.PendingHistoryCandidates??throw new IOException("United pending MAL history candidates missing"),
                                MisioFlixWatchHistoryService.ObserveStoredPendingCandidates))),
                    new(input.NativeConsumption??throw new IOException("United native consumption missing"),
                        input.LanguageConsumption??throw new IOException("United language consumption missing"),
                        input.NfoConsumption??throw new IOException("United NFO consumption missing"),
                        global::MisioFlix.United.Development.EngineStore.VerifyResumeOutput(new(scope.Server,scope.Profile),JsonSerializer.SerializeToElement(resume),header,
                            source.Values.Where(x=>x.type is "Movie" or "Series").ToDictionary(x=>Guid.Parse(x.id),x=>x.type),ct)),
                    resumeObservation!.HistoryProof(MisioFlixWatchHistoryService.ObserveStoredResumeHistory)):null
#endif
        };
    }
}
