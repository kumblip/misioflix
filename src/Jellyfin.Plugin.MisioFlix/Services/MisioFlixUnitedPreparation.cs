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
    private SharedFamilyInventory ReadSharedFamilyInventory(Guid server,CancellationToken cancel)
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
            nodes.Add(item switch
            {
                Movie m=>new(m.Id,ItemAddressKind.Movie,m.Id),
                Series s=>new(s.Id,ItemAddressKind.Series,s.Id),
                Season s=>new(s.Id,ItemAddressKind.Season,s.SeriesId),
                Episode e=>new(e.Id,ItemAddressKind.Episode,e.SeriesId,e.SeasonId),
                _=>throw new IOException("Unsupported native family item")
            });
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
                    externalSources.Add(new{profile,nfoCandidates=external.Nfo.Candidates,nfoPresent=external.Nfo.Present,languageRecords=external.Language.Count,languageFilePresent=external.Language.FilePresent});
                    nativeFamilies.Add(new{profile,episodes=family.Episodes,collectionRoots=family.CollectionRoots,collectionEdges=family.CollectionEdges});
                    nativeResume.Add(new{profile,resumeRows=resume.ResumeRows,fallbackRows=resume.FallbackRows,nextUpRows=resume.NextUpRows,historyCandidates=resume.HistoryCandidates,historyAuthorized=resume.HistoryAuthorized,hiddenRoots=resume.HiddenRoots,removedRoots=resume.RemovedRoots});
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
                catch(Exception ex) when(ex is not OperationCanceledException){results.Add((profile,null,0,ex.GetType().Name));}
            }
            // A later write or concurrent profile change must not make an incomplete batch appear successful.
            var report=results.Select(row=>new{profile=row.Profile,records=row.Records,ready=row.Revision is not null&&store.IsDurable(new(server,row.Profile),row.Revision),error=row.Error}).ToArray();
            await VerifyUnitedAdministratorAsync(origin,auth,administrator,cancel).ConfigureAwait(false);
            var profileSetChanged=!profiles.ToHashSet().SetEquals(_users.GetUsers().Select(u=>u.Id));
            var complete=!profileSetChanged&&report.Length>0&&report.All(x=>x.ready&&x.error is null);
#if UNITED_ENGINE_DEVELOPMENT
            SharedFamilyStageSummary? sharedFamily=null;string? sharedFamilyError=null;
            PrivateDependencyStageSummary[] privateDependencies=[];
            if(complete)
            {
                try
                {
                    var current=MisioFlixUnitedChanges.CaptureEngineObservationGuard(server)
                        ??throw new IOException("United shared observation unavailable");
                    var expected=store.SharedPreparationState(server);
                    var inventory=ReadSharedFamilyInventory(server,cancel);
                    var repeated=ReadSharedFamilyInventory(server,cancel);
                    if(inventory.Fingerprint!=repeated.Fingerprint||!current())throw new IOException("United shared family changed");
                    await VerifyUnitedAdministratorAsync(origin,auth,administrator,cancel).ConfigureAwait(false);
                    if(!profiles.ToHashSet().SetEquals(_users.GetUsers().Select(u=>u.Id)))throw new IOException("United profiles changed");
                    var staged=await store.StageSharedFamilyAsync(inventory,expected,results.ToDictionary(x=>x.Profile,x=>x.Revision!),current,cancel).ConfigureAwait(false);
                    sharedFamily=staged.Family;privateDependencies=staged.Private;
                }
                catch(Exception ex) when(ex is not OperationCanceledException){sharedFamilyError=ex.GetType().Name;complete=false;}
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
                },sharedFamilyError,privateDependencies=privateDependencies.Select(x=>new{profile=x.Profile,history=x.History,watchlist=x.Watchlist,mal=x.Mal,collections=x.Collections,unresolved=x.Unresolved}),
#endif
                results=report};
        }
        finally{UnitedPreparationGate.Release();}
    }
}
