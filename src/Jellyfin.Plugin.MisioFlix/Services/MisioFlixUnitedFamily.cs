using System.Text.Json;
using System.Text.Json.Nodes;
using MediaBrowser.Controller.Entities;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    private async Task<bool> ReadUnitedMetadataItemsAsync(Uri origin,string auth,string uid,HashSet<Guid> ids,UnitedFamilyInputs family,CancellationToken cancel)
    {
        foreach(var batch in ids.Chunk(64))
        {
            var path=$"Items?UserId={Uri.EscapeDataString(uid)}&Ids={Uri.EscapeDataString(string.Join(',',batch.Select(id=>id.ToString("N"))))}&Recursive=true&IncludeItemTypes=Movie,Series,Season&CollapseBoxSetItems=false&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount,ParentId&EnableUserData=true&EnableTotalRecordCount=false&Limit={batch.Length}";
            using var page=await GetJsonAsync(origin,path,auth,cancel).ConfigureAwait(false);
            var items=Get(page.RootElement,"Items");if(items.ValueKind!=JsonValueKind.Array)return false;
            var remaining=batch.ToHashSet();
            foreach(var item in items.EnumerateArray())
            {
                if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!remaining.Remove(id)||!family.NativeRows.TryGetValue(id,out var expected)||NativeProof(item,id)!=expected)return false;
                family.Selected[id]=item.Clone();
            }
            if(remaining.Count!=0)return false;
        }
        return true;
    }
    // Playback/history changes are not a technical catalogue change. Use the same
    // projection helpers as a full build, but only for the affected root families.
    // The journal only selects private freshness work. Live access remains
    // independent; full checks continue to audit missed/unknown source changes.
    private async Task<UnitedWatchlistPatch?> TryUnitedFamilyPatchAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,
        UnitedInputPages input,UnitedProof previous,UnitedPatchBaseline baseline,UnitedSourceClock.Stamp clock,HashSet<Guid> roots,CancellationToken cancel,bool refreshMetadata=false,JsonElement? malHeader=null,bool reconcileMalPlans=false,MisioFlixMalArchiveService.ArchivedWatchStatuses? sharedMalArchive=null,HashSet<Guid>? metadataItems=null)
    {
        var observation=CaptureUnitedExternal(uid);var expected=observation?.Stamp();
        if(expected is null||previous.FamilyIndependent is null||observation!.Stamp(exceptFamily:true)!=previous.FamilyIndependent)
        {
            MarkUnitedExternalDifference(input,previous.DiagnosticInputs,observation);input.Mark("unitedFamilyExternalChanged");return null;
        }
        if(observation.Clock!=clock){input.Mark("unitedFamilyGenerationRace");return null;}
        if(!UnitedTrackedFilesMatch(previous,input)){input.Mark("unitedFamilyExternalChanged");return null;}
        // The global resume ordering can change after one episode completes.
        // Compare per-root content, not the order of unrelated entries. Only
        // roots whose own resume membership/position changed are dependencies.
        var header=JsonNode.Parse(baseline.HeaderJson)!.AsObject();
        var oldResume=header["resume"]?.Deserialize<ResumeResponse>();
        if(oldResume is null)return null;
        bool ResumeAllowed(ResumeItem x)=>Guid.TryParse(x.catalog_id,out var id)&&previous.NativeRows.TryGetValue(id,out var native)&&(native.Type is "Movie" or "Series")&&baseline.Entries.ContainsKey(id.ToString("N"));
        var resume=await ReadResumeAsync(origin,auth,uid,cancel).ConfigureAwait(false);
        var visibleResume=new ResumeResponse(resume.items.Where(ResumeAllowed).ToList(),resume.hidden.Where(ResumeAllowed).ToList());
        static IEnumerable<(Guid Root,string Value)> ResumeInputs(ResumeResponse value)=>
            value.items.Select(x=>(Item:x,Hidden:false)).Concat(value.hidden.Select(x=>(Item:x,Hidden:true)))
                .Where(x=>Guid.TryParse(x.Item.catalog_id,out _)).Select(x=>(Guid.Parse(x.Item.catalog_id),JsonSerializer.Serialize(new{x.Hidden,x.Item})));
        roots=new HashSet<Guid>(roots);
        roots.UnionWith(UnitedResumeDependencies.Changed(ResumeInputs(oldResume),ResumeInputs(visibleResume)));
        if(roots.Count>UnitedSourceClock.MaxPatchRoots||UnitedSourceClock.Current(scope.Profile)!=clock||UnitedExternalStamp(uid)!=expected){input.Mark("unitedFamilyRootsOrClock");return null;}
        var affected=previous.NativeRows.Where(x=>roots.Contains(x.Value.Root)).Select(x=>x.Key).ToHashSet();
        if(affected.Count is 0 or >UnitedSourceClock.MaxPatchRows||!roots.IsSubsetOf(affected)){input.Mark("unitedFamilyRowScope");return null;}
        Dictionary<Guid,(CatalogItem Row,JsonObject Node)>? BuildSource(HashSet<Guid> ids)
        {
            var result=new Dictionary<Guid,(CatalogItem Row,JsonObject Node)>();
            foreach(var id in ids)
            {
                cancel.ThrowIfCancellationRequested();
                // A folder surrogate, missing/hidden item, or non-media scope is not
                // eligible. It must take the complete authenticated projection path.
                if(!baseline.Entries.TryGetValue(id.ToString("N"),out var entry))return null;
                var node=JsonNode.Parse(entry.Json)!.AsObject();
                var row=node.Deserialize<CatalogItem>();
                if(row is null||row.type is not ("Movie" or "Series" or "Season")||row.type!=previous.NativeRows[id].Type||
                    row.type=="Season"&&(!Guid.TryParse(row.parent_series_id,out var parent)||!roots.Contains(parent)||parent!=previous.NativeRows[id].Root))return null;
                if(roots.Contains(id)&&row.type=="Season")return null;
                result.Add(id,(row,node));
            }
            return result;
        }
        var source=BuildSource(affected);if(source is null)return null;
        var family=new UnitedFamilyInputs(roots,previous){Resume=resume,MetadataItems=metadataItems};
        input.Work("unitedFamilyAffectedRoots",roots.Count);input.Work("unitedFamilyAffectedRows",affected.Count);
        // Only the ordinary private-family path can reuse untouched freshness
        // pages. Metadata/MAL/plan reconciliation retain the complete audit.
        var scoped=false;var attemptedScopedSources=false;
        (string Hash,bool Unrestricted,bool Administrator)? scopedPolicy=null;
        var age=DateTimeOffset.UtcNow-(previous.FullAuditAt??previous.Created);
        if(!refreshMetadata&&!malHeader.HasValue&&!reconcileMalPlans&&metadataItems is null&&clock.Shared==previous.SharedRevision&&
            previous.DiagnosticInputs?.Stamp()==previous.External&&previous.EstimatedBytes<=8L*1024*1024&&
            age>=TimeSpan.Zero&&age<=TimeSpan.FromHours(3)&&
            UnitedSourceClock.ChangedRoots(scope.Profile,previous.ProfileRevision,clock) is { } journalRoots&&journalRoots.IsSubsetOf(roots))
        {
            var indexed=previous.Pages.Where(x=>x.Value.StructureHash is not null).ToDictionary(x=>x.Key,x=>x.Value.NativeIds,StringComparer.Ordinal);
            var plan=UnitedFamilyPagePlan.Select(indexed,previous.NativeRows.Keys.ToHashSet(),affected);
            if(plan is not null&&plan.Count<previous.Pages.Count)
            {
                // Do NOT infer access from the journal. Reuse the complete live
                // startup access verifier, with no legacy policy evidence: only
                // an unrestricted administrator is eligible. A restricted user
                // or any failed check takes the original verified source path.
                scopedPolicy=await UnitedStartupPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false);
                if(scopedPolicy.HasValue&&scopedPolicy.Value.Unrestricted&&scopedPolicy.Value.Administrator)
                {
                    var at=System.Diagnostics.Stopwatch.GetTimestamp();
                    input.Work("unitedFamilyAccessCandidateRows",baseline.Entries.Count);
                    var allowed=await VerifyUnitedStartupAccessAsync(caller,origin,auth,uid,scope,baseline,null,cancel,
                        (name,ms)=>input.Observe?.Invoke("unitedFamilyAccess"+name["unitedStartup".Length..],ms)).ConfigureAwait(false);
                    input.Time("unitedFamilyScopedAccess",at);
                    if(allowed&&UnitedSourceClock.Current(scope.Profile)==clock&&UnitedExternalStamp(uid)==expected)
                    {
                        var pages=previous.Pages.Where(x=>plan.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value,StringComparer.Ordinal);
                        var pageIds=pages.Values.SelectMany(x=>x.NativeIds!).ToHashSet();
                        input.Work("unitedFamilyScopedPages",pages.Count);input.Work("unitedFamilySkippedPages",previous.Pages.Count-pages.Count);
                        attemptedScopedSources=true;
                        scoped=await VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,expected,cancel,family:family,scopedPages:pages,scopedPageIds:pageIds).ConfigureAwait(false);
                    }
                }
                if(!scoped)input.Mark("unitedFamilyScopedFallback");
            }
            else input.Mark("unitedFamilyScopedIndexUnavailable");
        }
        else input.Mark("unitedFamilyScopedIneligible");
        // The scoped verifier may find private changes not represented by the
        // journal. Only this cause enables bounded recovery, after the live
        // unrestricted-admin access check has already succeeded. All other
        // rejections preserve the original fallback behavior.
        var recovering=!scoped&&attemptedScopedSources&&family.UnexpectedRoots.Count>0;
        var recoveryPrepared=false;
        try
        {
        if(!scoped)
        {
            if(attemptedScopedSources){input.Clear();family=new UnitedFamilyInputs(roots,previous){Resume=resume,MetadataItems=metadataItems,Recovering=recovering};}
            if(recovering)input.Mark("unitedFamilyRecoveryAttempt");
            if(!await VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,expected,cancel,family:family).ConfigureAwait(false))
            {input.Mark("unitedFamilySourcesRejected");return null;}
            if(recovering)
            {
                affected=previous.NativeRows.Where(x=>roots.Contains(x.Value.Root)).Select(x=>x.Key).ToHashSet();
                source=BuildSource(affected);
                if(source is null||!affected.SetEquals(family.Selected.Keys)||family.Resume is null)
                {input.Clear();return null;}
                input.Mark("unitedFamilyRecoveryVerified");
            }
        }
        else input.Mark("unitedFamilyScopedVerified");
        if(!affected.SetEquals(family.Selected.Keys)||family.Resume is null){input.Mark("unitedFamilySelectionRejected");return null;}
        if(metadataItems is not null&&!await ReadUnitedMetadataItemsAsync(origin,auth,uid,metadataItems,family,cancel).ConfigureAwait(false))return null;
        // A family event often means just one native rating. The verified
        // rating-independent page hashes and external stamp prove that none
        // of the other user data, history, MAL inputs or resume entries changed.
        // Use the narrow field patch instead of recalculating every season.
        var ratingIndependent=UnitedExternalStamp(uid,exceptNativeRatings:true);
        if(!refreshMetadata&&!malHeader.HasValue&&previous.NativeIndependent is not null&&ratingIndependent==previous.NativeIndependent&&clock.Native!=previous.NativeRevision&&
            ResumeDigest(resume)==previous.Resume&&previous.Pages.All(x=>family.Pages.TryGetValue(x.Key,out var page)&&page.RatingIndependentHash==x.Value.RatingIndependentHash))
        {
            var ratingRows=new Dictionary<Guid,JsonElement>();
            foreach(var (id,pair) in source)
            {
                var json=family.Selected[id];var score=PersonalRating(json);var known=Get(json,"UserData").ValueKind==JsonValueKind.Object;
                if(pair.Row.rating==score&&pair.Row.rating_known==known)continue;
                if(UnitedCatalogStore.NativeRatingRow(baseline.Entries[id.ToString("N")],score,known) is not { } changed)return null;
                ratingRows[id]=changed;
            }
            var ratingBytes=previous.EstimatedBytes+128L*(family.Ratings.Count-previous.NativeRatings.Count);
            var manual=UnitedExternalStamp(uid,true);var ratingLanguageIndependent=UnitedExternalStamp(uid,exceptLanguage:true);
            if(ratingBytes>8L*1024*1024||UnitedSourceClock.Current(scope.Profile)!=clock||UnitedExternalStamp(uid)!=expected||UnitedExternalStamp(uid,exceptNativeRatings:true)!=ratingIndependent||previous.Files.Any(x=>UnitedFile(x.Key)!=x.Value)){input.Clear();return null;}
            if((scoped||recovering)&&await UnitedStartupPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false)!=scopedPolicy){input.Clear();return null;}
            if((scoped||recovering)&&(UnitedSourceClock.Current(scope.Profile)!=clock||UnitedExternalStamp(uid)!=expected||caller.Headers.Authorization.ToString()!=auth)){input.Clear();return null;}
            input.Work("unitedFamilyProjectedRows",ratingRows.Count);
            var ratingProof=previous with {External=expected,Pages=family.Pages,NativeRows=family.NativeRows,NativeRatings=family.Ratings,NativeRevision=clock.Native,
                ProfileRevision=clock.Profile,ManualIndependent=manual,NativeIndependent=ratingIndependent,LanguageIndependent=ratingLanguageIndependent,MalIndependent=previous.MalProof is null?null:UnitedMalIndependent(uid,expected),EstimatedBytes=ratingBytes,FullAuditAt=scoped?previous.FullAuditAt:DateTimeOffset.UtcNow};
            var ratingPatch=new UnitedWatchlistPatch(scope,new Dictionary<Guid,DateTimeOffset?>(),ratingProof,PersonalRows:ratingRows);
            if(recovering){recoveryPrepared=true;input.Mark("unitedFamilyRecoveryPrepared");}
            return ratingPatch;
        }
        var plans=_history.ReadWatchlist(scope.Profile);
        using var trace=new UnitedSourceTrace();
        foreach(var (id,ids) in family.PhysicalMemberships)trace.PhysicalMemberships[id]=ids;
        var capture=new UnitedCapture {Caller=caller,Authenticated=(origin,auth,uid),Profile=scope.Profile,Input=input};
        if(malHeader.HasValue)capture.UseArchive(sharedMalArchive);
        foreach(var (id,json) in family.Selected)capture.AddNative(id,json);
        var historyRoots=new Dictionary<Guid,MisioFlixWatchHistoryService.RootHistory>();
        foreach(var root in roots)
        {
            if(_library.GetItemById(root) is not BaseItem item)return null;
            if(_history.ReadRootHistory(scope.Profile,item) is { } history&&history.LastPlayed.HasValue)historyRoots[root]=history;
        }
        // The metadata path reads NFO only for the verified affected families.
        if(refreshMetadata)
        {
            var archive=capture.Archive(_malArchive,uid);
            foreach(var (id,pair) in source)
            {
                if(!pair.Row.anime)continue;
                if(_library.GetItemById(id) is not BaseItem item)return null;
                var nfo=ReadNfo(item.Path,pair.Row.type);
                if(nfo?.MalId!=pair.Row.mal_id)
                {
                    // A new NFO identity can affect only its own family's MAL plans.
                    // Apply the canonical plan reconciliation for this bounded scope.
                    if(_mal.LinkedMalAccountId(uid)>0&&archive?.Complete!=true)return null;
                    reconcileMalPlans|=archive is not null;
                }
                RefreshUnitedNfoFields(pair.Row,pair.Node,nfo,archive);
            }
        }
        if(reconcileMalPlans)
        {
            var archive=capture.Archive(_malArchive,uid);var linked=_mal.LinkedMalAccountId(uid);
            if(archive is null||!archive.Complete||linked>0&&archive.MalUserId!=linked)return null;
            var observations=_history.ReadWatchlistObservations(scope.Profile,archive.MalUserId,archive.ReadStartedAtUtc);
            var planInput=WatchlistInput(archive,observations);
            var plannedIds=planInput.Statuses.Where(x=>x.Value=="plan_to_watch").Select(x=>x.Key).ToHashSet();
            var mapped=new Dictionary<Guid,HashSet<int>>();
            var animeRoots=source.Where(x=>x.Value.Row.anime&&(x.Value.Row.type is "Movie" or "Series")).Select(x=>x.Key).ToHashSet();
            foreach(var (id,pair) in source)
            {
                var root=previous.NativeRows[id].Root;
                if(!pair.Row.anime||pair.Row.mal_id is not int mid||!animeRoots.Contains(root))continue;
                if(!mapped.TryGetValue(root,out var ids))mapped[root]=ids=new();ids.Add(mid);
            }
            var import=BuildMalPlanImport(mapped,archive,planInput.Statuses,planInput.Dates,plannedIds);
            // Everything except this single known watchlist transaction must remain
            // unchanged, including the MAL archive and the user's access clock.
            var beforeImport=CaptureUnitedExternal(uid);var guard=beforeImport?.Stamp(exceptImportedPlans:true);
            if(guard is null||beforeImport!.Stamp()!=expected||beforeImport.Clock!=clock||!trace.SourcesMatch(previous)||
                previous.Files.Any(x=>UnitedFile(x.Key)!=x.Value))return null;
            if(!_history.TryImportUnitedWatchlist(scope.Profile,import.Candidates,archive.MalUserId,import.Reconciled,import.LegacyNonPlan,import.LegacyPlanDates,roots,clock,out var afterClock))return null;
            var afterImport=CaptureUnitedExternal(uid);var afterStamp=afterImport?.Stamp();
            if(afterStamp is null||afterImport!.Clock!=afterClock||afterImport.Stamp(exceptImportedPlans:true)!=guard||_mal.LinkedMalAccountId(uid)!=linked)return null;
            WatchlistImports.TryRemove(scope.Profile,out _);
            clock=afterClock;expected=afterStamp;plans=_history.ReadWatchlist(scope.Profile);
            previous=previous with {External=expected,ProfileRevision=clock.Profile,FamilyIndependent=afterImport.Stamp(exceptFamily:true),
                ManualIndependent=afterImport.Stamp(true),NativeIndependent=afterImport.Stamp(exceptNativeRatings:true),LanguageIndependent=afterImport.Stamp(exceptLanguage:true),
                MalIndependent=previous.MalProof is null?null:afterImport.Stamp(exceptMal:true)};
        }
        if(plans.Count>UnitedCatalogStore.MaxRows||plans.Any(x=>!roots.Contains(x.Key)&&(!previous.Watchlist.TryGetValue(x.Key,out var old)||old!=x.Value))||
            previous.Watchlist.Keys.Any(id=>!roots.Contains(id)&&!plans.ContainsKey(id)))return null;
        // Refresh the native inputs of the retained rows, not their unrelated metadata.
        foreach(var (id,pair) in source)
        {
            var (row,node)=pair;var json=family.Selected[id];var user=Get(json,"UserData");
            row.rating=PersonalRating(json);row.rating_known=user.ValueKind==JsonValueKind.Object;
            row.favorite=Get(user,"IsFavorite").ValueKind is JsonValueKind.True or JsonValueKind.False?Get(user,"IsFavorite").GetBoolean():null;
            row.last_played=Text(Get(user,"LastPlayedDate"));row.remaining=NonnegativeInt(Get(user,"UnplayedItemCount"));
            row.progress_percent=Progress(json);row.watch_status=WatchStatus(json);row.completed_count=null;row.cycle=null;
            void Set<T>(string field,T value)=>node[field]=JsonSerializer.SerializeToNode(value);
            Set("rating",row.rating);Set("rating_known",row.rating_known);Set("favorite",row.favorite);Set("last_played",row.last_played);
            Set("remaining",row.remaining);Set("progress_percent",row.progress_percent);Set("watch_status",row.watch_status);
            if(metadataItems?.Contains(id)==true)
            {
                // Use the full, freshly authorized native row only for event IDs.
                row.has_image=HasPrimaryImage(json);row.date_added=Text(Get(json,"DateCreated"));
                row.community_rating=PositiveRating(Get(json,"CommunityRating"));row.duration_minutes=Number(Get(json,"RunTimeTicks"))>0?Number(Get(json,"RunTimeTicks"))/TimeSpan.TicksPerMinute:null;
                Set("has_image",row.has_image);Set("date_added",row.date_added);Set("community_rating",row.community_rating);Set("duration_minutes",row.duration_minutes);
                void NativeCard(JsonObject target)
                {
                    target["hasPrimary"]=row.has_image;target["serverId"]=Text(Get(json,"ServerId"));
                    if(target["anime"]?.GetValue<bool>()!=true){target["title"]=Text(Get(json,"Name"));target["year"]=Text(Get(json,"ProductionYear"));target["description"]=Text(Get(json,"Overview"));target["genres"]=JsonSerializer.SerializeToNode(Strings(Get(json,"Genres")));}
                }
                if(!row.anime){row.title=Text(Get(json,"Name"));row.year=Text(Get(json,"ProductionYear"));row.plot=Text(Get(json,"Overview"));row.genres=Strings(Get(json,"Genres"));Set("title",row.title);Set("year",row.year);Set("plot",row.plot);Set("genres",row.genres);}
                if(node["card"] is JsonObject c)NativeCard(c);
                if(node["cardVariants"] is JsonObject vs)foreach(var v in vs)if(v.Value is JsonObject vc)NativeCard(vc);
            }
            void ApplyCard(JsonObject target){target["userRating"]=JsonSerializer.SerializeToNode(row.rating);target["positionTicks"]=Math.Max(0L,(long)Number(Get(user,"PlaybackPositionTicks")));target["watchStatus"]=row.watch_status;}
            if(node["card"] is JsonObject rootCard)ApplyCard(rootCard);
            if(node["cardVariants"] is JsonObject variants)foreach(var variant in variants)if(variant.Value is JsonObject v)ApplyCard(v);
            if(plans.TryGetValue(id,out var plannedAt))Set("plannedAt",plannedAt);else node.Remove("plannedAt");
            if(historyRoots.TryGetValue(id,out var h)&&h.LastPlayed is DateTimeOffset played)
                Set("history",new HistoryIndexRow(row.id,row.type,h.Summary.State,h.Summary.Count,h.Summary.Round,h.Summary.MalPending,h.Summary.MalStatus,played,row.library_ids.ToArray(),Text(Get(json,"Name")),row.anime));
            else node.Remove("history");
        }
        // Same fact/round/frame projection as the full catalogue, only the family.
        var catalog=new CatalogResponse(source.Values.Select(x=>x.Row.CopyForFacts()).ToList(),new GenreSets(Array.Empty<string>(),Array.Empty<string>()),_languageIndex.Revision);
        var factResponse=JsonSerializer.SerializeToElement(await ReadCarouselFactsAsync(caller,cancel,catalog,capture,plans,historyRoots).ConfigureAwait(false));
        var facts=Get(factResponse,"items").EnumerateArray().ToDictionary(x=>Text(Get(x,"id")),x=>x,StringComparer.Ordinal);
        var watch=await ReadRecommendationWatchStatusesAsync(caller,cancel,united:capture,sharedResume:resume).ConfigureAwait(false);
        var local=(await ReadLocalWatchStatusesAsync(caller,"",cancel,includeNative:true,summaryOnly:true,united:capture).ConfigureAwait(false)).ToDictionary(x=>x.id,StringComparer.Ordinal);
        foreach(var entry in resume.items.Concat(resume.hidden).Where(x=>!x.next_up&&x.position_ticks>0))
        {
            if(local.TryGetValue(entry.catalog_id,out var rootState)&&rootState.round==0)local[entry.catalog_id]=rootState with {watchStatus="started"};
            if(entry.season.HasValue)foreach(var season in source.Values.Select(x=>x.Row).Where(x=>x.type=="Season"&&x.parent_series_id==entry.catalog_id&&x.season_number==entry.season))
                if(local.TryGetValue(season.id,out var seasonState)&&seasonState.round==0)local[season.id]=seasonState with {watchStatus="started"};
        }
        var changes=new Dictionary<Guid,JsonElement>();
        foreach(var (id,pair) in source)
        {
            var (row,node)=pair;
            if(!facts.TryGetValue(row.id,out var fact)||!local.TryGetValue(row.id,out var state))return null;
            node["facts"]=JsonSerializer.SerializeToNode(fact);node["localWatch"]=JsonSerializer.SerializeToNode(state);
            if(watch.TryGetValue(row.id,out var frame))node["watch"]=JsonSerializer.SerializeToNode(frame);else node.Remove("watch");
            changes[id]=JsonSerializer.SerializeToElement(node);
        }
        // The MAL archive/account itself must be unchanged. Reconcile only the
        // affected families against that archive, including the unknown count.
        var unknowns=new Dictionary<Guid,int>(previous.PendingUnknowns);
        JsonElement? pendingJson=null;
        if(header["pendingMal"] is not null)
        {
            var wire=new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var oldPending=header["pendingMal"]?.Deserialize<PendingMalReport>(wire);
            if(oldPending is null||unknowns.Values.Sum()!=oldPending.unknown)return null;
            var pending=await ReadPendingMalAsync(caller,false,cancel,capture,roots).ConfigureAwait(false);
            if(pending.connected!=oldPending.connected)return null;
            foreach(var root in roots)unknowns.Remove(root);
            foreach(var (root,count) in capture.PendingUnknowns)unknowns[root]=count;
            bool PendingOutside(PendingMalRow x)=>!previous.NativeRows.TryGetValue(x.scopeId,out var row)||!roots.Contains(row.Root);
            var items=oldPending.items.Where(PendingOutside).Concat(pending.items.Where(r=>baseline.Entries.ContainsKey(r.id.ToString("N"))&&baseline.Entries.ContainsKey(r.scopeId.ToString("N"))))
                .OrderBy(x=>x.title,StringComparer.CurrentCultureIgnoreCase).ThenBy(x=>x.scopeId).ToArray();
            pendingJson=JsonSerializer.SerializeToElement(new PendingMalReport(items,items.Length,unknowns.Values.Sum(),pending.connected),wire);
        }
        var languageIndependent=UnitedExternalStamp(uid,exceptLanguage:true);var manualIndependent=UnitedExternalStamp(uid,true);var nativeIndependent=UnitedExternalStamp(uid,exceptNativeRatings:true);
        var bytes=previous.EstimatedBytes+128L*(plans.Count-previous.Watchlist.Count)+96L*(unknowns.Count-previous.PendingUnknowns.Count)+128L*(family.Ratings.Count-previous.NativeRatings.Count);
        var malIds=previous.MalIds;
        if(refreshMetadata&&malIds is not null)
        {
            malIds=new Dictionary<Guid,int>(malIds);
            foreach(var (id,pair) in source){malIds.Remove(id);if(pair.Row.anime&&pair.Row.mal_id is >0)malIds[id]=pair.Row.mal_id.Value;}
            bytes+=96L*(malIds.Count-previous.MalIds!.Count);
        }
        // Do not advance the technical proof's original age. Verify the source
        // generation again after all scoped helpers have completed.
        if(bytes>8L*1024*1024||UnitedSourceClock.Current(scope.Profile)!=clock||UnitedExternalStamp(uid)!=expected||
            UnitedExternalStamp(uid,exceptFamily:true)!=previous.FamilyIndependent||!trace.SourcesMatch(previous)||previous.Files.Any(x=>UnitedFile(x.Key)!=x.Value)){input.Clear();return null;}
        if((scoped||recovering)&&await UnitedStartupPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false)!=scopedPolicy){input.Clear();return null;}
        if((scoped||recovering)&&(UnitedSourceClock.Current(scope.Profile)!=clock||UnitedExternalStamp(uid)!=expected||caller.Headers.Authorization.ToString()!=auth)){input.Clear();return null;}
        input.Work("unitedFamilyProjectedRows",changes.Count);
        var proof=previous with {External=expected,Pages=family.Pages,NativeRows=family.NativeRows,NativeRatings=family.Ratings,NativeRevision=clock.Native,
            ProfileRevision=clock.Profile,ManualIndependent=manualIndependent,ManualWatchlist=clock.ManualWatchlist,NativeIndependent=nativeIndependent,Watchlist=plans,
            Resume=ResumeDigest(resume),PendingUnknowns=unknowns,LanguageIndependent=languageIndependent,MalIndependent=previous.MalProof is null?null:UnitedMalIndependent(uid,expected),MalIds=malIds,EstimatedBytes=bytes,FullAuditAt=scoped?previous.FullAuditAt:DateTimeOffset.UtcNow};
        var preparedPatch=new UnitedWatchlistPatch(scope,new Dictionary<Guid,DateTimeOffset?>(),proof,PersonalRows:changes,Resume:JsonSerializer.SerializeToElement(visibleResume),PendingMal:pendingJson,MalHeader:malHeader,RefreshMetadata:refreshMetadata);
        if(recovering){recoveryPrepared=true;input.Mark("unitedFamilyRecoveryPrepared");}
        return preparedPatch;
        }
        finally
        {
            // A successful source audit alone is not a prepared patch. Record
            // later projection/policy/generation failures too; the store marks
            // actual patch application separately.
            if(recovering&&!recoveryPrepared)input.Mark("unitedFamilyRecoveryRejected");
        }
    }
}
