using System.Text.Json;
using Microsoft.AspNetCore.Http;
#if UNITED_ENGINE_DEVELOPMENT
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MisioFlix.United.Development;
#endif

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    private static readonly SemaphoreSlim UnitedPreparationGate=new(1,1);
    private async Task EnsureUnitedDatabaseStorageAsync(CancellationToken cancel)
    {
        await _backup.EnsureUnitedMigrationBackupAsync(cancel).ConfigureAwait(false);
        await UnitedStore().EnsureReleaseBackupAsync(typeof(Plugin).Assembly.GetName().Version!.ToString(),cancel).ConfigureAwait(false);
    }
    private async Task VerifyUnitedAdministratorAsync(Uri origin,string auth,Guid expected,CancellationToken cancel)
    {
        using var me=await GetJsonAsync(origin,"Users/Me",auth,cancel).ConfigureAwait(false);
        if(!Guid.TryParse(Text(Get(me.RootElement,"Id")),out var id)||id!=expected||Get(Get(me.RootElement,"Policy"),"IsAdministrator").ValueKind!=JsonValueKind.True)
            throw new UnauthorizedAccessException("United preparation requires administrator");
    }
    private static string PreparedDomain(Guid server)=>"prepared-mal:"+server.ToString("N");
    private sealed record PreparedMal(int Account);
    private void EnsurePreparedMarkers(UnitedCatalogStore db,Guid server)
    {
        db.ImportSource(PreparedDomain(server),()=>
        {
            var folder=Path.Combine(Path.GetDirectoryName(_homePreferencesPath)!,"united-database-preparation-v1",server.ToString("N"));
            var rows=new List<UnitedCatalogStore.SourceRow>();
            if(!Directory.Exists(folder))return rows;
            foreach(var path in Directory.EnumerateFiles(folder,"*.json"))
            {
                if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out var profile)||profile==Guid.Empty)continue;
                try
                {
                    var record=JsonSerializer.Deserialize<PreparedMal>(File.ReadAllText(path));
                    if(record is not null&&record.Account>=0)rows.Add(UnitedCatalogStore.Source(profile,"state",record));
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){/* A bad legacy marker simply requires another MAL verification. */}
            }
            return rows;
        });
    }
    private bool PreparedForMal(UnitedCatalogStore db,Guid server,Guid profile,int account)
    {
        EnsurePreparedMarkers(db,server);
        var row=db.ReadSourceRecord(PreparedDomain(server),profile.ToString("N"),"state");
        return row is not null&&UnitedCatalogStore.ReadSourceValue<PreparedMal>(row).Account==account;
    }
    private void MarkPrepared(UnitedCatalogStore db,Guid server,Guid profile,int account,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();EnsurePreparedMarkers(db,server);
        db.WriteSource(PreparedDomain(server),new[]{UnitedCatalogStore.Source(profile,"state",new PreparedMal(account))});
    }
#if UNITED_ENGINE_DEVELOPMENT
    // Expose only fixed internal reason codes and a method name, never
    // raw exception messages (which can contain paths or request details).
    private static string PreparationFailure(Exception ex)
    {
        var reason=ex.Message switch
        {
            "United private generation changed during projection"=>"private-generation",
            "United access or private generation changed during projection"=>"access-generation",
            "United source generation changed"=>"source-generation",
            "Preparation receipt superseded"=>"preparation-receipt-superseded",
            "Preparation receipt invalid"=>"preparation-receipt-invalid",
            "Preparation receipt head mismatch"=>"preparation-receipt-head-mismatch",
            "United experimental observation superseded"=>"preparation-observation-superseded",
            "United experimental observation or journal superseded"=>"preparation-observation-superseded",
            "United experimental observation unavailable"=>"preparation-observation-unavailable",
            "United experimental observation incomplete"=>"preparation-observation-incomplete",
            "United owned or MAL source observation incomplete"=>"preparation-owned-source-incomplete",
            "United owned source observation changed"=>"preparation-owned-source-changed",
            "United MAL archive observation changed"=>"preparation-mal-archive-changed",
            "United MAL link observation changed"=>"preparation-mal-link-changed",
            "United carousel preferences changed during projection"=>"carousel-preferences",
            "United watchlist reconciliation busy"=>"watchlist-busy",
            "Incomplete United resume observation"=>"resume-observation",
            "Incomplete United family observation"=>"family-observation",
            "Incomplete United native listing traversal"=>"listing-observation",
            "United native observation policy changed or unavailable"=>"native-policy",
            "United resume fallback observation missing"=>"resume-fallback",
            "United resume history observation incomplete"=>"resume-history",
            "United collection observation incomplete"=>"collection-observation",
            "United episode identity unavailable"=>"episode-identity",
            "United projected language values differ from observed source"=>"language-projection",
            "United projected NFO values differ from observed source"=>"nfo-projection",
            "United projected native values differ from observed source"=>"native-projection",
            "United consumed MAL premiere dates differ from stored source"=>"mal-premiere-consumption",
            "United native common metadata changed or incomplete"=>"native-metadata",
            "Shared family preparation has stale profile receipt"=>"shared-family-stale-receipt",
            "Shared family preparation invalid"=>"shared-family-invalid",
            "United shared observation unavailable"=>"shared-observation-unavailable",
            "United shared family or NFO candidates changed"=>"shared-observation-changed",
            "United shared external source changed"=>"shared-external-changed",
            "United final external source changed"=>"final-external-changed",
            "United final external configuration changed"=>"final-external-configuration-changed",
            "United final external language changed"=>"final-external-language-changed",
            "United final external NFO coverage differs"=>"final-external-changed",
            "United native resume recheck superseded"=>"native-resume-recheck-superseded",
            "United private source observation superseded"=>"private-source-superseded",
            "United final preparation superseded"=>"final-preparation-superseded",
            "United final preparation profile registry changed"=>"profile-set-changed",
            "United final native listing changed"=>"final-native-listing-changed",
            "United final native listing coverage differs"=>"final-native-listing-coverage",
            "United final native family changed"=>"final-native-family-changed",
            "United final native family coverage differs"=>"final-native-family-coverage",
            "United final access policy changed"=>"final-access-policy-changed",
            "United final access policy coverage differs"=>"final-access-policy-coverage",
            "United final access policy unavailable"=>"final-access-policy-changed",
            "United native metadata staging superseded"=>"native-metadata-superseded",
            "United native metadata durable evidence superseded"=>"native-metadata-superseded",
            "United checkpoint publication gate inconsistent"=>"publication-gate-inconsistent",
            "United shared metadata content differs"=>"shared-metadata-content",
            "United shared metadata coverage differs"=>"shared-metadata-coverage",
            "United NFO watcher coverage count differs"=>"nfo-watcher-count",
            "United NFO source changed after profile preparation"=>"nfo-recheck-changed",
            "United external source observation changed"=>"external-observation-changed",
            "United profiles changed"=>"profile-set-changed",
            "Shared family preparation superseded"=>"shared-family-superseded",
            "Private dependency preparation superseded"=>"private-dependency-superseded",
            "United shared family preparation superseded"=>"shared-family-superseded",
            "United shared external preparation superseded"=>"shared-external-superseded",
            "United private consumption receipt missing or superseded"=>"private-consumption-superseded",
            "United consumed watchlist differs from stored source"=>"watchlist-consumption",
            "United projected watchlist differs from stored source"=>"watchlist-projection",
            "United consumed MAL archive differs from stored source"=>"mal-consumption",
            "United projected MAL archive differs from stored source"=>"mal-projection",
            "United consumed history differs from stored source"=>"history-consumption",
            "United projected history differs from stored source"=>"history-projection",
            "United consumed carousel preferences differ from stored source"=>"preferences-consumption",
            "United projected carousel preferences differ from stored source"=>"preferences-projection",
            "United projected collection values differ from observed source"=>"collection-projection",
            "United collection count observation invalid"=>"collection-count",
            "United consumed recommendation history differs from stored source"=>"recommendation-history",
            "United projected recommendation differs from source"=>"recommendation-projection",
            "United recommendation coverage differs from source"=>"recommendation-coverage",
            "United consumed viewing history differs from stored source"=>"viewing-history",
            "United consumed viewing archive differs from stored source"=>"viewing-archive",
            "United consumed viewing MAL mapping differs from observed source"=>"viewing-mal-mapping",
            "United consumed viewing comparisons differ from source"=>"viewing-comparisons",
            "United projected viewing facts differ from source"=>"viewing-facts",
            "United projected local watch differs from source"=>"local-watch",
            "United projected viewing coverage differs from source"=>"viewing-coverage",
            "United preparation coverage mismatch"=>"coverage-mismatch",
            "United projected resume differs from observed output"=>"resume-output-projection",
            "United final resume replay output differs"=>"final-resume-output",
            "United final resume replay budget exceeded"=>"final-resume-output-budget",
            "United independent resume replay differs"=>"resume-replay",
            "United projected pending MAL differs from source"=>"pending-mal-output",
            "United pending MAL candidate differs from source"=>"pending-mal-candidate",
            "Missing United card"=>"missing-card",
            _=>null
        };
        var site=ex.TargetSite?.Name;
        return ex.GetType().Name+(reason is not null?":"+reason:site is not null?":"+site:"");
    }
    private SharedFamilyInventory ReadSharedFamilyInventory(Guid server,CancellationToken cancel,Action<BaseItem,SharedFamilyNode>? observe=null)
    {
        cancel.ThrowIfCancellationRequested();
        // Native host query WITHOUT a user: no union of ACL-filtered rows.
        // Query count is independent of the returned bounded item array.
        var result=_library.GetItemsResult(new InternalItemsQuery
        {
            Recursive=true,IncludeItemTypes=new[]{BaseItemKind.Movie,BaseItemKind.Series,BaseItemKind.Season,BaseItemKind.Episode},
            Limit=SharedFamilyInventory.Limit+1,EnableTotalRecordCount=true,CollapseBoxSetItems=false
        });
        var nodes=new List<SharedFamilyNode>();
        foreach(var item in result.Items)
        {
            cancel.ThrowIfCancellationRequested();
            SharedFamilyNode node=item switch
            {
                Movie m=>new(m.Id,ItemAddressKind.Movie,m.Id),
                Series s=>new(s.Id,ItemAddressKind.Series,s.Id),
                Season s=>new(s.Id,ItemAddressKind.Season,s.SeriesId),
                Episode e=>new(e.Id,ItemAddressKind.Episode,e.SeriesId,e.SeasonId),
                _=>throw new IOException("Unsupported native family item")
            };
            nodes.Add(node);observe?.Invoke(item,node);
        }
        return SharedFamilyInventory.Create(new(server,Guid.Empty),result.TotalRecordCount,nodes,cancel)
            ??throw new IOException("Incomplete native server family inventory");
    }
