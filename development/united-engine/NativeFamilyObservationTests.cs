using System.Text.Json;
namespace MisioFlix.United.Development;
internal static class NativeFamilyObservationTests
{
    internal static void Run()
    {
        var scope=new Scope(Guid.NewGuid(),Guid.NewGuid());var series=Guid.NewGuid();var movie=Guid.NewGuid();var season=Guid.NewGuid();var episode=Guid.NewGuid();var other=Guid.NewGuid();var collection=Guid.NewGuid();
        var roots=new Dictionary<Guid,bool>{{series,true},{movie,false}};
        var seasons=new Dictionary<Guid,Guid>{{season,series}};
        var address=new NativeEpisodeAddress(episode,series,season,1,1);
        NativeFamilyObservation New()=>new(scope,roots,seasons);
        void Check(bool yes,string label){if(!yes)throw new Exception("Native family: "+label);Console.WriteLine("PASS native family: "+label);}
        JsonElement Total(int count)=>JsonSerializer.SerializeToElement(count);
        JsonElement Empty()=>JsonSerializer.SerializeToElement(Array.Empty<object>());
        JsonElement Row(int played=0,Guid? parent=null,bool data=true)=>JsonSerializer.SerializeToElement(new[]{new{Id=episode,Type="Episode",SeriesId=parent??series,SeasonId=season,UserData=data?new{Played=played>0,PlaybackPositionTicks=played*100}:null}});
        bool End(NativeFamilyObservation o,int count)=>o.Page(scope.Profile,count,Empty(),Total(count),[]);
        bool Collections(NativeFamilyObservation o,string name="Collection",int count=2)=>o.CollectionMembership(scope.Profile,series,[(collection,name)])&&o.CollectionMembership(scope.Profile,movie,[])&&o.CollectionCounts(scope.Profile,new Dictionary<Guid,int>{{collection,count}});
        NativeFamilyEvidence? Complete(int played=0,string name="Collection",int count=2)
        {
            var o=New();
            Check(o.Page(scope.Profile,0,Row(played),Total(1),[address])&&End(o,1)&&Collections(o,name,count),"complete episode traversal and collection memberships");
            return o.Seal();
        }
        var first=Complete();Check(first is {Episodes:1,CollectionRoots:2,CollectionEdges:1}&&first.Fingerprint.Length==64&&first==Complete(),"stable evidence");
        Check(first!=Complete(1),"episode playback changes fingerprint");
        Check(first!=Complete(0,"Renamed"),"collection rename changes fingerprint");
        Check(first!=Complete(count:3),"collection count changes fingerprint with identical memberships and episodes");
        Check(Complete(count:0) is not null&&first!=Complete(count:0),"explicit native zero is retained, not treated as missing");
        NativeFamilyObservation WithMemberships()
        {
            var o=New();
            Check(End(o,0)&&o.CollectionMembership(scope.Profile,series,[(collection,"A"),(other,"Z")])&&
                o.CollectionMembership(scope.Profile,movie,[(collection,"A")]),"two roots share chosen collection");
            return o;
        }
        Check(WithMemberships().Seal() is null,"missing native counts prevent seal");
        Check(!WithMemberships().CollectionCounts(scope.Profile,new Dictionary<Guid,int>()),"missing chosen collection count rejected");
        Check(!WithMemberships().CollectionCounts(scope.Profile,new Dictionary<Guid,int>{{collection,2},{other,2}}),"unconsumed count rejected");
        Check(!WithMemberships().CollectionCounts(scope.Profile,new Dictionary<Guid,int>{{collection,-1}}),"negative native count rejected");
        Check(!WithMemberships().CollectionCounts(Guid.NewGuid(),new Dictionary<Guid,int>{{collection,2}}),"foreign profile count rejected");
        var counted=WithMemberships();var mutable=new Dictionary<Guid,int>{{collection,2}};
        Check(counted.CollectionCounts(scope.Profile,mutable),"exact distinct chosen counts accepted");
        mutable[collection]=7;
        var unchanged=WithMemberships();
        Check(unchanged.CollectionCounts(scope.Profile,new Dictionary<Guid,int>{{collection,2}})&&counted.Seal()==unchanged.Seal(),
            "observed counts copied rather than retaining mutable input");
        var repeatedCounts=WithMemberships();
        Check(repeatedCounts.CollectionCounts(scope.Profile,new Dictionary<Guid,int>{{collection,2}})&&
            !repeatedCounts.CollectionCounts(scope.Profile,new Dictionary<Guid,int>{{collection,2}})&&repeatedCounts.Seal() is null,
            "duplicate count observation rejected");
        var noBadges=New();
        Check(End(noBadges,0)&&noBadges.CollectionMembership(scope.Profile,series,[])&&noBadges.CollectionMembership(scope.Profile,movie,[])&&
            noBadges.CollectionCounts(scope.Profile,new Dictionary<Guid,int>())&&noBadges.Seal() is not null,"verified empty count coverage allowed");
        var wrong=New();Check(!wrong.Page(scope.Profile,0,Row(parent:other),Total(1),[address]),"foreign series rejected");
        var wrongSeason=New();Check(!wrongSeason.Page(scope.Profile,0,Row(),Total(1),[address with{Season=other}]),"unknown season rejected");
        var missingData=New();Check(!missingData.Page(scope.Profile,0,Row(data:false),Total(1),[address]),"missing user data rejected");
        var repeated=New();Check(repeated.Page(scope.Profile,0,Row(),Total(2),[address])&&!repeated.Page(scope.Profile,1,Row(),Total(2),[address]),"duplicate episode rejected");
        var shortPage=New();Check(shortPage.Page(scope.Profile,0,Row(),Total(2),[address])&&!End(shortPage,1),"changing count rejected");
        var early=New();Check(!early.Page(scope.Profile,0,Empty(),Total(1),[]),"early end rejected");
        var foreign=New();Check(!foreign.Page(Guid.NewGuid(),0,Empty(),Total(0),[]),"foreign profile rejected");
        var incomplete=New();Check(incomplete.Page(scope.Profile,0,Row(),Total(1),[address])&&Collections(incomplete)&&incomplete.Seal() is null,"terminal episode page required");
        var noCollection=New();Check(End(noCollection,0)&&noCollection.CollectionMembership(scope.Profile,series,[])&&noCollection.Seal() is null,"each root needs collection observation even if empty");
        var duplicateCollection=New();Check(!duplicateCollection.CollectionMembership(scope.Profile,series,[(collection,"A"),(collection,"B")]),"duplicate collection rejected");
        var empty=New();Check(End(empty,0)&&Collections(empty)&&empty.Seal() is {Episodes:0},"verified empty episode listing allowed");
        using var stop=new CancellationTokenSource();stop.Cancel();bool cancelled=false;
        try{New().Page(scope.Profile,0,Empty(),Total(0),[],stop.Token);}catch(OperationCanceledException){cancelled=true;}
        Check(cancelled,"cancellation respected");
        Console.WriteLine("All C# native family observation tests passed.");
    }
}
