using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace MisioFlix.United.Development;
internal static class HeaderCompositionTests
{
    private sealed record Entry(int mal_id,string status,int score,int? episodes_watched,int? times_rewatched,bool? is_rewatching);
    internal static void Run(string directory)
    {
        var store=new EngineStore(Path.Combine(directory,"header-compose.db"),32);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());
        var root=Guid.NewGuid();var outside=Guid.NewGuid();var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        var now=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        void Check(bool yes,string label){if(!yes)throw new Exception("Header: "+label);Console.WriteLine("PASS header: "+label);}
        void Reconcile(Scope s)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,root)];
            Check(store.Commit(batch,new Prepared(delta,cps),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        Entry Mal(int id,int progress)=>new(id,"watching",7,progress,2,true);
        JsonElement Archive(int account,int minute,params Entry[] rows)=>JsonSerializer.SerializeToElement(new{
            account,complete=true,full=true,asOf=now.AddMinutes(minute),count=rows.Length,
            entries=rows.ToDictionary(x=>x.mal_id),versions=rows.ToDictionary(x=>x.mal_id,x=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(x)))),removed=Array.Empty<int>()});
        JsonElement EmptyResume()=>JsonSerializer.SerializeToElement(new{items=Array.Empty<object>(),hidden=Array.Empty<object>()});
        JsonElement EmptyPending(bool connected=true)=>JsonSerializer.SerializeToElement(new{items=Array.Empty<object>(),count=0,unknown=0,connected});
        var oldArchive=Archive(101,0,Mal(1,1),Mal(2,2));
        JsonElement Header(JsonElement archive,int account=101)=>JsonSerializer.SerializeToElement(new{
            schemaVersion=1,server=a.S,profile=a.P,malAccount=account,languageRevision="fixture",coverage=new[]{"media","resume","mal"},
            malConnection=new{connected=account>0,username="fixture",malUserId=account>0?(int?)account:null},
            libraries=Array.Empty<object>(),legacyLibraries=Array.Empty<string>(),carouselRules=new{customCarousels=Array.Empty<object>()},
            carouselIndexHash=new string('a',64),carouselNextCheck=now.AddDays(1).ToUnixTimeMilliseconds(),
            resume=EmptyResume(),pendingMal=EmptyPending(account>0),mal=archive,extraField=new{kept=true}});
        var old=Header(oldArchive);
        store.Initialize();store.Register(a);store.Register(b);Reconcile(a.Shared);Reconcile(a);Reconcile(b);var b0=store.GetState(b);
        IncrementalPlan Plan()
        {
            Check(store.Append(a,new(Guid.NewGuid(),Domain.Mal,EventKind.Invalidate,root,MalSourceKey.Encode(101,1)))==AppendResult.Added,"source event");
            return store.PlanIncremental(store.Capture(a)!,(s,d,id,h,c)=>[root]).Plan!;
        }
        var plan=Plan();
        ResumeHeaderPatch Resume(IncrementalPlan p,JsonElement header)=>store.CalculateResume(p,header,new(a,true,EmptyResume()),(s,id,c)=>null).Patch!;
        PendingHeaderPatch Pending(IncrementalPlan p,JsonElement header,int account=101)=>store.CalculatePending(p,header,new Dictionary<Guid,int>(),
            new(a,account,true,p.Families,EmptyPending(account>0),new Dictionary<Guid,int>()),(s,id,c)=>null).Patch!;
        IReadOnlyCollection<Guid>? Map(Scope s,int account,int id,bool current,CancellationToken c)
            =>s!=a||account!=101?null:id==1?[root]:id==2?[outside]:[];
        HeaderComposition Compose(JsonElement archive,bool observed=true)=>store.ComposeCoreHeader(plan,old,Resume(plan,old),Pending(plan,old),new(plan.Batch,observed,archive),Map);
        var result=Compose(oldArchive);
        Check(result.Status==HeaderStatus.Ready&&!result.Draft!.Changed&&result.Draft.ChangedMalIds.Count==0,"unchanged complete archive no-op");
        using(var d=JsonDocument.Parse(result.Draft!.Json))
            Check(d.RootElement.GetProperty("extraField").GetProperty("kept").GetBoolean()&&
                !d.RootElement.TryGetProperty("carouselIndexHash",out _)&&!d.RootElement.TryGetProperty("carouselNextCheck",out _),"preserve core fields, strip stale derived manifest and deadline");
        var changed=Archive(101,1,Mal(1,3),Mal(2,2));
        result=Compose(changed);
        Check(result.Status==HeaderStatus.Ready&&result.Draft!.Changed&&result.Draft.ChangedMalIds.SequenceEqual([1]),"single MAL update");
        using(var d=JsonDocument.Parse(result.Draft!.Json))
            Check(d.RootElement.GetProperty("mal").GetProperty("entries").GetProperty("1").GetProperty("episodes_watched").GetInt32()==3&&
                d.RootElement.GetProperty("mal").GetProperty("entries").GetProperty("2").GetProperty("times_rewatched").GetInt32()==2,"retain all full archive entries and rewatch fields");
        result=Compose(Archive(101,1,Mal(1,1)));
        Check(result.Status==HeaderStatus.Expand&&result.Draft is null&&result.RequiredFamilies!.ToHashSet().SetEquals([root,outside]),"removed MAL entry expands previous family dependencies");
        Check(store.GetState(a)==plan.Batch.Base&&store.GetState(b)==b0,"composition/expansion does not acknowledge events");
        var expanded=plan with {Families=[root,outside]};
        result=store.ComposeCoreHeader(expanded,old,Resume(expanded,old),Pending(expanded,old),new(expanded.Batch,true,Archive(101,1)),Map);
        Check(result.Status==HeaderStatus.Ready&&result.Draft!.ChangedMalIds.ToHashSet().SetEquals([1,2]),"verified complete empty archive valid after scope expansion");
        result=Compose(JsonSerializer.SerializeToElement(new{account=101,complete=false}));
        Check(result.Status==HeaderStatus.Reconcile&&store.GetState(a).Gap,"incomplete archive cannot erase full list");
        Reconcile(a);plan=Plan();
        result=Compose(Archive(202,1,Mal(1,3)));
        Check(result.Status==HeaderStatus.Reconcile&&store.GetState(a).Gap&&!store.GetState(b).Gap,"other account rejected");
        Reconcile(a);plan=Plan();
        result=Compose(Archive(101,-1,Mal(1,3)));
        Check(result.Status==HeaderStatus.Reconcile&&store.GetState(a).Gap,"older archive rejected");
        Reconcile(a);plan=Plan();
        var tampered=JsonNode.Parse(changed.GetRawText())!.AsObject();tampered["entries"]!["1"]!["score"]=9;
        result=Compose(JsonSerializer.SerializeToElement(tampered));
        Check(result.Status==HeaderStatus.Reconcile&&store.GetState(a).Gap,"version hash mismatch rejected");
        Reconcile(a);plan=Plan();
        result=Compose(changed,false);
        Check(result.Status==HeaderStatus.Reconcile&&store.GetState(a).Gap,"incomplete observation rejected");
        Reconcile(a);plan=Plan();
        var different=JsonNode.Parse(old.GetRawText())!.AsObject();different["extraField"]=false;
        var altered=JsonSerializer.SerializeToElement(different);
        result=store.ComposeCoreHeader(plan,old,Resume(plan,altered),Pending(plan,old),new(plan.Batch,true,changed),Map);
        Check(result.Status==HeaderStatus.Reconcile&&store.GetState(a).Gap,"mixed baseline headers rejected");
        Reconcile(a);plan=Plan();
        result=store.ComposeCoreHeader(plan,old,Resume(plan,old),Pending(plan,old),new(plan.Batch,true,changed),(s,account,id,current,c)=>null);
        Check(result.Status==HeaderStatus.Reconcile&&store.GetState(a).Gap,"unknown mapping rejected");
        Reconcile(a);plan=Plan();
        var oldResume=Resume(plan,old);var oldPending=Pending(plan,old);bool fired=false;
        result=store.ComposeCoreHeader(plan,old,oldResume,oldPending,new(plan.Batch,true,changed),(s,account,id,current,c)=>{
            if(!fired){fired=true;store.Append(a,new(Guid.NewGuid(),Domain.NativeUser,EventKind.Invalidate,root));}
            return [root];
        });
        Check(result.Status==HeaderStatus.Superseded&&!store.GetState(a).Gap,"new event rejects composition");
        Reconcile(a);plan=Plan();
        var disconnected=JsonSerializer.SerializeToElement(new{account=0,complete=false});var unlinked=Header(disconnected,0);
        result=store.ComposeCoreHeader(plan,unlinked,Resume(plan,unlinked),Pending(plan,unlinked,0),new(plan.Batch,true,disconnected),Map);
        Check(result.Status==HeaderStatus.Ready&&!result.Draft!.Changed,"disconnected profile has no fabricated MAL list");
        Check(store.GetState(b)==b0,"other profile untouched");
        Console.WriteLine("All C# header composition tests passed.");
    }
}
