using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Collections;

namespace MisioFlix.United.Development;

// Standalone compile target against Jellyfin 12.4. No registration in the live plugin.
// This adapter is for one server and one owner. It must not be used as an access gate.
internal sealed class JellyfinAdapter(ILibraryManager library,IUserDataManager data,
    IUserManager users,ICollectionManager collections,EventIngress ingress) : IDisposable
{
    private readonly object _lifecycle=new();
    private bool _attached,_used;
    private static ItemAddress Address(BaseItem? item)=>item switch
    {
        Movie m=>new(ItemAddressKind.Movie,m.Id,Guid.Empty),
        Series s=>new(ItemAddressKind.Series,s.Id,Guid.Empty),
        Season s=>new(ItemAddressKind.Season,s.Id,s.SeriesId),
        Episode e=>new(ItemAddressKind.Episode,e.Id,e.SeriesId),
        _=>default
    };
    private void LibraryChanged(object? sender,ItemChangeEventArgs args)
    {
        try{ingress.Library(Address(args.Item));}catch(Exception){ingress.Uncertain();}
    }
    private void UserDataChanged(object? sender,UserDataSaveEventArgs args)
    {
        try{ingress.Native(args.UserId,Address(args.Item));}catch(Exception){ingress.Uncertain();}
    }
    private void Unknown<T>(object? sender,T args)=>ingress.Uncertain();
    internal void Start()
    {
        lock(_lifecycle)
        {
            if(_used)throw new InvalidOperationException("Adapter is single use");
            _used=true;
            // Attach first. Notifications before Start are covered by the mandatory restart gap.
            // No producer/readers may start until Start returns successfully.
            _attached=true;
            try
            {
                library.ItemAdded+=LibraryChanged;library.ItemUpdated+=LibraryChanged;library.ItemRemoved+=LibraryChanged;
                collections.CollectionCreated+=Unknown;collections.ItemsAddedToCollection+=Unknown;collections.ItemsRemovedFromCollection+=Unknown;
                users.OnUserUpdated+=Unknown;data.UserDataSaved+=UserDataChanged;
                ingress.Start();
            }
            catch{try{ingress.Stop();}finally{Detach();}throw;}
        }
    }
    private void Detach()
    {
        if(!_attached)return;
        library.ItemAdded-=LibraryChanged;library.ItemUpdated-=LibraryChanged;library.ItemRemoved-=LibraryChanged;
        collections.CollectionCreated-=Unknown;collections.ItemsAddedToCollection-=Unknown;collections.ItemsRemovedFromCollection-=Unknown;
        users.OnUserUpdated-=Unknown;data.UserDataSaved-=UserDataChanged;_attached=false;
    }
    public void Dispose()
    {
        lock(_lifecycle)
        {
            if(!_attached)return;
            try{ingress.Stop();}finally{Detach();}
        }
    }
}
