using System.Text.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Collections;
using Microsoft.Extensions.Hosting;
#if UNITED_ENGINE_DEVELOPMENT
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using Microsoft.Extensions.Logging;
using MisioFlix.United.Development;
#endif

namespace Jellyfin.Plugin.MisioFlix.Services;

// The clock only avoids rebuilding an unchanged projection. Every response
// still uses the caller's current authenticated Jellyfin access checks.
public sealed class MisioFlixUnitedChanges : IHostedService
{
    private readonly ILibraryManager _library;
    private readonly IUserDataManager _data;
    private readonly IUserManager _users;
    private readonly ICollectionManager _collections;
    private readonly string _journalPath;
    private readonly UnitedCatalogStore _united;
#if UNITED_ENGINE_DEVELOPMENT
    // Native ingress only: no producer, completeness attestation or access lease.
    private readonly IServerApplicationHost _engineHost;
    private readonly MisioFlixBackupService _engineBackup;
    private readonly ILogger<MisioFlixUnitedChanges> _engineLogger;
    private readonly string _engineDatabasePath;
    private sealed record EngineBinding(string DatabasePath,EventIngress Ingress);
    private static EngineBinding? _engineBinding;
    private static EventIngress? CurrentIngress=>Volatile.Read(ref _engineBinding)?.Ingress;
    internal static bool ExperimentalIngressActive=>CurrentIngress?.Status==IngressState.Capturing;

    // Capture outside SQLite's writer transaction. The returned guard only
    // reads volatile state; it is safe inside a projection write. This binds
    // the actual server/ingress instance and the legacy source-notice clock.
    // It does not attest coverage of any domain or grant access.
    internal static Func<bool>? CaptureEngineObservationGuard(Guid server)
    {
        var binding=Volatile.Read(ref _engineBinding);
        if(binding is null||binding.Ingress.Server!=server)return null;
        var source=UnitedSourceClock.CaptureEngineObservationGuard();
        var ingress=binding.Ingress.CaptureObservationGuard();
        if(source is null||ingress is null)return null;
        bool Current()=>ReferenceEquals(Volatile.Read(ref _engineBinding),binding)&&source()&&ingress();
        return Current()?Current:null;
    }

