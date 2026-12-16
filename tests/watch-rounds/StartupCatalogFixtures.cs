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
        var hashRows = new[]{row, row with {id=Guid.NewGuid().ToString("N"), genres=new[]{"Żółć", "日本語", new string('x', 8192), "<>&\""}, personal=null},
            row with {id=Guid.NewGuid().ToString("N"), personal=personalB}, row with {id=Guid.NewGuid().ToString("N"), genres=Array.Empty<string>()}};
        var hashes = StartupCatalogStore.Versions(hashRows);
        Check(hashRows.All(value=>hashes[value.id]==value.Fingerprint()),"Reused JSON writer changed catalog fingerprints");
        // Use the identical generic MAL shape without requiring the server service in this fixture.
        var malRows = new[]{new {mal_id=1,status="watching",score=7,episodes_watched=(int?)1,times_rewatched=(int?)null,is_rewatching=(bool?)false},
            new {mal_id=2,status="completed",score=9,episodes_watched=(int?)24,times_rewatched=(int?)2,is_rewatching=(bool?)null}};
        var malHashes=StartupCatalogStore.Versions(malRows, value=>value.mal_id);
        Check(malRows.All(value=>malHashes[value.mal_id]==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value)))),"Reused writer changed MAL fingerprints");
        Check(StartupCatalogStore.Versions(Array.Empty<StartupCatalogRow>()).Count==0,"Empty catalog versions");
        // Verify allocation change on a representative whole-library hash batch,
        // warmed before measurement; not a wall-clock performance assertion.
        var many=Enumerable.Range(0,2000).Select(i=>row with {id=i.ToString("x32")}).ToArray();
        _=StartupCatalogStore.Versions(many);_=many.ToDictionary(value=>value.id,value=>value.Fingerprint(),StringComparer.Ordinal);
        var allocated=GC.GetAllocatedBytesForCurrentThread();
        var legacy=many.ToDictionary(value=>value.id,value=>value.Fingerprint(),StringComparer.Ordinal);
        var legacyBytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
        allocated=GC.GetAllocatedBytesForCurrentThread();
        var optimized=StartupCatalogStore.Versions(many);
        var optimizedBytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
        Check(legacy.All(pair=>optimized[pair.Key]==pair.Value),"Batch fingerprints changed");
        Check(optimizedBytes<legacyBytes,"Reused writer did not reduce allocations");
        Console.WriteLine($"PASS 292: 2000 catalog fingerprints allocate {legacyBytes} -> {optimizedBytes} bytes");
        var changed=row with {mal_id=43};
        Check(row.Fingerprint()!=changed.Fingerprint(),"Changed MAL mapping not detected");
        store.Save(generation,snapshot with {Started=snapshot.Started.AddSeconds(1),Rows=new[]{changed}});
        store.Save(generation,snapshot);
        Check(store.Read(snapshot.Scope)?.Rows[0].mal_id==43,"Older request overwrote new snapshot");
        store.Clear();store.Save(generation,snapshot);
        Check(store.Read(snapshot.Scope)==null,"Reset raced old write");
        store.Save(store.Begin(),snapshot);File.WriteAllText(Directory.GetFiles(folder,"*.json").Single(),"invalid");
        Check(store.Read(snapshot.Scope)==null,"Corrupt file accepted");store.Clear();
        var validationGen=store.Begin();
        Check(store.Save(validationGen,snapshot with {Rows=new[]{row,row with {id=Guid.Parse(row.id).ToString("D")}}}),"Duplicate fixture write failed");
        Check(store.Read(snapshot.Scope)==null,"Alternate-format duplicate GUID accepted");store.Clear();
        Check(store.Save(store.Begin(),snapshot with {Rows=new[]{row with {library_ids=new[]{"invalid"}}}}),"Bad library fixture write failed");
        Check(store.Read(snapshot.Scope)==null,"Invalid library GUID accepted");store.Clear();
        Check(store.Save(store.Begin(),snapshot with {Rows=new[]{row with {genres=new string[]{null!}}}}),"Bad genre fixture write failed");
        Check(store.Read(snapshot.Scope)==null,"Null genre accepted");store.Clear();
        var sharedFolder=Path.Combine(root,"shared-home-fixture");
        var shared=new StartupCatalogStore(sharedFolder);
        var sharedGen=shared.Begin();
        Check(!shared.SaveShared(sharedGen,"cfg","lang",DateTimeOffset.UtcNow,new[]{row}),"Private state entered shared snapshot");
        var publicRow=row with {personal=null};
        Check(shared.SaveShared(sharedGen,"cfg","lang",DateTimeOffset.UtcNow,new[]{publicRow}),"Shared snapshot was not persisted");
        // A shared row is never the source of the two users' personal data.
        var currentA=publicRow.ProjectAuthorized(publicRow.id,"Series","",new(){"Current"},99,"now",personalA);
        var currentB=publicRow.ProjectAuthorized(publicRow.id,"Series","",new(){"New"},null,"later",personalB);
        Check(StartupCatalogRow.From(currentA).personal==personalA && StartupCatalogRow.From(currentB).personal==personalB,
            "Shared startup lost or mixed current profiles");
        Check(currentA.mal_id==99 && currentB.mal_id is null && currentA.genres.SequenceEqual(new[]{"Current"}) &&
            currentB.date_added=="later" && publicRow.personal is null && publicRow.mal_id==42,
            "Shared startup used stale MAL/genre/date values or modified shared state");
        Check(!shared.SaveShared(sharedGen,"cfg","lang",DateTimeOffset.UtcNow,new[]{StartupCatalogRow.From(currentA)}),
            "Private projected row accepted in shared file");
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
        var libraryId=Guid.Parse(publicRow.library_ids.Single());
        var visible=new HashSet<Guid>{libraryId};var hidden=new HashSet<Guid>();
        Check(publicRow.MatchesAuthorized("Series","",visible,visible),"Authorized anime root rejected");
        Check(!publicRow.MatchesAuthorized("Series","",hidden,hidden),"Hidden membership accepted");
        Check(!publicRow.MatchesAuthorized("Series","",visible,hidden),"Ambiguous classification accepted");
        Check(!publicRow.MatchesAuthorized("Movie","",visible,visible),"Type mismatch accepted");
        Check(!row.MatchesAuthorized("Series","",visible,visible),"Private row accepted");
        var parentId=Guid.NewGuid();
        var seasonRow=publicRow with {type="Season",parent_series_id=parentId.ToString("N")};
        Check(seasonRow.MatchesAuthorized("Season",parentId.ToString(),visible,visible),"Current season parent rejected");
        Check(!seasonRow.MatchesAuthorized("Season",Guid.NewGuid().ToString(),visible,visible),"Stale season parent accepted");
        var ordinary=publicRow with {anime=false,type="Season"};
        Check(ordinary.MatchesAuthorized("Season","",visible,hidden),"Ordinary season skip marker rejected");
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
        var ticket=changes.ReadyRevision;changes.Add(id);Check(changes.ReadyRevision is null,"Dirty ticket accepted");
        changes.Finish(changes.Take()!,true);Check(changes.ReadyRevision.HasValue&&changes.ReadyRevision!=ticket,"Old ticket accepted after rebuild");
        for(var i=0;i<2049;i++) changes.Add(Guid.NewGuid());
        var overflow=changes.Take()!;
        Check(overflow.Full&&overflow.Ids.Length==0,"Overflow did not bound memory");
        changes.RequestFull();changes.Finish(overflow,true);
        Check(!changes.IsReady&&changes.Take()!.Full,"Structural invalidation lost during publication");
        Console.WriteLine("PASS shared Home: bounded coalescing, concurrent invalidation and retry");
        Console.WriteLine("PASS 266: durable startup snapshots, isolation, change fingerprints, stale-write and reset guards; shared Home disk snapshot");
    }
}
