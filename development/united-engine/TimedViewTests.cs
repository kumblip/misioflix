using System.Text.Json;
namespace MisioFlix.United.Development;

internal static class TimedViewTests
{
    internal static void Run(string directory)
    {
        var store=new EngineStore(Path.Combine(directory,"timed-views.db"),32);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());
        var first=Guid.NewGuid();var second=Guid.NewGuid();var future=Guid.NewGuid();var lib=Guid.NewGuid();
        var key="custom:"+Guid.NewGuid().ToString("N");var later="custom:"+Guid.NewGuid().ToString("N");
        var now=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        long Ms(int day)=>now.AddDays(day).ToUnixTimeMilliseconds();
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Timed views: "+label);Console.WriteLine("PASS timed views: "+label);}
        void Reconcile(Scope s,TemporalUpdate? temporal=null)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,first)];
            Check(store.Commit(batch,new Prepared(delta,cps,Temporal:temporal),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        void Seed()=>Reconcile(a,new(true,[new(first,Ms(0)),new(second,Ms(0)),new(future,Ms(1))]));
        JsonElement Header(long due,bool exclude=false,Scope? scope=null)
        {
            var s=scope??a;
            return JsonSerializer.SerializeToElement(new{server=s.S,profile=s.P,carouselNextCheck=due,
                libraries=new[]{new{id=lib.ToString("N"),category="movies"}},
                carouselRules=new{customCarousels=new object[]{
                    new{key,status=exclude?"completed":"started",ranges=new{days=new[]{1,2}}},
                    new{key=later,status=exclude?"completed":"started",ranges=new{days=new[]{4,5}}}}}});
        }
        FamilyProjection Family(Guid root)
        {
            var played=root==first?now.AddDays(-1):root==second?now.AddDays(-3):root==future?now:throw new Exception("Unexpected root");
            return new(a,root,[JsonSerializer.SerializeToElement(new{id=root.ToString("N"),type="Movie",title="Fixture",
                library_ids=new[]{lib.ToString("N")},shelf_ids=new[]{lib.ToString("N")},
                facts=new{watch_status="started",last_played=played.ToString("O")}})]);
        }
        Batch Signal()
        {
            Check(store.Append(a,new(Guid.NewGuid(),Domain.Carousel,EventKind.Invalidate,CarouselTimeAddress.View))==AppendResult.Added,"time signal");
            return store.Capture(a)!;
        }
        store.Initialize();store.Register(a);store.Register(b);Reconcile(a.Shared);Seed();Reconcile(b,new(true,[new(first,Ms(-1))]));
        var b0=store.GetState(b);var batch=Signal();int calls=0;
        var result=store.CalculateTimedViews(batch,Header(Ms(0)),(s,id,c)=>
        {Check(s==a&&id!=future,"only committed due family");calls++;return Family(id);},now);
        Check(result.Status==PlanStatus.Ready&&calls==2&&result.Patch!.Roots.ToHashSet().SetEquals([first,second]),"two due roots and no future reads");
        var patch=result.Patch!;
        Check(patch.Edits.ToHashSet().SetEquals([new ViewMembershipEdit(key,first,false),new ViewMembershipEdit(key,second,true)]),"exact boundary enters and leaves view");
        Check(patch.NextCheck==Ms(1)&&patch.Temporal.Edits.ToHashSet().SetEquals([new DeadlineEdit(first,Ms(2)),new DeadlineEdit(second,Ms(1))]),"new deadlines plus untouched future");
        Check(store.GetState(a)==batch.Base&&store.GetState(b)==b0,"calculation leaves journal pending and isolates profile");
        result=store.CalculateTimedViews(batch,Header(Ms(0),exclude:true),(s,id,c)=>Family(id),now);
        Check(result.Status==PlanStatus.Ready&&result.Patch!.Edits.Count==0&&result.Patch.NextCheck==Ms(1),"header deadline advances even without membership changes");
        result=store.CalculateTimedViews(batch,Header(Ms(0)),(s,id,c)=>Family(id),now.AddDays(6));
        Check(result.Status==PlanStatus.Ready&&result.Patch!.Edits.SequenceEqual([new ViewMembershipEdit(key,second,true)])&&result.Patch.NextCheck is null&&result.Patch.Temporal.Edits.All(x=>x.DueMs is null),"late wake crosses multiple boundaries directly");
        result=store.CalculateTimedViews(batch,Header(Ms(0)),(s,id,c)=>{store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,first));return Family(id);},now);
        Check(result.Status==PlanStatus.Superseded&&!store.GetState(a).Gap,"new event rejects computed result");
        Seed();batch=Signal();
        result=store.CalculateTimedViews(batch,Header(Ms(1)),(s,id,c)=>Family(id),now);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"header/index disagreement");
        Seed();batch=Signal();
        result=store.CalculateTimedViews(batch,Header(Ms(0)),(s,id,c)=>null,now);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"missing family is not deletion");
        Seed();batch=Signal();
        result=store.CalculateTimedViews(batch,Header(Ms(0)),(s,id,c)=>new(a,id,[]),now);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"empty indexed family invalid");
        Seed();batch=Signal();
        result=store.CalculateTimedViews(batch,Header(Ms(0),scope:b),(s,id,c)=>Family(id),now);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"wrong profile header");
        Seed();batch=Signal();
        using(var cts=new CancellationTokenSource())
        {
            cts.Cancel();bool cancelled=false;
            try{store.CalculateTimedViews(batch,Header(Ms(0)),(s,id,c)=>Family(id),now,cts.Token);}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled&&store.GetState(a)==batch.Base,"cancellation does not acknowledge");
        }
        store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,first));
        result=store.CalculateTimedViews(store.Capture(a)!,Header(Ms(0)),(s,id,c)=>throw new Exception("mixed work should not read"),now);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&store.GetState(b)==b0,"mixed work cannot partially acknowledge time");
        Reconcile(a,new(true,[new(first,Ms(0)),new(second,Ms(1))]));batch=Signal();
        result=store.CalculateTimedViews(batch,Header(Ms(0)),(s,id,c)=>Family(id),now.AddDays(1));
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"incorrect persisted family deadline rejected");
        Console.WriteLine("All C# timed view tests passed.");
    }
}
