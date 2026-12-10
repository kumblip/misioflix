using System.Text.Json;

namespace MisioFlix.United.Development;

internal static class FamilyCalculationTests
{
    internal static void Run(string directory)
    {
        var store=new EngineStore(Path.Combine(directory,"family-calc.db"),32);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());
        var root=Guid.NewGuid();var other=Guid.NewGuid();var season=Guid.NewGuid();var gone=Guid.NewGuid();var added=Guid.NewGuid();
        var library=Guid.NewGuid();var box=Guid.NewGuid();var episode=Guid.NewGuid();
        var checkpoints=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("Family calculation: "+label);Console.WriteLine("PASS calculation: "+label);}
        void Reconcile(Scope s,IReadOnlyList<DependencyEdit>? deps=null)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,root)];
            Check(store.Commit(batch,new Prepared(delta,checkpoints,Dependencies:deps),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        JsonElement Row(Guid id,Guid parent,string type,int progress,Guid[]? collections=null)=>
            JsonSerializer.SerializeToElement(new
            {
                id=id.ToString("N"),type,title="Fixture",parent_series_id=parent==Guid.Empty?null:parent.ToString("N"),
                library_ids=new[]{library.ToString("N")},shelf_ids=new[]{library.ToString("N")},
                collection_ids=(collections??[]).Select(x=>x.ToString("N")).ToArray(),
                progress_percent=progress,card=new{title="Fixture",positionTicks=progress},facts=new{watch_status="started"},
                history=new{count=2},localWatch=new{round=1},watch=new{frame="yellow"},
                plannedAt="2026-01-01",cardVariants=new{anime=new{title="Anime"},movies=new{title="Movie"}},futureField=new[]{1,2,3}
            });
        FamilyProjection Family(Guid id,params JsonElement[] rows)=>new(a,id,rows);
        store.Initialize();store.Register(a);store.Register(b);
        var ingress=new EventIngress(store,server);ingress.Start();
        Reconcile(a.Shared,[new(DependencyKind.Family,episode,root,false)]);Reconcile(a);Reconcile(b);
        var b0=store.GetState(b);
        IncrementalPlan Plan()
        {
            Check(ingress.Native(a.Profile,new(ItemAddressKind.Episode,episode,other))==IngressResult.Recorded,"source event");
            var result=store.PlanIncremental(store.Capture(a)!,(s,d,id,h,c)=>[other]);
            if(result.Status!=PlanStatus.Ready)throw new Exception("Expected ready plan");
            return result.Plan!;
        }
        var plan=Plan();
        var old=new Dictionary<Guid,FamilyProjection>
        {
            [root]=Family(root,Row(root,Guid.Empty,"Series",20),Row(season,root,"Season",10),Row(gone,root,"Season",0)),
            [other]=Family(other,Row(other,Guid.Empty,"Series",0))
        };
        var current=new Dictionary<Guid,FamilyProjection>
        {
            [root]=Family(root,Row(root,Guid.Empty,"Series",30),Row(added,root,"Season",0)),
            [other]=Family(other,Row(other,Guid.Empty,"Series",0),Row(season,other,"Season",10))
        };
        int oldCalls=0,newCalls=0;
        var result=store.CalculateFamilyRows(plan,(s,id,c)=>{oldCalls++;return old[id];},(s,id,c)=>{newCalls++;return current[id];});
        var patch=result.Patch!;
        Check(result.Status==PlanStatus.Ready&&oldCalls==2&&newCalls==2&&patch.PreviousCount==4&&patch.CurrentCount==4,"only two complete affected families read");
        Check(patch.Upserts.Select(x=>x.Id).ToHashSet().SetEquals([root,season,added])&&patch.Removed.SequenceEqual([gone]),"exact three upserts and one removal");
        Check(patch.Delta.Count==4&&patch.Delta.Count(x=>x.Id==season)==1&&patch.Upserts.Single(x=>x.Id==season).Root==other,"moved season not deleted");
        using(var d=JsonDocument.Parse(patch.Upserts.Single(x=>x.Id==root).Json))
        {
            var r=d.RootElement;
            Check(r.GetProperty("progress_percent").GetInt32()==30&&r.GetProperty("history").GetProperty("count").GetInt32()==2&&
                r.GetProperty("localWatch").GetProperty("round").GetInt32()==1&&r.GetProperty("cardVariants").GetProperty("anime").GetProperty("title").GetString()=="Anime"&&
                r.GetProperty("futureField").GetArrayLength()==3,"all current fields preserved");
        }
        Check(store.GetState(a)==plan.Batch.Base&&store.GetState(b)==b0,"calculation does not acknowledge journal or touch sibling");
        result=store.CalculateFamilyRows(plan,(s,id,c)=>old[id],(s,id,c)=>old[id]);
        Check(result.Status==PlanStatus.Ready&&result.Patch!.Delta.Count==0,"identical rows no delta");
        // Reorder all top-level fields, keeping arrays intact.
        FamilyProjection Reordered(Guid id)
        {
            var rows=old[id].Rows.Select(r=>JsonSerializer.SerializeToElement(r.EnumerateObject().Reverse().ToDictionary(p=>p.Name,p=>p.Value))).ToArray();
            return new(a,id,rows);
        }
        result=store.CalculateFamilyRows(plan,(s,id,c)=>old[id],(s,id,c)=>Reordered(id));
        Check(result.Status==PlanStatus.Ready&&result.Patch!.Delta.Count==0,"canonical object key order no false changes");
        result=store.CalculateFamilyRows(plan,(s,id,c)=>old[id],(s,id,c)=>{ingress.Native(a.Profile,new(ItemAddressKind.Episode,episode,other));return current[id];});
        Check(result.Status==PlanStatus.Superseded&&store.GetState(a).Head>plan.Batch.Base.Head&&!store.GetState(a).Gap,"new source event rejects calculated patch");
        Reconcile(a);plan=Plan();
        result=store.CalculateFamilyRows(plan,(s,id,c)=>old[id],(s,id,c)=>null);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"missing current family never means deletion");
        Reconcile(a);plan=Plan();
        result=store.CalculateFamilyRows(plan,(s,id,c)=>old[id],(s,id,c)=>Family(id));
        Check(result.Status==PlanStatus.Ready&&result.Patch!.Removed.Count==4&&result.Patch.Upserts.Count==0,"explicit complete empty families remove old rows");
        result=store.CalculateFamilyRows(plan,(s,id,c)=>old[id],(s,id,c)=>new(b,id,current[id].Rows));
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"wrong scope rejected");
        Reconcile(a);plan=Plan();
        result=store.CalculateFamilyRows(plan,(s,id,c)=>old[id],(s,id,c)=>id==root?Family(root,Row(season,root,"Season",0)):current[id]);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"orphan season rejected");
        Reconcile(a);plan=Plan();
        result=store.CalculateFamilyRows(plan,(s,id,c)=>old[id],(s,id,c)=>id==root?Family(root,Row(root,Guid.Empty,"Series",20,[box])):current[id]);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"collection topology changes require wider producer");
        Reconcile(a);plan=Plan();
        using(var secret=JsonDocument.Parse("{\"id\":\""+root.ToString("N")+"\",\"type\":\"Series\",\"title\":\"test\",\"library_ids\":[],\"card\":{\"access_token\":\"fixture\"}}"))
        {
            result=store.CalculateFamilyRows(plan,(s,id,c)=>old[id],(s,id,c)=>id==root?Family(root,secret.RootElement):current[id]);
            Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"nested secret rejected");
        }
        Reconcile(a);
        var now=DateTimeOffset.UtcNow;
        Check(ingress.CarouselDue(a.Profile,store.GetState(a),now.ToUnixTimeMilliseconds(),now)==IngressResult.Recorded,"time-only signal");
        plan=store.PlanIncremental(store.Capture(a)!,(s,d,id,h,c)=>throw new Exception("unexpected resolver")).Plan!;
        result=store.CalculateFamilyRows(plan,(s,id,c)=>throw new Exception("unexpected old read"),(s,id,c)=>throw new Exception("unexpected current read"));
        Check(result.Status==PlanStatus.Ready&&result.Patch!.Delta.Count==0&&result.Patch.Plan.TemporalDue,"time-only work needs no row reads, remains pending for view calculation");
        Check(store.GetState(b)==b0,"other profile untouched");
        ingress.Stop();
        Console.WriteLine("All C# family calculation tests passed.");
    }
}