#endif
    public async Task<object> PrepareUnitedDatabaseAsync(HttpRequest caller,bool refresh,CancellationToken cancel)
    {
        var (origin,auth,uid)=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);var administrator=Guid.Parse(uid);
        await VerifyUnitedAdministratorAsync(origin,auth,administrator,cancel).ConfigureAwait(false);
        if(!await UnitedPreparationGate.WaitAsync(0,cancel).ConfigureAwait(false))throw new InvalidOperationException("Przygotowywanie bazy United już trwa.");
        try
        {
            await EnsureUnitedDatabaseStorageAsync(cancel).ConfigureAwait(false);
            using var info=await GetJsonAsync(origin,"System/Info/Public",auth,cancel).ConfigureAwait(false);
            if(!Guid.TryParse(Text(Get(info.RootElement,"Id")),out var server)||server==Guid.Empty)throw new InvalidOperationException("Unknown server identity");
            _history.PrepareUnitedSources();
            await HomePreferencesGate.WaitAsync(cancel).ConfigureAwait(false);
            try{await ReadHomePreferencesFileAsync(cancel).ConfigureAwait(false);}finally{HomePreferencesGate.Release();}
            var profiles=_users.GetUsers().Select(u=>u.Id).Distinct().ToArray();
            var store=UnitedStore();var results=new List<(Guid Profile,string? Revision,int Records,string? Error)>();
            var malRefreshed=0;var malErrors=0;var sharedInput=new UnitedSharedInput();
#if UNITED_ENGINE_DEVELOPMENT
            var nativeFamilies=new List<object>();var nativeResume=new List<object>();var externalSources=new List<object>();
            var familyShapes=new Dictionary<Guid,UnitedNativeFamilyShape>();long familyShapeRows=0;
            var listingShapes=new Dictionary<Guid,UnitedNativeListingShape>();long listingQueries=0;
            var profileNfos=new List<ProfileNfoObservation>();
            var languageConsumption=new List<LanguageProjectionAudit>();
            var nfoConsumption=new List<NfoProjectionAudit>();
            var nativeConsumption=new List<NativeProjectionAudit>();
            var resumeOutputs=new List<ResumeOutputAudit>();
            var privateConsumption=new List<PrivateConsumptionAudit>();
            var profileNfoPaths=new HashSet<string>(NfoWatcherCoverageCheck.PathComparer);
#endif
            foreach(var profile in profiles)
            {
                cancel.ThrowIfCancellationRequested();await VerifyUnitedAdministratorAsync(origin,auth,administrator,cancel).ConfigureAwait(false);
                var user=profile.ToString("N");var scope=new UnitedCatalogScope(server,profile);int account;string? malError=null;
                try{account=_mal.LinkedMalAccountId(user);foreach(var legacy in _mal.ArchivedAccounts(user))_= _mal.ReadLocalArchive(user,legacy);}catch(Exception ex) when(ex is not OperationCanceledException){results.Add((profile,null,0,"MAL: "+ex.GetType().Name));malErrors++;continue;}
                try
                {
                    if(account>0&&(refresh||!PreparedForMal(store,server,profile,account)||_malArchive.ReadWatchStatuses(user)?.Complete!=true))
                    {await _malArchive.RefreshNowAsync(user,cancel).ConfigureAwait(false);malRefreshed++;}
                }
                catch(Exception ex) when(ex is not OperationCanceledException){malErrors++;malError="MAL: "+ex.GetType().Name;}
                try
                {
                    var backgroundTicket=UnitedSourceClock.BackgroundTicket(profile);
                    var input=new UnitedInputPages{Shared=sharedInput};
#if UNITED_ENGINE_DEVELOPMENT
                    input.NativeObservation=new(new global::MisioFlix.United.Development.Scope(server,profile));
#endif
                    var saved=await store.PrepareDurableAsync(scope,ct=>BuildUnitedProjectionAsync(caller,origin,auth,user,scope,input,ct,administrator),cancel
#if UNITED_ENGINE_DEVELOPMENT
                        ,stageReadIndices:true,observeMalLink:()=>_mal.ReadUnitedMalLinkForObservation(user)
#endif
                        ).ConfigureAwait(false);
#if UNITED_ENGINE_DEVELOPMENT
                    if(input.NativeEvidence is null||input.NativeFamilyEvidence is not { } family||input.NativeResumeEvidence is not { } resume||input.ExternalEvidence is not { } external)
                        throw new IOException("United native or external source evidence missing");
                    var listingShape=input.NativeListingShape??throw new IOException("United native listing shape missing");
                    listingQueries+=listingShape.Queries.Length;
                    if(listingQueries>131072)throw new IOException("United native listing query budget exceeded");
                    listingShapes.Add(profile,listingShape);
                    var familyShape=input.NativeFamilyShape??throw new IOException("United native family shape missing");
                    familyShapeRows+=(long)familyShape.Roots.Count+familyShape.Seasons.Count;
                    if(familyShapeRows>2000000)throw new IOException("United native family shape budget exceeded");
                    familyShapes.Add(profile,familyShape);
                    profileNfos.Add(input.NfoDependencies??throw new IOException("United profile NFO dependencies missing"));
                    languageConsumption.Add(input.LanguageConsumption??throw new IOException("United language consumption missing"));
                    nfoConsumption.Add(input.NfoConsumption??throw new IOException("United NFO consumption missing"));
                    nativeConsumption.Add(input.NativeConsumption??throw new IOException("United native consumption missing"));
                    profileNfoPaths.UnionWith(input.NfoPaths??throw new IOException("United profile NFO paths missing"));
                    if(profileNfoPaths.Count>SharedExternalInventory.Limit)throw new IOException("United NFO path budget exceeded");
                    externalSources.Add(new{profile,nfoCandidates=external.Nfo.Candidates,nfoPresent=external.Nfo.Present,languageRecords=external.Language.Count,languageFilePresent=external.Language.FilePresent});
                    nativeFamilies.Add(new{profile,episodes=family.Episodes,collectionRoots=family.CollectionRoots,collectionEdges=family.CollectionEdges});
                    nativeResume.Add(new{profile,resumeRows=resume.ResumeRows,fallbackRows=resume.FallbackRows,nextUpRows=resume.NextUpRows,historyCandidates=resume.HistoryCandidates,historyAuthorized=resume.HistoryAuthorized,hiddenRoots=resume.HiddenRoots,removedRoots=resume.RemovedRoots,replayVerified=resume.ReplayVerified});
#endif
                    sharedInput.Reuse=true;
                    // A change of linked account during preparation must not mark the new account ready.
                    if(saved.IncompatibleLibraries>0)malError=(malError is null?"":malError+"; ")+"Niepełne biblioteki: "+saved.IncompatibleLibraries;
                    if(malError is null&&account==_mal.LinkedMalAccountId(user))MarkPrepared(store,server,profile,account,cancel);
                    else if(malError is null)malError="Zmieniono konto MAL.";
                    results.Add((profile,saved.Revision,saved.Count,malError));
                    if(malError is null)UnitedBackgroundState.Mark(scope,backgroundTicket);
                    UnitedSourceClock.NotifyProfile(profile,"united-prepared");
                }
                catch(Exception ex) when(ex is not OperationCanceledException)
                {
#if UNITED_ENGINE_DEVELOPMENT
                    results.Add((profile,null,0,PreparationFailure(ex)));
#else
                    results.Add((profile,null,0,ex.GetType().Name));
#endif
                }
            }
            // A later write or concurrent profile change must not make an incomplete batch appear successful.
            var report=results.Select(row=>new{profile=row.Profile,records=row.Records,ready=row.Revision is not null&&store.IsDurable(new(server,row.Profile),row.Revision),error=row.Error}).ToArray();
            await VerifyUnitedAdministratorAsync(origin,auth,administrator,cancel).ConfigureAwait(false);
            var profileSetChanged=!profiles.ToHashSet().SetEquals(_users.GetUsers().Select(u=>u.Id));
            var complete=!profileSetChanged&&report.Length>0&&report.All(x=>x.ready&&x.error is null);
#if UNITED_ENGINE_DEVELOPMENT
            SharedFamilyStageSummary? sharedFamily=null;string? sharedFamilyError=null;
            PrivateDependencyStageSummary[] privateDependencies=[];SharedExternalSummary? sharedExternal=null;
            NfoWatcherCoverage? watcherCoverage=null;
            SharedNativeMetadataAudit? nativeMetadata=null;
            PreparationCoverageSummary? coverage=null;FinalPreparationAudit? finalAudit=null;CheckpointPublicationGate? publicationGate=null;
            bool publicationBaselineCaptured=false;
            PreparedSourceRecheck? sourceRecheck=null;
            OwnedPublicationSummary? ownedPublication=null;
            NativeMalPublicationSummary? nativeMalPublication=null;
            CombinedPublicationSummary? combinedPublication=null;
            ExternalPublicationSummary? externalPublication=null;
            int recheckedPolicies=0,recheckedFamilies=0,recheckedListings=0,recheckedPending=0;
            int finalExternalFiles=0,finalLanguageRecords=0;bool finalExternalChecked=false;
            int replayFullPages=0,replayLightPages=0,replayTargetedPages=0;
            if(complete)
            {
                try
                {
                    var current=MisioFlixUnitedChanges.CaptureEngineObservationGuard(server)
                        ??throw new IOException("United shared observation unavailable");
                    if(!profiles.ToHashSet().SetEquals(_users.GetUsers().Select(u=>u.Id)))
                        throw new IOException("United profiles changed");
                    if(!store.SynchronizeEngineRegistry(server,profiles,current,cancel))
                    {
                        if(!current())throw new IOException("United shared family or NFO candidates changed");
                        throw new IOException("United native registry changed or incomplete");
                    }
                    if(!profiles.ToHashSet().SetEquals(_users.GetUsers().Select(u=>u.Id)))
                        throw new IOException("United profiles changed");
                    if(!current())throw new IOException("United shared family or NFO candidates changed");
                    var expected=store.SharedPreparationState(server);
                    var config=UnitedCatalogConfigurationDigest()??throw new IOException("United configuration unavailable");
                    var languageSnapshot=_languageIndex;
                    var language=await ReadUnitedLanguageEvidenceAsync(languageSnapshot,cancel).ConfigureAwait(false)
                        ??throw new IOException("United shared language observation unavailable");
                    var nfos=new NfoContentObservation(cancel);var candidates=new HashSet<NativeNfoCandidate>();
                    var repeatedCandidates=new HashSet<NativeNfoCandidate>();
                    int missing=0,repeatedMissing=0;
                    bool Observe(BaseItem item,SharedFamilyNode node,HashSet<NativeNfoCandidate> target,bool read)
                    {
                        if(string.IsNullOrWhiteSpace(item.Path)||!Path.IsPathFullyQualified(item.Path))return false;
                        var type=node.Kind.ToString();
                        var paths=NfoCandidates(item.Path,type);
                        if(paths.Count==0)return false;
                        foreach(var path in paths)
                        {
                            cancel.ThrowIfCancellationRequested();
                            if(read)nfos.Track(path);
                            target.Add(new(node.Id,NfoContentObservation.PathDigest(path)));
                            if(target.Count>SharedExternalInventory.Limit)throw new IOException("United NFO dependency budget exceeded");
                        }
                        return true;
                    }
                    var nativeFields=new Dictionary<Guid,string>();var repeatedFields=new Dictionary<Guid,string>();
                    var coreFields=new Dictionary<Guid,string>();var repeatedCore=new Dictionary<Guid,string>();
                    static string Core(BaseItem item,SharedFamilyNode node)=>SharedMetadataConsumption.Core(node.Kind.ToString(),item.Name,item.Overview,
                        item.Genres,item.ProductionYear?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        item.DateCreated.ToString("O",System.Globalization.CultureInfo.InvariantCulture),item.RunTimeTicks,item.CommunityRating);
                    // Selected shared fields from native objects. No user
                    // data, path or credentials are hashed or retained.
                    static string Metadata(BaseItem item)=>ProjectionRowCodec.Hash(JsonSerializer.Serialize(
                        new{item.Name,item.Overview,item.Genres,item.DateCreated,item.ProductionYear,item.CommunityRating,
                            item.RunTimeTicks,item.IndexNumber,item.ParentIndexNumber,item.OriginalTitle}));
                    var inventory=ReadSharedFamilyInventory(server,cancel,(item,node)=>{
                        if(!Observe(item,node,candidates,true))missing++;
                        nativeFields.Add(node.Id,Metadata(item));coreFields.Add(node.Id,Core(item,node));
                    });
                    var repeated=ReadSharedFamilyInventory(server,cancel,(item,node)=>{
                        if(!Observe(item,node,repeatedCandidates,false))repeatedMissing++;
                        repeatedFields.Add(node.Id,Metadata(item));repeatedCore.Add(node.Id,Core(item,node));
                    });
                    nativeMetadata=SharedNativeMetadataAudit.Compare(inventory,nativeFields,repeatedFields,cancel)
                        ??throw new IOException("United native common metadata changed or incomplete");
                    if(SharedNativeMetadataAudit.Compare(inventory,coreFields,repeatedCore,cancel) is null||
                       inventory.Fingerprint!=repeated.Fingerprint||missing!=repeatedMissing||!candidates.SetEquals(repeatedCandidates)||
                       nfos.Seal() is null||!current())throw new IOException("United shared family or NFO candidates changed");
                    var languageAfter=await ReadUnitedLanguageEvidenceAsync(languageSnapshot,cancel).ConfigureAwait(false);
                    if(languageAfter!=language||config!=UnitedCatalogConfigurationDigest())throw new IOException("United shared external source changed");
                    var languageRows=languageSnapshot.Items.Select(x=>new LanguageSourceRow(Guid.Parse(x.Key),x.Value.pl,x.Value.en,x.Value.partial,x.Value.other_audio,x.Value.other_subtitles)).ToArray();
                    var externalInventory=SharedExternalInventory.Build(inventory,candidates,nfos.VerifiedFiles(),profileNfos,
                        language,languageRows,config,missing,cancel);
                    profileNfoPaths.UnionWith(nfos.VerifiedPaths());
                    if(profileNfoPaths.Count>SharedExternalInventory.Limit)throw new IOException("United NFO path budget exceeded");
                    // Recheck the union, including profile-only folder
                    // classifier inputs that may not be native family paths.
                    var expectedFiles=externalInventory.Edges.Where(e=>e.Kind==SharedExternalKind.Nfo)
                        .Select(e=>new NfoObservedFile(e.Source,e.Content)).Distinct().ToArray();
                    // Recheck this complete union at the final staging boundary,
                    // AFTER the native and policy replay, not before it.
                    await VerifyUnitedAdministratorAsync(origin,auth,administrator,cancel).ConfigureAwait(false);
                    if(!profiles.ToHashSet().SetEquals(_users.GetUsers().Select(u=>u.Id)))throw new IOException("United profiles changed");
                    // Repeat the actual native user-scoped traversal, including
                    // every terminal page, authorized history lookup and output
                    // replay. Run outside the SQLite writer, under the same
                    // administrator authorization and observation guard.
                    var repeatedResume=new Dictionary<Guid,NativeResumeReplayOutput>();long replayOutputBytes=0;
                    var repeatedResumeHistory=new Dictionary<Guid,ResumeHistoryProof>();long replayHistoryRecords=0;
                    var repeatedPending=new Dictionary<Guid,PendingMalReplay>();long pendingReplayBytes=0,pendingReplayRecords=0;
                    var repeatedFamilies=new Dictionary<Guid,NativeFamilyEvidence>();
                    var repeatedListings=new Dictionary<Guid,NativeListingEvidence>();
                    var repeatedMetadata=new Dictionary<Guid,SharedMetadataReplay>();long repeatedMetadataRecords=0;
                    var replayShared=new UnitedSharedInput();
                    foreach(var profile in profiles)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if(!current())throw new IOException("United native resume recheck superseded");
                        await VerifyUnitedAdministratorAsync(origin,auth,administrator,cancel).ConfigureAwait(false);
                        var observation=new NativeResumeObservation(new(server,profile),
                            id=>_library.GetItemById(id) is MediaBrowser.Controller.Entities.TV.Episode ep?ep.SeriesId:null);
                        await ReadResumeAsync(origin,auth,profile.ToString("N"),cancel,observation:observation).ConfigureAwait(false);
                        _=observation.Seal()??throw new IOException("United repeated native resume incomplete");
                        // The first pass proves local selection against SQLite.
                        // Repeated native identities and watched decisions must
                        // be complete and match that pass's bound digest.
                        var historyProof=observation.HistoryProof(MisioFlixWatchHistoryService.ObserveStoredResumeHistory);
                        replayHistoryRecords+=(long)historyProof.Candidates.Length+historyProof.Lookups.Length+historyProof.Watched.Length;
                        if(replayHistoryRecords>2000000)throw new IOException("United final resume history replay budget exceeded");
                        repeatedResumeHistory.Add(profile,historyProof);
                        var replayOutput=observation.CaptureVerifiedOutput(cancel);
                        replayOutputBytes+=System.Text.Encoding.UTF8.GetByteCount(replayOutput.Output.GetRawText());
                        if(replayOutputBytes>64L*1024*1024)throw new IOException("United final resume replay budget exceeded");
                        repeatedResume.Add(profile,replayOutput);
                        if(!current())throw new IOException("United private source observation superseded");
                        repeatedFamilies.Add(profile,await ReadUnitedNativeFamilyAsync(origin,auth,new(server,profile),
                            familyShapes[profile],cancel).ConfigureAwait(false));
                        if(!current())throw new IOException("United private source observation superseded");
                        var listingReplay=await ReadUnitedNativeListingAsync(origin,auth,new(server,profile),listingShapes[profile],replayShared,cancel).ConfigureAwait(false);
                        repeatedListings.Add(profile,listingReplay.Evidence);
                        repeatedMetadataRecords+=listingReplay.Metadata.Rows.Count;
                        if(repeatedMetadataRecords>2000000)throw new IOException("United shared metadata replay budget exceeded");
                        repeatedMetadata.Add(profile,listingReplay.Metadata);
                        replayShared.Reuse=true;
                        var pendingReplay=await ReadUnitedPendingReplayAsync(caller,origin,auth,new(server,profile),familyShapes[profile],cancel).ConfigureAwait(false);
                        pendingReplayBytes+=System.Text.Encoding.UTF8.GetByteCount(pendingReplay.Output.GetRawText());
                        pendingReplayRecords+=(long)pendingReplay.HistoryCandidates.Count+pendingReplay.Candidates.Count+pendingReplay.UnknownByRoot.Count;
                        if(pendingReplayBytes>64L*1024*1024||pendingReplayRecords>2000000)
                            throw new IOException("United final pending MAL replay budget exceeded");
                        repeatedPending.Add(profile,pendingReplay);
                        if(!current())throw new IOException("United private source observation superseded");
                    }
                    var resumeVisibility=await RecheckUnitedResumeVisibilityAsync(server,profiles,cancel).ConfigureAwait(false);
                    var repeatedMalLinks=new Dictionary<Guid,MalLinkObservation>();
                    var repeatedPolicies=new Dictionary<Guid,PreparationAccessObservation>();
                    foreach(var profile in profiles)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if(!current())throw new IOException("United private source observation superseded");
                        var policy=await UnitedColdPolicyAsync(origin,auth,profile,cancel).ConfigureAwait(false)
                            ??throw new IOException("United final access policy unavailable");
                        repeatedPolicies.Add(profile,new(new(server,profile),policy.ToLowerInvariant()));
                        repeatedMalLinks.Add(profile,_mal.ReadUnitedMalLinkForObservation(profile.ToString("N"))
                            ??throw new IOException("United final MAL link observation unavailable"));
                    }
                    if(!current())throw new IOException("United private source observation superseded");
                    await VerifyUnitedAdministratorAsync(origin,auth,administrator,cancel).ConfigureAwait(false);
                    if(!profiles.ToHashSet().SetEquals(_users.GetUsers().Select(u=>u.Id)))throw new IOException("United profiles changed");
                    if(!current())throw new IOException("United private source observation superseded");
                    var finalFiles=new NfoContentObservation(cancel).ReadFilesForRecheck(expectedFiles,profileNfoPaths)
                        ??throw new IOException("United NFO source changed after profile preparation");
                    var finalLanguageSnapshot=_languageIndex;
                    var finalLanguage=await ReadUnitedLanguageEvidenceAsync(finalLanguageSnapshot,cancel).ConfigureAwait(false)
                        ??throw new IOException("United final external source changed");
                    var finalLanguageRows=finalLanguageSnapshot.Items.Select(x=>new LanguageSourceRow(Guid.Parse(x.Key),x.Value.pl,x.Value.en,x.Value.partial,x.Value.other_audio,x.Value.other_subtitles)).ToArray();
                    var finalConfiguration=UnitedCatalogConfigurationDigest()
                        ??throw new IOException("United final external source changed");
                    var finalExternal=new FinalExternalObservation(new(server,Guid.Empty),externalInventory.Fingerprint,finalConfiguration,finalLanguage,finalFiles);
                    externalInventory.VerifyFinalObservation(finalExternal,cancel);
                    watcherCoverage=MisioFlixUnitedChanges.AuditNfoWatchers(finalConfiguration,profileNfoPaths,cancel);
                    if(watcherCoverage.Candidates!=externalInventory.Summary.NfoCandidates)
                        throw new IOException("United NFO watcher coverage count differs");
                    if(!current())throw new IOException("United final preparation superseded");
                    var staged=await store.StageSharedFamilyAsync(inventory,externalInventory,finalExternal,expected,results.ToDictionary(x=>x.Profile,x=>x.Revision!),current,cancel,nativeFields,repeatedFields,watcherCoverage,resumeVisibility,repeatedResume,repeatedResumeHistory,repeatedPending,repeatedMalLinks,repeatedPolicies,repeatedFamilies,repeatedListings,repeatedMetadata,coreFields,finalLanguageRows).ConfigureAwait(false);
                    finalExternalChecked=true;finalExternalFiles=finalFiles.Length;finalLanguageRecords=finalLanguage.Count;
                    recheckedPolicies=repeatedPolicies.Count;recheckedFamilies=repeatedFamilies.Count;recheckedListings=repeatedListings.Count;recheckedPending=repeatedPending.Count;
                    replayFullPages=replayShared.FullPages;replayLightPages=replayShared.LightPages;replayTargetedPages=replayShared.TargetedPages;
                    foreach(var receipt in staged.Receipts)
                        privateConsumption.Add(receipt.Consumption??throw new IOException("United private consumption receipt missing or superseded"));
                    sharedFamily=staged.Family;privateDependencies=staged.Private;sharedExternal=staged.External;
                    // Report only the durable receipt counters, verified in
                    // the staging transaction against the normalized rows.
                    nativeConsumption=staged.Receipts.Select(r=>r.Projection?.Native??throw new IOException("United native consumption missing")).ToList();
                    languageConsumption=staged.Receipts.Select(r=>r.Projection!.Language).ToList();
                    nfoConsumption=staged.Receipts.Select(r=>r.Projection!.Nfo).ToList();
                    resumeOutputs=staged.Receipts.Select(r=>r.Projection!.ResumeOutput??throw new IOException("United projected resume differs from observed output")).ToList();
                    coverage=staged.Coverage;finalAudit=staged.Audit;publicationGate=staged.PublicationGate;
                    sourceRecheck=staged.SourceRecheck;
                    publicationBaselineCaptured=staged.PublicationBaselineCaptured;ownedPublication=staged.OwnedPublication;nativeMalPublication=staged.NativeMalPublication;combinedPublication=staged.CombinedPublication;externalPublication=staged.ExternalPublication;
                }
                catch(Exception ex) when(ex is not OperationCanceledException){sharedFamilyError=PreparationFailure(ex);complete=false;}
            }
            profileSetChanged=!profiles.ToHashSet().SetEquals(_users.GetUsers().Select(u=>u.Id));
            complete=complete&&!profileSetChanged;
