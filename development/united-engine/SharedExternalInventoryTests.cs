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
        NfoObservedFile[] finalFiles=[files[0],files[1],observed[1]];
        var final=new FinalExternalObservation(scope,first.Fingerprint,H('f'),language,finalFiles);
        first.VerifyFinalObservation(final,default);
        var material=first.BuildPublicationMaterial(family,final,rows,default);
        Check(material.Nfo.Count==3&&material.Nfo.Single(k=>k.Source==H('a')).Roots.Count==2&&
            material.Nfo.Single(k=>k.Source==H('d')).Unresolved&&material.Nfo.Single(k=>k.Source==H('c')).Content is null,
            "external producer retains complete NFO identity, fanout and absence");
        Check(material.LanguageKeys.Count==5&&material.Fingerprints.Count==1&&material.Dependencies.Count==1&&
            material.Fingerprints[0].Domain==Domain.Language&&material.Fingerprints[0].Source==episode&&material.Fingerprints[0].Root==series&&
            material.LanguageKeys.Single(k=>k.Source==stale).Root==Guid.Empty&&material.LanguageKeys.Single(k=>k.Source==season).Content is null,
            "external producer maps present language rows and retains missing and orphan keys");
        Check(Refused(()=>first.BuildPublicationMaterial(family,final,[rows[0] with{Pl="both"},rows[1]],default)),
            "same-count final language field change refused");
        Check(Refused(()=>first.BuildPublicationMaterial(family,final,[rows[0],rows[0]],default)),
            "duplicate final language row refused");
        Check(Refused(()=>(first with{Edges=first.Edges.Where(e=>e.Kind!=SharedExternalKind.Language||e.Source!=season.ToString("N")).ToArray()})
            .BuildPublicationMaterial(family,final,rows,default)),"missing language absence edge refused");
        Check(Refused(()=>first.BuildPublicationMaterial(family with{Fingerprint=H('a')},final,rows,default)),
            "foreign family digest refused");
        var native=EngineStore.BuildNativePublicationMaterial(family,
            family.Nodes.ToDictionary(n=>n.Id,_=>H('a')),family.Nodes.ToDictionary(n=>n.Id,_=>H('a')),default)!;
        var merged=EngineStore.MergePublicationIndices(native.Fingerprints.Concat(material.Fingerprints),
            native.Dependencies.Concat(material.Dependencies),default);
        Check(merged.Fingerprints.Count==5&&merged.Dependencies.Count==4,
            "language adds distinct fingerprint without duplicating family edge");
        first.VerifyFinalObservation(final with{Files=finalFiles.Reverse().ToArray()},default);
        first.VerifyFinalObservation(final with{Configuration=H('F')},default);
        Check(Refused(()=>first.VerifyFinalObservation(final with{Configuration=H('G')},default)),
            "invalid hexadecimal configuration rejected even after normalization");
        Check(true,"final external read matches exact configuration, language and deduplicated NFO coverage");
        Check(Refused(()=>first.VerifyFinalObservation(final with{Configuration=H('a')},default)),"late configuration change rejected");
        Check(Refused(()=>first.VerifyFinalObservation(final with{Language=language with{Fingerprint=H('a')}},default)),"late same-count language change rejected");
        Check(Refused(()=>first.VerifyFinalObservation(final with{Language=language with{FilePresent=false}},default)),"late language file disappearance rejected");
        Check(Refused(()=>first.VerifyFinalObservation(final with{Files=[files[0],files[1]]},default)),"missing final profile-only NFO candidate rejected");
        Check(Refused(()=>first.VerifyFinalObservation(final with{Files=[files[0],files[1],files[1]]},default)),"duplicate final NFO cannot substitute missing candidate");
        Check(Refused(()=>first.VerifyFinalObservation(final with{Files=[files[0],files[1],new(H('d'),H('b'))]},default)),"late NFO creation rejected");
        Check(Refused(()=>first.VerifyFinalObservation(final with{Files=[new(H('a'),null),files[1],observed[1]]},default)),"late NFO removal rejected");
        Check(Refused(()=>first.VerifyFinalObservation(final with{Scope=new(Guid.NewGuid(),Guid.Empty)},default))&&
            Refused(()=>first.VerifyFinalObservation(final with{InventoryFingerprint=H('a')},default)),"foreign server or inventory substitution rejected");
        using var stopped=new CancellationTokenSource();stopped.Cancel();bool cancelled=false;
        try{first.VerifyFinalObservation(final,stopped.Token);}catch(OperationCanceledException){cancelled=true;}
        Check(cancelled,"final external comparison respects cancellation");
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