    // The existing source owner locks remain in charge of mutation ordering.
    // The experimental ingress replaces the legacy SQLite transaction, never
    // appends an event after committing source data. Absence of the binding
    // means full-only operation (no experimental reads); an attached but
    // faulted ingress must report failure, not silently lose a journal event.
    internal static bool TryWriteOwnedSource(string databasePath,string domain,UnitedCatalogStore.SourceRow row,
        IReadOnlyCollection<Guid>? completeWatchlistRoots)
    {
        var binding=Volatile.Read(ref _engineBinding);
        if(binding is null)return false;
        if(!string.Equals(Path.GetFullPath(databasePath),binding.DatabasePath,
                OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))
            throw new InvalidOperationException("Experimental owned source database mismatch");
        if(!Guid.TryParseExact(row.Owner,"N",out var profile)||profile==Guid.Empty)
            throw new ArgumentException("Invalid United owned profile");
        var result=domain switch
        {
            "watch-history" when Guid.TryParseExact(row.Key,"N",out var root)&&root!=Guid.Empty
                =>binding.Ingress.SaveHistory(profile,root,row.Json),
            "watchlist" when row.Key=="state"
                =>binding.Ingress.SaveWatchlist(profile,row.Json,completeWatchlistRoots),
            "home-preferences" when row.Key=="state"
                =>binding.Ingress.SavePreferences(profile,row.Json),
            _=>throw new ArgumentException("Invalid United owned source")
        };
        if(result is not (IngressResult.Recorded or IngressResult.Gap or IngressResult.Unchanged))
            throw new IOException("United owned source transaction unavailable: "+result);
        return true;
    }
    internal static bool TryWriteMalArchive(string databasePath,Guid profile,int account,string expectedRevision,
        string metaJson,IReadOnlyDictionary<int,string> entries,int? changedId)
    {
        var binding=Volatile.Read(ref _engineBinding);
        if(binding is null)return false;
        if(!string.Equals(Path.GetFullPath(databasePath),binding.DatabasePath,
                OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))
            throw new InvalidOperationException("Experimental MAL source database mismatch");
        // No complete old/new authorized MAL-to-family mapping at this layer.
        // Persist the precise archive change and a private reconciliation gap.
        var result=changedId is int id
            ?binding.Ingress.SaveMalEntry(profile,account,id,expectedRevision,entries[id],metaJson)
            :binding.Ingress.SaveMalFull(profile,account,expectedRevision,metaJson,entries);
        if(result is not (IngressResult.Recorded or IngressResult.Gap or IngressResult.Unchanged))
            throw new IOException("United MAL archive transaction unavailable: "+result);
        return true;
    }
    private CarouselClockObservation? _engineClock;
    // Files/configuration are external sources, not part of SQLite's transaction.
    // Mark uncertainty before and after a managed mutation under its existing
    // owner lock. Do not claim a complete checkpoint or release a reader.
    internal static void ExternalPrivateChanged(Guid profile)=>CurrentIngress?.Uncertain(profile);
    internal static void MalAccountChanged(Guid profile)=>CurrentIngress?.MalAccountChanged(profile);
    internal static void LanguageChanged()=>CurrentIngress?.LanguageIndexChanged();
    private static void ExternalSharedChanged()=>CurrentIngress?.Uncertain();
    private static void NfoDelivery(NfoDeliveryKind kind)=>CurrentIngress?.ObserveNfoDelivery(kind);
    private static ItemAddress EngineAddress(BaseItem? item)=>item switch
    {
        Movie m=>new(ItemAddressKind.Movie,m.Id,Guid.Empty),
        Series s=>new(ItemAddressKind.Series,s.Id,Guid.Empty),
        Season s=>new(ItemAddressKind.Season,s.Id,s.SeriesId),
        Episode e=>new(ItemAddressKind.Episode,e.Id,e.SeriesId),
        _=>default
    };
    private async Task StartEngineIngressAsync(CancellationToken cancel)
    {
        if(Plugin.Instance?.Configuration.Enabled!=true)return;
        EngineBinding? binding=null;
        try
        {
            if(!Guid.TryParse(_engineHost.SystemId,out var server)||server==Guid.Empty)
                throw new InvalidOperationException("Unknown Jellyfin server identity");
            // Initialize the legacy schema and permissions only after rollback point.
            await _engineBackup.EnsureUnitedMigrationBackupAsync(cancel).ConfigureAwait(false);
            await _united.InitializeDevelopmentStorageAsync(cancel).ConfigureAwait(false);
            var ingress=new EventIngress(new EngineStore(_engineDatabasePath),server);
            binding=new EngineBinding(Path.GetFullPath(_engineDatabasePath),ingress);
            if(Interlocked.CompareExchange(ref _engineBinding,binding,null) is not null)
                throw new InvalidOperationException("Experimental ingress already attached");
            // Listeners already attached: earlier events covered by restart gap.
            ingress.Start();
            _engineClock=new CarouselClockObservation(ingress);
            _engineLogger.LogInformation("MisioFlix experimental native journal active; reconciliation still required");
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested)
        {
            if(binding is not null)Interlocked.CompareExchange(ref _engineBinding,null,binding);
            throw;
        }
        catch(Exception ex)
        {
            if(binding is not null)Interlocked.CompareExchange(ref _engineBinding,null,binding);
            _engineLogger.LogError(ex,"MisioFlix experimental native journal unavailable; authorized full catalogue remains available");
        }
    }
    private void StopEngineIngress()
    {
        var ingress=Interlocked.Exchange(ref _engineBinding,null)?.Ingress;
        if(ingress is null)return;
        try{ingress.Stop();}
        catch(Exception ex){_engineLogger.LogError(ex,"MisioFlix experimental journal restart barrier failed");}
    }
#endif
    private CancellationTokenSource? _journalStop;
    private Task? _journalWorker;
    private long _savedVersion=-1;
    private string? _configurationStamp;
    private int _rebuildNfoWatchers;
    private readonly List<FileSystemWatcher> _nfoWatchers=new();
#if UNITED_ENGINE_DEVELOPMENT
    private string? _watchRootStamp;
    private static NfoWatcherRegistration? _watchRegistration;
    internal static NfoWatcherCoverage AuditNfoWatchers(string configuration,IReadOnlyCollection<string> candidates,CancellationToken cancel)
    {
        var registration=Volatile.Read(ref _watchRegistration);
        return NfoWatcherCoverageCheck.Audit(registration,configuration,candidates,cancel,
            ()=>ReferenceEquals(Volatile.Read(ref _watchRegistration),registration));
    }
#endif
    private void DisposeNfoWatchers()
    {
#if UNITED_ENGINE_DEVELOPMENT
        Volatile.Write(ref _watchRegistration,null);
#endif
        foreach(var watcher in _nfoWatchers)watcher.Dispose();_nfoWatchers.Clear();
    }
    private void WatchConfiguration()
    {
        var config=Plugin.Instance?.Configuration;
        if(config is null)
        {
#if UNITED_ENGINE_DEVELOPMENT
            if(Volatile.Read(ref _watchRegistration) is not null)
            {DisposeNfoWatchers();ExternalSharedChanged();_configurationStamp=null;_watchRootStamp=null;}
#endif
            return;
        }
        // Fingerprint only catalog-relevant configuration, not token/secret fields.
#if UNITED_ENGINE_DEVELOPMENT
        var stamp=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(config.UnitedCatalogSourceBytes()));
#else
        var stamp=JsonSerializer.Serialize(new{config.Enabled,config.LibraryPathsConfigured,config.LibraryPathsRevision,config.LibraryPaths,config.AnimeRoot,config.AnimeOriginalRoot,config.JellyfinLoopbackUrl,config.RecommendationSets,config.RecommendationGenres,config.HomeCarouselOrder,config.HiddenHomeCarousels});
#endif
#if UNITED_ENGINE_DEVELOPMENT
        // Native library roots are authoritative for all media categories,
        // not just configured anime paths. Sample the small virtual-folder
        // list, never the media library, on the existing configuration tick.
        var configured=(config.LibraryPathsConfigured?(config.LibraryPaths??new()).SelectMany(x=>(x.Paths??new()).Concat(x.JellyfinPaths??new())):new[]{config.AnimeRoot,config.AnimeOriginalRoot});
        var requested=configured.Concat(_library.GetVirtualFolders().Where(v=>v.Locations is not null).SelectMany(v=>v.Locations!))
            .Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(NfoWatcherCoverageCheck.PathComparer).ToArray();
        var normalized=requested.Select(NfoWatcherCoverageCheck.Normalize).ToArray();
        var rootCandidates=normalized.Where(x=>x is not null).Select(x=>x!).Distinct(NfoWatcherCoverageCheck.PathComparer).OrderBy(x=>x,NfoWatcherCoverageCheck.PathComparer).ToArray();
        var existing=rootCandidates.Where(Directory.Exists).ToArray();
        int missing=normalized.Count(x=>x is null)+rootCandidates.Length-existing.Length;
        var rootStamp=JsonSerializer.Serialize(new{roots=rootCandidates,existing,missing});
#endif
        var rebuild=Interlocked.Exchange(ref _rebuildNfoWatchers,0)!=0;
#if UNITED_ENGINE_DEVELOPMENT
        if(!rebuild&&stamp==_configurationStamp&&rootStamp==_watchRootStamp&&Volatile.Read(ref _watchRegistration) is {Ready:true})return;
        _watchRootStamp=rootStamp;
#else
        if(!rebuild&&stamp==_configurationStamp)return;
#endif
        var changed=_configurationStamp is not null;_configurationStamp=stamp;
#if UNITED_ENGINE_DEVELOPMENT
        // Config updates and watcher coverage transitions are shared uncertainty.
        CurrentIngress?.ConfigurationChanged();
#endif
        DisposeNfoWatchers();
#if UNITED_ENGINE_DEVELOPMENT
        var paths=existing;
        var registering=new NfoWatcherRegistration(stamp,[],missing,0,false);
        Volatile.Write(ref _watchRegistration,registering);
        var installed=new List<string>();int failed=0;
#else
        var paths=(config.LibraryPathsConfigured?(config.LibraryPaths??new()).SelectMany(x=>(x.Paths??new()).Concat(x.JellyfinPaths??new())):new[]{config.AnimeRoot,config.AnimeOriginalRoot})
            .Where(x=>!string.IsNullOrWhiteSpace(x)&&Directory.Exists(x)).Distinct(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
#endif
        foreach(var path in paths)
        {
            try
            {
#if UNITED_ENGINE_DEVELOPMENT
                // Directory changes and renames into/out of .nfo may hide
                // dependencies. No filename-to-item guesses or stored paths.
                var watcher=new FileSystemWatcher(path,"*"){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size};
                watcher.Changed+=(_,e)=>{if(Path.GetExtension(e.FullPath).Equals(".nfo",StringComparison.OrdinalIgnoreCase))NfoChanged(_,e);};
                watcher.Created+=NfoChanged;watcher.Deleted+=NfoChanged;watcher.Renamed+=NfoChanged;
#else
                var watcher=new FileSystemWatcher(path,"*.nfo"){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite|NotifyFilters.Size};
                watcher.Changed+=NfoChanged;watcher.Created+=NfoChanged;watcher.Deleted+=NfoChanged;watcher.Renamed+=NfoChanged;
#endif
                watcher.Error+=(_,_)=>{
                    Interlocked.Exchange(ref _rebuildNfoWatchers,1);UnitedSourceClock.TouchShared("nfo-watcher-error");
#if UNITED_ENGINE_DEVELOPMENT
                    Volatile.Write(ref _watchRegistration,null);
                    NfoDelivery(NfoDeliveryKind.CoverageLost);
#endif
                };
                _nfoWatchers.Add(watcher);watcher.EnableRaisingEvents=true;
#if UNITED_ENGINE_DEVELOPMENT
                installed.Add(path);
#endif
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
#if UNITED_ENGINE_DEVELOPMENT
                failed++;ExternalSharedChanged();
#endif
                /* periodic proof remains the fallback */
            }
        }
#if UNITED_ENGINE_DEVELOPMENT
        // If a watcher reported an error while being installed, do not
        // overwrite its invalidation with a seemingly complete snapshot.
        Interlocked.CompareExchange(ref _watchRegistration,new NfoWatcherRegistration(stamp,installed.ToArray(),missing,failed,true),registering);
#endif
        if(changed)UnitedSourceClock.TouchShared();
    }
    private static void NfoChanged(object sender,FileSystemEventArgs args)
    {
        UnitedSourceClock.TouchShared("nfo-file");
#if UNITED_ENGINE_DEVELOPMENT
        // Staging is not an authoritative dependency baseline.
        var kind=args.ChangeType switch
        {
            WatcherChangeTypes.Changed=>NfoDeliveryKind.Changed,
            WatcherChangeTypes.Created=>NfoDeliveryKind.Created,
            WatcherChangeTypes.Deleted=>NfoDeliveryKind.Deleted,
            WatcherChangeTypes.Renamed=>NfoDeliveryKind.Renamed,
            _=>NfoDeliveryKind.CoverageLost
        };
        // Hash only actual NFO paths with the same canonicalization as the
        // staging inventory. A crossing rename or unknown directory event
        // remains a boundary; no raw path enters the journal.
        string? Key(string path)
        {
            try{return NfoContentObservation.PathDigest(path);}
            catch(Exception ex) when(ex is IOException or ArgumentException or NotSupportedException){return null;}
        }
        var key=Key(args.FullPath);
        var oldKey=args is RenamedEventArgs rename?Key(rename.OldFullPath):null;
        CurrentIngress?.ObserveNfoDelivery(kind,key,oldKey,key is null||kind==NfoDeliveryKind.Renamed&&oldKey is null);
#endif
    }
    public MisioFlixUnitedChanges(ILibraryManager library,IUserDataManager data,IUserManager users,ICollectionManager collections,IApplicationPaths paths
#if UNITED_ENGINE_DEVELOPMENT
        ,IServerApplicationHost engineHost,MisioFlixBackupService engineBackup,ILogger<MisioFlixUnitedChanges> engineLogger
#endif
        )
    {
        _library=library;_data=data;_users=users;_collections=collections;
        _journalPath=Path.Combine(paths.DataPath,"misioflix","united-changes.json");
        var directory=Path.Combine(paths.DataPath,"misioflix","united-database-v1");
        _united=new UnitedCatalogStore(directory);
#if UNITED_ENGINE_DEVELOPMENT
        _engineHost=engineHost;_engineBackup=engineBackup;_engineLogger=engineLogger;
        _engineDatabasePath=Path.Combine(directory,UnitedCatalogStore.DatabaseName);
#endif
    }
    private void RestoreJournal()
    {
        try{var file=new FileInfo(_journalPath);if(file.Exists&&file.Length<=4*1024*1024)
            UnitedSourceClock.RestoreJournal(JsonSerializer.Deserialize<UnitedSourceClock.JournalEntry[]>(File.ReadAllText(_journalPath))??Array.Empty<UnitedSourceClock.JournalEntry>());}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){}
    }
    private async Task FlushJournalAsync(CancellationToken cancel)
    {
        var (version,entries)=UnitedSourceClock.JournalSnapshot();if(version==_savedVersion)return;
        var temp=_journalPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_journalPath)!);
            await File.WriteAllBytesAsync(temp,JsonSerializer.SerializeToUtf8Bytes(entries),cancel).ConfigureAwait(false);
            if(!OperatingSystem.IsWindows())File.SetUnixFileMode(temp,UnixFileMode.UserRead|UnixFileMode.UserWrite);
            File.Move(temp,_journalPath,true);_savedVersion=version;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        finally{try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    private async Task JournalLoopAsync(CancellationToken cancel)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(15));
        try{while(await timer.WaitForNextTickAsync(cancel).ConfigureAwait(false)){
            try{WatchConfiguration();}catch(InvalidOperationException){_configurationStamp=null;UnitedSourceClock.TouchShared();
#if UNITED_ENGINE_DEVELOPMENT
                Volatile.Write(ref _watchRegistration,null);ExternalSharedChanged();
#endif
            }
#if UNITED_ENGINE_DEVELOPMENT
            _engineClock?.Observe(DateTimeOffset.UtcNow);
#endif
            await FlushJournalAsync(cancel).ConfigureAwait(false);await _united.RefreshDueCarouselSnapshotsAsync(cancel).ConfigureAwait(false);}}
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
    }
    private static void LibraryChanged<T>(object? sender,T args)
    {
        UnitedSourceClock.TouchShared();
#if UNITED_ENGINE_DEVELOPMENT
        CurrentIngress?.Uncertain();
#endif
    }
    private static void StructureChanged(object? sender,ItemChangeEventArgs args)
    {
        UnitedSourceClock.TouchShared();
#if UNITED_ENGINE_DEVELOPMENT
        CurrentIngress?.Library(EngineAddress(args.Item));
#endif
    }
    private static void MetadataChanged(object? sender,ItemChangeEventArgs args)
    {
        if(args.Item is Movie or Series or Season)UnitedSourceClock.TouchMetadata(args.Item.Id);
        else if(args.Item is Episode episode&&episode.SeriesId!=Guid.Empty&&episode.SeasonId!=Guid.Empty)
        {UnitedSourceClock.TouchMetadata(episode.SeasonId);UnitedSourceClock.TouchMetadata(episode.SeriesId);}
        else UnitedSourceClock.TouchShared();
#if UNITED_ENGINE_DEVELOPMENT
        CurrentIngress?.Library(EngineAddress(args.Item));
#endif
    }
    private static void UserDataChanged(object? sender,UserDataSaveEventArgs args)
    {
        UnitedSourceClock.TouchNativeProfile(args.UserId,args.Item switch { Episode ep=>ep.SeriesId, Season season=>season.SeriesId, Movie movie=>movie.Id, Series series=>series.Id, _=>Guid.Empty });
#if UNITED_ENGINE_DEVELOPMENT
        CurrentIngress?.Native(args.UserId,EngineAddress(args.Item));
#endif
    }
