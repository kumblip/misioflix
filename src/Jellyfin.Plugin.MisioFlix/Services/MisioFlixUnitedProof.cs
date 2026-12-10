using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Comparison inputs, never an authorization lease. Retained only in the
    // bounded RAM manifest cache, not on disk or the wire.
    private static string UnitedDigest(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal sealed class UnitedInputPages
    {
        private readonly Dictionary<string,string> pages=new(StringComparer.Ordinal);
        internal UnitedSharedInput? Shared;
        private long bytes;
        internal ResumeResponse? Resume;
        internal List<HomeLibrary>? Views;
        private string? stamp;
        internal void Bind(string value,List<HomeLibrary> views){stamp=value;Views=views;}
        internal void Prepare(string? value){if(stamp is null||value!=stamp)Clear();}
        internal List<HomeLibrary>? TakeViews(){var views=Views;Views=null;return views;}
        internal void Remember(string path,string raw)
        {
            var cost=2L*(path.Length+raw.Length)+128;
            if(bytes+cost>32L*1024*1024||pages.ContainsKey(path))return;
            pages.Add(path,raw);bytes+=cost;
        }
        internal JsonDocument? Take(string path)
        {
            if(!pages.Remove(path,out var raw))return null;
            bytes-=2L*(path.Length+raw.Length)+128;return JsonDocument.Parse(raw);
        }
        internal void Clear(){pages.Clear();bytes=0;Resume=null;Views=null;stamp=null;}
    }
    private sealed record UnitedFileState(bool Exists,bool Directory,long Length,long Modified,long Created);
    private static UnitedFileState? UnitedFile(string path)
    {
        try
        {
            var attributes=File.GetAttributes(path);
            if((attributes&FileAttributes.Directory)!=0){var d=new DirectoryInfo(path);return new(true,true,0,d.LastWriteTimeUtc.Ticks,d.CreationTimeUtc.Ticks);}
            var f=new FileInfo(path);return new(true,false,f.Length,f.LastWriteTimeUtc.Ticks,f.CreationTimeUtc.Ticks);
        }
        catch(FileNotFoundException){return new(false,false,0,0,0);}
        catch(DirectoryNotFoundException){return new(false,false,0,0,0);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return null;}
    }
    private sealed record UnitedProof(DateTimeOffset Created,string External,string Views,string Resume,
        Dictionary<string,UnitedPageProof> Pages,Dictionary<Guid,string> Memberships,Dictionary<string,UnitedFileState> Files,
        string? ManualIndependent,long ManualWatchlist,Dictionary<Guid,DateTimeOffset> Watchlist,
        string? NativeIndependent,long NativeRevision,Dictionary<Guid,double?> NativeRatings,
        string? FamilyIndependent,long ProfileRevision,Dictionary<Guid,UnitedNativeProof> NativeRows,Dictionary<Guid,int> PendingUnknowns,string? LanguageIndependent,string LanguageRevision,Dictionary<string,LanguageFlagInfo> LanguageFlags,long EstimatedBytes):IUnitedCatalogProof
    {
        internal string? MalIndependent {get;init;}
        internal string? NfoIndependent {get;init;}
        internal string? NfoMalIndependent {get;init;}
        internal long SharedRevision {get;init;}
        internal UnitedMalProof? MalProof {get;init;}
        internal Dictionary<Guid,int>? MalIds {get;init;}
    }
    private sealed class UnitedSourceTrace:IDisposable
    {
        private static readonly AsyncLocal<UnitedSourceTrace?> Slot=new();
        internal static UnitedSourceTrace? Current=>Slot.Value;
        private readonly UnitedSourceTrace? previous;
        private bool valid=true;
        private long bytes;
        private readonly Dictionary<string,UnitedPageProof> pages=new(StringComparer.Ordinal);
        private readonly Dictionary<Guid,double?> nativeRatings=new();
        private readonly Dictionary<Guid,UnitedNativeProof> nativeRows=new();
        private readonly Dictionary<Guid,string> memberships=new();
        private readonly Dictionary<string,UnitedFileState> files=new(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
        internal readonly Dictionary<(string Path,string Type,bool RequireMalId),LocalNfo?> Nfos=new();
        internal readonly Dictionary<Guid,string[]> PhysicalMemberships=new();
        internal UnitedSourceTrace(){previous=Slot.Value;Slot.Value=this;}
        public void Dispose()=>Slot.Value=previous;
        internal void Invalidate()=>valid=false;
        internal bool SourcesMatch(UnitedProof proof)=>valid&&files.All(x=>proof.Files.TryGetValue(x.Key,out var old)&&old==x.Value&&UnitedFile(x.Key)==x.Value);
        private bool Reserve(long count){bytes+=count;return valid=valid&&bytes<=8L*1024*1024;}
        internal void Track(string path)
        {
            if(!valid||files.ContainsKey(path))return;
            var value=UnitedFile(path);if(value is null){Invalidate();return;}
            if(Reserve(2L*path.Length+160))files.Add(path,value);
        }
        internal void Page(string path,JsonElement items)
        {
            var check=path.Replace("&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount,ParentId&EnableUserData=true", "&Fields=ChildCount,RecursiveItemCount,ParentId&EnableUserData=true&EnableImages=false",StringComparison.Ordinal);
            var main=path!=check;
            if(main)foreach(var item in items.EnumerateArray())if(Guid.TryParse(Text(Get(item,"Id")),out var id))
            {
                if(Get(item,"UserData").ValueKind==JsonValueKind.Object&&Reserve(128))nativeRatings[id]=PersonalRating(item);
                if(Reserve(368))nativeRows[id]=NativeProof(item,id);
            }
            if(Reserve(2L*(path.Length+check.Length)+512))pages[path]=new(check,PageDigest(path,items),main?PageDigest(path,items,true):null,main?PageDigest(path,items,ignorePrivate:true):null,MetadataStructureDigest(path,items));
        }
        internal void Membership(Guid id,string? path,IEnumerable<string> libraries)
        {var ids=libraries.ToArray();PhysicalMemberships[id]=ids;if(Reserve(240))memberships[id]=MembershipDigest(path,ids);}
        internal UnitedProof? Seal(string? before,string? after,List<HomeLibrary> views,ResumeResponse resume,
            string? beforeManual,string? afterManual,long manualRevision,Dictionary<Guid,DateTimeOffset> watchlist,
            string? beforeNative,string? afterNative,long nativeRevision,string? beforeFamily,string? afterFamily,long profileRevision,Dictionary<Guid,int> pendingUnknowns,string? beforeLanguage,string? afterLanguage,LanguageIndexSnapshot language,IEnumerable<string> eligibleLanguageIds)
        {
            if(!valid||before is null||before!=after||pages.Count==0||files.Any(x=>UnitedFile(x.Key)!=x.Value))return null;
            var independent=beforeManual==afterManual?beforeManual:null;
            var plans=Reserve(128L*watchlist.Count)?new Dictionary<Guid,DateTimeOffset>(watchlist):new Dictionary<Guid,DateTimeOffset>();
            if(!Reserve(96L*pendingUnknowns.Count))return null;
            var languageFlags=new Dictionary<string,LanguageFlagInfo>(StringComparer.Ordinal);
            foreach(var id in eligibleLanguageIds)if(language.Items.TryGetValue(id,out var flag))languageFlags[id]=flag;
            if(!Reserve(256L*languageFlags.Count))return null;
            return new(DateTimeOffset.UtcNow,before,ViewsDigest(views),ResumeDigest(resume),pages,memberships,files,independent,manualRevision,plans,beforeNative==afterNative?beforeNative:null,nativeRevision,nativeRatings,beforeFamily==afterFamily?beforeFamily:null,profileRevision,nativeRows,new(pendingUnknowns),beforeLanguage==afterLanguage?beforeLanguage:null,language.Revision,languageFlags,bytes+512);
        }
    }
    private sealed record UnitedPageProof(string CheckPath,string Hash,string? RatingIndependentHash,string? StructureHash,string MetadataStructureHash);
    private sealed record UnitedNativeProof(Guid Root,string Type,string UserHash,string MetadataHash);
    private static UnitedNativeProof NativeProof(JsonElement item,Guid id)
    {
        var root=Text(Get(item,"Type"))=="Season"?(Guid.TryParse(NormalizeCatalogGuid(Get(item,"SeriesId"),Get(item,"ParentId")),out var series)?series:Guid.Empty):id;
        return new(root,Text(Get(item,"Type")),UnitedDigest(UserDigest(Get(item,"UserData"),false)),UnitedDigest(JsonSerializer.Serialize(new {
            name=Text(Get(item,"Name")),runtime=Text(Get(item,"RunTimeTicks")),year=Text(Get(item,"ProductionYear")),rating=Text(Get(item,"CommunityRating"))})));
    }
    private sealed class UnitedFamilyInputs(HashSet<Guid> roots,UnitedProof previous)
    {
        internal readonly HashSet<Guid> Roots=roots;
        internal readonly Dictionary<Guid,JsonElement> Selected=new();
        internal readonly Dictionary<Guid,UnitedNativeProof> NativeRows=new(previous.NativeRows);
        internal readonly Dictionary<Guid,double?> Ratings=new(previous.NativeRatings);
        internal readonly Dictionary<string,UnitedPageProof> Pages=new(previous.Pages,StringComparer.Ordinal);
        internal readonly HashSet<Guid> Seen=new();
        internal readonly Dictionary<Guid,string[]> PhysicalMemberships=new();
        internal ResumeResponse? Resume;
        internal HashSet<Guid>? MetadataItems;
    }
    // When the journal identifies an NFO-related metadata update, membership
    // and parent/child shape still must match. A reorder across page boundaries
    // is deliberately conservative; within a page, order is not membership.
    private static string MetadataStructureDigest(string path,JsonElement items)
    {
        var main=path.Contains("&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount,ParentId&EnableUserData=true",StringComparison.Ordinal);
        return UnitedDigest(JsonSerializer.Serialize(items.EnumerateArray().Select(item=>new {
            id=Text(Get(item,"Id")),type=Text(Get(item,"Type")),parent=main?Text(Get(item,"ParentId")):"",series=main?Text(Get(item,"SeriesId")):"",
            child=main?Text(Get(item,"ChildCount")):"",recursive=main?Text(Get(item,"RecursiveItemCount")):""}).OrderBy(x=>x.id,StringComparer.Ordinal)));
    }
    private static string PageDigest(string originalPath,JsonElement items,bool ignoreNativeRating=false,bool ignorePrivate=false)
    {
        // Metadata changes also invalidate the event clock. Compare identity,
        // relationships and native personal/count inputs directly, even if a
        // notification was missed. No descriptions, images or NFO here.
        if(!originalPath.Contains("&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount,ParentId&EnableUserData=true",StringComparison.Ordinal))return UnitedDigest(items.GetRawText());
        return UnitedDigest(JsonSerializer.Serialize(items.EnumerateArray().Select(item=>new {
            id=Text(Get(item,"Id")),type=Text(Get(item,"Type")),parent=Text(Get(item,"ParentId")),series=Text(Get(item,"SeriesId")),
            child=Text(Get(item,"ChildCount")),recursive=Text(Get(item,"RecursiveItemCount")),
            runtime=ignorePrivate?Text(Get(item,"RunTimeTicks")):"",name=ignorePrivate?Text(Get(item,"Name")):"",user=ignorePrivate?"":UserDigest(Get(item,"UserData"),ignoreNativeRating)
        })));
    }
    private static string UserDigest(JsonElement user,bool ignoreRating)
    {
        if(user.ValueKind==JsonValueKind.Undefined)return "";
        if(user.ValueKind!=JsonValueKind.Object)return user.GetRawText();
        // Preserve every other native field, including play count, dates, favourites,
        // playback positions and future fields. Compare canonical field order.
        return JsonSerializer.Serialize(user.EnumerateObject().Where(p=>!ignoreRating||p.Name!="Rating").OrderBy(p=>p.Name,StringComparer.Ordinal).ToDictionary(p=>p.Name,p=>p.Value,StringComparer.Ordinal));
    }
    private static string ViewsDigest(IEnumerable<HomeLibrary> views)=>UnitedDigest(JsonSerializer.Serialize(views.OrderBy(x=>x.id)));
    private static string ResumeDigest(ResumeResponse value)=>UnitedDigest(JsonSerializer.Serialize(value));
    private static string MembershipDigest(string? path,IEnumerable<string> libraries)=>UnitedDigest(JsonSerializer.Serialize(new{path,libraries=libraries.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase)}));
    // Take one source observation per verification phase. Derive the full and
    // independent hashes from the same observation instead of reopening MAL
    // token/archive files and stat'ing the same paths five times.
    private sealed record UnitedExternalInputs(UnitedSourceClock.Stamp Clock,string?[] Files,string Mal,string Archive,string Language,JsonElement Config,string CarouselRules)
    {
        internal string? Stamp(bool exceptManualWatchlist=false,bool exceptNativeRatings=false,bool exceptFamily=false,bool exceptLanguage=false,bool exceptMal=false,bool exceptImportedPlans=false,bool exceptSharedMetadata=false)
        {
            var clock=exceptSharedMetadata?Clock with {Shared=0}:Clock;
            var files=Files.Where((file,index)=>(!exceptFamily||index==2)&&(!exceptManualWatchlist||index!=4)&&(!exceptLanguage||index!=2)&&(!exceptImportedPlans||index!=4)).ToArray();
            if(files.Any(x=>x is null))return null;
            var generation=exceptFamily?new {clock.Active,clock.Shared,Profile=0L,Native=0L,ManualWatchlist=0L}:exceptManualWatchlist
                ? new {clock.Active,clock.Shared,Profile=clock.NonManual,clock.Native,ManualWatchlist=0L}
                : exceptNativeRatings
                ? new {clock.Active,clock.Shared,Profile=clock.History,Native=0L,clock.ManualWatchlist}
                : new {clock.Active,clock.Shared,clock.Profile,clock.Native,clock.ManualWatchlist};
            return UnitedDigest(JsonSerializer.Serialize(new{generation=exceptImportedPlans?(object)new{clock.Active,clock.Shared,clock.Native,clock.History,clock.ManualWatchlist}:generation,files,mal=Mal,archive=exceptMal?"":Archive,language=exceptLanguage?"":Language,config=Config,carouselRules=CarouselRules}));
        }
    }
    private static readonly object UnitedPrivateStampGate=new();
    private static readonly Dictionary<string,(UnitedFileState State,Dictionary<Guid,string> Profiles)> UnitedPrivateStamps=new(StringComparer.Ordinal);
    private static string? UnitedPrivateFileStamp(string path,Guid profile)
    {
        lock(UnitedPrivateStampGate)
        {
            var state=UnitedFile(path);if(state is null)return null;if(!state.Exists)return "absent";
            if(state.Directory||state.Length>128L*1024*1024)return null;
            if(!UnitedPrivateStamps.TryGetValue(path,out var saved)||saved.State!=state)
            {
                using var stream=File.OpenRead(path);using var doc=JsonDocument.Parse(stream);
                if(doc.RootElement.ValueKind!=JsonValueKind.Object)return null;
                var profiles=new Dictionary<Guid,string>();
                foreach(var field in doc.RootElement.EnumerateObject())
                {
                    if(!Guid.TryParse(field.Name,out var id)||profiles.Count>=4096||!profiles.TryAdd(id,UnitedDigest(field.Value.GetRawText())))return null;
                }
                if(UnitedFile(path)!=state)return null;
                if(UnitedPrivateStamps.Count>=16&&!UnitedPrivateStamps.ContainsKey(path))UnitedPrivateStamps.Clear();
                UnitedPrivateStamps[path]=saved=(state,profiles);
            }
            return saved.Profiles.GetValueOrDefault(profile)??"absent";
        }
    }
    private UnitedExternalInputs? CaptureUnitedExternal(string uid)
    {
        try
        {
            var clock=UnitedSourceClock.Current(Guid.Parse(uid));if(!clock.Active)return null;
            var dir=Path.GetDirectoryName(_homePreferencesPath)!;
            var paths=new[]{_hiddenResumePath,_removedResumePath,_languageFlagsPath,Path.Combine(dir,"watch-history.json"),Path.Combine(dir,"watchlist.json")};
            var profile=Guid.Parse(uid);
            var files=paths.Select((path,index)=>index>=3?"united-source":index==2?(UnitedFile(path) is { } flagState?JsonSerializer.Serialize(flagState):null):UnitedPrivateFileStamp(path,profile)).ToArray();
            var mal=_mal.UnitedCacheStamp(uid);var archive=_malArchive.UnitedArchiveStamp(uid);
            if(mal is null||archive is null||UnitedSourceClock.Current(Guid.Parse(uid))!=clock)return null;
            return new(clock,files,mal,archive,_languageIndex.Revision,JsonSerializer.SerializeToElement(Plugin.Instance?.Configuration),UnitedDigest(ReadUnitedCarouselRules(profile).GetRawText()));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){return null;}
    }
    private string? UnitedExternalStamp(string uid,bool exceptManualWatchlist=false,bool exceptNativeRatings=false,bool exceptFamily=false,bool exceptLanguage=false,bool exceptMal=false)
        =>CaptureUnitedExternal(uid)?.Stamp(exceptManualWatchlist,exceptNativeRatings,exceptFamily,exceptLanguage,exceptMal);
    private async Task<JsonDocument> ReadUnitedPageAsync(Uri origin,string path,string auth,CancellationToken cancel,UnitedInputPages input)
    {
        var page=input.Shared is { } shared
            ?(input.Take(path)??await shared.ReadAsync(path,p=>GetJsonAsync(origin,p,auth,cancel)).ConfigureAwait(false))
            :(input.Take(path)??await GetJsonAsync(origin,path,auth,cancel).ConfigureAwait(false));
        var items=Get(page.RootElement,"Items");if(items.ValueKind==JsonValueKind.Array)UnitedSourceTrace.Current?.Page(path,items);else UnitedSourceTrace.Current?.Invalidate();return page;
    }
    private async Task<bool> VerifyUnitedProofAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedInputPages input,IUnitedCatalogProof proof,CancellationToken cancel)
    {
        if(proof is not UnitedProof previous||UnitedExternalStamp(uid)!=previous.External)return false;
        return await VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,previous.External,cancel).ConfigureAwait(false);
    }
    private async Task<bool> VerifyUnitedSourcesAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedInputPages input,UnitedProof previous,string expectedExternal,CancellationToken cancel,Dictionary<Guid,double?>? ratings=null,Dictionary<string,UnitedPageProof>? updatedPages=null,UnitedFamilyInputs? family=null)
    {
        if(previous.Files.Any(x=>UnitedFile(x.Key)!=x.Value))return false;
        var views=await GetHomeLibrariesAsync(origin,auth,uid,cancel).ConfigureAwait(false);
        input.Bind(expectedExternal,views);
        if(ViewsDigest(views)!=previous.Views)return false;
        if(family?.Resume is { } familyResume)input.Resume=familyResume;
        // Recheck the current user-scoped source IDs and native personal inputs, including direct
        // library membership. No NFO projection, MAL import or history build.
        // On a changed direct-view page, the full reader consumes the verified
        // identical request rather than issuing it again within this exchange.
        foreach(var (path,check) in previous.Pages)
        {
            cancel.ThrowIfCancellationRequested();
            using var page=await GetJsonAsync(origin,check.CheckPath,auth,cancel).ConfigureAwait(false);
            var items=Get(page.RootElement,"Items");if(items.ValueKind!=JsonValueKind.Array){input.Clear();return false;}
            if(path==check.CheckPath)input.Remember(path,page.RootElement.GetRawText());
            var hash=PageDigest(path,items);
            if(family is not null&&check.StructureHash is not null)
            {
                if(family.MetadataItems is null?PageDigest(path,items,ignorePrivate:true)!=check.StructureHash:MetadataStructureDigest(path,items)!=check.MetadataStructureHash){input.Clear();return false;}
                foreach(var item in items.EnumerateArray())
                {
                    if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!family.Seen.Add(id)||!previous.NativeRows.TryGetValue(id,out var old)){input.Clear();return false;}
                    var now=NativeProof(item,id);
                    if(now.Root!=old.Root||now.Type!=old.Type||now.UserHash!=old.UserHash&&!family.Roots.Contains(now.Root)||
                        family.MetadataItems is not null&&!family.MetadataItems.Contains(id)&&now.MetadataHash!=old.MetadataHash){input.Clear();return false;}
                    family.NativeRows[id]=now;
                    if(family.Roots.Contains(now.Root))
                    {
                        if(family.Selected.Count>=UnitedSourceClock.MaxPatchRows){input.Clear();return false;}
                        family.Selected[id]=item.Clone();
                        if(Get(item,"UserData").ValueKind==JsonValueKind.Object)family.Ratings[id]=PersonalRating(item);else family.Ratings.Remove(id);
                    }
                }
                family.Pages[path]=check with {Hash=hash,RatingIndependentHash=PageDigest(path,items,true),StructureHash=PageDigest(path,items,ignorePrivate:true)};
            }
            else if(family?.MetadataItems is not null&&check.StructureHash is null)
            {
                // Direct views contribute membership, not metadata. Names can
                // change in the same NFO edit without changing that membership.
                if(MetadataStructureDigest(path,items)!=check.MetadataStructureHash){input.Clear();return false;}
                family.Pages[path]=check with {Hash=hash};
            }
            else if(hash!=check.Hash)
            {
                if(ratings is null||updatedPages is null||check.RatingIndependentHash is null||PageDigest(path,items,true)!=check.RatingIndependentHash)
                {if(UnitedExternalStamp(uid)!=expectedExternal)input.Clear();return false;}
                foreach(var item in items.EnumerateArray())
                {
                    if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||Get(item,"UserData").ValueKind!=JsonValueKind.Object)continue;
                    var score=PersonalRating(item);
                    if(!previous.NativeRatings.TryGetValue(id,out var old)||old!=score)ratings[id]=score;
                }
                updatedPages[path]=check with {Hash=hash};
            }
        }
        foreach(var (id,hash) in previous.Memberships)
        {
            cancel.ThrowIfCancellationRequested();var item=_library.GetItemById(id);
            if(item is null){input.Clear();return false;}
            var memberships=_library.GetCollectionFolders(item).Select(f=>f.Id.ToString("N")).ToArray();
            if(MembershipDigest(item.Path,memberships)!=hash){input.Clear();return false;}
            if(family?.Selected.ContainsKey(id)==true)family.PhysicalMemberships[id]=memberships;
        }
        // Resume/NextUp may contain episodes outside the root/season pages;
        // these must still be freshly checked by the existing authorized reader.
        var resume=family?.Resume??await ReadResumeAsync(origin,auth,uid,cancel).ConfigureAwait(false);input.Resume=resume;
        if(family is not null){family.Resume=resume;if(family.Seen.Count!=previous.NativeRows.Count){input.Clear();return false;}}
        else if(ResumeDigest(resume)!=previous.Resume){if(UnitedExternalStamp(uid)!=expectedExternal)input.Clear();return false;}
        var finalViews=await GetHomeLibrariesAsync(origin,auth,uid,cancel).ConfigureAwait(false);
        var (liveOrigin,liveAuth,liveUser)=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
        if(liveOrigin!=origin||liveAuth!=auth||Guid.Parse(liveUser)!=scope.Profile)throw new UnauthorizedAccessException("United proof scope changed");
        var same=ViewsDigest(finalViews)==previous.Views&&UnitedExternalStamp(uid)==expectedExternal&&previous.Files.All(x=>UnitedFile(x.Key)==x.Value);
        // If a verified private patch cannot be applied, the full projection may
        // still reuse the authorized direct-view pages and resume result.
        if(!same)input.Clear();return same;
    }
    private async Task<UnitedWatchlistPatch?> TryUnitedWatchlistPatchAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedInputPages input,IUnitedCatalogProof proof,CancellationToken cancel)
    {
        if(proof is not UnitedProof previous||previous.ManualIndependent is null)return null;
        var clock=UnitedSourceClock.Current(scope.Profile);
        if(!clock.Active||clock.ManualWatchlist==previous.ManualWatchlist||UnitedExternalStamp(uid,true)!=previous.ManualIndependent)return null;
        var expected=UnitedExternalStamp(uid);if(expected is null)return null;
        if(!await VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,expected,cancel).ConfigureAwait(false))return null;
        var plans=_history.ReadWatchlist(scope.Profile);
        var nativeIndependent=UnitedExternalStamp(uid,exceptNativeRatings:true);var languageIndependent=UnitedExternalStamp(uid,exceptLanguage:true);
        if(plans.Count>UnitedCatalogStore.MaxRows||UnitedSourceClock.Current(scope.Profile)!=clock||UnitedExternalStamp(uid)!=expected||UnitedExternalStamp(uid,true)!=previous.ManualIndependent)return null;
        var changes=new Dictionary<Guid,DateTimeOffset?>();
        foreach(var (id,at) in plans)if(!previous.Watchlist.TryGetValue(id,out var old)||old!=at)changes[id]=at;
        foreach(var id in previous.Watchlist.Keys)if(!plans.ContainsKey(id))changes[id]=null;
        var bytes=previous.EstimatedBytes+128L*(plans.Count-previous.Watchlist.Count);
        if(bytes>8L*1024*1024)return null;
        return new(scope,changes,previous with {External=expected,ManualWatchlist=clock.ManualWatchlist,Watchlist=plans,NativeIndependent=nativeIndependent,ProfileRevision=clock.Profile,LanguageIndependent=languageIndependent,MalIndependent=previous.MalProof is null?null:UnitedMalIndependent(uid,expected),EstimatedBytes=bytes});
    }
    private async Task<UnitedWatchlistPatch?> TryUnitedPrivatePatchAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedInputPages input,IUnitedCatalogProof proof,UnitedPatchBaseline baseline,CancellationToken cancel)
    {
        var patch=await TryUnitedPrivatePatchCoreAsync(caller,origin,auth,uid,scope,input,proof,baseline,cancel).ConfigureAwait(false);
        if(patch?.Proof is not UnitedProof saved)return patch;
        var observation=CaptureUnitedExternal(uid);
        if(observation?.Stamp()!=saved.External)return null;
        return patch with {Proof=saved with {SharedRevision=observation!.Clock.Shared,NfoIndependent=observation.Stamp(exceptSharedMetadata:true),NfoMalIndependent=observation.Stamp(exceptMal:true,exceptSharedMetadata:true)}};
    }
    private async Task<UnitedWatchlistPatch?> TryUnitedPrivatePatchCoreAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedInputPages input,IUnitedCatalogProof proof,UnitedPatchBaseline baseline,CancellationToken cancel)
    {
        if(proof is not UnitedProof previous)return null;
        var clock=UnitedSourceClock.Current(scope.Profile);
        if(!clock.Active)return null;
        // A single observation distinguishes MAL/NFO-only changes from a
        // private mutation. Do not retry other patch paths after a scoped
        // metadata import, which may have advanced the private generation.
        if(clock.Profile==previous.ProfileRevision)
        {
            var observation=CaptureUnitedExternal(uid);var external=observation?.Stamp();
            if(external is not null&&(external==previous.External||previous.MalIndependent is not null&&observation!.Stamp(exceptMal:true)==previous.MalIndependent))
                return await TryUnitedMetadataPatchAsync(caller,origin,auth,uid,scope,input,previous,baseline,clock,observation!,cancel).ConfigureAwait(false);
            if(external is not null&&clock.Shared!=previous.SharedRevision&&(previous.NfoIndependent is not null&&observation!.Stamp(exceptSharedMetadata:true)==previous.NfoIndependent||
                previous.MalProof is not null&&previous.NfoMalIndependent is not null&&observation!.Stamp(exceptMal:true,exceptSharedMetadata:true)==previous.NfoMalIndependent)&&
                UnitedSourceClock.ChangedMetadata(previous.SharedRevision,clock,scope.Profile) is {Count:>0} metadataItems)
                return await TryUnitedMetadataPatchAsync(caller,origin,auth,uid,scope,input,previous,baseline,clock,observation!,cancel,metadataItems).ConfigureAwait(false);
        }
        // All retained proofs are verified against live inputs. Age alone is not a mutation.
        if(previous.LanguageRevision!=_languageIndex.Revision&&previous.LanguageIndependent is not null&&UnitedExternalStamp(uid,exceptLanguage:true)==previous.LanguageIndependent)
            return await TryUnitedLanguagePatchAsync(caller,origin,auth,uid,scope,input,previous,baseline,clock,cancel).ConfigureAwait(false);
        if(clock.ManualWatchlist!=previous.ManualWatchlist&&previous.ManualIndependent is not null&&UnitedExternalStamp(uid,true)==previous.ManualIndependent)
            return await TryUnitedWatchlistPatchAsync(caller,origin,auth,uid,scope,input,proof,cancel).ConfigureAwait(false);
        if(previous.FamilyIndependent is not null&&UnitedExternalStamp(uid,exceptFamily:true)==previous.FamilyIndependent&&
            UnitedSourceClock.ChangedRoots(scope.Profile,previous.ProfileRevision,clock) is { } roots)
            return await TryUnitedFamilyPatchAsync(caller,origin,auth,uid,scope,input,previous,baseline,clock,roots,cancel).ConfigureAwait(false);
        if(previous.NativeIndependent is null||clock.Native==previous.NativeRevision||UnitedExternalStamp(uid,exceptNativeRatings:true)!=previous.NativeIndependent)return null;
        var expected=UnitedExternalStamp(uid);if(expected is null)return null;
        var ratings=new Dictionary<Guid,double?>();var pages=new Dictionary<string,UnitedPageProof>(previous.Pages,StringComparer.Ordinal);
        if(!await VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,expected,cancel,ratings,pages).ConfigureAwait(false))return null;
        var manualIndependent=UnitedExternalStamp(uid,true);var languageIndependent=UnitedExternalStamp(uid,exceptLanguage:true);
        if(UnitedSourceClock.Current(scope.Profile)!=clock||UnitedExternalStamp(uid)!=expected||UnitedExternalStamp(uid,exceptNativeRatings:true)!=previous.NativeIndependent)return null;
        var allRatings=new Dictionary<Guid,double?>(previous.NativeRatings);foreach(var (id,score) in ratings)allRatings[id]=score;
        // The independent hash proved that the native user data changed only in Rating.
        // Do not advance proof age: structural metadata still has its original horizon.
        return new(scope,new Dictionary<Guid,DateTimeOffset?>(),previous with {External=expected,Pages=pages,NativeRevision=clock.Native,NativeRatings=allRatings,ManualIndependent=manualIndependent,FamilyIndependent=null,ProfileRevision=clock.Profile,LanguageIndependent=languageIndependent,MalIndependent=previous.MalProof is null?null:UnitedMalIndependent(uid,expected)},ratings);
    }

}
