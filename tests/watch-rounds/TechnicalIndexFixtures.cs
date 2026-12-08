namespace Jellyfin.Plugin.MisioFlix.Services;
internal static class TechnicalIndexFixtures
{
    private static void Check(bool ok, string description) { if (!ok) throw new Exception(description); }
    internal static void Verify(string root)
    {
        var folder = Path.Combine(root, "technical-fixture"); Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "index.json"); var nfo = Path.Combine(folder, "season.nfo");
        File.WriteAllText(nfo, "<season>42</season>");
        var info = new FileInfo(nfo); var id = Guid.NewGuid(); var other = Guid.NewGuid();
        var index = new TechnicalNfoIndex(path); var generation = index.Begin();
        var entry = new TechnicalNfoIndex.Entry(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc, "title", "alt", "2026", new[]{"Fantasy"}, 42);
        index.Remember(generation, id, nfo, entry.Length, entry.ModifiedUtc, entry.CreatedUtc, () => entry);
        index.Flush(generation);
        Check(File.Exists(path), "Durable index was not written");
        Check(!File.ReadAllText(path).Contains(nfo), "Physical file path leaked into index");
        // Switch backing file to discard all in-memory state, then reopen disk.
        _ = new TechnicalNfoIndex(Path.Combine(folder, "other.json")).Begin();
        index = new TechnicalNfoIndex(path); generation = index.Begin();
        Check(index.TryRead(generation, id, nfo, new FileInfo(nfo), out var saved) && saved?.MalId == 42 && saved.Genres.SequenceEqual(entry.Genres), "Index not restored from disk");
        Check(!index.TryRead(generation, other, nfo, new FileInfo(nfo), out _), "Different Jellyfin ID used old mapping");
        File.WriteAllText(nfo, "<season>123456</season>");
        Check(!index.TryRead(generation, id, nfo, new FileInfo(nfo), out _), "Edited NFO reused old mapping");
        File.Delete(nfo);
        Check(!index.TryRead(generation, id, nfo, new FileInfo(nfo), out _), "Deleted NFO reused old mapping");
        index.Clear();
        index.Remember(generation, id, nfo, entry.Length, entry.ModifiedUtc, entry.CreatedUtc, () => entry); index.Flush(generation);
        Check(!File.Exists(path), "Stale generation repopulated cleared index");
        File.WriteAllText(nfo, "<season>42</season>"); File.WriteAllText(path, "invalid JSON"); _ = new TechnicalNfoIndex(Path.Combine(folder,"other.json")).Begin();
        generation = index.Begin(); Check(!index.TryRead(generation, id, nfo, new FileInfo(nfo), out _), "Corrupt index accepted"); index.Clear();
        // Relevance is determined by all plans and existing roots, not just series NFO.
        var series=Guid.NewGuid(); var season=Guid.NewGuid(); var old=Guid.NewGuid(); var unrelated=Guid.NewGuid();
        var wanted=WatchlistMalMappingIndex.SelectRelevantRoots(new[]{(series,"Series","",(int?)null),(season,"Season",series.ToString("N"),(int?)42),
            (unrelated,"Movie","",(int?)9),(Guid.NewGuid(),"Season","invalid",(int?)42)},new HashSet<int>{42},new HashSet<Guid>{old});
        Check(wanted.SetEquals(new[]{series,old}), "Relevant roots lost season plan or reconciliation");
        var row=new CatalogItem { id=id.ToString("N"), type="Movie", title="title", genres=new(){"Fantasy"} };
        var hash=OwnCatalogFingerprintCache.Get("scope-A",row,()=>"hash");
        var known=new Dictionary<string,string>{{row.id,hash}};
        Check(OwnCatalogFingerprintCache.TryVerifyKnown("scope-A",new[]{row},known), "Exact fresh row rejected");
        Check(!OwnCatalogFingerprintCache.TryVerifyKnown("scope-B",new[]{row},known), "Cross-profile hash reused");
        Check(!OwnCatalogFingerprintCache.TryVerifyKnown("scope-A",Array.Empty<CatalogItem>(),known), "Missing authorized row ignored");
        var changed=new CatalogItem { id=row.id, type="Movie", title="new title", genres=new(){"Fantasy"} };
        Check(!OwnCatalogFingerprintCache.TryVerifyKnown("scope-A",new[]{changed},known), "Changed metadata was not detected");
        known[row.id]="wrong";Check(!OwnCatalogFingerprintCache.TryVerifyKnown("scope-A",new[]{row},known), "Wrong hash accepted");
        OwnCatalogFingerprintCache.Clear();
        Console.WriteLine("PASS 265 extended: durable NFO index, generation reset, relevant roots and verified unchanged catalog");
    }
}
