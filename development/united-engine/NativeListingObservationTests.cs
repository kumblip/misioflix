using System.Text.Json;
namespace MisioFlix.United.Development;
internal static class NativeListingObservationTests
{
    internal static void Run()
    {
        var scope=new Scope(Guid.NewGuid(),Guid.NewGuid());var view=Guid.NewGuid();var item=Guid.NewGuid();var second=Guid.NewGuid();
        var main=new NativeListingKey(NativeListingKind.Main);var direct=new NativeListingKey(NativeListingKind.Direct,view);
        void Check(bool yes,string label){if(!yes)throw new Exception("Native listing: "+label);Console.WriteLine("PASS native listing: "+label);}
        JsonElement Rows(params (Guid Id,int Played)[] rows)=>JsonSerializer.SerializeToElement(rows.Select(x=>new{Id=x.Id.ToString("N"),Type="Movie",UserData=new{PlayCount=x.Played}}));
        bool Page(NativeListingObservation o,NativeListingKey k,int offset,int total,params (Guid,int)[] rows)
            =>o.Page(scope.Profile,k,offset,Rows(rows),JsonSerializer.SerializeToElement(total));
        NativeListingEvidence? Complete(int played=0)
        {
            var o=new NativeListingObservation(scope);
            Check(Page(o,main,0,2,(item,played))&&Page(o,main,1,2,(second,0))&&Page(o,main,2,2),"short pages advance to exact terminal count");
            Check(Page(o,direct,0,1,(item,played))&&Page(o,direct,1,1),"direct view has independent terminal count");
            return o.Seal([view]);
        }
        var first=Complete();Check(first is {Queries:2,Records:3}&&first.Fingerprint.Length==64&&first==Complete(),"complete listing evidence deterministic");
        Check(first!=Complete(1),"personal data changes fingerprint at equal count");
        var ordered=new NativeListingObservation(scope);var reordered=new NativeListingObservation(scope);
        var original=JsonSerializer.SerializeToElement(new[]{new{Id=item.ToString("N"),Type="Movie",UserData=new{PlayCount=1,Played=true}}});
        var differentOrder=JsonSerializer.SerializeToElement(new[]{new{UserData=new{Played=true,PlayCount=1},Type="Movie",Id=item.ToString("N")}});
        Check(ordered.Page(scope.Profile,main,0,original,JsonSerializer.SerializeToElement(1))&&Page(ordered,main,1,1)&&
              reordered.Page(scope.Profile,main,0,differentOrder,JsonSerializer.SerializeToElement(1))&&Page(reordered,main,1,1)&&
              ordered.Seal([])==reordered.Seal([]),"JSON object property order does not change content evidence");
        Check(ordered.ReplayKeys().SequenceEqual(new[]{main})&&
            NativeListingObservation.QueryPath(scope.Profile,direct,400).Contains($"ParentId={view:N}&Recursive=false")&&
            NativeListingObservation.QueryPath(scope.Profile,new(NativeListingKind.Target,view,item),1).EndsWith("StartIndex=1&Limit=1"),
            "replay keys and query shape are explicit and bounded");
        var missing=new NativeListingObservation(scope);Page(missing,main,0,0);
        Check(missing.Seal([view]) is null,"missing direct view cannot seal");
        var shortPage=new NativeListingObservation(scope);
        Check(Page(shortPage,main,0,2,(item,0))&&!Page(shortPage,main,1,2)&&shortPage.Seal([]) is null,"early empty page rejected");
        var duplicate=new NativeListingObservation(scope);
        Check(Page(duplicate,main,0,2,(item,0))&&!Page(duplicate,main,1,2,(item,1)),"duplicate across pages rejected");
        var changed=new NativeListingObservation(scope);
        Check(Page(changed,main,0,2,(item,0))&&!Page(changed,main,1,3,(second,0)),"changing total rejected");
        var skipped=new NativeListingObservation(scope);
        Check(!Page(skipped,main,1,2,(item,0)),"skipped first page rejected");
        var foreign=new NativeListingObservation(scope);
        Check(!foreign.Page(Guid.NewGuid(),main,0,Rows(),JsonSerializer.SerializeToElement(0)),"foreign profile rejected");
        var target=new NativeListingObservation(scope);
        Check(!Page(target,new(NativeListingKind.Target,view,item),0,1,(second,0)),"target identity mismatch rejected");
        var notEnded=new NativeListingObservation(scope);Page(notEnded,main,0,1,(item,0));
        Check(notEnded.Seal([]) is null,"terminal page is mandatory even at reported total");
        var missingTotal=new NativeListingObservation(scope);
        Check(!missingTotal.Page(scope.Profile,main,0,Rows(),default),"missing count cannot be assumed zero");
        var empty=new NativeListingObservation(scope);
        Check(Page(empty,main,0,0)&&empty.Seal([]) is {Records:0,Queries:1},"verified empty main listing allowed");
        var cancelled=new NativeListingObservation(scope);using var stop=new CancellationTokenSource();stop.Cancel();
        bool observed=false;try{cancelled.Page(scope.Profile,main,0,Rows(),JsonSerializer.SerializeToElement(0),stop.Token);}catch(OperationCanceledException){observed=true;}
        Check(observed,"cancellation respected");
        Console.WriteLine("All C# native listing observation tests passed.");
    }
}
