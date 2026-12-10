using Jellyfin.Plugin.MisioFlix.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MisioFlix.Controllers;

[ApiController]
[Route("MisioFlix/api/backups")]
[Authorize(Policy = Policies.RequiresElevation)]
public sealed class MisioFlixBackupController(MisioFlixBackupService backups) : ControllerBase
{
    private void NoCache() => Response.Headers.CacheControl = "private, no-store";
    [HttpGet]
    public async Task<IActionResult> Status(CancellationToken cancel)
    { NoCache(); return Ok(await backups.StatusAsync(cancel)); }

    public sealed record BeforeUpdateRequest(string TargetVersion);
    public sealed record RestoreRequest(string Name);
    [HttpPost("create")]
    public Task<IActionResult> Create(CancellationToken cancel) => CreateCore(null,cancel);
    [HttpPost("before-update")]
    public Task<IActionResult> BeforeUpdate([FromBody] BeforeUpdateRequest request,CancellationToken cancel)
        => string.IsNullOrWhiteSpace(request.TargetVersion) ? Task.FromResult<IActionResult>(BadRequest(new {error="Brak wersji docelowej."})) : CreateCore(request.TargetVersion,cancel);
    private async Task<IActionResult> CreateCore(string? target,CancellationToken cancel)
    {
        NoCache();
        try { return Ok(await backups.CreateAsync(target,cancel)); }
        catch (ArgumentException) { return BadRequest(new {error="Nieprawidłowa wersja docelowa."}); }
        catch (InvalidOperationException ex) { return Conflict(new {error=ex.Message}); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return StatusCode(500,new {error="Nie udało się utworzyć i sprawdzić kopii. Sprawdź log Jellyfin."}); }
    }
    [HttpGet("download")]
    public async Task<IActionResult> Download([FromQuery] string name,CancellationToken cancel)
    {
        NoCache();
        try { return File(await backups.OpenAsync(name,cancel),"application/zip",name); }
        catch (FileNotFoundException) { return NotFound(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return BadRequest(new {error="Nieprawidłowa lub uszkodzona kopia."}); }
    }
    [HttpPost("restore")]
    public async Task<IActionResult> Restore([FromBody] RestoreRequest request,CancellationToken cancel)
    {
        NoCache();
        try { await backups.StageRestoreAsync(request.Name,cancel); return Ok(new {pending=true}); }
        catch (FileNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new {error=ex.Message}); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return BadRequest(new {error="Nie udało się przygotować przywracania."}); }
    }
    [HttpPost("cancel-restore")]
    public async Task<IActionResult> Cancel(CancellationToken cancel)
    { NoCache(); await backups.CancelRestoreAsync(cancel); return Ok(new {pending=false}); }
}
