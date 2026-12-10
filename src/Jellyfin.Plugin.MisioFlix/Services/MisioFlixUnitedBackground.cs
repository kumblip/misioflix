using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Jellyfin.Plugin.MisioFlix.Services;

// The operator explicitly supplies a revocable Jellyfin service API key via
// the server environment. No interactive user's token is retained, no key is
// placed in SQLite, settings, responses or logs. Without a key the worker is off.
internal static class UnitedBackgroundState
{
    private static readonly ConcurrentDictionary<UnitedCatalogScope,string> Fresh=new();
    internal static string? Authorization()
    {
        var key=Environment.GetEnvironmentVariable("MISIOFLIX_UNITED_SERVICE_API_KEY");
        return key is {Length:32}&&key.All(c=>Uri.IsHexDigit(c))?"MediaBrowser Token=\""+key+"\"":null;
    }
    internal static void Mark(UnitedCatalogScope scope,string observed)
    {
        if(observed==UnitedSourceClock.BackgroundTicket(scope.Profile))Fresh[scope]=observed;
    }
    internal static bool IsFresh(UnitedCatalogScope scope,string ticket)=>
        Fresh.TryGetValue(scope,out var found)&&found==ticket;
    internal static void Prune(HashSet<UnitedCatalogScope> scopes)
    {foreach(var scope in Fresh.Keys)if(!scopes.Contains(scope))Fresh.TryRemove(scope,out _);}
}

public sealed partial class MisioFlixCatalogService
{
    private static Uri BackgroundOrigin()
    {
        var config=Plugin.Instance?.Configuration??throw new InvalidOperationException("United unavailable");
        var origin=new Uri(config.JellyfinLoopbackUrl.TrimEnd('/')+"/",UriKind.Absolute);
        if(!config.Enabled||origin.Scheme!=Uri.UriSchemeHttp||origin.Host is not ("localhost" or "127.0.0.1" or "::1")||origin.UserInfo.Length!=0)
            throw new UnauthorizedAccessException("United background origin denied");
        return origin;
    }
    private async Task VerifyUnitedBackgroundAccessAsync(Uri origin,string auth,UnitedCatalogScope scope,CancellationToken cancel)
    {
        if(auth!=UnitedBackgroundState.Authorization()||origin!=BackgroundOrigin()||_users.GetUserById(scope.Profile) is null)
            throw new UnauthorizedAccessException("United background scope changed");
        using var info=await GetJsonAsync(origin,"System/Info/Public",auth,cancel).ConfigureAwait(false);
        if(!Guid.TryParse(Text(Get(info.RootElement,"Id")),out var server)||server!=scope.Server)throw new UnauthorizedAccessException("United background server changed");
        // Request the explicit target profile through Jellyfin's own API, not
        // a generic admin projection. Every Items/Views call also has UserId.
        using var user=await GetJsonAsync(origin,$"Users/{scope.Profile:N}",auth,cancel).ConfigureAwait(false);
        if(!Guid.TryParse(Text(Get(user.RootElement,"Id")),out var id)||id!=scope.Profile||Get(Get(user.RootElement,"Policy"),"IsDisabled").ValueKind!=JsonValueKind.False)
            throw new UnauthorizedAccessException("United background profile unavailable");
    }
    internal async Task RefreshUnitedBackgroundAsync(UnitedCatalogScope scope,string observed,CancellationToken cancel)
    {
        var auth=UnitedBackgroundState.Authorization()??throw new UnauthorizedAccessException("United background not configured");
        var origin=BackgroundOrigin();await VerifyUnitedBackgroundAccessAsync(origin,auth,scope,cancel).ConfigureAwait(false);
        // Only a previously prepared profile is eligible. Background generations
        // never become foreground access proofs, even for the same profile.
        var request=new DefaultHttpContext().Request;request.Headers.Authorization=auth;
        await EnsureUnitedDatabaseStorageAsync(cancel).ConfigureAwait(false);
        var store=UnitedStore();
        bool StillCurrent()=>auth==UnitedBackgroundState.Authorization()&&Plugin.Instance?.Configuration.Enabled==true&&UnitedSourceClock.BackgroundTicket(scope.Profile)==observed;
        var result=await store.PrepareDurableAsync(scope,ct=>BuildUnitedProjectionAsync(request,origin,auth,scope.Profile.ToString("N"),scope,new UnitedInputPages(),ct,background:true),cancel,StillCurrent).ConfigureAwait(false);
        if(result.IncompatibleLibraries>0)throw new InvalidOperationException("Incomplete United background libraries");
        await VerifyUnitedBackgroundAccessAsync(origin,auth,scope,cancel).ConfigureAwait(false);
        if(!StillCurrent())throw new InvalidOperationException("United background generation changed");
        UnitedBackgroundState.Mark(scope,observed);
        UnitedSourceClock.NotifyProfile(scope.Profile,"united-background");
    }
}

