using System.Text.Json;
namespace MisioFlix.United.Development;
internal static class ExternalCatalogObservationTests
{
    internal static void Run(string directory)
    {
        void Check(bool yes,string label){if(!yes)throw new Exception("External content: "+label);Console.WriteLine("PASS external content: "+label);}
        var folder=Path.Combine(directory,"external-content-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try
        {
            var path=Path.Combine(folder,"movie.nfo");var absent=Path.Combine(folder,"season.nfo");
            File.WriteAllText(path,"<movie>A</movie>");
            NfoContentObservation New()=>new(CancellationToken.None);
            NfoContentEvidence? Complete(){var o=New();o.Track(absent);o.Track(path);_=o.Read(path);return o.Seal();}
            var first=Complete();Check(first is {Candidates:2,Present:1}&&first==Complete(),"NFO content and absent candidate stable");
            var changed=New();changed.Track(path);var stamp=File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path,"<movie>B</movie>");File.SetLastWriteTimeUtc(path,stamp);
            Check(changed.Seal() is null&&Complete()!=first,"same-size same-timestamp NFO edit detected");
            var during=New();during.Track(path);File.WriteAllText(path,"<movie>C</movie>");bool refused=false;
            try{_=during.Read(path);}catch(IOException){refused=true;}
            Check(refused,"NFO bytes must match prior observation");
            var created=New();created.Track(absent);File.WriteAllText(absent,"<season/>");
            Check(created.Seal() is null,"new fallback candidate detected");
            var deleted=New();deleted.Track(absent);File.Delete(absent);Check(deleted.Seal() is null,"removed candidate detected");
            var recheck=New();recheck.Track(path);recheck.Track(absent);Check(recheck.Seal() is not null,"recheck fixture sealed");
            var verifiedFiles=recheck.VerifiedFiles();var verifiedPaths=recheck.VerifiedPaths();
            Check(New().RecheckFiles(verifiedFiles,verifiedPaths),"all candidate contents rechecked");
            Check(!New().RecheckFiles(verifiedFiles,[path]),"missing candidate path refused");
            File.WriteAllText(absent,"<season/>");
            Check(!New().RecheckFiles(verifiedFiles,verifiedPaths),"profile-only candidate creation refused");
            File.Delete(absent);
            var folderId=Guid.NewGuid();var folderPath=Path.Combine(folder,"classified");Directory.CreateDirectory(folderPath);
            var negative=New();Check(negative.ClassifyFolder(folderId,folderPath)==""&&negative.Seal() is {Candidates:2,Present:0}&&
                negative.VerifiedFolders().Single().Type=="","absent files yield observed negative folder classification");
            var creating=New();_=creating.ClassifyFolder(folderId,folderPath);File.WriteAllText(Path.Combine(folderPath,"movie.nfo"),"<movie/>");
            Check(creating.Seal() is null,"new NFO invalidates negative folder observation");
            var movieCheck=New();Check(movieCheck.ClassifyFolder(folderId,folderPath)=="Movie"&&movieCheck.Seal() is not null,"movie folder classification observed");
            File.WriteAllText(Path.Combine(folderPath,"tvshow.nfo"),"<tvshow/>");
            var seriesCheck=New();Check(seriesCheck.ClassifyFolder(folderId,folderPath)=="Series"&&seriesCheck.Seal() is not null,"series classifier retains priority with both files");
            var id=Guid.NewGuid();var at=DateTimeOffset.UnixEpoch;
            var row=new LanguageSourceRow(id,"audio",null,true,null,false);
            string Disk(string? pl="audio",bool partial=true,DateTimeOffset? updated=null)=>JsonSerializer.Serialize(new{Schema=2,UpdatedUtc=updated??at,Items=new Dictionary<Guid,object>{{id,new{id=id.ToString("N"),pl,en=(string?)null,partial,other_audio=(bool?)null,other_subtitles=false}}}});
            var language=LanguageContentObservation.Observe(Disk(),at,[row]);
            Check(language is {Count:1,FilePresent:true}&&language==LanguageContentObservation.Observe(Disk(),at,[row]),"language disk and RAM match");
            Check(LanguageContentObservation.Observe(Disk("both"),at,[row]) is null&&LanguageContentObservation.Observe(Disk(partial:false),at,[row]) is null,"same revision differing language content refused");
            Check(LanguageContentObservation.Observe(Disk(updated:at.AddSeconds(1)),at,[row]) is null,"different language generation refused");
            Check(LanguageContentObservation.Observe(Disk(),at,[]) is null&&LanguageContentObservation.Observe(null,at,[row]) is null,"missing source or missing memory row refused");
            Check(LanguageContentObservation.Observe("{",null,[]) is null&&LanguageContentObservation.Observe("{}",null,[]) is null,"malformed language file is not empty");
            Check(LanguageContentObservation.Observe(null,null,[]) is {Count:0,FilePresent:false},"absent initial empty index allowed");
            Check(LanguageContentObservation.Observe(Disk(),at,[row,row]) is null,"duplicate language IDs refused");
            var emptyId=Guid.NewGuid();
            var index=new Dictionary<Guid,LanguageSourceRow>{{id,row}};
            JsonElement Project(Guid key,string? pl,bool partial,bool? audio,bool? subs,bool? otherSubs)
                =>JsonSerializer.SerializeToElement(new{id=key.ToString("N"),nativeType="Movie",
                    pl_audio=audio,pl_subtitles=subs,en_subtitles=subs,other_audio=(bool?)null,other_subtitles=otherSubs,
                    flags=new{id=key.ToString("N"),pl,en=(string?)null,partial,other_audio=(bool?)null,other_subtitles=otherSubs}});
            var projected=Project(id,"audio",true,true,null,false);
            var unknown=Project(emptyId,null,true,null,null,null);
            Check(LanguageProjectionConsumption.Check([projected,unknown],index) is {Rows:2,Indexed:1,Unknown:1},"projection consumes indexed and absent flags");
            Check(LanguageProjectionConsumption.Check([Project(id,"audio",true,false,null,false)],index) is null,"incorrect derived audio rejected");
            Check(LanguageProjectionConsumption.Check([Project(id,"both",true,true,null,false)],index) is null,"incorrect nested flags rejected");
            Check(LanguageProjectionConsumption.Check([Project(emptyId,null,true,false,null,null)],index) is null,"unknown flag cannot become false");
            Check(LanguageProjectionConsumption.Check([projected,projected],index) is null,"duplicate projected identity rejected");
            Console.WriteLine("All C# external catalog observation tests passed.");
        }
        finally{Directory.Delete(folder,true);}
    }
}
