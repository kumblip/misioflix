namespace MisioFlix.United.Development;
internal static class NfoWatcherCoverageTests
{
    internal static void Run(string directory)
    {
        var root=Path.Combine(directory,"watcher-coverage-"+Guid.NewGuid().ToString("N"));
        var media=Path.Combine(root,"media");var sibling=Path.Combine(root,"media-other");
        Directory.CreateDirectory(media);Directory.CreateDirectory(sibling);
        try
        {
            var a=Path.Combine(media,"movie.nfo");var b=Path.Combine(media,"absent.nfo");File.WriteAllText(a,"<movie/>");
            var external=Path.Combine(sibling,"movie.nfo");var missingParent=Path.Combine(media,"not-created","movie.nfo");
            var registration=new NfoWatcherRegistration("config",[media],0,0,true);
            void Check(bool yes,string label){if(!yes)throw new Exception("NFO watcher coverage: "+label);Console.WriteLine("PASS NFO watcher coverage: "+label);}
            var good=NfoWatcherCoverageCheck.Audit(registration,"config",[a,b,a]);
            Check(good.AllCovered&&good.Candidates==2&&good.Covered==2,"existing and absent files deduplicated under registered directory");
            var outside=NfoWatcherCoverageCheck.Audit(registration,"config",[a,external]);
            Check(!outside.AllCovered&&outside.Outside==1,"sibling prefix not a descendant");
            Check(NfoWatcherCoverageCheck.Audit(registration,"config",[missingParent]).UncertainPaths==1,"missing parent is uncertain");
            Check(!NfoWatcherCoverageCheck.Audit(registration,"other",[a]).RegistrationCurrent,"configuration mismatch refused");
            Check(!NfoWatcherCoverageCheck.Audit(registration with{FailedRoots=1},"config",[a]).AllCovered,"failed root blocks complete coverage");
            Check(!NfoWatcherCoverageCheck.Audit(registration with{MissingRoots=1},"config",[a]).AllCovered,"missing configured root blocks complete coverage");
            Check(!NfoWatcherCoverageCheck.Audit(registration with{Ready=false},"config",[a]).AllCovered,"partly installed registration refused");
            int calls=0;Check(!NfoWatcherCoverageCheck.Audit(registration,"config",[a],stillCurrent:()=>++calls==1).AllCovered,"registration replaced during audit");
            Check(!NfoWatcherCoverageCheck.Audit(null,"config",[]).AllCovered,"empty candidates do not prove active registration");
            if(!OperatingSystem.IsWindows())
            {
                var linked=Path.Combine(media,"linked");Directory.CreateSymbolicLink(linked,sibling);
                Check(NfoWatcherCoverageCheck.Audit(registration,"config",[Path.Combine(linked,"movie.nfo")]).UncertainPaths==1,"linked directory does not prove watcher coverage");
                var linkedFile=Path.Combine(media,"link.nfo");File.CreateSymbolicLink(linkedFile,external);
                Check(NfoWatcherCoverageCheck.Audit(registration,"config",[linkedFile]).UncertainPaths==1,"linked file does not prove watcher coverage");
            }
            Console.WriteLine("All C# NFO watcher coverage tests passed.");
        }
        finally{Directory.Delete(root,true);}
    }
}
