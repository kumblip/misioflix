using System.Text.Json;
using System.Text.Json.Nodes;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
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
            if(!_archiveRead){_archive=service.ReadWatchStatuses(userId);_archiveRead=true;}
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
        internal Dictionary<Guid,JsonElement> Native = new();
        // Only accepted native rows from this full projection. Not a shared
        // cache, permission grant or replacement for the final live checks.
        internal UnitedSourceClock.Stamp? DecorationClock;
        private readonly Dictionary<Guid,BaseItem> decorationItems=new();
        internal long DecorationHits,DecorationReads;
        internal void RememberDecorationItem(Guid id,BaseItem item)
        {
            if(DecorationClock is {Active:true}&&Native.ContainsKey(id)&&item.Id==id)
                decorationItems[id]=item;
        }
        internal void ForgetDecorationItem(Guid id)=>decorationItems.Remove(id);
        internal BaseItem? DecorationItem(ILibraryManager library,Guid id)
        {
            if(DecorationClock is {Active:true} captured&&decorationItems.TryGetValue(id,out var item))
            {
                var current=UnitedSourceClock.Current(Profile);
                if(current.Active&&current.Shared==captured.Shared&&current.Native==captured.Native)
                {DecorationHits++;return item;}
                decorationItems.Clear();
            }
            DecorationReads++;
            return library.GetItemById(id);
        }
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

    public async Task<UnitedCatalogPacket> ReadUnitedCatalogAsync(HttpRequest caller,int schemaVersion,string? revision,CancellationToken cancel,bool fresh=false,bool fullCheck=false,bool compactHeader=false,bool headerDelta=false,bool startup=false,Action<string,double>? requestTiming=null)
    {
        // Retry only an exchange abandoned BEFORE projection because the source
        // generation moved. Reauthenticate and capture a fresh ticket, never reuse
        // an authorization result or loop indefinitely on active playback writes.
        try{return await ReadUnitedCatalogCoreAsync(caller,schemaVersion,revision,cancel,fresh,fullCheck,compactHeader,headerDelta,startup,requestTiming).ConfigureAwait(false);}
        catch(UnitedProjectionSupersededException)
        {
            cancel.ThrowIfCancellationRequested();
            return await ReadUnitedCatalogCoreAsync(caller,schemaVersion,revision,cancel,fresh,fullCheck,compactHeader,headerDelta,startup,requestTiming).ConfigureAwait(false);
        }
    }
    // Factory isolates the deferred write from the caller's closure: only
    // immutable generation values and a profile GUID cross the request boundary.
    private static Func<bool> UnitedInitialSaveGuard(Guid profile,UnitedSourceClock.Stamp clock,UnitedSourceClock.Notification ticket)
        =>()=>Plugin.Instance?.Configuration.Enabled==true&&UnitedSourceClock.Current(profile)==clock&&UnitedSourceClock.Ticket(profile)==ticket;

    private async Task<UnitedCatalogPacket> ReadUnitedCatalogCoreAsync(HttpRequest caller,int schemaVersion,string? revision,CancellationToken cancel,bool fresh,bool fullCheck,bool compactHeader,bool headerDelta,bool startup,Action<string,double>? requestTiming)
    {
        var diagnostic=MisioFlixDiagnostics.Begin("unitedSync");
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        void Observe(string operation,double ms){if(diagnostic is long gen){MisioFlixDiagnostics.Complete(operation,gen,ms,false);requestTiming?.Invoke(operation,ms);}}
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
            patchColdRows:fullCheck?null:(evidence,baseline,ct)=>TryUnitedColdMetadataPatchAsync(caller,origin,auth,uid,scope,input,evidence,baseline,ct),
            deferInitialSaveGuard:startup&&revision is null&&!fresh&&!fullCheck&&accessClock.Active?UnitedInitialSaveGuard(user,accessClock,initialTicket):null).ConfigureAwait(false);
        // A joined or queued response is not a permission lease: a policy or
        // library change during this request invalidates publication even if
        // another worker prepared the packet before that change.
        var endClock=UnitedSourceClock.Current(user);
        if(accessClock.Active&&(!endClock.Active||accessClock.Shared!=endClock.Shared||accessClock.Native!=endClock.Native||accessClock.ManualWatchlist!=endClock.ManualWatchlist))throw new InvalidOperationException("United access generation changed during exchange");
        // All normal United reads use the durable MAL database. The hosted
        // seven-day scheduler and explicit refresh are the only pull triggers.
        // Do not reopen SQLite while the first derived transaction is running.
        // A later ordinary exchange confirms the actual durable head.
        var durable=!packet.SaveDeferred&&UnitedStore().IsDurable(scope,packet.Revision);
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

    private async Task<UnitedCatalogProjection> BuildUnitedProjectionAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedInputPages input,CancellationToken ct,Guid? preparingAdministrator=null,bool background=false)
    {
        var phaseStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        void Phase(string name){input.Time(name,phaseStarted);phaseStarted=System.Diagnostics.Stopwatch.GetTimestamp();}
        await EnsureLanguageIndexAsync(ct).ConfigureAwait(false);
        using var trace=new UnitedSourceTrace();
        var sourceEpoch=UnitedSourceClock.Current(scope.Profile);
        var carouselRules=ReadUnitedCarouselRules(scope.Profile);
        var beforeSources=CaptureUnitedExternal(uid);
        var before=beforeSources?.Stamp();input.Prepare(before);
        var coldBefore=UnitedColdStamp(uid,beforeSources);
        var coldPolicyBefore=await UnitedColdPolicyAsync(origin,auth,scope.Profile,ct).ConfigureAwait(false);
        var capture=new UnitedCapture { Caller=caller,Authenticated=(origin,auth,uid),Profile=scope.Profile,Input=input,DecorationClock=sourceEpoch };
        var connection=await _mal.ReadLocalConnectionAsync(uid,ct).ConfigureAwait(false);var linked=connection.MalUserId??0;
        // Exactly one full media projection. Other queries below obtain only
        // memberships/resume facts; they do not fetch another media catalogue.
        Phase("unitedProjectionSetup");
        var catalog=await ReadForAuthenticatedUserAsync(caller,ct,carouselFacts:true,united:capture).ConfigureAwait(false);
        if(capture.Profile!=scope.Profile||catalog.items.Count>UnitedCatalogStore.MaxRows)throw new UnauthorizedAccessException("United scope changed");
        Phase("unitedProjectionMedia");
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
        string ShelfPath(HomeLibrary view,int offset)=>$"Items?UserId={Uri.EscapeDataString(uid)}&ParentId={view.id}&Recursive=false&CollapseBoxSetItems=false&EnableImages=false&EnableUserData=false&EnableTotalRecordCount=false&SortBy=SortName&SortOrder=Ascending&StartIndex={offset}&Limit=400";
        foreach(var wave in views.Chunk(input.Shared is null?3:1))
        {
            // The first native page for each independent library can be read in
            // parallel. Take() runs before the first await in each call; trace,
            // pagination and all source/capture mutations remain sequential.
            var first=wave.Select(view=>ReadUnitedPageRawAsync(origin,ShelfPath(view,0),auth,ct,input)).ToArray();
            try
            {
                await Task.WhenAll(first).ConfigureAwait(false);
                for(var viewIndex=0;viewIndex<wave.Length;viewIndex++)
                {
                    var view=wave[viewIndex];
                    ct.ThrowIfCancellationRequested();var direct=new HashSet<string>(StringComparer.Ordinal);var seen=new HashSet<Guid>();var offset=0;var incompatible=false;
                    while(true)
                    {
                        using var page=offset==0?TraceUnitedPage(ShelfPath(view,0),first[viewIndex].Result):await ReadUnitedPageAsync(origin,ShelfPath(view,offset),auth,ct,input).ConfigureAwait(false);
                        var items=Get(page.RootElement,"Items");if(items.ValueKind!=JsonValueKind.Array)throw new HttpRequestException("Invalid United view membership");
                        var count=items.GetArrayLength();if(count==0)break;var seenBefore=seen.Count;
                        foreach(var item in items.EnumerateArray())
                        {
                            if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!seen.Add(id))continue;
                            var type=Text(Get(item,"Type"));var key=id.ToString("N");
                            if(type=="Folder")type=AnimeFolderMediaType(_library.GetItemById(id)?.Path);
                            if(view.category=="collections"?type!="BoxSet":type is not ("Movie" or "Series"))continue;
                            if(!source.TryGetValue(key,out var row)||row.type!=type||view.category=="anime"&&!row.anime)
                            {
                                var extra=new UnitedCapture {Caller=caller,Authenticated=(origin,auth,uid),Profile=scope.Profile,Input=input};
                                var scoped=await ReadForAuthenticatedUserAsync(caller,ct,libraryId:Guid.Parse(view.id),carouselFacts:true,united:extra,targetItem:id).ConfigureAwait(false);
                                var replacement=scoped.items.FirstOrDefault(x=>SameGuid(x.id,id)&&x.type==type);
                                if(replacement is null||!extra.Native.TryGetValue(id,out var native)||view.category=="anime"&&!replacement.anime){incompatible=true;continue;}
                                replacement.id=key;replacement.library_ids=replacement.library_ids.Concat(row?.library_ids??new List<string>()).Append(view.id).Where(byView.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.Ordinal).ToList();
                                if(capture.Native.ContainsKey(id))capture.Native[id]=native;else capture.AddNative(id,native);
                                capture.ForgetDecorationItem(id); // a newly scoped DTO must not reuse an older local object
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
            }
            finally
            {
                // Also dispose successful responses when another page in the wave fails.
                foreach(var firstPage in first)if(firstPage.IsCompletedSuccessfully)firstPage.Result.Dispose();
            }
        }
        Phase("unitedProjectionShelves");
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
        Phase("unitedProjectionImport");
        var historyEpoch=UnitedSourceClock.Current(scope.Profile);
        var watchlist=_history.ReadWatchlist(scope.Profile);
        var historyRoots=_history.ReadPlaybackRoots(scope.Profile);
        var factsCatalog=catalog with { items=source.Values.Where(x=>x.type!="BoxSet"&&Text(Get(capture.Native[Guid.Parse(x.id)],"Type"))!="Folder").Select(x=>x.CopyForFacts()).ToList() };
        var factsResponse=JsonSerializer.SerializeToElement(await ReadCarouselFactsAsync(caller,ct,factsCatalog,capture,watchlist,historyRoots).ConfigureAwait(false));
        var facts=Get(factsResponse,"items").EnumerateArray().ToDictionary(x=>Text(Get(x,"id")),x=>x,StringComparer.Ordinal);
        Phase("unitedProjectionFacts");
        var resume=input.Resume??await ReadResumeAsync(origin,auth,uid,ct).ConfigureAwait(false);input.Resume=null;
        Phase("unitedProjectionResume");
        var watch=await ReadRecommendationWatchStatusesAsync(caller,ct,united:capture,sharedResume:resume).ConfigureAwait(false);
        Phase("unitedProjectionWatch");
        var localWatch=(await ReadLocalWatchStatusesAsync(caller,"",ct,includeNative:true,summaryOnly:true,united:capture).ConfigureAwait(false)).ToDictionary(x=>x.id,StringComparer.Ordinal);
        if(historyEpoch!=UnitedSourceClock.Current(scope.Profile))throw new InvalidOperationException("United private generation changed during projection");
        Phase("unitedProjectionLocalWatch");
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
        Phase("unitedProjectionRelations");
        var badges=await ReadCollectionMembershipAsync(origin,auth,uid,roots.Select(x=>Guid.Parse(x.id)),ct,memberships).ConfigureAwait(false);
        Phase("unitedProjectionBadges");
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
        Phase("unitedProjectionPending");
        input.Work("unitedProjectionDecorationHits",capture.DecorationHits);
        input.Work("unitedProjectionDecorationReads",capture.DecorationReads);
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
        Phase("unitedProjectionRows");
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
        Phase("unitedProjectionFinal");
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
        var finalEpoch=UnitedSourceClock.Current(scope.Profile);
        if(sourceEpoch.Active&&(!finalEpoch.Active||sourceEpoch.Shared!=finalEpoch.Shared||sourceEpoch.Native!=finalEpoch.Native||historyEpoch.Profile!=finalEpoch.Profile))throw new InvalidOperationException("United access or private generation changed during projection");
        // An administrator's preparation must NEVER become an authorization proof for the target user's token.
        var projection=new UnitedCatalogProjection(scope,header,rows,preparingAdministrator.HasValue||background?null:proof)
        {
            // A preparation can supply comparison evidence, but only a real
            // user-scoped live verification can promote it to a RAM proof.
            ColdEvidence=SealUnitedColdEvidence(proof,trace,coldBefore,coldAfter,coldPolicyBefore,coldPolicyAfter,memberships,badges,source,capture)
        };
        Phase("unitedProjectionEvidence");
        return projection;
    }
}
