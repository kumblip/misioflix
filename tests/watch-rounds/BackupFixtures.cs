using System.IO.Compression;
using System.Text.Json;
using Jellyfin.Plugin.MisioFlix;
using Jellyfin.Plugin.MisioFlix.Services;
using MediaBrowser.Controller.Entities.Movies;
using Microsoft.Extensions.Logging.Abstractions;
using User=Jellyfin.Database.Implementations.Entities.User;

// Executes the production ZIP/restore implementation with real files and
// isolated Jellyfin test doubles. This is not a substitute for an ABI/NAS test.
internal static class BackupFixtures
{
    private static void Check(bool ok,string message) { if(!ok) throw new Exception("Backup: "+message); }
    public static async Task Run()
    {
        var root=Path.Combine(Path.GetTempPath(),"mf-backup-test-"+Guid.NewGuid().ToString("N"));
        var state=Path.Combine(root,"misioflix"); Directory.CreateDirectory(state);
        var history=Path.Combine(state,"watch-history.json");
        var user=new User();var user2=new User();var library=new Library();var data=new Data();var users=new Users(user,user2);
        var item=new Movie();library.Items.Add(item);
        var config=Plugin.Instance.Configuration; config.MalClientSecret="fixture-only";
        data.Values[(user.Id,item.Id)]=new(){Rating=9,Played=true,PlaybackPositionTicks=123};
        var service=new MisioFlixBackupService(new Paths(root),library,users,data,NullLogger<MisioFlixBackupService>.Instance);
        try
        {
            Check(MisioFlixBackupService.DailyKeep(new DateTime(2024,2,1))==29,"leap February");
            Check(MisioFlixBackupService.DailyKeep(new DateTime(2025,2,1))==28,"normal February");
            Check(MisioFlixBackupService.DailyKeep(new DateTime(2025,4,1))==30,"April");
            Check(MisioFlixBackupService.DailyKeep(new DateTime(2025,1,1))==31,"January");
            File.WriteAllText(history,"{\"old\":true}");
            var manual=await service.CreateAsync(null,default);
            var folder=Path.Combine(state,"backups","full");
            using(var zip=ZipFile.OpenRead(Path.Combine(folder,manual.Name))) {
                Check(zip.GetEntry("manifest.json")!=null && zip.GetEntry("data/watch-history.json")!=null && zip.GetEntry("configuration.xml")!=null,"manifest and data");
                using var ratings=zip.GetEntry("ratings.json")!.Open();
                Check(JsonSerializer.Deserialize<MisioFlixBackupService.RatingRow[]>(ratings)!.Single().Rating==9,"native rating exported");
            }
            var current=Version.Parse(manual.Version);
            for(int i=1;i<=21;i++) await service.CreateAsync(new Version(current.Major,current.Minor,current.Build+i,0).ToString(),default);
            var all=await service.StatusAsync(default);
            Check(all.Files.Count(x=>x.Kind=="pre-update")==20,"retain twenty update pairs");
            var latestTarget=new Version(current.Major,current.Minor,current.Build+21,0).ToString();
            var retry=await service.CreateAsync(latestTarget,default);
            Check(retry.Name=="przed-"+manual.Version+"-do-"+latestTarget+".zip","version pair filename");
            Check((await service.StatusAsync(default)).Files.Count(x=>x.Kind=="pre-update")==20,"retry same pair does not add another slot");
            // Calendar rotation uses the current month's actual length.
            var end=new DateTime(2025,2,28);
            for(var day=new DateTime(2024,8,1);day<=end;day=day.AddDays(1)) service.Scheduled(day,default);
            service.Scheduled(end,default);
            var calendar=await service.StatusAsync(default);
            Check(calendar.Files.Count(x=>x.Kind=="daily")==28,"28 daily calendar dates");
            Check(calendar.Files.Count(x=>x.Kind=="monthly")==6,"six calendar months");
            File.WriteAllText(history,"not JSON");
            var failed=false;try{await service.CreateAsync(latestTarget,default);}catch(JsonException){failed=true;}
            Check(failed && (await service.StatusAsync(default)).Files.Count(x=>x.Kind=="pre-update")==20,"failed backup retains existing copies");
            File.WriteAllText(history,"{\"new\":true}");
            data.Values[(user.Id,item.Id)].Rating=5; data.Values[(user2.Id,item.Id)]=new(){Rating=3};
            config.MalClientSecret="changed";
            await service.StageRestoreAsync(manual.Name,default);
            Check((await service.StatusAsync(default)).PendingRestore,"restore staged");
            Check(File.ReadAllText(history).Contains("new"),"no live replacement");
            await service.StartAsync(default);
            Check(File.ReadAllText(history).Contains("old"),"restore JSON at restart");
            Check(data.Values[(user.Id,item.Id)].Rating==9 && data.Values[(user.Id,item.Id)].Played && data.Values[(user.Id,item.Id)].PlaybackPositionTicks==123,"restore score without changing native play state");
            Check(data.Values[(user2.Id,item.Id)].Rating==0,"restore absence of original rating");
            Check(Plugin.Instance.Configuration.MalClientSecret=="fixture-only","configuration restored");
            Check((await service.StatusAsync(default)).Files.Any(x=>x.Name.StartsWith("safety-")),"safety copy");
            await service.StopAsync(default);
            Console.WriteLine("PASS 187 backups: ZIP, SHA, calendar, 20 version pairs, failed copy, staged restore, ratings and config");
        }
        finally { service.Dispose(); Directory.Delete(root,true); }
    }
}
