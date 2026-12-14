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
        // Actual native positions, precedence, visibility and history replacement
        // are independently replayed from the observed pages.
        NativeResumeObservation Replay(bool removed=false,bool watched=false,bool history=false)
        {
            var o=new NativeResumeObservation(scope,_=>root);
            var rows=JsonSerializer.SerializeToElement(new[]{new{Id=id.ToString("N"),Type="Movie",RunTimeTicks=1000L,
                UserData=new{PlaybackPositionTicks=250L,LastPlayedDate="2026-01-02T00:00:00Z"}}});
            var episodes=JsonSerializer.SerializeToElement(new[]{new{Id=episode.ToString("N"),Type="Episode",SeriesId=root.ToString("N"),
                RunTimeTicks=1000L,ParentIndexNumber=1,IndexNumber=2,UserData=new{PlaybackPositionTicks=0L}}});
            if(!Page(o,resume,0,1,rows)||!Page(o,resume,1,1,Empty())||!o.RequireFallback(scope.Profile,false)||
               !Page(o,next,0,1,episodes)||!Page(o,next,1,1,Empty())||
               !o.SetHistory(scope.Profile,history?[new(root,episode,500,DateTimeOffset.UnixEpoch)]:[]))
                throw new Exception("replay fixture");
            if(history&&!o.HistoryBatch(scope.Profile,[episode],episodes,Total(1)))throw new Exception("history replay fixture");
            if(!o.Visibility(scope.Profile,new([root],removed?new Dictionary<Guid,RemovedResumeInput>{{id,new(id,DateTimeOffset.Parse("2026-01-03T00:00:00Z"))}}:new Dictionary<Guid,RemovedResumeInput>())))
                throw new Exception("visibility replay fixture");
            return o;
        }
        object Entry(Guid item,Guid catalog,double progress,bool nextUp,long ticks,string type,string last,int? season=null,int? episodeNumber=null)
            =>new{id=item.ToString("N"),catalog_id=catalog.ToString("N"),progress_percent=progress,season,episode=episodeNumber,
                next_up=nextUp,position_ticks=ticks,resume_type=type,last_played=last};
        var movieEntry=Entry(id,id,25,false,250,"Movie","2026-01-02T00:00:00Z");
        var nextEntry=Entry(episode,root,0,true,0,"Episode","",1,2);
        JsonElement Output(object[] items,object[] hidden)=>JsonSerializer.SerializeToElement(new{items,hidden});
        var decisions=new Dictionary<Guid,bool>{{id,false},{episode,false}};
        var replay=Replay();
        Check(replay.VerifyReplay(scope.Profile,decisions,Output([movieEntry],[nextEntry]),default)&&replay.Seal()?.ReplayVerified==true,
            "independent replay preserves real position and hidden NextUp");
        bool OutputRefused(Action action)
        {try{action();return false;}catch(InvalidDataException){return true;}}
        var sealedOutput=replay.CaptureVerifiedOutput(default);
        var allowed=new Dictionary<Guid,string>{{id,"Movie"},{root,"Series"}};
        JsonElement Header(JsonElement value)=>JsonSerializer.SerializeToElement(new{server=scope.S,profile=scope.P,resume=value});
        var header=Header(Output([movieEntry],[nextEntry]));
        var audit=EngineStore.VerifyResumeOutput(scope,sealedOutput.Output,header,allowed,default);
        EngineStore.VerifyRepeatedResumeProjection(scope,sealedOutput.Evidence,audit,sealedOutput,header,allowed,default);
        Check(audit is {SourceRows:2,VisibleRows:1,HiddenRows:1,ExcludedRows:0},"final replay binds actual ordered header");
        var restricted=new Dictionary<Guid,string>{{id,"Movie"}};
        var restrictedHeader=Header(Output([movieEntry],[]));
        var restrictedAudit=EngineStore.VerifyResumeOutput(scope,sealedOutput.Output,restrictedHeader,restricted,default);
        EngineStore.VerifyRepeatedResumeProjection(scope,sealedOutput.Evidence,restrictedAudit,sealedOutput,restrictedHeader,restricted,default);
        Check(restrictedAudit.ExcludedRows==1&&restrictedAudit.HiddenRows==0,"final replay preserves authorized exclusion evidence");
        Check(OutputRefused(()=>EngineStore.VerifyRepeatedResumeProjection(scope,sealedOutput.Evidence,
            restrictedAudit with{ExcludedRows=0,SourceRows=1},sealedOutput,restrictedHeader,restricted,default)),
            "final replay rejects fabricated exclusion counters");
        Check(OutputRefused(()=>EngineStore.VerifyRepeatedResumeProjection(scope,sealedOutput.Evidence,audit,
            sealedOutput with{Output=Output([Entry(id,id,30,false,300,"Movie","2026-01-02T00:00:00Z")],[nextEntry])},header,allowed,default)),
            "final replay rejects same-count output substitution");
        Check(OutputRefused(()=>EngineStore.VerifyRepeatedResumeProjection(scope,sealedOutput.Evidence,audit,sealedOutput,
            Header(Output([movieEntry,nextEntry],[])),allowed,default)),"final replay rejects stored hidden-to-visible mutation");
        Check(OutputRefused(()=>EngineStore.VerifyRepeatedResumeProjection(scope,sealedOutput.Evidence,audit,sealedOutput,
            Header(Output([Entry(id,id,30,false,300,"Movie","2026-01-02T00:00:00Z")],[nextEntry])),allowed,default)),
            "final replay rejects changed durable position");
        Check(OutputRefused(()=>EngineStore.VerifyRepeatedResumeProjection(scope,sealedOutput.Evidence,audit,
            sealedOutput with{Evidence=sealedOutput.Evidence with{Scope=new(scope.Server,Guid.NewGuid())}},header,allowed,default)),
            "final replay rejects foreign profile");
        Check(OutputRefused(()=>EngineStore.VerifyRepeatedResumeProjection(scope,sealedOutput.Evidence,null,sealedOutput,header,allowed,default)),
            "final replay rejects missing output receipt");
        Check(OutputRefused(()=>Replay().CaptureVerifiedOutput(default)),"unsealed replay cannot yield output material");
        Check(!Replay().VerifyReplay(scope.Profile,decisions,Output([movieEntry,nextEntry],[]),default),"independent replay rejects visibility mismatch");
        Check(!Replay().VerifyReplay(scope.Profile,decisions,Output([Entry(id,id,30,false,300,"Movie","2026-01-02T00:00:00Z")],[nextEntry]),default),
            "independent replay rejects incorrect position");
        Check(Replay(removed:true).VerifyReplay(scope.Profile,decisions,Output([],[nextEntry]),default),"independent replay applies removal cutoff");
        Check(Replay().VerifyReplay(scope.Profile,new Dictionary<Guid,bool>{{id,true},{episode,false}},Output([],[nextEntry]),default),"independent replay applies local watched filter");
        Check(Replay(history:true).VerifyReplay(scope.Profile,decisions,Output([movieEntry],[Entry(episode,root,50,false,500,"Episode",DateTimeOffset.UnixEpoch.ToString("O"),1,2)]),default),
            "independent replay replaces NextUp with local playback");
        Check(Replay().Seal() is null,"enabled replay cannot seal without verification");
        using var stop=new CancellationTokenSource();stop.Cancel();bool cancelled=false;
        try{New().Page(scope.Profile,resume,0,Empty(),Total(0),stop.Token);}catch(OperationCanceledException){cancelled=true;}
        Check(cancelled,"cancellation respected");
        var emptyProof=ResumeVisibilityEvidence.Capture(scope,emptyVisibility);
        var visibleProof=ResumeVisibilityEvidence.Capture(scope,visibility!);
        bool VisibilityRefused(ResumeVisibilityEvidence? a,ResumeVisibilityEvidence? b)
        {
            try{ResumeVisibilityEvidence.Verify(scope,a,b);return false;}
            catch(InvalidDataException){return true;}
        }
        ResumeVisibilityEvidence.Verify(scope,visibleProof,ResumeVisibilityEvidence.Capture(scope,visibility!));
        Check(visibleProof.HiddenRoots==1&&visibleProof.RemovedRoots==1&&visibleProof!=emptyProof,"visibility proof binds consumed hidden and removed roots");
        Check(VisibilityRefused(visibleProof,emptyProof),"visibility recheck rejects removed entries");
        Check(VisibilityRefused(null,emptyProof),"visibility recheck rejects missing initial evidence");
        Check(VisibilityRefused(visibleProof,null),"visibility recheck rejects missing repeat evidence");
        Check(VisibilityRefused(visibleProof,ResumeVisibilityEvidence.Capture(scope,new([id],visibility!.Removed))),"visibility recheck rejects same count hidden substitution");
        Check(VisibilityRefused(visibleProof,ResumeVisibilityEvidence.Capture(scope,new(visibility!.Hidden,new Dictionary<Guid,RemovedResumeInput>{{root,new(id,visibility.Removed[root].RemovedAtUtc)}}))),"visibility recheck rejects replaced removed resume id");
        Check(VisibilityRefused(visibleProof,ResumeVisibilityEvidence.Capture(scope,new(visibility!.Hidden,new Dictionary<Guid,RemovedResumeInput>{{root,visibility.Removed[root] with{RemovedAtUtc=visibility.Removed[root].RemovedAtUtc.AddSeconds(1)}}}))),"visibility recheck rejects changed removal cutoff");
        Check(VisibilityRefused(visibleProof,ResumeVisibilityEvidence.Capture(new(scope.Server,Guid.NewGuid()),visibility!)),"visibility recheck refuses foreign profile");
        Check(ResumeVisibilityEvidence.Capture(scope,new(visibility!.Hidden,new Dictionary<Guid,RemovedResumeInput>{{root,visibility.Removed[root] with{RemovedAtUtc=visibility.Removed[root].RemovedAtUtc.ToOffset(TimeSpan.FromHours(2))}}}))==visibleProof,"visibility fingerprint normalizes equivalent timestamps");
        Check(first!.Visibility==emptyProof,"native traversal seals the exact consumed visibility evidence");
        NativeResumeEvidence Replayed(bool watched=false,bool removed=false,bool history=false)
        {
            var o=Replay(removed:removed,history:history);
            o.RecordWatchedDecision(id,new(id,id,"Movie",0,0),watched);
            o.RecordWatchedDecision(episode,new(episode,root,"Episode",1,2),false);
            var expected=Output(watched||removed?[]:[movieEntry],
                history?[Entry(episode,root,50,false,500,"Episode",DateTimeOffset.UnixEpoch.ToString("O"),1,2)]:[nextEntry]);
            if(!o.VerifyReplay(scope.Profile,new Dictionary<Guid,bool>{{id,watched},{episode,false}},expected,default))
                throw new Exception("Repeated replay fixture");
            return o.Seal()??throw new Exception("Repeated resume evidence missing");
        }
        var nativeProof=Replayed();var repeatProof=Replayed();
        bool RecheckRefused(NativeResumeEvidence? a,NativeResumeEvidence? b)
        {
            try{NativeResumeEvidence.VerifyRepeated(scope,a,b);return false;}
            catch(InvalidDataException){return true;}
        }
        NativeResumeEvidence.VerifyRepeated(scope,nativeProof,repeatProof);
        Check(nativeProof.CompleteForRecheck(scope)&&nativeProof==repeatProof,"native recheck matches independently replayed traversal");
        Check(nativeProof.Records==2,"native recheck counts all source rows");
        Check(RecheckRefused(nativeProof,Replayed(watched:true)),"native recheck rejects changed watched decision");
        Check(RecheckRefused(nativeProof,Replayed(removed:true)),"native recheck rejects changed removal output");
        Check(RecheckRefused(nativeProof,Replayed(history:true)),"native recheck rejects changed history candidate");
        Check(RecheckRefused(nativeProof,nativeProof with{Fingerprint=first.Fingerprint}),"native recheck rejects same-count changed page digest");
        Check(RecheckRefused(nativeProof,nativeProof with{OutputFingerprint=null}),"native recheck rejects missing output proof");
        Check(RecheckRefused(nativeProof,nativeProof with{DecisionFingerprint=null}),"native recheck rejects missing decisions proof");
        Check(RecheckRefused(nativeProof,nativeProof with{Scope=new(scope.Server,Guid.NewGuid())}),"native recheck rejects foreign profile");
        Check(RecheckRefused(first,first),"native recheck cannot accept non-replayed observations");
        Check(RecheckRefused(nativeProof,null),"native recheck rejects missing repeated observation");
        Console.WriteLine("All C# native resume observation tests passed.");
    }
}
