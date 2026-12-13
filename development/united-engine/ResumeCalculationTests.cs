using System.Text.Json;
namespace MisioFlix.United.Development;
internal static class ResumeCalculationTests
{
    internal static void Run(string directory)
    {
        var store=new EngineStore(Path.Combine(directory,"resume-calc.db"),32);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());
        var first=Guid.NewGuid();var second=Guid.NewGuid();var series=Guid.NewGuid();var episode=Guid.NewGuid();var nextEpisode=Guid.NewGuid();
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Resume: "+label);Console.WriteLine("PASS resume: "+label);}
        void Reconcile(Scope s)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,first)];
            Check(store.Commit(batch,new Prepared(delta,cps),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        JsonElement Entry(Guid root,int progress=10,bool next=false,Guid? ep=null)=>
            JsonSerializer.SerializeToElement(new{id=(ep??root).ToString("D"),catalog_id=root.ToString("N"),
                progress_percent=progress,season=ep.HasValue?(int?)1:null,episode=ep.HasValue?(int?)2:null,
                next_up=next,position_ticks=next?0L:123L*progress,resume_type=ep.HasValue?"Episode":"Movie",
                last_played="2026-01-01T00:00:00Z"});
        JsonElement Resume(JsonElement[] items,JsonElement[] hidden)=>JsonSerializer.SerializeToElement(new{items,hidden});
        JsonElement Header(JsonElement resume,Scope? scope=null)=>JsonSerializer.SerializeToElement(new{server=(scope??a).S,profile=(scope??a).P,resume});
        string? Kind(Scope s,Guid id,bool current)=>s!=a?null:id==first||id==second?"Movie":id==series?"Series":null;
        store.Initialize();store.Register(a);store.Register(b);Reconcile(a.Shared);Reconcile(a);Reconcile(b);
        var b0=store.GetState(b);
        IncrementalPlan Plan()
        {
            Check(store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,first))==AppendResult.Added,"source event");
            return store.PlanIncremental(store.Capture(a)!,(s,d,id,h,c)=>[first]).Plan!;
        }
        var plan=Plan();var one=Entry(first);var two=Entry(second);var ep=Entry(series,10,ep:episode);
        var old=Resume([one,two,ep],[]);
        var authorized=new Dictionary<Guid,string>{{first,"Movie"},{series,"Series"}};
        var expectedOutput=Resume([one],[ep]);
        ResumeOutputAudit Audit(JsonElement raw,JsonElement output,Scope? scope=null)=>
            EngineStore.VerifyResumeOutput(a,raw,Header(output,scope),authorized,CancellationToken.None);
        bool AuditRefused(Action run){try{run();return false;}catch(InvalidDataException){return true;}}
        var fullOutput=Resume([one,two],[ep]);
        Check(Audit(fullOutput,expectedOutput) is {SourceRows:3,VisibleRows:1,HiddenRows:1,ExcludedRows:1},
            "preparation verifies exact header output and authorized filtering");
        Check(AuditRefused(()=>Audit(fullOutput,Resume([one,two],[ep]))),"preparation rejects unauthorized root");
        Check(AuditRefused(()=>Audit(fullOutput,Resume([Entry(first,50)],[ep]))),"preparation rejects changed playback position");
        Check(AuditRefused(()=>Audit(fullOutput,Resume([one,ep],[]))),"preparation rejects changed visibility");
        Check(AuditRefused(()=>Audit(Resume([one,ep],[]),Resume([ep,one],[]))),"preparation rejects changed order");
        Check(AuditRefused(()=>Audit(Resume([one],[one]),Resume([one],[]))),"preparation rejects duplicate roots");
        Check(AuditRefused(()=>Audit(fullOutput,expectedOutput,b)),"preparation rejects foreign scope");
        Check(Audit(Resume([],[]),Resume([],[])) is {SourceRows:0,VisibleRows:0,HiddenRows:0,ExcludedRows:0},
            "preparation accepts positively empty output");
        ResumeCalculation Calc(JsonElement value,bool complete=true,Scope? scope=null)=>store.CalculateResume(plan,Header(old),new(scope??a,complete,value),Kind);
        var result=Calc(Resume([Entry(first,50),two,ep],[]));
        Check(result.Status==ResumeStatus.Ready&&result.Patch!.Changed&&result.Patch.ChangedRoots.SequenceEqual([first]),"single playback update");
        using(var doc=JsonDocument.Parse(result.Patch!.ResumeJson))
        {
            var items=doc.RootElement.GetProperty("items");
            Check(items[0].GetProperty("progress_percent").GetInt32()==50&&items[2].GetProperty("id").GetString()==episode.ToString("D"),"exact item order and episode identity");
        }
        result=Calc(Resume([ep,two,one],[]));
        Check(result.Status==ResumeStatus.Ready&&result.Patch!.Changed&&result.Patch.ChangedRoots.Count==0,"order-only header change");
        result=Calc(old);
        Check(result.Status==ResumeStatus.Ready&&!result.Patch!.Changed&&result.Patch.ChangedRoots.Count==0,"identical response no-op");
        result=Calc(Resume([two,ep],[one]));
        Check(result.Status==ResumeStatus.Ready&&result.Patch!.ChangedRoots.SequenceEqual([first]),"hide and unhide counted as family change");
        result=Calc(Resume([two,ep],[]));
        Check(result.Status==ResumeStatus.Ready&&result.Patch!.ChangedRoots.SequenceEqual([first]),"removed resume entry");
        result=Calc(Resume([one,two,Entry(series,0,true,nextEpisode)],[]));
        Check(result.Status==ResumeStatus.Expand&&result.Patch is null&&result.RequiredFamilies!.ToHashSet().SetEquals([first,series]),"next-up change outside plan requests expansion");
        Check(store.GetState(a)==plan.Batch.Base&&!store.GetState(a).Gap,"expansion never acknowledges or invalidates current batch");
        result=store.CalculateResume(plan with {Families=[first,series]},Header(old),new(a,true,Resume([one,two,Entry(series,0,true,nextEpisode)],[])),Kind);
        Check(result.Status==ResumeStatus.Ready&&result.Patch!.ChangedRoots.SequenceEqual([series]),"expanded plan captures next-up");
        result=Calc(Resume([],[]));
        Check(result.Status==ResumeStatus.Expand&&result.RequiredFamilies!.ToHashSet().SetEquals([first,second,series]),"complete empty response identifies all removed roots");
        result=Calc(Resume([],[]),false);
        Check(result.Status==ResumeStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"incomplete empty response cannot erase resume");
        Reconcile(a);plan=Plan();
        result=Calc(Resume([one,two,ep],[one]));
        Check(result.Status==ResumeStatus.Reconcile&&store.GetState(a).Gap,"duplicate root across visible and hidden refused");
        Reconcile(a);plan=Plan();
        result=Calc(Resume([Entry(Guid.NewGuid())],[]));
        Check(result.Status==ResumeStatus.Reconcile&&store.GetState(a).Gap,"unproven root rejected");
        Reconcile(a);plan=Plan();
        result=Calc(old,scope:b);
        Check(result.Status==ResumeStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"wrong observation profile rejected");
        Reconcile(a);plan=Plan();
        bool fired=false;
        result=store.CalculateResume(plan,Header(old),new(a,true,old),(s,id,current)=>{
            if(!fired){fired=true;store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,first));}
            return Kind(s,id,current);
        });
        Check(result.Status==ResumeStatus.Superseded&&!store.GetState(a).Gap,"source event during header comparison rejects result");
        Check(store.GetState(b)==b0,"other profile unchanged");
        Console.WriteLine("All C# resume calculation tests passed.");
    }
}
