using System.Text.Json;
namespace MisioFlix.United.Development;
internal static class PendingCalculationTests
{
    internal static void Run(string directory)
    {
        var store=new EngineStore(Path.Combine(directory,"pending-calc.db"),32);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());
        var root=Guid.NewGuid();var season=Guid.NewGuid();var outside=Guid.NewGuid();var outsideSeason=Guid.NewGuid();
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Pending: "+label);Console.WriteLine("PASS pending: "+label);}
        void Reconcile(Scope s)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,root)];
            Check(store.Commit(batch,new Prepared(delta,cps),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        JsonElement Row(Guid id,string title,int progress=1)=>JsonSerializer.SerializeToElement(new{
            id=id.ToString("D"),scopeId=id.ToString("D"),type="Season",title,malId=123,
            local=new{episodes=progress,round=2},remote=new{episodes=0},reasons=new[]{"progress"}});
        JsonElement Report(JsonElement[] items,int unknown,bool connected=true)=>JsonSerializer.SerializeToElement(new{items,count=items.Length,unknown,connected});
        var old=Report([Row(outsideSeason,"A"),Row(season,"Z")],5);
        var previous=new Dictionary<Guid,int>{{root,2},{outside,3}};
        JsonElement Header(JsonElement value,int account=101,Scope? scope=null)=>JsonSerializer.SerializeToElement(new{server=(scope??a).S,profile=(scope??a).P,malAccount=account,pendingMal=value});
        PendingIdentity? Lookup(Scope s,Guid id,bool current)=>s!=a?null:id==root||id==outside?new(id,"Series"):id==season?new(root,"Season"):id==outsideSeason?new(outside,"Season"):null;
        store.Initialize();store.Register(a);store.Register(b);Reconcile(a.Shared);Reconcile(a);Reconcile(b);
        var b0=store.GetState(b);
        IncrementalPlan Plan()
        {
            Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,root))==AppendResult.Added,"source event");
            return store.PlanIncremental(store.Capture(a)!,(s,d,id,h,c)=>[root]).Plan!;
        }
        var plan=Plan();
        PendingObservation Obs(JsonElement report,int unknown=0,int account=101,bool complete=true,Scope? scope=null)
            =>new(scope??a,account,complete,[root],report,unknown==0?new Dictionary<Guid,int>():new Dictionary<Guid,int>{{root,unknown}});
        PendingCalculation Calc(PendingObservation observation)=>store.CalculatePending(plan,Header(old),previous,observation,Lookup);
        var result=Calc(Obs(Report([Row(season,"0",2)],1),1));
        Check(result.Status==PlanStatus.Ready&&result.Patch!.Changed&&result.Patch.UnknownByRoot[root]==1&&result.Patch.UnknownByRoot[outside]==3,"merge replaces only affected unknown count");
        using(var d=JsonDocument.Parse(result.Patch!.ReportJson))
        {
            var r=d.RootElement;var items=r.GetProperty("items");
            Check(r.GetProperty("count").GetInt32()==2&&r.GetProperty("unknown").GetInt32()==4&&
                items[0].GetProperty("id").GetString()==season.ToString("D")&&items[0].GetProperty("local").GetProperty("round").GetInt32()==2&&
                items[1].GetProperty("id").GetString()==outsideSeason.ToString("D"),"exact ordered rows and local/remote data retained");
        }
        result=Calc(Obs(Report([Row(season,"Z")],2),2));
        Check(result.Status==PlanStatus.Ready&&!result.Patch!.Changed,"unchanged report no-op");
        result=Calc(Obs(Report([],0)));
        Check(result.Status==PlanStatus.Ready&&result.Patch!.UnknownByRoot.Count==1&&result.Patch.UnknownByRoot[outside]==3,"resolved family removes only own entries and unknown");
        using(var d=JsonDocument.Parse(result.Patch!.ReportJson))
            Check(d.RootElement.GetProperty("items").GetArrayLength()==1&&d.RootElement.GetProperty("unknown").GetInt32()==3,"untouched family retained");
        Check(store.GetState(a)==plan.Batch.Base&&store.GetState(b)==b0,"calculation leaves journal pending and isolates profile");
        result=Calc(Obs(Report([],0),complete:false));
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"incomplete report cannot erase entries");
        Reconcile(a);plan=Plan();
        result=Calc(Obs(Report([],0),account:202));
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"different account rejected");
        Reconcile(a);plan=Plan();
        result=Calc(Obs(Report([Row(outsideSeason,"A")],0)));
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"out-of-scope replacement rejected");
        Reconcile(a);plan=Plan();
        result=Calc(Obs(Report([Row(season,"Z"),Row(season,"Z")],0)));
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"duplicate scope rejected");
        Reconcile(a);plan=Plan();
        result=Calc(Obs(Report([],2),1));
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"unknown count mismatch rejected");
        Reconcile(a);plan=Plan();
        result=store.CalculatePending(plan,Header(old),new Dictionary<Guid,int>(),Obs(Report([],0)),Lookup);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"missing previous unknown evidence not treated as zero");
        Reconcile(a);plan=Plan();
        result=Calc(Obs(Report([],0)) with {CoveredRoots=[]});
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"incomplete family coverage rejected");
        Reconcile(a);plan=Plan();
        result=Calc(Obs(Report([],0),scope:b));
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"wrong profile rejected");
        Reconcile(a);plan=Plan();
        bool fired=false;
        result=store.CalculatePending(plan,Header(old),previous,Obs(Report([],0)),(s,id,current)=>{
            if(!fired){fired=true;store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,root));}
            return Lookup(s,id,current);
        });
        Check(result.Status==PlanStatus.Superseded&&!store.GetState(a).Gap,"concurrent event rejects stale merge");
        Check(store.GetState(b)==b0,"other profile unchanged");
        Console.WriteLine("All C# pending calculation tests passed.");
    }
}
