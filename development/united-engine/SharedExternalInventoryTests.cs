namespace MisioFlix.United.Development;
internal static class SharedExternalInventoryTests
{
    internal static void Run()
    {
        var scope=new Scope(Guid.NewGuid(),Guid.Empty);var profile=new Scope(scope.Server,Guid.NewGuid());
        var movie=Guid.NewGuid();var series=Guid.NewGuid();var season=Guid.NewGuid();var episode=Guid.NewGuid();var stale=Guid.NewGuid();
        var family=SharedFamilyInventory.Create(scope,4,[new(movie,ItemAddressKind.Movie,movie),new(series,ItemAddressKind.Series,series),
            new(season,ItemAddressKind.Season,series),new(episode,ItemAddressKind.Episode,series,season)])!;
        string H(char c)=>new(c,64);
        NfoObservedFile[] files=[new(H('a'),H('b')),new(H('c'),null)];
        NativeNfoCandidate[] candidates=[new(movie,H('a')),new(series,H('a')),new(season,H('c'))];
        NfoObservedFile[] observed=[files[0],new(H('d'),null)];
        ProfileNfoObservation P(NfoObservedFile[] f)=>new(profile,NfoContentObservation.Evidence(f),f);
        LanguageSourceRow[] rows=[new(episode,"audio",null,false,null,null),new(stale,null,null,true,null,null)];
        var language=new LanguageContentEvidence(2,true,H('e'));
        SharedExternalInventory Build(NfoObservedFile[]? observedFiles=null,NativeNfoCandidate[]? keys=null,ProfileNfoObservation[]? profiles=null)
            =>SharedExternalInventory.Build(family,keys??candidates,observedFiles??files,profiles??[P(observed)],language,rows,H('f'),0);
        void Check(bool yes,string label){if(!yes)throw new Exception("Shared external: "+label);Console.WriteLine("PASS shared external: "+label);}
        bool Refused(Action action){try{action();return false;}catch(InvalidDataException){return true;}}
        var first=Build();
        Check(first.Summary is {NfoCandidates:3,NfoPresent:1,NfoEdges:4,UnmappedNfo:1,LanguageRecords:2,LanguageEdges:5,UnmappedLanguage:1},"candidate and unresolved counts");
        Check(first.Edges.Contains(new(SharedExternalKind.Nfo,H('a'),movie,H('b')))&&
            first.Edges.Contains(new(SharedExternalKind.Nfo,H('a'),series,H('b'))),"one NFO candidate affects multiple families");
        Check(first.Edges.Contains(new(SharedExternalKind.Nfo,H('c'),series,null)),"missing NFO candidate retained");
        Check(first.Edges.Any(e=>e.Kind==SharedExternalKind.Language&&e.Source==episode.ToString("N")&&e.Root==series&&e.Content is not null),
            "episode language source maps to series");
        Check(first.Edges.Contains(new(SharedExternalKind.Language,season.ToString("N"),series,null)),"missing language row retains native family");
        Check(first.Edges.Any(e=>e.Kind==SharedExternalKind.Language&&e.Source==stale.ToString("N")&&e.Root==Guid.Empty),"orphan language record remains unresolved");
        Check(first.Fingerprint==Build(observedFiles:files.Reverse().ToArray(),keys:candidates.Reverse().ToArray()).Fingerprint,"deterministic shared graph");
        Check(Refused(()=>Build(observedFiles:[new(H('a'),H('c')),files[1]])),"different profile and global NFO content refused");
        Check(Refused(()=>Build(keys:[candidates[0],candidates[1]])),"unbound native NFO observation refused");
        Check(Refused(()=>Build(keys:[..candidates,candidates[0]])),"duplicate native dependency refused");
        Check(Refused(()=>Build(profiles:[P(observed) with{Evidence=new(2,1,H('a'))}])),"profile NFO digest mismatch refused");
        Check(Refused(()=>Build(profiles:[P(observed) with{Scope=new(Guid.NewGuid(),profile.Profile)}])),"other server profile refused");
        var folder=Guid.NewGuid();var checks=new[]{new FolderNfoCheck(folder,H('d'),H('c'),"")};
        var folderFiles=new[]{files[0],files[1],observed[1]};
        var classified=new ProfileNfoObservation(profile,NfoContentObservation.Evidence(folderFiles,checks),folderFiles,checks);
        var classifiedGraph=Build(profiles:[classified]);
        Check(classifiedGraph.Summary is {FolderChecks:1,FolderSources:2,UnmappedNfo:1,UnattributedNfo:0},
            "negative classification explains candidate without inventing family root");
        Check(classifiedGraph.Edges.Contains(new(SharedExternalKind.Nfo,H('d'),Guid.Empty,null)),
            "classification still requires conservative invalidation");
        Check(Refused(()=>Build(profiles:[classified with{Folders=[]}])),"folder provenance bound into NFO receipt");
        Check(Refused(()=>NfoContentObservation.Evidence(folderFiles,[checks[0] with{Type="Movie"}])),"classification must match candidate presence");
        Check(Refused(()=>NfoContentObservation.Evidence(folderFiles,[checks[0],checks[0]])),"duplicate folder check refused");
        var other=new Scope(scope.Server,Guid.NewGuid());
        var unresolved=Build(profiles:[classified,P(observed) with{Scope=other}]);
        Check(unresolved.Summary.UnattributedNfo==1,"one profile cannot explain another profile's unresolved candidate");
        Console.WriteLine("All C# shared external inventory tests passed.");
    }
}
