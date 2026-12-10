using System.Security.Cryptography;
using System.Text;
namespace MisioFlix.United.Development;

// Special address, interpreted ONLY in Domain.Carousel. Never resolve it as a
// Jellyfin item. The producer refreshes the due view(s), not media metadata.
internal static class CarouselTimeAddress
{
    internal static readonly Guid View=Guid.ParseExact("4d464354000000000000000000000001","N");
}

internal sealed partial class EngineStore
{
    // Expected must be captured together with carouselNextCheck from the
    // committed projection in one read transaction (future reader contract).
    // Only the clean current private scope can schedule this derivative event.
    internal IngressResult AppendCarouselDue(Scope scope,State expected,long boundaryMs,DateTimeOffset now)
    {
        Validate(scope);
        if(scope.IsShared)throw new ArgumentException("Temporal view requires profile");
        _=DateTimeOffset.FromUnixTimeMilliseconds(boundaryMs);
        if(boundaryMs>now.ToUnixTimeMilliseconds())return IngressResult.Unchanged;
        using var db=Open();using var tx=db.BeginTransaction(deferred:false);
        var state=Read(db,tx,scope);var shared=Read(db,tx,scope.Shared);
        if(state!=expected||!state.Prepared||state.Gap||state.Head!=state.Cursor||
           !shared.Prepared||shared.Gap||shared.Head!=shared.Cursor||state.SharedGeneration!=shared.Generation)
            return IngressResult.Superseded;
        if(!HasCheckpointCoverage(db,tx,scope.Shared,shared))
        {
            Run(db,tx,EngineSql.ServerGap,("$s",scope.S),("$reason",(int)GapReason.Unknown));
            tx.Commit();return IngressResult.Gap;
        }
        if(!HasCheckpointCoverage(db,tx,scope,state))
        {
            MarkGap(db,tx,scope,GapReason.Unknown);tx.Commit();return IngressResult.Gap;
        }
        var view=CarouselTimeAddress.View.ToString("N");
        Run(db,tx,EngineSql.Append,Args(scope,("$seq",checked(state.Head+1)),("$id",Guid.NewGuid().ToString("N")),
            ("$domain",(int)Domain.Carousel),("$kind",(int)EventKind.Invalidate),("$root",view),("$source",view)));
        Run(db,tx,EngineSql.AdvanceHead,Args(scope));
        tx.Commit();return IngressResult.Recorded;
    }
}

internal sealed partial class EventIngress
{
    internal IngressResult ConfigurationChanged()=>Run(()=>Gap(null));
    // Until the existing language index supplies complete old/new dependencies,
    // a language update is shared uncertainty, not a guessed family.
    internal IngressResult LanguageIndexChanged()=>Run(()=>Gap(null));
    internal IngressResult CarouselDue(Guid profile,State expected,long boundaryMs,DateTimeOffset now)
    {
        if(profile==Guid.Empty)throw new ArgumentException("Temporal view requires profile");
        return Run(()=>
        {
            var result=store.AppendCarouselDue(new Scope(server,profile),expected,boundaryMs,now);
            if(result==IngressResult.Recorded)_recorded++;
            else if(result==IngressResult.Gap)_gaps++;
            return result;
        });
    }
}

// Store ONLY an in-process SHA-256 of a caller's allowlisted, canonical catalog
// configuration projection. The production config and its secrets stay outside
// the journal. Startup/restart remains a mandatory durable barrier.
internal sealed class ConfigurationObservation(EventIngress ingress)
{
    private readonly object _gate=new();
    private string? _last;
    internal IngressResult Observe(ReadOnlySpan<byte> catalogProjection)
    {
        var stamp=Convert.ToHexString(SHA256.HashData(catalogProjection));
        lock(_gate)
        {
            if(ingress.Status==IngressState.Faulted)return IngressResult.Faulted;
            if(ingress.Status!=IngressState.Capturing)return IngressResult.Offline;
            if(stamp==_last)return IngressResult.Unchanged;
            var result=ingress.ConfigurationChanged();
            if(result==IngressResult.Gap)_last=stamp;
            return result;
        }
    }
}

// One observer per server. Backward UTC jumps can re-enter expired elapsed-day
// ranges. Force reconciliation rather than silently accepting a future view.
internal sealed class CarouselClockObservation(EventIngress ingress)
{
    private readonly object _gate=new();
    private DateTimeOffset? _last;
    internal IngressResult Observe(DateTimeOffset now)
    {
        lock(_gate)
        {
            if(ingress.Status==IngressState.Faulted)return IngressResult.Faulted;
            if(ingress.Status!=IngressState.Capturing)return IngressResult.Offline;
            if(_last is { } last&&now<last)
            {
                var result=ingress.Uncertain();
                if(result==IngressResult.Gap)_last=now;
                return result;
            }
            _last=now;return IngressResult.Unchanged;
        }
    }
}
