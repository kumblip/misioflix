using System.Text.Json;
namespace MisioFlix.United.Development;
internal static class NativeResumeObservationTests
{
    internal static void Run()
    {
        var scope=new Scope(Guid.NewGuid(),Guid.NewGuid());var id=Guid.NewGuid();var root=Guid.NewGuid();var episode=Guid.NewGuid();
        var resume=NativeResumeKind.Resume;var fallback=NativeResumeKind.ResumableFallback;var next=NativeResumeKind.NextUp;
        void Check(bool yes,string label){if(!yes)throw new Exception("Native resume: "+label);Console.WriteLine("PASS native resume: "+label);}
        JsonElement Total(int count)=>JsonSerializer.SerializeToElement(count);
        JsonElement Empty()=>JsonSerializer.SerializeToElement(Array.Empty<object>());
        JsonElement Row(Guid item,string type="Movie",int position=100)=>JsonSerializer.SerializeToElement(new[]{new{Id=item,Type=type,UserData=new{PlaybackPositionTicks=position}}});
        NativeResumeObservation New()=>new(scope);
        bool Page(NativeResumeObservation o,NativeResumeKind kind,int offset,int total,JsonElement rows)=>o.Page(scope.Profile,kind,offset,rows,Total(total));
        var emptyVisibility=ResumeVisibilityInput.Parse(scope.Profile,null,null)!;
        var hidden=JsonSerializer.Serialize(new Dictionary<Guid,Guid[]>{{scope.Profile,[root]}});
        var removed=JsonSerializer.Serialize(new Dictionary<Guid,Dictionary<Guid,object>>{{scope.Profile,new(){{root,new{resumeId=episode,removedAtUtc="2026-01-01T00:00:00Z"}}}}});
        var visibility=ResumeVisibilityInput.Parse(scope.Profile,hidden,removed);
        Check(visibility is not null&&visibility.Hidden.Single()==root&&visibility.Removed[root].ResumeId==episode,"private visibility sources parsed");
        Check(ResumeVisibilityInput.Parse(scope.Profile,"{",null) is null&&ResumeVisibilityInput.Parse(scope.Profile,"null",null) is null&&
            ResumeVisibilityInput.Parse(scope.Profile,null,"[]") is null,"malformed files are not empty state");
        Check(ResumeVisibilityInput.Parse(scope.Profile,JsonSerializer.Serialize(new Dictionary<Guid,Guid[]>{{Guid.NewGuid(),[root]}}),null)!.Hidden.Count==0,
            "other profile does not affect visibility");
        Check(ResumeVisibilityInput.Parse(scope.Profile,JsonSerializer.Serialize(new Dictionary<Guid,Guid[]>{{scope.Profile,[root,root]}}),null) is null,"duplicate visibility roots rejected");
        NativeResumeEvidence? Complete(int position=100,ResumeVisibilityInput? v=null)
        {
            var o=New();
            Check(Page(o,resume,0,1,Row(id,position:position))&&Page(o,resume,1,1,Empty())&&o.RequireFallback(scope.Profile,false),"resume has exact terminal count");
            Check(Page(o,next,0,1,Row(episode,"Episode",0))&&Page(o,next,1,1,Empty()),"NextUp has exact terminal count");
            Check(o.SetHistory(scope.Profile,[new(root,episode,100,DateTimeOffset.UnixEpoch)])&&
                o.HistoryBatch(scope.Profile,[episode],Row(episode,"Episode"),Total(1))&&o.Visibility(scope.Profile,v??emptyVisibility),"history and visibility observed");
            return o.Seal();
        }
        var first=Complete();Check(first is {ResumeRows:1,NextUpRows:1,HistoryCandidates:1,HistoryAuthorized:1}&&first==Complete(),"deterministic evidence");
        Check(first!=Complete(200)&&first!=Complete(v:visibility),"playback and visibility changes change digest");
        var truncated=New();Check(Page(truncated,resume,0,2,Row(id))&&!Page(truncated,resume,1,2,Empty()),"early terminal refused");
        var dup=New();Check(Page(dup,resume,0,2,Row(id))&&!Page(dup,resume,1,2,Row(id)),"duplicate native row refused");
        var changed=New();Check(Page(changed,resume,0,2,Row(id))&&!Page(changed,resume,1,3,Row(episode,"Episode")),"changed count refused");
        var foreign=New();Check(!foreign.Page(Guid.NewGuid(),resume,0,Empty(),Total(0)),"foreign profile refused");
        var wrongNext=New();Check(!Page(wrongNext,next,0,1,Row(id)),"NextUp only accepts episodes");
        var missing=New();Check(!missing.Page(scope.Profile,resume,0,Empty(),default),"missing count refused");
        var incomplete=New();Check(Page(incomplete,resume,0,0,Empty())&&incomplete.RequireFallback(scope.Profile,true)&&
            Page(incomplete,next,0,0,Empty())&&incomplete.SetHistory(scope.Profile,[])&&incomplete.Visibility(scope.Profile,emptyVisibility)&&
            incomplete.Seal() is null,"required fallback cannot be skipped");
        var excluded=New();Check(Page(excluded,resume,0,0,Empty())&&excluded.RequireFallback(scope.Profile,true)&&Page(excluded,fallback,0,0,Empty())&&
            Page(excluded,next,0,0,Empty())&&excluded.SetHistory(scope.Profile,[new(root,episode,0,DateTimeOffset.UnixEpoch)])&&
            excluded.HistoryBatch(scope.Profile,[episode],Empty(),Total(0))&&excluded.Visibility(scope.Profile,emptyVisibility)&&
            excluded.Seal() is {HistoryCandidates:1,HistoryAuthorized:0},"counted inaccessible history row is not projected");
        var badBatch=New();Check(badBatch.SetHistory(scope.Profile,[new(root,episode,0,DateTimeOffset.UnixEpoch)])&&
            !badBatch.HistoryBatch(scope.Profile,[episode],Row(id),Total(1)),"unexpected history result refused");
        var many=New();int size=3201;
        for(int offset=0;offset<size;)
        {
            int length=Math.Min(200,size-offset);
            var rows=JsonSerializer.SerializeToElement(Enumerable.Range(offset,length).Select(n=>new{Id=new Guid(n+1,0,0,new byte[8]),Type="Movie",UserData=new{PlaybackPositionTicks=100}}));
            if(!Page(many,resume,offset,size,rows))throw new Exception("large resume traversal");
            offset+=length;
        }
        Check(Page(many,resume,size,size,Empty())&&many.RequireFallback(scope.Profile,false)&&Page(many,next,0,0,Empty())&&
            many.SetHistory(scope.Profile,[])&&many.Visibility(scope.Profile,emptyVisibility)&&many.Seal() is {ResumeRows:3201},"more than 3000 resume rows supported");
        using var stop=new CancellationTokenSource();stop.Cancel();bool cancelled=false;
        try{New().Page(scope.Profile,resume,0,Empty(),Total(0),stop.Token);}catch(OperationCanceledException){cancelled=true;}
        Check(cancelled,"cancellation respected");
        Console.WriteLine("All C# native resume observation tests passed.");
    }
}
