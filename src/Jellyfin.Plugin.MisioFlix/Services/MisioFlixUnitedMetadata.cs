using System.Text.Json;
using System.Text.Json.Nodes;
using MediaBrowser.Controller.Entities;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // These are comparison hashes of the profile's own local archive, not a
    // second MAL database. Keep them only with the bounded RAM source proof.
    private sealed record UnitedMalProof(int Account,Dictionary<int,string> PlanRows,Dictionary<int,string> Rows,long Bytes);
    private UnitedMalProof? BuildUnitedMalProof(string uid,MisioFlixMalArchiveService.ArchivedWatchStatuses? archive)
    {
        if(archive is null||!archive.Complete||archive.MalUserId<=0||archive.MalUserId!=_mal.LinkedMalAccountId(uid)||archive.Entries.Count>UnitedCatalogStore.MaxRows)return null;
        var observations=_history.ReadWatchlistObservations(Guid.Parse(uid),archive.MalUserId,archive.ReadStartedAtUtc);
        var plans=WatchlistInput(archive,observations);
        // ImportWatchlist distinguishes plans, known non-plans and unknown
        // entries (legacy migration). A change within known non-plans cannot
        // change plan membership. Retain dates including legacy provenance.
        static string Kind(string value)=>value=="plan_to_watch"?"plan":value is "watching" or "completed" or "on_hold" or "dropped" or "not_in_list"?"nonplan":"unknown";
        var planRows=plans.Statuses.Keys.Concat(plans.Dates.Keys).Concat(archive.PlanDates.Keys).Distinct().ToDictionary(id=>id,id=>
            UnitedDigest(JsonSerializer.Serialize(new{status=Kind(plans.Statuses.GetValueOrDefault(id)??""),date=plans.Dates.TryGetValue(id,out var date)?(DateTimeOffset?)date:null,
                legacy=archive.PlanDates.TryGetValue(id,out var legacy)?(DateTimeOffset?)legacy:null})));
        var rows=new Dictionary<int,string>();
        foreach(var (id,status) in archive.Entries)
        {
            rows[id]=UnitedDigest(JsonSerializer.Serialize(new{status,score=archive.Scores.TryGetValue(id,out var score)?(int?)score:null,
                rewatch=archive.RewatchCounts.TryGetValue(id,out var rewatch)?(int?)rewatch:null,progress=archive.Progress.GetValueOrDefault(id),
                premiere=archive.PremiereDates.GetValueOrDefault(id),viewed=archive.ViewingDates.TryGetValue(id,out var viewed)?(DateTimeOffset?)viewed:null,
                plan=archive.PlanDates.TryGetValue(id,out var plan)?(DateTimeOffset?)plan:null}));
        }
        if(planRows.Count>UnitedCatalogStore.MaxRows)return null;
        return new(archive.MalUserId,planRows,rows,256+160L*(rows.Count+planRows.Count));
    }

    private string? UnitedMalIndependent(string uid,string expected)
    {
        var observation=CaptureUnitedExternal(uid);
        return observation?.Stamp()==expected?observation?.Stamp(exceptMal:true):null;
    }

    // Resolve only files whose exact tracked stamps changed. A folder surrogate,
    // an unowned/unknown file, moved media or structural event must take the
    // normal complete authorized projection. Never infer ownership by title.
    private HashSet<Guid>? UnitedNfoRoots(UnitedProof previous,UnitedPatchBaseline baseline,Dictionary<string,UnitedFileState> observed,CancellationToken cancel,out HashSet<Guid> nfoItems)
    {
        nfoItems=new();
        var comparer=OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal;
        var changed=observed.Where(x=>previous.Files[x.Key]!=x.Value).Select(x=>x.Key).ToHashSet(comparer);
        if(changed.Count==0)return new();
        if(changed.Count>UnitedSourceClock.MaxMetadataItems)return null;
        var nfos=changed.Where(x=>string.Equals(Path.GetExtension(x),".nfo",StringComparison.OrdinalIgnoreCase)&&!observed[x].Directory&&!previous.Files[x].Directory).ToHashSet(comparer);
        if(nfos.Count==0)return null;
        var covered=new HashSet<string>(comparer);var roots=new HashSet<Guid>();
        foreach(var (key,entry) in baseline.Entries)
        {
            cancel.ThrowIfCancellationRequested();
            if(!Guid.TryParse(key,out var id)||!previous.NativeRows.TryGetValue(id,out var native))continue;
            if(native.Type is not ("Movie" or "Series" or "Season" or "Folder"))continue;
            if(_library.GetItemById(id) is not BaseItem item||string.IsNullOrWhiteSpace(item.Path))continue;
            // No NFO parsing here. Only the affected source filenames and their
            // owning media paths participate in dependency resolution.
            var folder=Directory.Exists(item.Path)?item.Path:Path.GetDirectoryName(item.Path);
            if(string.IsNullOrWhiteSpace(folder)||!nfos.Any(x=>comparer.Equals(Path.GetDirectoryName(x),folder)))continue;
            using var doc=JsonDocument.Parse(entry.Json);var row=doc.RootElement;
            if(native.Type=="Folder"||Text(Get(row,"type"))!=native.Type)return null;
            var owned=NfoCandidates(item.Path,native.Type).Where(nfos.Contains).ToArray();
            if(owned.Length==0)continue;
            if(native.Root==Guid.Empty)return null;
            roots.Add(native.Root);nfoItems.Add(id);covered.UnionWith(owned);
            if(changed.Contains(item.Path)&&observed[item.Path].Directory&&previous.Files[item.Path].Directory&&
                observed[item.Path].Created==previous.Files[item.Path].Created)covered.Add(item.Path);
        }
        return changed.SetEquals(covered)&&roots.Count is >0 and <=UnitedSourceClock.MaxPatchRoots?roots:null;
    }

    // Rebuild NFO-derived fields with the same rules as the full catalogue.
    // Keep native identity, membership, episode counts and other technical data.
    private static void RefreshUnitedNfoFields(CatalogItem row,JsonObject node,LocalNfo? nfo,MisioFlixMalArchiveService.ArchivedWatchStatuses? archive)
    {
        row.title=nfo?.OriginalTitle??"Brak tytułu w NFO";
        row.search_titles=nfo is null?new():new[]{nfo.OriginalTitle,nfo.DisplayTitle}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        row.year=nfo?.Year??"";row.plot=nfo?.Plot??"";row.kind=nfo?.Kind??"";row.genres=nfo?.Genres??new();
        row.mal_id=nfo?.MalId;row.season_number=row.type=="Season"?nfo?.SeasonNumber:null;
        row.air_year=nfo?.AirYear;row.air_season=nfo?.AirSeason??"";
        if(row.air_season.Length==0&&row.mal_id is int mid&&archive?.PremiereDates.TryGetValue(mid,out var premiere)==true)
        {
            var (year,season)=ParseAirDate(premiere);
            if(row.air_year is null||year==row.air_year){row.air_year??=year;row.air_season=season;}
        }
        void Set<T>(string field,T value)=>node[field]=JsonSerializer.SerializeToNode(value);
        Set("title",row.title);Set("search_titles",row.search_titles);Set("year",row.year);Set("plot",row.plot);Set("kind",row.kind);
        Set("genres",row.genres);Set("mal_id",row.mal_id);Set("season_number",row.season_number);Set("air_year",row.air_year);Set("air_season",row.air_season);
        void Card(JsonObject target)
        {
            if(target["anime"]?.GetValue<bool>()!=true)return;
            target["title"]=string.IsNullOrWhiteSpace(nfo?.OriginalTitle)?"Brak tytułu w NFO":nfo.OriginalTitle;
            target["year"]=row.year;target["format"]=row.kind;target["description"]=row.plot;
            target["genres"]=JsonSerializer.SerializeToNode(row.genres);target["malId"]=JsonSerializer.SerializeToNode(row.mal_id);
        }
        if(node["card"] is JsonObject card)Card(card);
        if(node["cardVariants"] is JsonObject variants)foreach(var variant in variants)if(variant.Value is JsonObject variantCard)Card(variantCard);
    }

    private async Task<UnitedWatchlistPatch?> TryUnitedMetadataPatchAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,
        UnitedInputPages input,UnitedProof previous,UnitedPatchBaseline baseline,UnitedSourceClock.Stamp clock,UnitedExternalInputs before,CancellationToken cancel,HashSet<Guid>? metadataItems=null)
    {
        var expected=before.Stamp();
        if(expected is null||before.Clock!=clock||!clock.Active||clock.Profile!=previous.ProfileRevision)return null;
        // Observe tracked files once. Unrelated or structural changes must not
        // be hidden by a selective metadata patch.
        var observed=new Dictionary<string,UnitedFileState>(previous.Files.Comparer);
        foreach(var (path,old) in previous.Files)
        {
            cancel.ThrowIfCancellationRequested();var now=UnitedFile(path);if(now is null)return null;observed[path]=now;
        }
        var roots=UnitedNfoRoots(previous,baseline,observed,cancel,out var nfoItems);
        if(roots is null)return null;
        var nfoChanged=roots.Count>0;
        if(metadataItems is not null)
        {
            // Only a known authorized movie/series/season metadata event may
            // extend the scoped update. Unknown structural events still rebuild.
            if(metadataItems.Any(id=>!previous.NativeRows.TryGetValue(id,out var native)||native.Root==Guid.Empty||native.Type is not ("Movie" or "Series" or "Season")||!baseline.Entries.ContainsKey(id.ToString("N"))))return null;
            foreach(var id in metadataItems)roots.Add(previous.NativeRows[id].Root);
        }
        JsonElement? malHeader=null;var malProof=previous.MalProof;var reconcilePlans=false;
        MisioFlixMalArchiveService.ArchivedWatchStatuses? archive=null;
        var archiveChanged=metadataItems is null?expected!=previous.External:before.Stamp(exceptSharedMetadata:true)!=previous.NfoIndependent;
        if(archiveChanged)
        {
            // Exclude ONLY the archive file from the external proof, not the
            // linked account, native event clock, history, permissions or config.
            if(malProof is null||(metadataItems is null
                ?previous.MalIndependent is null||before.Stamp(exceptMal:true)!=previous.MalIndependent
                :previous.NfoMalIndependent is null||before.Stamp(exceptMal:true,exceptSharedMetadata:true)!=previous.NfoMalIndependent))return null;
            archive=_malArchive.ReadWatchStatuses(uid);var current=BuildUnitedMalProof(uid,archive);
            if(current is null||current.Account!=malProof.Account)return null;
            var changed=UnitedMalDependencies.Changed(malProof.Rows,current.Rows);
            var changedPlans=UnitedMalDependencies.Changed(malProof.PlanRows,current.PlanRows);
            reconcilePlans=changedPlans.Count>0;
            changed.UnionWith(changedPlans);
            // One MAL ID can be used by several authorized Jellyfin roots and
            // seasons. Update every actual alias, never assume S01 == root.
            if(previous.MalIds is null)return null;
            if(changed.Count>0)foreach(var (id,mid) in previous.MalIds)
            {
                cancel.ThrowIfCancellationRequested();
                if(!changed.Contains(mid))continue;
                if(!previous.NativeRows.TryGetValue(id,out var native)||native.Root==Guid.Empty||native.Type is not ("Movie" or "Series" or "Season"))return null;
                roots.Add(native.Root);if(roots.Count>UnitedSourceClock.MaxPatchRoots)return null;
            }
            // StartupMal uses the same durable archive snapshot and does not
            // contact MAL. The wire header remains compatible with United v1.
            var capture=new UnitedCapture{Caller=caller,Authenticated=(origin,auth,uid),Profile=scope.Profile,Input=input};
            capture.UseArchive(archive);
            malHeader=JsonSerializer.SerializeToElement(StartupMal(uid,united:capture));
            if(Get(malHeader.Value,"complete").ValueKind!=JsonValueKind.True)return null;
            var bytes=previous.EstimatedBytes-malProof.Bytes+current.Bytes;
            if(bytes>8L*1024*1024)return null;
            malProof=current;previous=previous with {EstimatedBytes=bytes};
        }
        else if(!nfoChanged&&metadataItems is null)return null;
        // Refresh native metadata of each changed NFO owner, also when the
        // filesystem edit happened before Jellyfin delivered its event.
        if(nfoItems.Count>0){metadataItems=metadataItems is null?nfoItems:new HashSet<Guid>(metadataItems.Concat(nfoItems));if(metadataItems.Count>UnitedSourceClock.MaxMetadataItems)return null;}
        if(roots.Count>UnitedSourceClock.MaxPatchRoots||UnitedSourceClock.Current(scope.Profile)!=clock||UnitedExternalStamp(uid)!=expected)return null;
        // We have established that all changed sources are either explicitly
        // owned NFO files or the same account's verified MAL archive. Rebase
        // the proof on these observed values, never on a new permission scope.
        var rebased=previous with {External=expected,Files=observed,MalProof=malProof,
            MalIndependent=malProof is null?null:before.Stamp(exceptMal:true),FamilyIndependent=before.Stamp(exceptFamily:true),
            ManualIndependent=before.Stamp(true),NativeIndependent=before.Stamp(exceptNativeRatings:true),LanguageIndependent=before.Stamp(exceptLanguage:true)};
        if(roots.Count==0)
        {
            if(!malHeader.HasValue||!await VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,rebased,expected,cancel).ConfigureAwait(false))return null;
            return new(scope,new Dictionary<Guid,DateTimeOffset?>(),rebased,MalHeader:malHeader);
        }
        return await TryUnitedFamilyPatchAsync(caller,origin,auth,uid,scope,input,rebased,baseline,clock,roots,cancel,refreshMetadata:true,malHeader:malHeader,reconcileMalPlans:reconcilePlans,sharedMalArchive:archive,metadataItems:metadataItems).ConfigureAwait(false);
    }
}
