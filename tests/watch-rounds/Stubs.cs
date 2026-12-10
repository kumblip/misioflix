// Standalone fixture: links the real history service, not a second implementation.
// Jellyfin contracts here are test doubles, not an ABI validation.
namespace Jellyfin.Plugin.MisioFlix { public sealed class Plugin { public static Plugin Instance {get;}=new();public Jellyfin.Plugin.MisioFlix.Configuration.PluginConfiguration Configuration {get;private set;}=new();public void UpdateConfiguration(Jellyfin.Plugin.MisioFlix.Configuration.PluginConfiguration config)=>Configuration=config; } }
namespace Jellyfin.Plugin.MisioFlix.Configuration {public sealed class PluginConfiguration {public bool Enabled {get;set;}=true;public string MalClientSecret{get;set;}="";}}
namespace Jellyfin.Data.Enums { public enum BaseItemKind {Episode,Movie,Series,Season} }
namespace MediaBrowser.Model.Entities {public enum UserDataSaveReason {TogglePlayed,UpdateUserRating}}
namespace MediaBrowser.Model.Dto {public sealed class UpdateUserItemDataDto {public double? Rating{get;set;}}}
namespace Jellyfin.Database.Implementations.Entities { public sealed class User {public Guid Id{get;set;}=Guid.NewGuid();} }
namespace MediaBrowser.Common.Configuration { public interface IApplicationPaths {string DataPath{get;}} }
namespace MediaBrowser.Controller.Entities {public class BaseItem {public Guid Id{get;set;}=Guid.NewGuid();public string Path{get;set;}="fixture";public long? RunTimeTicks{get;set;}} }
namespace MediaBrowser.Controller.Entities.Movies {public sealed class Movie:MediaBrowser.Controller.Entities.BaseItem{} }
namespace MediaBrowser.Controller.Entities.TV {
 public sealed class Episode:MediaBrowser.Controller.Entities.BaseItem {public Guid SeriesId{get;set;}public Guid SeasonId{get;set;}public int? IndexNumber{get;set;}public int? ParentIndexNumber{get;set;}}
 public sealed class Season:MediaBrowser.Controller.Entities.BaseItem {public Guid SeriesId{get;set;}}
 public sealed class Series:MediaBrowser.Controller.Entities.BaseItem{}
}
namespace MediaBrowser.Controller.Library {
 using MediaBrowser.Controller.Entities;using Jellyfin.Database.Implementations.Entities;using Jellyfin.Data.Enums;using MediaBrowser.Model.Entities;using MediaBrowser.Model.Dto;
 public sealed class InternalItemsQuery {public InternalItemsQuery(){}public InternalItemsQuery(User u){}public Guid ParentId{get;set;}public bool Recursive{get;set;}public bool EnableTotalRecordCount{get;set;}public BaseItemKind[] IncludeItemTypes{get;set;}=Array.Empty<BaseItemKind>();}
 public interface ILibraryManager {IReadOnlyList<BaseItem> GetItemList(InternalItemsQuery q);BaseItem? GetItemById(Guid id);}
 public interface IUserManager {User? GetUserById(Guid id);IEnumerable<User> GetUsers();}
 public sealed class UserItemData {public bool Played{get;set;}public long PlaybackPositionTicks{get;set;}public double? Rating{get;set;}}
 public sealed class UserDataSaveEventArgs:EventArgs {public UserDataSaveReason SaveReason{get;set;}public Guid UserId{get;set;}public required BaseItem Item{get;set;}public required UserItemData UserData{get;set;}}
 public interface IUserDataManager {event EventHandler<UserDataSaveEventArgs>? UserDataSaved;UserItemData? GetUserData(User u,BaseItem i);Dictionary<Guid,UserItemData> GetUserDataBatch(IReadOnlyList<BaseItem> items,User u);void SaveUserData(User u,BaseItem i,UpdateUserItemDataDto dto,UserDataSaveReason reason);}
 public class PlaybackProgressEventArgs:EventArgs {public List<User> Users{get;set;}=new();public required BaseItem Item{get;set;}public string PlaySessionId{get;set;}="";public string DeviceId{get;set;}="";public MediaBrowser.Controller.Session.SessionInfo? Session{get;set;}public long? PlaybackPositionTicks{get;set;}}
 public sealed class PlaybackStopEventArgs:PlaybackProgressEventArgs {public bool PlayedToCompletion{get;set;}}
}
namespace MediaBrowser.Controller.Session {
 using MediaBrowser.Controller.Library;
 public sealed class SessionInfo {public string Id{get;set;}="";}
 public interface ISessionManager {event EventHandler<PlaybackProgressEventArgs>? PlaybackStart;event EventHandler<PlaybackProgressEventArgs>? PlaybackProgress;event EventHandler<PlaybackStopEventArgs>? PlaybackStopped;}
}
