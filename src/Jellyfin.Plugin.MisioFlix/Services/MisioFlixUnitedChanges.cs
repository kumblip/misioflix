using System.Text.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Collections;
using Microsoft.Extensions.Hosting;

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
    private CancellationTokenSource? _journalStop;
    private Task? _journalWorker;
    private long _savedVersion=-1;
    private string? _configurationStamp;
    private int _rebuildNfoWatchers;
    private readonly List<FileSystemWatcher> _nfoWatchers=new();
    private void DisposeNfoWatchers(){foreach(var watcher in _nfoWatchers)watcher.Dispose();_nfoWatchers.Clear();}
    private void WatchConfiguration()
    {
        var config=Plugin.Instance?.Configuration;if(config is null)return;
        // Fingerprint only catalog-relevant configuration, not token/secret fields.
        var stamp=JsonSerializer.Serialize(new{config.Enabled,config.LibraryPathsConfigured,config.LibraryPathsRevision,config.LibraryPaths,config.AnimeRoot,config.AnimeOriginalRoot,config.JellyfinLoopbackUrl,config.RecommendationSets,config.RecommendationGenres,config.HomeCarouselOrder,config.HiddenHomeCarousels});
        var rebuild=Interlocked.Exchange(ref _rebuildNfoWatchers,0)!=0;
        if(!rebuild&&stamp==_configurationStamp)return;
        var changed=_configurationStamp is not null;_configurationStamp=stamp;
        DisposeNfoWatchers();
        var paths=(config.LibraryPathsConfigured?(config.LibraryPaths??new()).SelectMany(x=>(x.Paths??new()).Concat(x.JellyfinPaths??new())):new[]{config.AnimeRoot,config.AnimeOriginalRoot})
            .Where(x=>!string.IsNullOrWhiteSpace(x)&&Directory.Exists(x)).Distinct(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
        foreach(var path in paths)
        {
            try
            {
                var watcher=new FileSystemWatcher(path,"*.nfo"){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite|NotifyFilters.Size};
                watcher.Changed+=NfoChanged;watcher.Created+=NfoChanged;watcher.Deleted+=NfoChanged;watcher.Renamed+=NfoChanged;
                watcher.Error+=(_,_)=>{Interlocked.Exchange(ref _rebuildNfoWatchers,1);UnitedSourceClock.TouchShared("nfo-watcher-error");};
                _nfoWatchers.Add(watcher);watcher.EnableRaisingEvents=true;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException or InvalidOperationException or System.ComponentModel.Win32Exception){/* periodic proof remains the fallback */}
        }
        if(changed)UnitedSourceClock.TouchShared();
    }
    private static void NfoChanged(object sender,FileSystemEventArgs args)=>UnitedSourceClock.TouchShared("nfo-file");
    public MisioFlixUnitedChanges(ILibraryManager library,IUserDataManager data,IUserManager users,ICollectionManager collections,IApplicationPaths paths)
        { _library=library;_data=data;_users=users;_collections=collections;_journalPath=Path.Combine(paths.DataPath,"misioflix","united-changes.json");_united=new UnitedCatalogStore(Path.Combine(paths.DataPath,"misioflix","united-database-v1")); }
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
        try{while(await timer.WaitForNextTickAsync(cancel).ConfigureAwait(false)){try{WatchConfiguration();}catch(InvalidOperationException){_configurationStamp=null;UnitedSourceClock.TouchShared();}await FlushJournalAsync(cancel).ConfigureAwait(false);await _united.RefreshDueCarouselSnapshotsAsync(cancel).ConfigureAwait(false);}}
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
    }
    private static void LibraryChanged<T>(object? sender,T args)=>UnitedSourceClock.TouchShared();
    private static void MetadataChanged(object? sender,ItemChangeEventArgs args)
    {
        if(args.Item is Movie or Series or Season)UnitedSourceClock.TouchMetadata(args.Item.Id);
        else if(args.Item is Episode episode&&episode.SeriesId!=Guid.Empty&&episode.SeasonId!=Guid.Empty)
        {UnitedSourceClock.TouchMetadata(episode.SeasonId);UnitedSourceClock.TouchMetadata(episode.SeriesId);}
        else UnitedSourceClock.TouchShared();
    }
    private static void UserDataChanged(object? sender,UserDataSaveEventArgs args)=>UnitedSourceClock.TouchNativeProfile(args.UserId,args.Item switch { Episode ep=>ep.SeriesId, Season season=>season.SeriesId, Movie movie=>movie.Id, Series series=>series.Id, _=>Guid.Empty });
    public Task StartAsync(CancellationToken cancel)
    {
        _library.ItemAdded+=LibraryChanged;_library.ItemUpdated+=MetadataChanged;_library.ItemRemoved+=LibraryChanged;
        _collections.CollectionCreated+=LibraryChanged;_collections.ItemsAddedToCollection+=LibraryChanged;_collections.ItemsRemovedFromCollection+=LibraryChanged;
        _users.OnUserUpdated+=LibraryChanged;_data.UserDataSaved+=UserDataChanged;
        RestoreJournal();UnitedSourceClock.SetActive(true);WatchConfiguration();_journalStop=new();_journalWorker=JournalLoopAsync(_journalStop.Token);return Task.CompletedTask;
    }
    public async Task StopAsync(CancellationToken cancel)
    {
        UnitedSourceClock.SetActive(false);
        _library.ItemAdded-=LibraryChanged;_library.ItemUpdated-=MetadataChanged;_library.ItemRemoved-=LibraryChanged;
        _collections.CollectionCreated-=LibraryChanged;_collections.ItemsAddedToCollection-=LibraryChanged;_collections.ItemsRemovedFromCollection-=LibraryChanged;
        _users.OnUserUpdated-=LibraryChanged;_data.UserDataSaved-=UserDataChanged;
        _journalStop?.Cancel();if(_journalWorker is not null)await _journalWorker.ConfigureAwait(false);_journalStop?.Dispose();DisposeNfoWatchers();
        await FlushJournalAsync(cancel).ConfigureAwait(false);
    }
}
