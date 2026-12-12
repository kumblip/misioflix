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
        bool Collections(NativeFamilyObservation o,string name="Collection")=>o.CollectionMembership(scope.Profile,series,[(collection,name)])&&o.CollectionMembership(scope.Profile,movie,[]);
        NativeFamilyEvidence? Complete(int played=0,string name="Collection")
        {
            var o=New();
            Check(o.Page(scope.Profile,0,Row(played),Total(1),[address])&&End(o,1)&&Collections(o,name),"complete episode traversal and collection memberships");
            return o.Seal();
        }
        var first=Complete();Check(first is {Episodes:1,CollectionRoots:2,CollectionEdges:1}&&first.Fingerprint.Length==64&&first==Complete(),"stable evidence");
        Check(first!=Complete(1),"episode playback changes fingerprint");
        Check(first!=Complete(0,"Renamed"),"collection rename changes fingerprint");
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