#endif
            return new{background=new{configured=UnitedBackgroundState.Authorization() is not null,freshProfiles=profiles.Count(p=>UnitedBackgroundState.IsFresh(new(server,p),UnitedSourceClock.BackgroundTicket(p)))},complete,profileSetChanged,profiles=report.Length,prepared=report.Count(x=>x.ready),malRefreshed,malErrors,sharedMetadata=new {fullPages=sharedInput.FullPages,lightPages=sharedInput.LightPages,targetedPages=sharedInput.TargetedPages,reusedRows=sharedInput.ReusedRows,uniqueRows=sharedInput.UniqueRows},database=store.DatabaseSummary(server),
#if UNITED_ENGINE_DEVELOPMENT
                nativeFamilies,nativeResume,externalSources,sharedFamily=sharedFamily is null?null:new
                {
                    movies=sharedFamily.Movies,series=sharedFamily.Series,seasons=sharedFamily.Seasons,episodes=sharedFamily.Episodes,
                    profiles=sharedFamily.Profiles,projectedNativeRows=sharedFamily.ProjectedNativeRows,
                    unsupportedProjectedRows=sharedFamily.UnsupportedProjectedRows,unprojectedRoots=sharedFamily.UnprojectedRoots
                },sharedFamilyError,sharedExternal=sharedExternal is null?null:new
                {
                    nfoCandidates=sharedExternal.NfoCandidates,nfoPresent=sharedExternal.NfoPresent,nfoEdges=sharedExternal.NfoEdges,
                    unmappedNfo=sharedExternal.UnmappedNfo,languageRecords=sharedExternal.LanguageRecords,languageEdges=sharedExternal.LanguageEdges,
                    unmappedLanguage=sharedExternal.UnmappedLanguage,nativeWithoutPath=sharedExternal.NativeWithoutPath,
                    folderChecks=sharedExternal.FolderChecks,folderSources=sharedExternal.FolderSources,unattributedNfo=sharedExternal.UnattributedNfo
                },checkpointReadiness=new
                {
                    authoritative=false,
                    // Coverage and source observation are not proof that
                    // every authoritative field was consumed by the producer.
                    nfoContentRechecked=sharedExternal is not null&&finalExternalChecked,
                    finalExternalRecheck=sharedExternal is null?null:new
                    {
                        rechecked=complete&&finalExternalChecked,nfoCandidates=finalExternalFiles,languageRecords=finalLanguageRecords
                    },
                    nativeCommonMetadata=sharedFamily is null||nativeMetadata is null?null:new
                    {
                        records=nativeMetadata.Records,durable=true,fields=new[]{"Name","Overview","Genres","DateCreated","ProductionYear","CommunityRating","RunTimeTicks","IndexNumber","ParentIndexNumber","OriginalTitle"},fingerprint=nativeMetadata.Fingerprint
                    },
                    languageProjection=sharedFamily is null?null:new
                    {
                        profiles=languageConsumption.Count,rows=languageConsumption.Sum(x=>x.Rows),
                        indexed=languageConsumption.Sum(x=>x.Indexed),unknown=languageConsumption.Sum(x=>x.Unknown)
                    },
                    nfoProjection=sharedFamily is null?null:new
                    {
                        profiles=nfoConsumption.Count,catalogRows=nfoConsumption.Sum(x=>x.CatalogRows),
                        cards=nfoConsumption.Sum(x=>x.Cards),missing=nfoConsumption.Sum(x=>x.Missing),present=nfoConsumption.Sum(x=>x.Present),
                        malAirCandidates=nfoConsumption.Sum(x=>x.MalAirCandidates),malAirEnriched=nfoConsumption.Sum(x=>x.MalAirEnriched)
                    },
                    sharedMetadataConsumption=sharedFamily is null?null:new
                    {
                        profiles=nativeConsumption.Count(x=>x.Shared is not null),
                        nativeRecords=nativeConsumption.Sum(x=>(long)(x.Shared?.NativeRecords??0)),
                        commonRows=nativeConsumption.Sum(x=>(long)(x.Shared?.CommonRows??0)),
                        fields=new[]{"Name","Overview","Genres","ProductionYear","DateCreated","RunTimeTicks","CommunityRating"},
                        listingProfiles=nativeConsumption.Count(x=>x.Shared?.ListingFingerprint is not null),
                        listingFields=new[]{"Type","Name","Overview","Genres","ProductionYear","DateCreated","CommunityRating","RunTimeTicks","ImageTags.Primary (presence)","ServerId","SeriesId/ParentId","ChildCount","RecursiveItemCount"},rechecked=true
                    },
                    nativeProjection=sharedFamily is null?null:new
                    {
                        profiles=nativeConsumption.Count,rows=nativeConsumption.Sum(x=>x.Rows),nativeMedia=nativeConsumption.Sum(x=>x.NativeMedia),
                        folders=nativeConsumption.Sum(x=>x.Folders),collections=nativeConsumption.Sum(x=>x.Collections),
                        cards=nativeConsumption.Sum(x=>x.Cards),nativeCards=nativeConsumption.Sum(x=>x.NativeCards),animeCards=nativeConsumption.Sum(x=>x.AnimeCards)
                    },
                    privateProjection=sharedFamily is null?null:new
                    {
                        profiles=privateConsumption.Count,watchlistEntries=privateConsumption.Sum(x=>x.WatchlistEntries),
                        projectedPlans=privateConsumption.Sum(x=>x.ProjectedPlans),linkedMalRecords=privateConsumption.Sum(x=>x.LinkedMalRecords),
                        historicalMalProfiles=privateConsumption.Count(x=>x.HistoricalMalUsed)
                    },
                    historyPreferencesProjection=sharedFamily is null?null:new
                    {
                        profiles=privateConsumption.Count(x=>x.HistoryPreferences is not null),
                        historyRecords=privateConsumption.Sum(x=>x.HistoryPreferences?.HistoryRecords??0),
                        playbackRoots=privateConsumption.Sum(x=>x.HistoryPreferences?.PlaybackRoots??0),
                        projectedHistory=privateConsumption.Sum(x=>x.HistoryPreferences?.ProjectedHistory??0),
                        preferenceRecords=privateConsumption.Sum(x=>x.HistoryPreferences?.PreferenceRecords??0),
                        supportedCarousels=privateConsumption.Sum(x=>x.HistoryPreferences?.SupportedCarousels??0),
                        unsupportedCarousels=privateConsumption.Sum(x=>x.HistoryPreferences?.UnsupportedCarousels??0)
                    },
                    collectionProjection=sharedFamily is null?null:new
                    {
                        profiles=privateConsumption.Count(x=>x.Collections is not null),roots=privateConsumption.Sum(x=>x.Collections?.Roots??0),
                        collections=privateConsumption.Sum(x=>x.Collections?.Collections??0),edges=privateConsumption.Sum(x=>x.Collections?.Edges??0),
                        unprojectedEdges=privateConsumption.Sum(x=>x.Collections?.UnprojectedEdges??0),countReads=privateConsumption.Sum(x=>x.Collections?.CountReads??0),
                        badges=privateConsumption.Sum(x=>x.Collections?.Badges??0),zeroCounts=privateConsumption.Sum(x=>x.Collections?.ZeroCounts??0)
                    },
                    recommendationProjection=sharedFamily is null?null:new
                    {
                        profiles=privateConsumption.Count(x=>x.Recommendations is not null),roots=privateConsumption.Sum(x=>x.Recommendations?.Roots??0),
                        durableSummaries=privateConsumption.Sum(x=>x.Recommendations?.DurableSummaries??0),noHistory=privateConsumption.Sum(x=>x.Recommendations?.NoHistory??0),
                        legacyFallbacks=privateConsumption.Sum(x=>x.Recommendations?.LegacyFallbacks??0),resuming=privateConsumption.Sum(x=>x.Recommendations?.Resuming??0)
                    },
                    viewingProjection=sharedFamily is null?null:new
                    {
                        profiles=privateConsumption.Count(x=>x.Viewing is not null),rows=privateConsumption.Sum(x=>x.Viewing?.Rows??0),
                        withViewingHistory=privateConsumption.Sum(x=>x.Viewing?.WithViewingHistory??0),
                        withSearchHistory=privateConsumption.Sum(x=>x.Viewing?.WithSearchHistory??0),
                        malMappings=privateConsumption.Sum(x=>x.Viewing?.MalMappings??0),malComparisons=privateConsumption.Sum(x=>x.Viewing?.MalComparisons??0),
                        unknownComparisons=privateConsumption.Sum(x=>x.Viewing?.UnknownComparisons??0),unprojectedMappings=privateConsumption.Sum(x=>x.Viewing?.UnprojectedMappings??0),
                        resumeOverrides=privateConsumption.Sum(x=>x.Viewing?.ResumeOverrides??0),historicalArchiveProfiles=privateConsumption.Count(x=>x.Viewing?.HistoricalArchive==true)
                    },
                    pendingMalOutput=sharedFamily is null?null:new
                    {
                        profiles=privateConsumption.Count(x=>x.Viewing?.Pending is not null),
                        candidates=privateConsumption.Sum(x=>x.Viewing?.Pending?.Candidates??0),
                        items=privateConsumption.Sum(x=>x.Viewing?.Pending?.Items??0),
                        unknown=privateConsumption.Sum(x=>x.Viewing?.Pending?.Unknown??0),
                        connectedProfiles=privateConsumption.Count(x=>x.Viewing?.Pending?.Connected==true),
                        candidateCoverageProfiles=privateConsumption.Count(x=>x.Viewing?.Pending?.Coverage is not null),
                        historyCandidates=privateConsumption.Sum(x=>x.Viewing?.Pending?.Coverage?.HistoryCandidates??0),
                        excludedCandidates=privateConsumption.Sum(x=>x.Viewing?.Pending?.Coverage?.Excluded??0),
                        recheckedProfiles=recheckedPending,rechecked=complete&&recheckedPending==profiles.Length
                    },
                    nativeListingRecheck=sharedFamily is null?null:new
                    {
                        profiles=recheckedListings,
                        rechecked=complete&&recheckedListings==profiles.Length,
                        fullPages=replayFullPages,lightPages=replayLightPages,targetedPages=replayTargetedPages
                    },
                    nativeFamilyRecheck=sharedFamily is null?null:new
                    {
                        profiles=recheckedFamilies,
                        rechecked=complete&&recheckedFamilies==profiles.Length
                    },
                    accessPolicyRecheck=sharedFamily is null?null:new
                    {
                        profiles=recheckedPolicies,
                        rechecked=complete&&recheckedPolicies==profiles.Length
                    },
                    privateSourceRecheck=sharedFamily is null?null:new
                    {
                        profiles=privateConsumption.Count,
                        domains=4*privateConsumption.Count,
                        historyRecords=privateConsumption.Sum(x=>(long)(x.HistoryPreferences?.HistoryRecords??0)),
                        preferenceRecords=privateConsumption.Sum(x=>(long)(x.HistoryPreferences?.PreferenceRecords??0)),
                        linkedMalRecords=privateConsumption.Sum(x=>(long)x.LinkedMalRecords),
                        connectedProfiles=privateConsumption.Count(x=>x.Viewing?.Pending?.Connected==true),
                        rechecked=complete&&privateConsumption.Count==profiles.Length
                    },
                    nativeResumeRecheck=sharedFamily is null?null:new
                    {
                        profiles=privateConsumption.Count(x=>x.NativeResume is not null),
                        resumeRows=privateConsumption.Sum(x=>(long)(x.NativeResume?.ResumeRows??0)),
                        fallbackRows=privateConsumption.Sum(x=>(long)(x.NativeResume?.FallbackRows??0)),
                        nextUpRows=privateConsumption.Sum(x=>(long)(x.NativeResume?.NextUpRows??0)),
                        historyCandidates=privateConsumption.Sum(x=>(long)(x.NativeResume?.HistoryCandidates??0)),
                        historyAuthorized=privateConsumption.Sum(x=>(long)(x.NativeResume?.HistoryAuthorized??0)),
                        rechecked=complete&&privateConsumption.Count(x=>x.NativeResume is not null)==profiles.Length
                    },
                    resumeVisibility=sharedFamily is null?null:new
                    {
                        profiles=privateConsumption.Count(x=>x.ResumeVisibility is not null),
                        hiddenRoots=privateConsumption.Sum(x=>x.ResumeVisibility?.HiddenRoots??0),
                        removedRoots=privateConsumption.Sum(x=>x.ResumeVisibility?.RemovedRoots??0),
                        rechecked=complete&&privateConsumption.Count(x=>x.ResumeVisibility is not null)==profiles.Length
                    },
                    resumeHistory=sharedFamily is null?null:new
                    {
                        profiles=privateConsumption.Count(x=>x.ResumeHistory is not null),
                        historyRecords=privateConsumption.Sum(x=>x.ResumeHistory?.HistoryRecords??0),
                        candidates=privateConsumption.Sum(x=>x.ResumeHistory?.Candidates??0),
                        nativeLookups=privateConsumption.Sum(x=>x.ResumeHistory?.Lookups??0),
                        watchedDecisions=privateConsumption.Sum(x=>x.ResumeHistory?.WatchedDecisions??0)
                    },
                    resumeOutput=sharedFamily is null?null:new
                    {
                        profiles=resumeOutputs.Count,sourceRows=resumeOutputs.Sum(x=>x.SourceRows),
                        visibleRows=resumeOutputs.Sum(x=>x.VisibleRows),hiddenRows=resumeOutputs.Sum(x=>x.HiddenRows),
                        excludedRows=resumeOutputs.Sum(x=>x.ExcludedRows),
                        rechecked=complete&&resumeOutputs.Count==profiles.Length
                    },
                    externalPublication=!complete||externalPublication is null?null:new
                    {
                        nfoKeys=externalPublication.NfoKeys,nfoPresent=externalPublication.NfoPresent,
                        nfoUnresolved=externalPublication.NfoUnresolved,nfoDependencies=externalPublication.NfoDependencies,
                        languageKeys=externalPublication.LanguageKeys,languagePresent=externalPublication.LanguagePresent,
                        languageMissing=externalPublication.LanguageMissing,languageUnresolved=externalPublication.LanguageUnresolved,
                        languageFingerprints=externalPublication.LanguageFingerprints,languageDependencies=externalPublication.LanguageDependencies,
                        authoritative=false
                    },
                    combinedPublication=!complete||combinedPublication is null?null:new
                    {
                        profiles=combinedPublication.Profiles,writerIndexLimit=combinedPublication.WriterIndexLimit,sharedWriterIndexLimit=combinedPublication.SharedWriterIndexLimit,
                        sharedFingerprints=combinedPublication.SharedFingerprints,sharedDependencies=combinedPublication.SharedDependencies,
                        privateFingerprints=combinedPublication.PrivateFingerprints,privateDependencies=combinedPublication.PrivateDependencies,
                        maxPrivateFingerprints=combinedPublication.MaxPrivateFingerprints,maxPrivateDependencies=combinedPublication.MaxPrivateDependencies,
                        overBudgetScopes=combinedPublication.OverBudgetScopes,withinWriterBudget=combinedPublication.WithinWriterBudget,authoritative=false
                    },
                    nativeMalPublication=!complete||nativeMalPublication is null?null:new
                    {
                        nativeRecords=nativeMalPublication.NativeRecords,nativeFingerprints=nativeMalPublication.NativeFingerprints,
                        nativeDependencies=nativeMalPublication.NativeDependencies,profiles=nativeMalPublication.Profiles,
                        connectedProfiles=nativeMalPublication.ConnectedProfiles,malRecords=nativeMalPublication.MalRecords,
                        malKeys=nativeMalPublication.MalKeys,malMissing=nativeMalPublication.MalMissing,malUnmapped=nativeMalPublication.MalUnmapped,
                        malFingerprints=nativeMalPublication.MalFingerprints,malDependencies=nativeMalPublication.MalDependencies,
                        withinWriterBudget=nativeMalPublication.WithinWriterBudget,authoritative=false
                    },
                    ownedPublication=!complete||ownedPublication is null?null:new
                    {
                        profiles=ownedPublication.Profiles,domains=ownedPublication.Domains,
                        historyKeys=ownedPublication.HistoryKeys,watchlistKeys=ownedPublication.WatchlistKeys,
                        preferenceRecords=ownedPublication.PreferenceRecords,fingerprints=ownedPublication.Fingerprints,
                        dependencies=ownedPublication.Dependencies,unresolved=ownedPublication.Unresolved,authoritative=false
                    },
                    publicationSourceRecheck=!complete||sourceRecheck is null?null:new
                    {
                        profiles=sourceRecheck.Profiles,candidateScopes=sourceRecheck.CandidateScopes,
                        localDomainObservations=sourceRecheck.LocalDomainObservations,
                        manifestCurrent=sourceRecheck.ManifestCurrent,candidatesMatched=sourceRecheck.CandidatesMatched,
                        publicationAllowed=sourceRecheck.PublicationAllowed,fingerprint=sourceRecheck.Fingerprint
                    },
                    publicationBaseline=!complete||publicationGate is null?null:new
                    {
                        captured=publicationBaselineCaptured,profiles=publicationGate.Profiles,authoritative=false
                    },
                    publicationGate=!complete||publicationGate is null?null:new
                    {
                        status=publicationGate.Status,manifestCurrent=publicationGate.ManifestCurrent,
                        publicationAllowed=publicationGate.PublicationAllowed,profiles=publicationGate.Profiles,
                        fingerprint=publicationGate.Fingerprint,blockers=publicationGate.Blockers
                    },
                    finalAudit=!complete||finalAudit is null?null:new
                    {
                        authoritative=false,profiles=finalAudit.Profiles,familyNodes=finalAudit.FamilyNodes,metadataRecords=finalAudit.MetadataRecords,
                        externalEdges=finalAudit.ExternalEdges,folderChecks=finalAudit.FolderChecks,privateEdges=finalAudit.PrivateEdges,
                        blockers=finalAudit.Blockers,fingerprint=finalAudit.Fingerprint,
                        projectionSeals=finalAudit.ProjectionSeals,candidateSeals=finalAudit.CandidateSeals
                    },
                    coverage=!complete||coverage is null?null:new
                    {
                        profiles=coverage.Profiles,receiptProfiles=coverage.ReceiptProfiles,projectionProfiles=coverage.ProjectionProfiles,
                        privateProfiles=coverage.PrivateProfiles,rows=coverage.Rows,sourceDigests=coverage.SourceDigests,
                        crossChecked=coverage.CrossChecked,blockers=coverage.Blockers
                    },
                    blockers=complete&&coverage is not null?coverage.Blockers:new[]{"preparation-incomplete","source-consumption-proof","shared-metadata-coverage","authoritative-publication-not-integrated"},
                    nfoDelivery=!complete||finalAudit?.NfoDelivery is not { } delivery?null:new
                    {
                        total=delivery.Total,classified=delivery.Classified,legacy=delivery.Legacy,
                        stagedMatches=delivery.StagedMatches,unmapped=delivery.Unmapped,boundaries=delivery.Boundaries,
                        coverageLost=delivery.CoverageLost,fingerprint=delivery.Fingerprint,authoritative=false
                    },
                    nfoWatchers=watcherCoverage is null?null:new
                    {
                        registrationCurrent=watcherCoverage.RegistrationCurrent,roots=watcherCoverage.Roots,
                        missingRoots=watcherCoverage.MissingRoots,failedRoots=watcherCoverage.FailedRoots,
                        candidates=watcherCoverage.Candidates,covered=watcherCoverage.Covered,outside=watcherCoverage.Outside,
                        uncertainPaths=watcherCoverage.UncertainPaths,allCovered=watcherCoverage.AllCovered
                    }
                },privateDependencies=privateDependencies.Select(x=>new{profile=x.Profile,history=x.History,watchlist=x.Watchlist,mal=x.Mal,collections=x.Collections,unresolved=x.Unresolved}),
#endif
                results=report};
        }
        finally{UnitedPreparationGate.Release();}
    }
}
