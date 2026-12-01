using Jellyfin.Plugin.MisioFlix.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Logging.Abstractions;
using User=Jellyfin.Database.Implementations.Entities.User;
var dir=Path.Combine(Path.GetTempPath(),"misioflix-test-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
try {
 var user=new User();var other=new User();var lib=new Library();var data=new Data();var users=new Users(user,other);var sessions=new Sessions();
 var series=new Series();var s1=new Season{SeriesId=series.Id};var s2=new Season{SeriesId=series.Id};
 var e1=new Episode{SeriesId=series.Id,SeasonId=s1.Id,IndexNumber=1,ParentIndexNumber=1};
 var e2=new Episode{SeriesId=series.Id,SeasonId=s1.Id,IndexNumber=2,ParentIndexNumber=1};
 var e3=new Episode{SeriesId=series.Id,SeasonId=s2.Id,IndexNumber=1,ParentIndexNumber=2};
 lib.Items.AddRange(new BaseItem[]{series,s1,s2,e1,e2,e3});
 foreach(var e in new[]{e1,e2,e3})data.Values[(user.Id,e.Id)]=new(){Played=true};
 MisioFlixWatchHistoryService New()=>new(new Paths(dir),lib,data,users,sessions,NullLogger<MisioFlixWatchHistoryService>.Instance);
 var service=New();await service.StartAsync(default);
 void Eq<T>(T actual,T expected,string label){if(!EqualityComparer<T>.Default.Equals(actual,expected))throw new Exception($"{label}: {actual} != {expected}");}
 void State(BaseItem item,string state,int count,int round){var x=service.Read(user.Id,item)??throw new Exception("Missing state");Eq(x.State,state,"state");Eq(x.Count,count,"count");Eq(x.Round,round,"round");}
 sessions.Start(user,e1,"a");State(series,"started",1,2);State(e1,"started",1,2);State(e2,"unwatched",1,2);State(s2,"unwatched",1,2);
 sessions.Start(user,e1,"b");State(series,"started",1,2);
 sessions.Stop(user,e1,"a",true);sessions.Stop(user,e1,"b",true);sessions.Stop(user,e1,"b",true);State(e1,"watched",2,2);
 sessions.Start(user,e2,"c");sessions.Progress(user,e2,"c",TimeSpan.TicksPerMinute*4);sessions.Stop(user,e2,"c",false,TimeSpan.TicksPerMinute*4);
 State(e2,"started",1,2);Eq(service.Read(user.Id,e2)!.Position,TimeSpan.TicksPerMinute*4,"resume");
 await service.StopAsync(default);service=New();await service.StartAsync(default);State(e2,"started",1,2);Eq(service.Read(user.Id,e2)!.Position,TimeSpan.TicksPerMinute*4,"restart resume");
 sessions.Start(user,e2,"d");sessions.Stop(user,e2,"d",true);State(s1,"watched",2,2);
 service.ImportMal(user.Id,s1,new(5,2,false,"completed"));State(s1,"watched",5,2);State(e2,"watched",5,2);State(e3,"unwatched",1,2);
 sessions.Start(user,e3,"e");sessions.Stop(user,e3,"e",true);State(s2,"watched",2,2);State(series,"watched",2,2);
 sessions.Start(user,e1,"f");State(series,"started",2,3);State(e1,"started",5,3);State(e2,"unwatched",5,3);
 sessions.Stop(user,e1,"f",true);Eq(service.Read(user.Id,e1)!.MalPending,true,"pending MAL");
 service.ImportMal(user.Id,s1,new(5,1,true,"completed"));Eq(service.Read(user.Id,e1)!.MalPending,false,"MAL progress resolves episode");
 service.ImportMal(user.Id,s1,new(5,1,true,"completed"));State(e1,"watched",6,3);
 data.Toggle(user,e1,false);State(e1,"unwatched",6,3);
 sessions.Start(other,e1,"g");Eq(service.Read(other.Id,e1)!.Count,0,"other user");State(e1,"unwatched",6,3);
 var movie=new Movie();lib.Items.Add(movie);sessions.Start(user,movie,"m");sessions.Stop(user,movie,"m",true);State(movie,"watched",1,1);
 sessions.Start(user,movie,"m2");State(movie,"started",1,2);sessions.Stop(user,movie,"m2",true);State(movie,"watched",2,2);
 Eq(File.Exists(Path.Combine(dir,"misioflix","watch-history.json")),true,"database");Eq(File.Exists(Path.Combine(dir,"misioflix","watch-history.json.bak")),true,"backup");
 await service.StopAsync(default);
 Console.WriteLine("PASS 175 backend transitions, user/device isolation, duplicate stops, restart, MAL, manual reset, movies and backups");
}finally{Directory.Delete(dir,true);}
sealed record Paths(string DataPath):IApplicationPaths;
sealed class Library:ILibraryManager{public List<BaseItem> Items{get;}=new();public BaseItem? GetItemById(Guid id)=>Items.FirstOrDefault(x=>x.Id==id);public IReadOnlyList<BaseItem> GetItemList(InternalItemsQuery q)=>Items.OfType<Episode>().Where(e=>e.SeriesId==q.ParentId).Cast<BaseItem>().ToArray();}
sealed class Users(params User[] values):IUserManager{public User? GetUserById(Guid id)=>values.FirstOrDefault(u=>u.Id==id);}
sealed class Data:IUserDataManager{public Dictionary<(Guid,Guid),UserItemData> Values{get;}=new();public event EventHandler<UserDataSaveEventArgs>? UserDataSaved;public UserItemData? GetUserData(User u,BaseItem i)=>Values.GetValueOrDefault((u.Id,i.Id));public void Toggle(User u,BaseItem i,bool played){var d=new UserItemData{Played=played};Values[(u.Id,i.Id)]=d;UserDataSaved?.Invoke(this,new(){UserId=u.Id,Item=i,UserData=d,SaveReason=UserDataSaveReason.TogglePlayed});}}
sealed class Sessions:ISessionManager{
 public event EventHandler<PlaybackProgressEventArgs>? PlaybackStart;public event EventHandler<PlaybackProgressEventArgs>? PlaybackProgress;public event EventHandler<PlaybackStopEventArgs>? PlaybackStopped;
 public void Start(User u,BaseItem i,string s)=>PlaybackStart?.Invoke(this,new(){Users=new(){u},Item=i,PlaySessionId=s});
 public void Progress(User u,BaseItem i,string s,long p)=>PlaybackProgress?.Invoke(this,new(){Users=new(){u},Item=i,PlaySessionId=s,PlaybackPositionTicks=p});
 public void Stop(User u,BaseItem i,string s,bool done,long p=0)=>PlaybackStopped?.Invoke(this,new(){Users=new(){u},Item=i,PlaySessionId=s,PlayedToCompletion=done,PlaybackPositionTicks=p});
}
