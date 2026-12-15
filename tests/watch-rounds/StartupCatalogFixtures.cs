namespace Jellyfin.Plugin.MisioFlix.Services;
internal static class StartupCatalogFixtures
{
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    internal static void Verify(string root)
    {
        var nvme=Path.Combine(root,"preferred-cache");
        Directory.CreateDirectory(nvme);
        var fallback=Path.Combine(root,"misioflix");
        Check(CatalogCacheLocation.Select(root,null)==fallback,"Unset disk preference must preserve old storage");
        Check(CatalogCacheLocation.Select(root,Path.Combine(root,"not-mounted"),_=>long.MaxValue)==fallback,"Missing mount accepted");
        Check(CatalogCacheLocation.Select(root,nvme,_=>CatalogCacheLocation.PreferredFreeBytes-1)==fallback,"Low-space mount accepted");
        Check(!Directory.Exists(Path.Combine(nvme,"misioflix-catalog-cache-v1")),"Low-space mount was modified");
        Check(CatalogCacheLocation.Select(root,nvme,_=>long.MaxValue)==Path.Combine(nvme,"misioflix-catalog-cache-v1"),"Writable preferred mount ignored");
        Check(Directory.GetFiles(Path.Combine(nvme,"misioflix-catalog-cache-v1")).Length==0,"Probe left a file");
        var folder=Path.Combine(root,"startup-fixture");
        var store=new StartupCatalogStore(folder);var generation=store.Begin();
        var row=StartupCatalogRow.From(new CatalogItem {id=Guid.NewGuid().ToString("N"),type="Series",anime=true,genres=new(){"Fantasy"},library_ids=new(){Guid.NewGuid().ToString("N")},mal_id=42,other_subtitles=true});
        var personalA = new StartupPersonalState(true, 8, "watched", 2, 0, "2026-01-01", false, "watched", 2, 2, true, false, null);
        var personalB = personalA with { rating = 3, nativeStatus = "started", positionTicks = 123, localState = "started", completedCount = 0, round = 1 };
        row = row with { personal = personalA };
        var snapshot=new StartupCatalogStore.Snapshot(2,"server|user-A","views","1",DateTimeOffset.UtcNow,new[]{row});
        store.Save(generation,snapshot);
        var restored=new StartupCatalogStore(folder).Read(snapshot.Scope);
        Check(restored?.Rows.Length==1&&restored.Rows[0].Fingerprint()==row.Fingerprint(),"Persistent snapshot not restored");
        Check(store.Read("server|user-B")==null&&store.Read("other-server|user-A")==null,"Cross-profile or cross-server snapshot");
        store.Save(generation,snapshot with {Scope="server|user-B",Rows=new[]{row with {personal=personalB}}});
        Check(store.Read(snapshot.Scope)?.Rows[0].personal==personalA && store.Read("server|user-B")?.Rows[0].personal==personalB,"Private rating, playback and rounds crossed profiles");
        Check(row.Fingerprint()!=(row with {personal=personalB}).Fingerprint(),"Personal-only change did not alter fingerprint");
        var changed=row with {mal_id=43};
        Check(row.Fingerprint()!=changed.Fingerprint(),"Changed MAL mapping not detected");
        store.Save(generation,snapshot with {Started=snapshot.Started.AddSeconds(1),Rows=new[]{changed}});
        store.Save(generation,snapshot);
        Check(store.Read(snapshot.Scope)?.Rows[0].mal_id==43,"Older request overwrote new snapshot");
        store.Clear();store.Save(generation,snapshot);
        Check(store.Read(snapshot.Scope)==null,"Reset raced old write");
        store.Save(store.Begin(),snapshot);File.WriteAllText(Directory.GetFiles(folder,"*.json").Single(),"invalid");
        Check(store.Read(snapshot.Scope)==null,"Corrupt file accepted");store.Clear();
        var sharedFolder=Path.Combine(root,"shared-home-fixture");
        var shared=new StartupCatalogStore(sharedFolder);
        var sharedGen=shared.Begin();
        Check(!shared.SaveShared(sharedGen,"cfg","lang",DateTimeOffset.UtcNow,new[]{row}),"Private state entered shared snapshot");
        var publicRow=row with {personal=null};
        Check(shared.SaveShared(sharedGen,"cfg","lang",DateTimeOffset.UtcNow,new[]{publicRow}),"Shared snapshot was not persisted");
        var loaded=new StartupCatalogStore(sharedFolder).ReadShared("cfg","lang");
        Check(loaded?.Rows.Single().Fingerprint()==publicRow.Fingerprint()&&loaded.Rows.Single().personal is null,"Shared snapshot failed round trip");
        Check(shared.ReadShared("changed","lang") is null&&shared.ReadShared("cfg","changed") is null,"Stale shared revision accepted");
        Check(!shared.SaveShared(sharedGen,"cfg","lang",DateTimeOffset.UtcNow,new StartupCatalogRow[30001]),"Oversized shared snapshot accepted");
        shared.Clear();
        Check(!shared.SaveShared(sharedGen,"cfg","lang",DateTimeOffset.UtcNow,new[]{publicRow})&&shared.ReadShared("cfg","lang") is null,"Reset raced shared write");
        Check(shared.SaveShared(shared.Begin(),"cfg","lang",DateTimeOffset.UtcNow,new[]{publicRow}),"Shared rebuild failed");
        File.WriteAllText(Directory.GetFiles(sharedFolder,"*.json").Single(),"invalid");
        Check(shared.ReadShared("cfg","lang") is null,"Corrupt shared file accepted");
        shared.Clear();
        var changes=new SharedHomeChanges();
        var id=Guid.NewGuid();var other=Guid.NewGuid();
        var initial=changes.Take()!;
        Check(initial.Full&&!changes.IsReady,"Initial full preparation not gated");
        changes.Add(id);changes.Add(id);
        changes.Finish(initial,true);
        Check(!changes.IsReady,"Concurrent change lost after full preparation");
        var delta=changes.Take()!;
        Check(!delta.Full&&delta.Ids.SequenceEqual(new[]{id}),"Duplicate changes not coalesced");
        changes.Add(other);changes.Finish(delta,false);
        var retry=changes.Take()!;
        Check(retry.Ids.ToHashSet().SetEquals(new[]{id,other}),"Failed batch lost changes");
        changes.Finish(retry,true);
        Check(changes.IsReady,"Clean catalog not ready");
        for(var i=0;i<2049;i++) changes.Add(Guid.NewGuid());
        var overflow=changes.Take()!;
        Check(overflow.Full&&overflow.Ids.Length==0,"Overflow did not bound memory");
        changes.RequestFull();changes.Finish(overflow,true);
        Check(!changes.IsReady&&changes.Take()!.Full,"Structural invalidation lost during publication");
        Console.WriteLine("PASS shared Home: bounded coalescing, concurrent invalidation and retry");
        Console.WriteLine("PASS 266: durable startup snapshots, isolation, change fingerprints, stale-write and reset guards; shared Home disk snapshot");
    }
}