// Separate hosted loop: a slow full source read never blocks time-based
// carousel boundaries, journal flushing or normal foreground requests.
public sealed class MisioFlixUnitedBackground : BackgroundService
{
    private readonly IServiceScopeFactory _services;
    private readonly IUserManager _users;
    private readonly UnitedCatalogStore _store;
    private readonly ILogger<MisioFlixUnitedBackground> _logger;
    private readonly Dictionary<UnitedCatalogScope,(string Ticket,DateTimeOffset First,DateTimeOffset Changed,DateTimeOffset Retry)> _pending=new();
    public MisioFlixUnitedBackground(IServiceScopeFactory services,IApplicationPaths paths,IUserManager users,ILogger<MisioFlixUnitedBackground> logger)
    { _services=services;_users=users;_logger=logger;_store=UnitedCatalogStore.ForDataRoot(Path.Combine(paths.DataPath,"misioflix")); }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            while(await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                if(UnitedBackgroundState.Authorization() is null||Plugin.Instance?.Configuration.Enabled!=true)continue;
                try
                {
                    var now=DateTimeOffset.UtcNow;var users=_users.GetUsers().Select(u=>u.Id).ToHashSet();
                    var scopes=_store.PreparedScopes().Where(scope=>users.Contains(scope.Profile)).ToHashSet();UnitedBackgroundState.Prune(scopes);
                    foreach(var stale in _pending.Keys.Where(x=>!scopes.Contains(x)).ToArray())_pending.Remove(stale);
                    foreach(var scope in scopes)
                    {
                        var ticket=UnitedSourceClock.BackgroundTicket(scope.Profile);
                        if(UnitedBackgroundState.IsFresh(scope,ticket)){_pending.Remove(scope);continue;}
                        if(!_pending.TryGetValue(scope,out var previous))_pending[scope]=(ticket,now,now,now);
                        else if(previous.Ticket!=ticket)_pending[scope]=(ticket,previous.First,now,previous.Retry);
                    }
                    // Debounce bursts (library scan/playback), but do not starve
                    // a busy profile forever. Only one projection at a time.
                    var next=_pending.Where(x=>x.Value.Retry<=now&&(now-x.Value.Changed>=TimeSpan.FromSeconds(30)||now-x.Value.First>=TimeSpan.FromMinutes(5))).OrderBy(x=>x.Value.First).FirstOrDefault();
                    if(next.Key is null)continue;
                    try
                    {
                        using var di=_services.CreateScope();var catalog=di.ServiceProvider.GetRequiredService<MisioFlixCatalogService>();
                        await catalog.RefreshUnitedBackgroundAsync(next.Key,next.Value.Ticket,stoppingToken).ConfigureAwait(false);
                        _pending.Remove(next.Key);
                    }
                    catch(Exception ex) when(ex is not OperationCanceledException||!stoppingToken.IsCancellationRequested)
                    {
                        _pending[next.Key]=(next.Value.Ticket,next.Value.First,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddMinutes(2));
                        // Never log a request, header, response body or exception message.
                        _logger.LogWarning("United background refresh failed: {Kind}",ex.GetType().Name);
                    }
                }
                catch(Exception ex) when(ex is not OperationCanceledException||!stoppingToken.IsCancellationRequested)
                {_logger.LogWarning("United background scheduling failed: {Kind}",ex.GetType().Name);}
            }
        }
        catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){}
    }
}
