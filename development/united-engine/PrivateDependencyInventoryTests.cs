namespace MisioFlix.United.Development;
internal static class PrivateDependencyInventoryTests
{
    internal static void Run()
    {
        var scope=new Scope(Guid.NewGuid(),Guid.NewGuid());var movie=Guid.NewGuid();var series=Guid.NewGuid();var season=Guid.NewGuid();var box=Guid.NewGuid();var absent=Guid.NewGuid();
        PrivateDependencyRow[] rows=[new(movie,"Movie",Guid.Empty,42,true,null,false),new(series,"Series",Guid.Empty,42,true,43,true),
            new(season,"Season",series,44,true,43,true),new(box,"BoxSet",Guid.Empty,null,false,null,false)];
        PrivateCollectionEdge[] collection=[new(box,movie),new(box,series)];
        void Check(bool yes,string label){if(!yes)throw new Exception("Private dependency inventory: "+label);Console.WriteLine("PASS private dependency inventory: "+label);}
        bool Refused(Action action){try{action();return false;}catch(InvalidDataException){return true;}}
        PrivateDependencyInventory Build(int account=7,PrivateDependencyRow[]? data=null,Guid[]? history=null,PrivateCollectionEdge[]? reverse=null,Scope? owner=null)
            =>PrivateDependencyInventory.Build(owner??scope,account,data??rows,history??[movie,absent],[season,absent],collection,reverse??collection);
        var first=Build();
        bool Has(PrivatePreparationKind kind,Guid source,Guid target)=>first.Edges.Contains(new(kind,source,target));
        Check(Has(PrivatePreparationKind.History,movie,movie)&&Has(PrivatePreparationKind.History,absent,Guid.Empty),"history key retained when absent from projection");
        Check(Has(PrivatePreparationKind.Watchlist,season,series)&&Has(PrivatePreparationKind.Watchlist,absent,Guid.Empty),"watchlist season resolves to family; absent stays unresolved");
        Check(Has(PrivatePreparationKind.Mal,MalSourceKey.Encode(7,42),movie)&&Has(PrivatePreparationKind.Mal,MalSourceKey.Encode(7,42),series),"one MAL entry fans out to multiple families");
        Check(Has(PrivatePreparationKind.Mal,MalSourceKey.Encode(7,44),series)&&Has(PrivatePreparationKind.Mal,MalSourceKey.Encode(7,43),series),"season and frame MAL mappings retained");
        Check(Has(PrivatePreparationKind.Collection,box,movie)&&Has(PrivatePreparationKind.Collection,box,series),"collection reverse map");
        Check(first.Fingerprint==Build(data:rows.Reverse().ToArray()).Fingerprint,"deterministic private graph");
        Check(first.Fingerprint!=Build(account:8).Fingerprint&&first.Fingerprint!=Build(owner:new(scope.Server,Guid.NewGuid())).Fingerprint,"account and profile isolation");
        Check(!Build(account:0).Edges.Any(e=>e.Kind==PrivatePreparationKind.Mal),"disconnected account has no MAL event dependencies");
        Check(Refused(()=>Build(reverse:[collection[0]])),"one-sided collection mapping refused");
        Check(Refused(()=>Build(data:[rows[0],rows[2],rows[3]])),"missing season family refused");
        Check(Refused(()=>Build(history:[movie,movie])),"duplicate source key refused");
        Check(Refused(()=>Build(owner:scope.Shared)),"private graph cannot use shared scope");
        Console.WriteLine("All C# private dependency inventory tests passed.");
    }
}
