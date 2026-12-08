// Real mapping index with a minimal DTO matching the fields it reads.
namespace Jellyfin.Plugin.MisioFlix.Services;
public sealed class CatalogItem
{
    public string id { get; set; } = "";
    public string type { get; set; } = "";
    public string parent_series_id { get; set; } = "";
    public int? mal_id { get; set; }
    internal StartupPersonalState? StartupPersonal { get; set; }
    public List<string> library_ids { get; set; } = new();
    public bool anime { get; set; }
    public string title { get; set; } = "";
    public List<string> search_titles { get; set; } = new();
    public string year { get; set; } = "";
    public List<string> genres { get; set; } = new();
    public string date_added { get; set; } = "";
    public string last_played { get; set; } = "";
    public bool? pl_audio { get; set; }
    public bool? pl_subtitles { get; set; }
    public bool? en_subtitles { get; set; }
    public bool? other_audio { get; set; }
    public bool? other_subtitles { get; set; }
}
internal static class CombinedCatalogFixtures
{
    public static void Verify()
    {
        var root = Guid.NewGuid(); var other = Guid.NewGuid(); var movie = Guid.NewGuid();
        CatalogItem Row(Guid id, string type, Guid? parent = null, int? mal = null, bool anime = true)
            => new() { id = id.ToString("N"), type = type, parent_series_id = parent?.ToString("N") ?? "", mal_id = mal, anime = anime };
        var series = Row(root,"Series"); var film = Row(movie,"Movie",mal:22);
        var regular = Row(other,"Series",mal:99,anime:false);
        var linked = Row(Guid.NewGuid(),"Season",root,11);
        var missing = Row(Guid.NewGuid(),"Season",root);
        var orphan = Row(Guid.NewGuid(),"Season",Guid.NewGuid(),44);
        var denied = Row(Guid.NewGuid(),"Season",other,55);
        var nonAnime = Row(Guid.NewGuid(),"Season",root,66,false);
        var pool = new[] {linked,orphan,missing,regular,film,series,denied,nonAnime};
        var all = WatchlistMalMappingIndex.ProjectFreshLightCatalog(pool,null);
        if(!all.SequenceEqual(new[]{film,series,linked}))throw new Exception("Combined projection: unexpected roots/seasons");
        var scoped = WatchlistMalMappingIndex.ProjectFreshLightCatalog(pool,new HashSet<Guid>{root});
        if(!scoped.SequenceEqual(new[]{series,linked}))throw new Exception("Combined removal-only projection crossed scope");
        if(WatchlistMalMappingIndex.ProjectFreshLightCatalog(pool,new HashSet<Guid>()).Count!=0)throw new Exception("Empty removal scope");
        if(pool.Length!=8||linked.mal_id!=11)throw new Exception("Combined projection mutated catalog");
        var accountA=Guid.NewGuid();var accountB=Guid.NewGuid();
        var map=new Dictionary<Guid,HashSet<int>>{{root,new(){11}},{movie,new(){22}}};
        WatchlistMalMappingIndex.Store(accountA,all,map);
        if(!WatchlistMalMappingIndex.TryRead(accountA,all,out var read)||!ReferenceEquals(read,map))throw new Exception("Same-profile exact index failed");
        if(WatchlistMalMappingIndex.TryRead(accountB,all,out _))throw new Exception("Cross-profile map reuse");
        WatchlistMalMappingIndex.Clear();
        Console.WriteLine("PASS 265: shared projection scope, no mutation and separate profile indexes");
    }
}