#if UNITED_ENGINE_DEVELOPMENT
    public async Task StartAsync(CancellationToken cancel)
#else
    public Task StartAsync(CancellationToken cancel)
#endif
    {
        _library.ItemAdded+=StructureChanged;_library.ItemUpdated+=MetadataChanged;_library.ItemRemoved+=StructureChanged;
        _collections.CollectionCreated+=LibraryChanged;_collections.ItemsAddedToCollection+=LibraryChanged;_collections.ItemsRemovedFromCollection+=LibraryChanged;
        _users.OnUserUpdated+=LibraryChanged;_data.UserDataSaved+=UserDataChanged;
#if UNITED_ENGINE_DEVELOPMENT
        await StartEngineIngressAsync(cancel).ConfigureAwait(false);
#endif
        RestoreJournal();UnitedSourceClock.SetActive(true);WatchConfiguration();_journalStop=new();_journalWorker=JournalLoopAsync(_journalStop.Token);
#if !UNITED_ENGINE_DEVELOPMENT
        return Task.CompletedTask;
#endif
    }
    public async Task StopAsync(CancellationToken cancel)
    {
        UnitedSourceClock.SetActive(false);
#if UNITED_ENGINE_DEVELOPMENT
        StopEngineIngress();
#endif
        _library.ItemAdded-=StructureChanged;_library.ItemUpdated-=MetadataChanged;_library.ItemRemoved-=StructureChanged;
        _collections.CollectionCreated-=LibraryChanged;_collections.ItemsAddedToCollection-=LibraryChanged;_collections.ItemsRemovedFromCollection-=LibraryChanged;
        _users.OnUserUpdated-=LibraryChanged;_data.UserDataSaved-=UserDataChanged;
        _journalStop?.Cancel();if(_journalWorker is not null)await _journalWorker.ConfigureAwait(false);_journalStop?.Dispose();DisposeNfoWatchers();
        await FlushJournalAsync(cancel).ConfigureAwait(false);
    }
}
