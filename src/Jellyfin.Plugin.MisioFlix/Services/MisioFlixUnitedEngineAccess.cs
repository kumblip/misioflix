#if UNITED_ENGINE_DEVELOPMENT
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using MisioFlix.United.Development;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Opt-in compile only on the test branch. No route, no production switch,
    // no initialization or writes to the existing store. The host must keep
    // the old authorized route for null and guard actual HTTP publication.
    internal async Task<ProjectionStartup?> ReadUnitedEngineStartupAsync(HttpRequest caller,
        string? revision,CancellationToken cancel)
    {
        try
        {
            JsonElement me=default;
            var (origin,auth,uid)=await AuthenticatedUserAsync(caller,cancel,user=>me=user.Clone()).ConfigureAwait(false);
            if(!Guid.TryParse(uid,out var profile)||profile==Guid.Empty||
               !StartupAccessInput.EligibleUnrestrictedUser(me,profile))return null;
            var policy=UnitedStartupPolicy(me,profile);
            if(policy is null||!policy.Value.Unrestricted)return null;
            using var info=await GetJsonAsync(origin,"System/Info/Public",auth,cancel).ConfigureAwait(false);
            if(!Guid.TryParse(Text(Get(info.RootElement,"Id")),out var server)||server==Guid.Empty)return null;
            var scope=new UnitedCatalogScope(server,profile);
            var clock=UnitedSourceClock.Current(profile);var ticket=UnitedSourceClock.Ticket(profile);
            var account=_mal.LinkedMalAccountId(uid);
            var loopback=Plugin.Instance?.Configuration.JellyfinLoopbackUrl;
            bool Current()=>clock.Active&&Plugin.Instance?.Configuration.Enabled==true&&
                Plugin.Instance?.Configuration.JellyfinLoopbackUrl==loopback&&
                caller.Headers.Authorization.ToString()==auth&&
                UnitedSourceClock.Current(profile)==clock&&UnitedSourceClock.Ticket(profile)==ticket&&
                _mal.LinkedMalAccountId(uid)==account;
            if(!Current())return null;
            var store=new EngineStore(Path.Combine(Path.GetDirectoryName(_homePreferencesPath)!,
                "united-database-v1",UnitedCatalogStore.DatabaseName));
            async Task<bool> Verify(ProjectionStartup candidate,CancellationToken ct)
            {
                if(!Current()||candidate.Scope!=new Scope(server,profile)||candidate.MalAccount!=account)return false;
                var header=StartupAccessInput.VerificationHeader(candidate);if(header is null||!StartupAccessInput.VisibleLibraryReferences(candidate))return false;
                using var metadata=JsonDocument.Parse(candidate.MetadataJson);
                async Task<bool> HeaderCurrent()
                {
                    if(!Current()||!JsonElement.DeepEquals(Get(metadata.RootElement,"carouselRules"),ReadUnitedCarouselRules(profile)))return false;
                    var connection=await _mal.ReadLocalConnectionAsync(uid,ct).ConfigureAwait(false);
                    var live=JsonSerializer.SerializeToElement(new{connected=connection.Connected,username=connection.Username,malUserId=connection.MalUserId});
                    return Current()&&JsonElement.DeepEquals(Get(metadata.RootElement,"malConnection"),live);
                }
                if(!await HeaderCurrent().ConfigureAwait(false))return false;
                var rows=candidate.ResumeRows.ToDictionary(row=>row.Id.ToString("N"),
                    row=>new UnitedCatalogEntry(row.Id.ToString("N"),UnitedDigest(row.Json),row.Json),StringComparer.Ordinal);
                // Reuse the production live ID, type, episode/root, library,
                // collection and final Users/Me verifier. Explicit experimental
                // live-only mode, not fabricated historical policy evidence.
                // Restricted profiles must still use the fully verified route.
                if(!await VerifyUnitedStartupAccessAsync(caller,origin,auth,uid,scope,
                    new UnitedPatchBaseline(rows,header),null,ct,authenticatedUser:me,allowUnrestrictedEngineUser:true).ConfigureAwait(false))return false;
                if(!await HeaderCurrent().ConfigureAwait(false))return false;
                // Final live policy, including playback rights, after every
                // async dependency and before returning to the read stamp CAS.
                var last=await UnitedStartupPolicyAsync(origin,auth,profile,ct).ConfigureAwait(false);
                return last==policy&&Current();
            }
            var result=await store.ReadAuthorizedStartupAsync(new StartupAuthorization(new Scope(server,profile),Verify,Current),
                revision,()=>DateTimeOffset.UtcNow,cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            return Current()?result:null;
        }
        catch(Exception ex) when(ex is HttpRequestException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or IOException)
        {cancel.ThrowIfCancellationRequested();return null;}
    }
}
#endif
