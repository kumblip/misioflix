using Jellyfin.Plugin.MisioFlix.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MisioFlix.Controllers;

[ApiController]
[Route("MisioFlix/api/diagnostics")]
[Authorize(Policy = Policies.RequiresElevation)]
public sealed class MisioFlixDiagnosticsController : ControllerBase
{
    [HttpGet("state")]
    public async Task<IActionResult> State([FromServices] MisioFlixCatalogService catalog, [FromServices] MisioFlixMalService mal, [FromServices] MisioFlixNfoCollectionsService nfo, CancellationToken cancel)
    {
        Response.Headers.CacheControl = "private, no-store";
        var checks = new Dictionary<string, object>();
        async Task Check(string name, Func<Task<object>> read)
        {
            try { checks[name] = new { ok = true, data = await read().ConfigureAwait(false) }; }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception ex) { checks[name] = new { ok = false, error = ex.GetType().Name }; }
        }
        string user;
        try { user = await catalog.GetAuthenticatedUserIdAsync(Request, cancel).ConfigureAwait(false); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { return new EmptyResult(); }
        try
        {
            await Check("storage", () => catalog.ReadDiagnosticStorageAsync(Request, cancel));
            await Check("mal", async () => { var c = await mal.GetConnectionAsync(user, cancel, refreshProfile: true).ConfigureAwait(false); return new { connected = c.Connected }; });
            await Check("languageIndex", async () => await catalog.ReadLanguageFlagsIndexStatusAsync(cancel).ConfigureAwait(false));
            var nfoStatus = nfo.Status;
            return Ok(new { version = typeof(Plugin).Assembly.GetName().Version?.ToString(), enabled = Plugin.Instance?.Configuration.Enabled == true, checkedUtc = DateTimeOffset.UtcNow, checks, nfo = new { nfoStatus.Running, nfoStatus.LastRunUtc, nfoStatus.ScannedMedia, nfoStatus.Error }, performance = MisioFlixDiagnostics.Snapshot() });
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { return new EmptyResult(); }
    }

    [HttpGet("memory-maintenance")]
    public IActionResult MemoryMaintenance() { Response.Headers.CacheControl = "private, no-store"; return Ok(MisioFlixCatalogWarmupHostedService.MemoryMaintenanceState()); }
    [HttpPost("memory-maintenance")]
    public IActionResult QueueMemoryMaintenance([FromServices] MisioFlixCatalogWarmupHostedService maintenance,
        CancellationToken cancel, [FromQuery] bool immediate = false)
    {
        Response.Headers.CacheControl = "private, no-store";
        return Ok(immediate ? maintenance.RunMemoryMaintenanceNow(cancel) : MisioFlixCatalogWarmupHostedService.RequestMemoryMaintenance());
    }

    [HttpGet]
    public IActionResult Read() { Response.Headers.CacheControl = "private, no-store"; return Ok(MisioFlixDiagnostics.Snapshot()); }
    [HttpPost("enable")]
    public IActionResult Enable([FromQuery] bool enabled, [FromQuery] bool capture = false)
    {
        if (!enabled && capture)
        {
            Response.Headers.CacheControl = "private, no-store";
            return Ok(MisioFlixDiagnostics.StopAndSnapshot());
        }
        MisioFlixDiagnostics.SetEnabled(enabled);
        return Read();
    }
    [HttpPost("reset")]
    public IActionResult Reset() { MisioFlixDiagnostics.Reset(); return Read(); }
}
