using System.Text.Json;
using Jellyfin.Plugin.MisioFlix.Services;
namespace MisioFlix.United.Development;
internal static class FamilyViewTests
{
    internal static void Run(string directory)
    {
        var store=new EngineStore(Path.Combine(directory,"family-view.db"),32);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());
        var root=Guid.NewGuid();var season=Guid.NewGuid();var unrelated=Guid.NewGuid();var lib=Guid.NewGuid();
        var custom=Guid.NewGuid();var pendingKey=Guid.NewGuid();var timeKey=Guid.NewGuid();
        var now=new DateTimeOffset(2026,1,5,0,0,0,TimeSpan.Zero);
        var checkpoints=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        string Key(Guid id)=>"custom:"+id.ToString("N");
        string genre=UnitedCarouselText.SingleGenreKey(UnitedCarouselText.Normalize("Przygoda"));
        void Check(bool yes,string label){if(!yes)throw new Exception("View: "+label);Console.WriteLine("PASS view: "+label);}
        void Reconcile(Scope s)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,root)];
            Check(store.Commit(batch,new Prepared(delta,checkpoints),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        JsonElement Header(Guid[] pending,bool due=false,bool modified=false,Scope? scope=null)
        {
            var h=scope??a;
            var rules=new
            {
                genreOrder=new[]{genre},genreLanguages=new Dictionary<string,string[]>{{genre,["pl_audio"]}},
                customCarousels=new object[]
                {
                    new{key=Key(custom),status=modified?"completed":"started",episodeScope="season",ranges=new{episode_count=new[]{10,20}}},
                    new{key=Key(pendingKey),pending="yes"},
                    new{key=Key(timeKey),ranges=new{days=new[]{0,6}}}
                }
            };
            return JsonSerializer.SerializeToElement(new{server=h.S,profile=h.P,libraries=new[]{new{id=lib.ToString("N"),category="anime"}},
                carouselRules=rules,carouselNextCheck=now.AddDays(due?-1:1).ToUnixTimeMilliseconds(),
                pendingMal=new{connected=true,items=pending.Select(id=>new{id=id.ToString("D"),scopeId=id.ToString("N")}).ToArray()}});
        }
        JsonElement Row(Guid id,bool child,bool changed)=>JsonSerializer.SerializeToElement(new
        {
            id=id.ToString("N"),type=child?"Season":"Series",title="Fixture",parent_series_id=child?root.ToString("N"):null,
            library_ids=new[]{lib.ToString("N")},shelf_ids=new[]{lib.ToString("N")},anime=true,pl_audio=true,
            genres=child&&changed?new[]{"Przygoda"}:Array.Empty<string>(),
            facts=new{watch_status="started",episode_count=child?(changed?12:5):30,last_played=now.AddDays(-2).ToString("O")}
        });
        store.Initialize();store.Register(a);store.Register(b);var ingress=new EventIngress(store,server);ingress.Start();
        Reconcile(a.Shared);Reconcile(a);Reconcile(b);var b0=store.GetState(b);
        FamilyRowPatch Patch(bool remove=false,bool unchanged=false)
        {
            Check(ingress.Native(a.Profile,new(ItemAddressKind.Series,root,Guid.Empty))==IngressResult.Recorded,"source event");
            var plan=store.PlanIncremental(store.Capture(a)!,(s,d,id,h,c)=>[root]).Plan!;
            var old=new FamilyProjection(a,root,[Row(root,false,false),Row(season,true,false)]);
            var current=new FamilyProjection(a,root,remove?[]:[Row(root,false,false),Row(season,true,!unchanged)]);
            var result=store.CalculateFamilyRows(plan,(s,id,c)=>old,(s,id,c)=>current);
            if(result.Status!=PlanStatus.Ready)throw new Exception("Expected row patch");
            return result.Patch!;
        }
        var patch=Patch();
        Check(patch.Upserts.Count==1&&patch.Upserts[0].Id==season,"only season row changed");
        var result=store.CalculateFamilyViews(patch,Header([]),Header([season]),now);
        Check(result.Status==PlanStatus.Ready&&result.Patch!.Edits.Count==4&&result.Patch.Edits.All(x=>x.Root==root&&!x.Remove),"new inherited genre, language, season-range and pending memberships");
        Check(result.Patch!.ChangedKeys.ToHashSet().SetEquals([genre,"genre-lang:"+genre,Key(custom),Key(pendingKey)]),"exact new keys, unchanged library and timed view");
        Check(result.Patch.AffectedNextCheck==now.AddDays(5).ToUnixTimeMilliseconds()&&result.Patch.EvaluatedFamilies==1,"affected temporal boundary, not global deadline");
        Check(store.GetState(a)==patch.Plan.Batch.Base&&store.GetState(b)==b0,"no acknowledgement or other profile mutation");
        result=store.CalculateFamilyViews(patch,Header([]),Header([unrelated]),now);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"pending change outside scope requires reconciliation");
        Reconcile(a);patch=Patch(unchanged:true);
        result=store.CalculateFamilyViews(patch,Header([season]),Header([]),now);
        Check(result.Status==PlanStatus.Ready&&result.Patch!.Edits.SequenceEqual([new ViewMembershipEdit(Key(pendingKey),root,true)])&&patch.Delta.Count==0,"pending-only change removes membership without changed row");
        result=store.CalculateFamilyViews(patch,Header([]),Header([]),now);
        Check(result.Status==PlanStatus.Ready&&result.Patch!.Edits.Count==0,"unchanged membership no-op");
        result=store.CalculateFamilyViews(patch,Header([]),Header([],modified:true),now);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"global rule change cannot use local patch");
        Reconcile(a);patch=Patch(remove:true);
        result=store.CalculateFamilyViews(patch,Header([season]),Header([]),now);
        Check(result.Status==PlanStatus.Ready&&result.Patch!.Edits.Count==3&&result.Patch.Edits.All(e=>e.Remove&&e.Root==root),"removed family loses old library, pending and timed memberships");
        result=store.CalculateFamilyViews(patch,Header([],due:true),Header([]),now);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap,"expired global deadline requires dedicated producer");
        Reconcile(a);patch=Patch();
        result=store.CalculateFamilyViews(patch,Header([]),Header([],scope:b),now);
        Check(result.Status==PlanStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"wrong header profile rejected");
        Reconcile(a);patch=Patch();
        ingress.Native(a.Profile,new(ItemAddressKind.Series,root,Guid.Empty));
        result=store.CalculateFamilyViews(patch,Header([]),Header([]),now);
        Check(result.Status==PlanStatus.Superseded&&!store.GetState(a).Gap,"stale family patch rejected");
        Check(store.GetState(b)==b0,"sibling profile untouched");
        ingress.Stop();
        Console.WriteLine("All C# family view tests passed.");
    }
}
