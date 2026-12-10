using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.MisioFlix.Services;

internal static class MisioFlixMaintenanceSchedule
{
    internal static bool RetryAllowed(DateTimeOffset? lastAttempt, DateTimeOffset now) =>
        !lastAttempt.HasValue || lastAttempt.Value > now || now - lastAttempt.Value >= TimeSpan.FromHours(6);

    internal static bool IsDue(DateTimeOffset? lastSuccess, DateTimeOffset now) =>
        !lastSuccess.HasValue || lastSuccess.Value > now || now - lastSuccess.Value >= TimeSpan.FromDays(3);
}

public sealed class MisioFlixLanguageRefreshHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<MisioFlixLanguageRefreshHostedService> _logger;
    public MisioFlixLanguageRefreshHostedService(IServiceScopeFactory scopes, ILogger<MisioFlixLanguageRefreshHostedService> logger)
    { _scopes = scopes; _logger = logger; }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Stagger initial work relative to the NFO service (2 min).
            await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                if (Plugin.Instance?.Configuration is { Enabled: true, AutoRefreshLanguageFlags: true })
                {
                    try
                    {
                        using var scope = _scopes.CreateScope();
                        var catalog = scope.ServiceProvider.GetRequiredService<MisioFlixCatalogService>();
                        var status = await catalog.ReadLanguageFlagsIndexStatusAsync(stoppingToken).ConfigureAwait(false);
                        if (MisioFlixMaintenanceSchedule.IsDue(status.updatedUtc, DateTimeOffset.UtcNow))
                            await catalog.RefreshLanguageFlagsNativeAsync(stoppingToken, onlyIfDue: true).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                    catch (Exception ex) { _logger.LogWarning(ex, "MisioFlix scheduled language refresh failed; will retry"); }
                }
                await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
