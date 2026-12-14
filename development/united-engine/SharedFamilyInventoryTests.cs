namespace MisioFlix.United.Development;
internal static class SharedFamilyInventoryTests
{
    internal static void Run()
    {
        var scope=new Scope(Guid.NewGuid(),Guid.Empty);var movie=Guid.NewGuid();var series=Guid.NewGuid();var season=Guid.NewGuid();var episode=Guid.NewGuid();
        SharedFamilyNode[] nodes=[new(movie,ItemAddressKind.Movie,movie),new(series,ItemAddressKind.Series,series),
            new(season,ItemAddressKind.Season,series),new(episode,ItemAddressKind.Episode,series,season)];
        void Check(bool yes,string label){if(!yes)throw new Exception("Shared family inventory: "+label);Console.WriteLine("PASS shared family inventory: "+label);}
        SharedFamilyInventory? Make(SharedFamilyNode[] data,int? count=null)=>SharedFamilyInventory.Create(scope,count??data.Length,data);
        var first=Make(nodes);
        Check(first is not null&&first.Nodes.Length==4&&first.Fingerprint==Make(nodes.Reverse().ToArray())?.Fingerprint,"ordered server-wide identity digest");
        Check(Make(nodes,5) is null&&Make(nodes,3) is null,"reported total must equal traversal");
        Check(Make([..nodes,nodes[0]]) is null,"duplicate native ID refused");
        Check(Make([nodes[0],nodes[2],nodes[3]]) is null,"orphan season or episode refused");
        Check(Make([nodes[0],nodes[1],nodes[3]]) is null,"missing season refused");
        Check(Make([..nodes[..3],nodes[3] with{Root=movie}]) is null,"movie cannot be episode root");
        Check(Make([..nodes[..3],nodes[3] with{Season=movie}]) is null,"non-season parent refused");
        Check(Make([..nodes[..3],nodes[3] with{Season=Guid.Empty}]) is not null,"episode without season explicitly supported");
        Check(Make([nodes[0] with{Root=series},..nodes[1..]]) is null,"movie must map to itself");
        Check(SharedFamilyInventory.Create(new(scope.Server,Guid.NewGuid()),4,nodes) is null,"private scope cannot attest server inventory");
        Check(SharedFamilyInventory.Create(scope,SharedFamilyInventory.Limit+1,[]) is null,"bounded inventory refuses overflow");
        Check(Make([]) is {Nodes.Length:0},"positively counted empty inventory accepted");
        var hashes=nodes.ToDictionary(x=>x.Id,x=>new string('a',64));
        var repeat=new Dictionary<Guid,string>(hashes);
        Check(SharedNativeMetadataAudit.Compare(first!,hashes,repeat) is {Records:4},"native common metadata covers every global identity");
        var material=EngineStore.BuildNativePublicationMaterial(first!,hashes,repeat,default)!;
        Check(material.Fingerprints.Count==4&&material.Dependencies.Count==4&&material.WithinWriterBudget&&
            material.Fingerprints.Single(x=>x.Source==episode).Root==series&&material.Dependencies.Single(x=>x.Source==season).Dependent==series,
            "native producer emits exact family fingerprints and dependency edges");
        var reparented=Make([..nodes[..3],nodes[3] with{Season=Guid.Empty}])!;
        Check(EngineStore.BuildNativePublicationMaterial(reparented,hashes,repeat,default)!.Fingerprints.Single(x=>x.Source==episode).Fingerprint!=
            material.Fingerprints.Single(x=>x.Source==episode).Fingerprint,"native source hash binds family address");
        Check(EngineStore.BuildNativePublicationMaterial(first! with{Fingerprint=new string('b',64)},hashes,repeat,default) is null,
            "native producer refuses modified inventory digest");
        repeat[episode]=new string('b',64);
        Check(EngineStore.BuildNativePublicationMaterial(first!,hashes,repeat,default) is null,"native producer refuses changed metadata");
        Check(SharedNativeMetadataAudit.Compare(first!,hashes,repeat) is null,"metadata-only mutation detected");
        repeat.Remove(episode);repeat[Guid.NewGuid()]=new string('a',64);
        Check(SharedNativeMetadataAudit.Compare(first!,hashes,repeat) is null,"same count with wrong metadata identity refused");
        repeat.Remove(season);
        Check(SharedNativeMetadataAudit.Compare(first!,hashes,repeat) is null,"incomplete metadata traversal refused");
        Console.WriteLine("All C# shared family inventory tests passed.");
    }
}
