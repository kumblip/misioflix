using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Comparison inputs, never an authorization lease. Live proofs remain
    // process-local. Only revision-bound source evidence may survive restart.
    private static string UnitedDigest(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal sealed class UnitedInputPages
    {
        private readonly Dictionary<string,string> pages=new(StringComparer.Ordinal);
        internal UnitedSharedInput? Shared;
#if UNITED_ENGINE_DEVELOPMENT
        internal global::MisioFlix.United.Development.NativeListingObservation? NativeObservation;
        internal global::MisioFlix.United.Development.NativeListingEvidence? NativeEvidence;
        internal UnitedNativeListingShape? NativeListingShape;
        internal global::MisioFlix.United.Development.NativeFamilyEvidence? NativeFamilyEvidence;
        internal UnitedNativeFamilyShape? NativeFamilyShape;
        internal global::MisioFlix.United.Development.NativeResumeEvidence? NativeResumeEvidence;
        internal global::MisioFlix.United.Development.ExternalCatalogEvidence? ExternalEvidence;
        internal global::MisioFlix.United.Development.ProfileNfoObservation? NfoDependencies;
        internal string[]? NfoPaths;
        internal global::MisioFlix.United.Development.LanguageProjectionAudit? LanguageConsumption;
        internal global::MisioFlix.United.Development.NfoProjectionAudit? NfoConsumption;
        internal global::MisioFlix.United.Development.NativeProjectionAudit? NativeConsumption;
#endif
        internal Action<string,double>? Observe;
        internal Action<string,long>? Count;
        internal void Work(string name,long count)=>Count?.Invoke(name,count);
        internal void Mark(string name)=>Observe?.Invoke(name,0);
        internal bool Reject(string name){Mark(name);return false;}
        internal void Time(string name,long started)=>Observe?.Invoke(name,System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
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
        internal UnitedExternalInputs? DiagnosticInputs {get;init;} // RAM only, never wire or cold evidence
        internal string? NfoIndependent {get;init;}
        internal string? NfoMalIndependent {get;init;}
        internal long SharedRevision {get;init;}
        // Process-local audit horizon. Scoped patches never advance it.
        internal DateTimeOffset? FullAuditAt {get;set;}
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
        internal readonly Dictionary<string,string> FullPages=new(StringComparer.Ordinal);
        internal readonly Dictionary<Guid,UnitedColdNativeDigest> ColdNative=new();
        private readonly Dictionary<Guid,double?> nativeRatings=new();
        private readonly Dictionary<Guid,UnitedNativeProof> nativeRows=new();
        private readonly Dictionary<Guid,string> memberships=new();
        private readonly Dictionary<string,UnitedFileState> files=new(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
        internal readonly Dictionary<(string Path,string Type,bool RequireMalId),LocalNfo?> Nfos=new();
        internal readonly Dictionary<Guid,string[]> PhysicalMemberships=new();
#if UNITED_ENGINE_DEVELOPMENT
        internal global::MisioFlix.United.Development.NfoContentObservation? NfoObservation;
#endif
        internal UnitedSourceTrace(){previous=Slot.Value;Slot.Value=this;}
        public void Dispose()=>Slot.Value=previous;
        internal void Invalidate()=>valid=false;
        internal bool SourcesMatch(UnitedProof proof)=>valid&&files.All(x=>proof.Files.TryGetValue(x.Key,out var old)&&old==x.Value&&UnitedFile(x.Key)==x.Value);
        private bool Reserve(long count){bytes+=count;return valid=valid&&bytes<=8L*1024*1024;}
        internal void Track(string path)
        {
#if UNITED_ENGINE_DEVELOPMENT
            // Independent of the legacy 8 MB proof budget.
            if(NfoObservation is not null&&Path.GetExtension(path).Equals(".nfo",StringComparison.OrdinalIgnoreCase))
                NfoObservation.Track(path);
#endif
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
                if(Reserve(192))ColdNative[id]=ColdNativeDigest(item);
            }
            if(Reserve(2L*(path.Length+check.Length)+640))
            {
                var nativeIds=main?ReadNativePageIds(items):null;
                if(nativeIds is not null&&!Reserve(48L*nativeIds.Length))return;
                pages[path]=new(check,PageDigest(path,items),main?PageDigest(path,items,true):null,main?PageDigest(path,items,ignorePrivate:true):null,MetadataStructureDigest(path,items)){NativeIds=nativeIds};
                FullPages[path]=UnitedDigest(items.GetRawText());
            }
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
    // RAM-only index, recovered from actual verified responses after restart.
    // Never persist an additional source index or trust an incomplete one.
    private sealed record UnitedPageProof(string CheckPath,string Hash,string? RatingIndependentHash,string? StructureHash,string MetadataStructureHash)
    {
        internal Guid[]? NativeIds {get;init;}
    }
    private static Guid[]? ReadNativePageIds(JsonElement items)
    {
        if(items.ValueKind!=JsonValueKind.Array)return null;
        var ids=new List<Guid>();var seen=new HashSet<Guid>();
        foreach(var item in items.EnumerateArray())
        {
            if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||id==Guid.Empty||!seen.Add(id))return null;
            ids.Add(id);
        }
        return ids.ToArray();
    }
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
        internal readonly HashSet<Guid> UnexpectedRoots=new();
        internal bool Recovering;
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
        internal string? ColdStamp(string privateSources)
        {
            if(Files.Any(x=>x is null))return null;
            // Deliberately excludes process counters, not actual source contents.
            return UnitedDigest(JsonSerializer.Serialize(new{files=Files,mal=Mal,archive=Archive,language=Language,config=Config,carouselRules=CarouselRules,privateSources}));
        }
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
    private static void MarkUnitedExternalDifference(UnitedInputPages input,UnitedExternalInputs? saved,UnitedExternalInputs? current)
    {
        if(current is null){input.Mark("unitedExternalUnavailable");return;}
        if(saved is null){input.Mark("unitedExternalBaselineUnknown");return;}
        if(saved.Clock.Shared!=current.Clock.Shared)input.Mark("unitedExternalSharedChanged");
        if(saved.Clock.Profile!=current.Clock.Profile)input.Mark("unitedExternalProfileChanged");
        if(saved.Clock.Native!=current.Clock.Native)input.Mark("unitedExternalNativeChanged");
        if(saved.Mal!=current.Mal)input.Mark("unitedExternalMalLinkChanged");
        if(saved.Archive!=current.Archive)input.Mark("unitedExternalMalArchiveChanged");
        if(saved.Language!=current.Language||saved.Files.ElementAtOrDefault(2)!=current.Files.ElementAtOrDefault(2))input.Mark("unitedExternalLanguageChanged");
        if(saved.Config.GetRawText()!=current.Config.GetRawText())input.Mark("unitedExternalConfigChanged");
        if(saved.CarouselRules!=current.CarouselRules)input.Mark("unitedExternalCarouselChanged");
        if(saved.Files.ElementAtOrDefault(0)!=current.Files.ElementAtOrDefault(0)||saved.Files.ElementAtOrDefault(1)!=current.Files.ElementAtOrDefault(1))input.Mark("unitedExternalResumeFilesChanged");
    }
    private static bool UnitedTrackedFilesMatch(UnitedProof previous,UnitedInputPages input)
    {
        foreach(var (path,state) in previous.Files)
        {
            if(UnitedFile(path)==state)continue;
            input.Mark(state.Directory?"unitedTrackedDirectoryChanged":Path.GetExtension(path).Equals(".nfo",StringComparison.OrdinalIgnoreCase)?"unitedTrackedNfoChanged":"unitedTrackedMediaChanged");
            return false;
        }
        return true;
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
    // A cold validation record contains only server-private comparison inputs,
    // never a token or a permission grant. It is bound to the exact disk
    // revision by the store and rechecked with the current user's own session.
    private sealed record UnitedColdCollection(Guid[] Members,int? BadgeCount);
    private sealed record UnitedColdEvidence(int Version,string Stamp,string Policy,UnitedProof Comparison,
        Dictionary<string,string> FullPages,Guid[] Roots,Dictionary<Guid,UnitedColdCollection> Collections,
        UnitedMalProof? MalProof,Dictionary<Guid,int>? MalIds,bool NfoIndependent,bool NfoMalIndependent,bool MalIndependent,Dictionary<Guid,UnitedColdNativeDigest>? NativeDigests=null);
    private string? UnitedColdStamp(string uid,UnitedExternalInputs? observation)
    {
        if(observation is null||!observation.Clock.Active)return null;
        var privateSources=UnitedStore().ColdPrivateSourceStamp(Guid.Parse(uid));
        return privateSources is null||UnitedSourceClock.Current(Guid.Parse(uid))!=observation.Clock?null:observation.ColdStamp(privateSources);
    }
    private async Task<string?> UnitedColdPolicyAsync(Uri origin,string auth,Guid profile,CancellationToken cancel)
    {
        try
        {
            using var doc=await GetJsonAsync(origin,$"Users/{profile:N}",auth,cancel).ConfigureAwait(false);
            var policy=Get(doc.RootElement,"Policy");
            if(!Guid.TryParse(Text(Get(doc.RootElement,"Id")),out var id)||id!=profile||policy.ValueKind!=JsonValueKind.Object||Get(policy,"IsDisabled").ValueKind!=JsonValueKind.False)return null;
            return UnitedDigest(policy.GetRawText());
        }
        catch(Exception ex) when(ex is HttpRequestException or UnauthorizedAccessException or JsonException){return null;}
    }
    private static string? SealUnitedColdEvidence(UnitedProof? proof,UnitedSourceTrace trace,string? before,string? after,string? policyBefore,string? policyAfter,
        IReadOnlyDictionary<Guid,(Guid Id,string Name)[]> memberships,IReadOnlyDictionary<Guid,(int Count,string Name)> badges,
        IReadOnlyDictionary<string,CatalogItem> source,UnitedCapture capture)
    {
        if(proof is null||before is null||before!=after||policyBefore is null||policyBefore!=policyAfter||trace.FullPages.Count!=proof.Pages.Count)return null;
        // Badges and memberships can change while Jellyfin is stopped even
        // when the number of items in a BoxSet is unchanged. Record the
        // authorized collection edges, not just its child count.
        var collections=source.Values.Where(x=>x.type=="BoxSet").ToDictionary(x=>Guid.Parse(x.id),x=>new List<Guid>());
        var counts=new Dictionary<Guid,int>();
        foreach(var (root,found) in memberships)
        {
            foreach(var (id,name) in found)
            {
                // No collection not present in the authorized source may be
                // accepted as a durable badge dependency.
                if(!collections.TryGetValue(id,out var members)||!capture.Native.TryGetValue(id,out var native)||Text(Get(native,"Name"))!=name)return null;
                members.Add(root);
            }
            if(found.Length==0)continue;
            var chosen=found[0];var count=badges.TryGetValue(root,out var badge)?badge.Count:0;
            if(counts.TryGetValue(chosen.Id,out var prior)&&prior!=count)return null;
            counts[chosen.Id]=count;
        }
        var savedCollections=collections.ToDictionary(x=>x.Key,x=>new UnitedColdCollection(x.Value.Distinct().Order().ToArray(),counts.TryGetValue(x.Key,out var count)?count:null));
        var json=JsonSerializer.Serialize(new UnitedColdEvidence(1,before,policyBefore,proof,trace.FullPages,memberships.Keys.Order().ToArray(),savedCollections,
            proof.MalProof,proof.MalIds,proof.NfoIndependent is not null,proof.NfoMalIndependent is not null,proof.MalIndependent is not null,trace.ColdNative));
        return Encoding.UTF8.GetByteCount(json)<=8*1024*1024?json:null;
    }
    private async Task<bool> VerifyUnitedColdCollectionsAsync(Uri origin,string auth,string uid,UnitedColdEvidence evidence,CancellationToken cancel)
    {
        var roots=evidence.Roots.ToHashSet();
        if(roots.Count!=evidence.Roots.Length||roots.Count>UnitedCatalogStore.MaxRows||evidence.Collections.Count>UnitedCatalogStore.MaxRows)return false;
        // One authorized paged listing per collection, not one collection
        // manager scan per movie/series. Do not fetch any card metadata.
        foreach(var batch in evidence.Collections.Chunk(3))
        {
            var checkedCollections=await Task.WhenAll(batch.Select(async pair=>
            {
                var expected=pair.Value;
                if(expected is null||expected.Members is null||expected.Members.Any(id=>!roots.Contains(id)))return false;
                var seen=new HashSet<Guid>();var members=new HashSet<Guid>();var offset=0;int? total=null;
                while(true)
                {
                    cancel.ThrowIfCancellationRequested();
                    using var page=await GetJsonAsync(origin,$"Items?UserId={Uri.EscapeDataString(uid)}&ParentId={pair.Key:N}&Recursive=false&CollapseBoxSetItems=false&EnableImages=false&EnableUserData=false&EnableTotalRecordCount=true&SortBy=SortName&SortOrder=Ascending&StartIndex={offset}&Limit=400",auth,cancel).ConfigureAwait(false);
                    var items=Get(page.RootElement,"Items");var rawTotal=Get(page.RootElement,"TotalRecordCount");
                    if(items.ValueKind!=JsonValueKind.Array||rawTotal.ValueKind!=JsonValueKind.Number||!rawTotal.TryGetInt32(out var count)||count<0||count>UnitedCatalogStore.MaxRows||total.HasValue&&total.Value!=count)return false;
                    total=count;
                    foreach(var item in items.EnumerateArray())
                    {
                        if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!seen.Add(id))return false;
                        if(roots.Contains(id))members.Add(id);
                    }
                    offset+=items.GetArrayLength();
                    if(offset==count)break;
                    if(items.GetArrayLength()==0||offset>count)return false;
                }
                return members.SetEquals(expected.Members)&&(!expected.BadgeCount.HasValue||expected.BadgeCount==total);
            })).ConfigureAwait(false);
            if(checkedCollections.Any(x=>!x))return false;
        }
        return true;
    }
    private static bool ValidColdPage(string path,UnitedPageProof proof,Guid profile)
    {
        const string prefix="Items?UserId=";
        if(!path.StartsWith(prefix,StringComparison.Ordinal)||path.Contains('#')||path.Contains('\\')||path.Any(char.IsControl))return false;
        var end=path.IndexOf('&',prefix.Length);
        if(end<0||!Guid.TryParse(path[prefix.Length..end],out var owner)||owner!=profile)return false;
        // No arbitrary endpoint or alternate identity can be recovered from a
        // database record; the lightweight check must be the known derivation.
        if(path[(end+1)..].Split('&').Any(x=>x.StartsWith("UserId=",StringComparison.OrdinalIgnoreCase)))return false;
        return proof.CheckPath==path.Replace("&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount,ParentId&EnableUserData=true", "&Fields=ChildCount,RecursiveItemCount,ParentId&EnableUserData=true&EnableImages=false",StringComparison.Ordinal);
    }
    private async Task<IUnitedCatalogProof?> RecoverUnitedColdProofAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedInputPages input,string json,CancellationToken cancel)
    {
        UnitedColdEvidence? evidence;
        try{evidence=JsonSerializer.Deserialize<UnitedColdEvidence>(json);}
        catch(JsonException){return null;}
        var saved=evidence?.Comparison;
        if(evidence is null||evidence.Version!=1||string.IsNullOrEmpty(evidence.Stamp)||string.IsNullOrEmpty(evidence.Policy)||saved is null||saved.Pages is null||evidence.FullPages is null||saved.Memberships is null||saved.Files is null||
            evidence.Roots is null||evidence.Collections is null||saved.Watchlist is null||saved.NativeRatings is null||saved.NativeRows is null||saved.PendingUnknowns is null||saved.LanguageFlags is null||
            saved.Pages.Count is 0 or >1024||saved.Pages.Count!=evidence.FullPages.Count||saved.Pages.Any(x=>x.Value is null||!ValidColdPage(x.Key,x.Value,scope.Profile)||!evidence.FullPages.ContainsKey(x.Key)))return null;
        var observed=CaptureUnitedExternal(uid);var external=observed?.Stamp();
        if(observed is null||external is null||UnitedColdStamp(uid,observed)!=evidence.Stamp||await UnitedColdPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false)!=evidence.Policy)return null;
        // Rebase only after proving the actual contents and current access.
        // Preserve the detailed comparison inputs used by selective mutations.
        var previous=RebaseUnitedColdProof(saved,evidence,observed,external,json.Length);
        if(!await VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,external,cancel,coldPages:evidence.FullPages).ConfigureAwait(false))return null;
        try{if(!await VerifyUnitedColdCollectionsAsync(origin,auth,uid,evidence,cancel).ConfigureAwait(false))return null;}
        catch(Exception ex) when(ex is HttpRequestException or UnauthorizedAccessException){input.Clear();return null;}
        var after=CaptureUnitedExternal(uid);
        if(after?.Stamp()!=external||UnitedColdStamp(uid,after)!=evidence.Stamp||await UnitedColdPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false)!=evidence.Policy){input.Clear();return null;}
        var live=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
        if(live.origin!=origin||live.auth!=auth||Guid.Parse(live.userId)!=scope.Profile)throw new UnauthorizedAccessException("United cold scope changed");
        return previous;
    }
    private static UnitedProof RebaseUnitedColdProof(UnitedProof saved,UnitedColdEvidence evidence,UnitedExternalInputs observed,string external,int jsonLength)
    {
        return saved with {Created=DateTimeOffset.UtcNow,External=external,SharedRevision=observed.Clock.Shared,
            ProfileRevision=observed.Clock.Profile,NativeRevision=observed.Clock.Native,ManualWatchlist=observed.Clock.ManualWatchlist,
            ManualIndependent=saved.ManualIndependent is null?null:observed.Stamp(true),
            NativeIndependent=saved.NativeIndependent is null?null:observed.Stamp(exceptNativeRatings:true),
            FamilyIndependent=saved.FamilyIndependent is null?null:observed.Stamp(exceptFamily:true),
            LanguageIndependent=saved.LanguageIndependent is null?null:observed.Stamp(exceptLanguage:true),
            NfoIndependent=evidence.NfoIndependent?observed.Stamp(exceptSharedMetadata:true):null,
            NfoMalIndependent=evidence.NfoMalIndependent?observed.Stamp(exceptMal:true,exceptSharedMetadata:true):null,
            MalIndependent=evidence.MalIndependent?observed.Stamp(exceptMal:true):null,MalProof=evidence.MalProof,MalIds=evidence.MalIds,
            EstimatedBytes=Math.Max(saved.EstimatedBytes,2L*jsonLength)+48L*saved.NativeRows.Count,DiagnosticInputs=observed};
    }
    private sealed record UnitedColdNativeDigest(string Full,string Other);
    // Only fields already handled by the existing targeted native metadata
    // projector. All other fields, including UserData and identity, must match.
    private static UnitedColdNativeDigest ColdNativeDigest(JsonElement item)
    {
        var props=item.EnumerateObject().OrderBy(x=>x.Name,StringComparer.Ordinal).ToArray();
        bool Mutable(string name)=>name is "Overview" or "Genres" or "CommunityRating" or "DateCreated" or "RunTimeTicks" or "ImageTags";
        string Hash(IEnumerable<JsonProperty> values)=>UnitedDigest(JsonSerializer.Serialize(values.ToDictionary(x=>x.Name,x=>x.Value,StringComparer.Ordinal)));
        return new(Hash(props),Hash(props.Where(x=>!Mutable(x.Name))));
    }
    private async Task<UnitedWatchlistPatch?> TryUnitedColdMetadataPatchAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,
        UnitedInputPages input,string json,UnitedPatchBaseline baseline,CancellationToken cancel)
    {
        try
        {
            var e=JsonSerializer.Deserialize<UnitedColdEvidence>(json);var saved=e?.Comparison;
            if(e is null||e.Version!=1||saved is null||saved.Pages is null||e.FullPages is null||saved.Files is null||saved.NativeRows is null||
                e.Roots is null||e.Collections is null||saved.Pages.Count is 0 or >1024||saved.Pages.Count!=e.FullPages.Count||
                saved.Pages.Any(x=>x.Value is null||!ValidColdPage(x.Key,x.Value,scope.Profile)||!e.FullPages.ContainsKey(x.Key)))return null;
            var observed=CaptureUnitedExternal(uid);var external=observed?.Stamp();
            if(observed is null||external is null||UnitedColdStamp(uid,observed)!=e.Stamp||await UnitedColdPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false)!=e.Policy)return null;
            var previous=RebaseUnitedColdProof(saved,e,observed,external,json.Length);
            var changed=new HashSet<Guid>();var seen=new HashSet<Guid>();
            var pages=new Dictionary<string,string>(StringComparer.Ordinal);var native=new Dictionary<Guid,UnitedColdNativeDigest>();
            foreach(var batch in saved.Pages.Chunk(3))
            {
                var results=await Task.WhenAll(batch.Select(async pair=>{
                    using var doc=await GetJsonAsync(origin,pair.Key,auth,cancel).ConfigureAwait(false);
                    return (pair.Key,pair.Value,Items:Get(doc.RootElement,"Items").Clone());
                })).ConfigureAwait(false);
                foreach(var result in results)
                {
                    var items=result.Items;if(items.ValueKind!=JsonValueKind.Array)return null;
                    var digest=UnitedDigest(items.GetRawText());pages[result.Key]=digest;
                    if(result.Value.StructureHash is null){if(digest!=e.FullPages[result.Key])return null;continue;}
                    if(MetadataStructureDigest(result.Key,items)!=result.Value.MetadataStructureHash)return null;
                    foreach(var item in items.EnumerateArray())
                    {
                        if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!seen.Add(id)||!saved.NativeRows.ContainsKey(id))return null;
                        var current=ColdNativeDigest(item);native[id]=current;
                        if(e.NativeDigests is null){if(digest!=e.FullPages[result.Key])return null;continue;}
                        if(!e.NativeDigests.TryGetValue(id,out var old)||old.Other!=current.Other)return null;
                        if(old.Full!=current.Full)changed.Add(id);
                    }
                }
            }
            if(seen.Count!=saved.NativeRows.Count||changed.Count>UnitedSourceClock.MaxMetadataItems||!await VerifyUnitedColdCollectionsAsync(origin,auth,uid,e,cancel).ConfigureAwait(false))return null;
            if(UnitedExternalStamp(uid)!=external||UnitedColdStamp(uid,CaptureUnitedExternal(uid))!=e.Stamp)return null;
            input.Clear();
            var patch=await TryUnitedMetadataPatchAsync(caller,origin,auth,uid,scope,input,previous,baseline,observed.Clock,observed,cancel,changed.Count==0?null:changed).ConfigureAwait(false);
            if(patch?.Proof is not UnitedProof next)return null;
            // A second observation prevents sealing evidence across a concurrent change.
            if(UnitedExternalStamp(uid)!=external||UnitedColdStamp(uid,CaptureUnitedExternal(uid))!=e.Stamp||await UnitedColdPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false)!=e.Policy)return null;
            // Seal only after the updated proof agrees with the full native
            // inputs collected before the patch; otherwise let the normal
            // projection handle the concurrently changed source.
            if(!await VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,next,external,cancel,coldPages:pages).ConfigureAwait(false))return null;
            if(UnitedColdStamp(uid,CaptureUnitedExternal(uid))!=e.Stamp||await UnitedColdPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false)!=e.Policy)return null;
            var sealedEvidence=JsonSerializer.Serialize(e with {Comparison=next,FullPages=pages,NativeDigests=native,MalIds=next.MalIds,MalProof=next.MalProof});
            return patch with {ColdEvidence=Encoding.UTF8.GetByteCount(sealedEvidence)<=8*1024*1024?sealedEvidence:null};
        }
        catch(Exception ex) when(ex is HttpRequestException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or IOException){input.Clear();return null;}
    }
    private async Task<bool> VerifyUnitedProofAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedInputPages input,IUnitedCatalogProof proof,CancellationToken cancel,bool firstLoad=false)
    {
        var stampStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        var observation=CaptureUnitedExternal(uid);
        var matches=proof is UnitedProof saved&&observation?.Stamp()==saved.External;
        input.Time("unitedProofExternal",stampStarted);
        if(!matches||proof is not UnitedProof previous){MarkUnitedExternalDifference(input,(proof as UnitedProof)?.DiagnosticInputs,observation);return input.Reject("unitedProofExternalMismatch");}
        // Ordinary synchronization still audits all source pages and memberships.
        var verified=await VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,previous.External,cancel,parallelPages:true).ConfigureAwait(false);
        if(verified)previous.FullAuditAt=DateTimeOffset.UtcNow;
        return verified;
    }
    private async Task<bool> VerifyUnitedSourcesAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedInputPages input,UnitedProof previous,string expectedExternal,CancellationToken cancel,Dictionary<Guid,double?>? ratings=null,Dictionary<string,UnitedPageProof>? updatedPages=null,UnitedFamilyInputs? family=null,IReadOnlyDictionary<string,string>? coldPages=null,bool parallelPages=false,IReadOnlyDictionary<string,UnitedPageProof>? scopedPages=null,HashSet<Guid>? scopedPageIds=null)
    {
        if(scopedPages is not null&&(family is null||scopedPageIds is null||coldPages is not null||parallelPages))return false;
        // Recovery is a complete authenticated audit, never a partial-page proof.
        if(family?.Recovering==true&&(scopedPages is not null||coldPages is not null||parallelPages||family.MetadataItems is not null))return false;
        var recoveryPages=family?.Recovering==true?new List<JsonElement>():null;
        long recoveryChars=0;
        if(!UnitedTrackedFilesMatch(previous,input)){input.Mark("unitedSourceFilesChanged");return false;}
        var phaseStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        var views=await GetHomeLibrariesAsync(origin,auth,uid,cancel).ConfigureAwait(false);
        input.Bind(expectedExternal,views);
        if(ViewsDigest(views)!=previous.Views){input.Mark("unitedSourceViewsChanged");return false;}
        input.Time("unitedSourceViews",phaseStarted);phaseStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        if(family?.Resume is { } familyResume)input.Resume=familyResume;
        // Recheck the current user-scoped source IDs and native personal inputs, including direct
        // library membership. No NFO projection, MAL import or history build.
        // On a changed direct-view page, the full reader consumes the verified
        // identical request rather than issuing it again within this exchange.
        if(coldPages is not null||parallelPages)
        {
            // Cold recovery verifies the complete native response (including
            // metadata), since a restart could have missed an event. Limit
            // loopback fan-out to three and keep the original fallback pages.
            foreach(var batch in previous.Pages.ToArray().Chunk(3))
            {
                input.Work("unitedSourcePagesRead",batch.Length);
                var checkedPages=await Task.WhenAll(batch.Select(async pair=>
                {
                    var query=coldPages is null?pair.Value.CheckPath:pair.Key;
                    using var page=await GetJsonAsync(origin,query,auth,cancel).ConfigureAwait(false);
                    var items=Get(page.RootElement,"Items");
                    var match=items.ValueKind==JsonValueKind.Array&&(coldPages is null||UnitedDigest(items.GetRawText())==coldPages[pair.Key])&&PageDigest(pair.Key,items)==pair.Value.Hash;
                    return (Path:pair.Key,Raw:query==pair.Key&&items.ValueKind==JsonValueKind.Array?page.RootElement.GetRawText():null,Match:match,NativeCount:pair.Value.StructureHash is not null&&items.ValueKind==JsonValueKind.Array?items.GetArrayLength():0,NativeIds:coldPages is not null&&pair.Value.StructureHash is not null?ReadNativePageIds(items):null);
                })).ConfigureAwait(false);
                foreach(var page in checkedPages)if(page.Raw is not null)input.Remember(page.Path,page.Raw);
                input.Work("unitedSourceNativeRowsRead",checkedPages.Sum(x=>x.NativeCount));
                if(checkedPages.Any(x=>!x.Match)){input.Mark("unitedSourcePageMismatch");input.Time("unitedSourcePages",phaseStarted);if(UnitedExternalStamp(uid)!=expectedExternal)input.Clear();return false;}
                // Cold recovery owns its deserialized comparison proof. Recreate
                // the optional index only from the actually verified response.
                if(coldPages is not null)foreach(var page in checkedPages)
                    if(previous.Pages[page.Path].StructureHash is not null)
                        previous.Pages[page.Path]=previous.Pages[page.Path] with {NativeIds=page.NativeIds};
            }
        }
        else foreach(var batch in (scopedPages??previous.Pages).Chunk(family is null?1:3))
        {
            input.Work("unitedSourcePagesRead",batch.Length);
            var replies=await Task.WhenAll(batch.Select(async pair=>
            {
                using var doc=await GetJsonAsync(origin,pair.Value.CheckPath,auth,cancel).ConfigureAwait(false);
                var items=Get(doc.RootElement,"Items");
                return (Path:pair.Key,Check:pair.Value,Items:items.ValueKind==JsonValueKind.Array?items.Clone():default,
                    Raw:pair.Key==pair.Value.CheckPath&&items.ValueKind==JsonValueKind.Array?doc.RootElement.GetRawText():null);
            })).ConfigureAwait(false);
            input.Work("unitedSourceNativeRowsRead",replies.Sum(x=>x.Check.StructureHash is not null&&x.Items.ValueKind==JsonValueKind.Array?x.Items.GetArrayLength():0));
            foreach(var (path,check,items,raw) in replies)
            {
            cancel.ThrowIfCancellationRequested();
            if(items.ValueKind!=JsonValueKind.Array){input.Clear();return false;}
            if(path==check.CheckPath)input.Remember(path,raw!);
            var hash=PageDigest(path,items);
            if(family is not null&&check.StructureHash is not null)
            {
                if(family.MetadataItems is null?PageDigest(path,items,ignorePrivate:true)!=check.StructureHash:MetadataStructureDigest(path,items)!=check.MetadataStructureHash){input.Mark("unitedFamilyPageStructureChanged");input.Clear();return false;}
                if(recoveryPages is not null)
                {
                    // Retain already fetched page arrays only for the exceptional
                    // recovery pass. A family may span earlier and later pages.
                    recoveryChars+=items.GetRawText().Length;
                    if(recoveryChars>16L*1024*1024){input.Mark("unitedFamilyRecoveryLimit");input.Clear();return false;}
                    recoveryPages.Add(items);
                }
                foreach(var item in items.EnumerateArray())
                {
                    if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!family.Seen.Add(id)||!previous.NativeRows.TryGetValue(id,out var old)){input.Clear();return false;}
                    var now=NativeProof(item,id);
                    if(now.Root!=old.Root||now.Type!=old.Type)
                    {input.Mark("unitedFamilyUnexpectedNativeChanged");input.Mark("unitedFamilyUnexpectedIdentityChanged");input.Clear();return false;}
                    var unexpectedPrivate=now.UserHash!=old.UserHash&&!family.Roots.Contains(now.Root);
                    if((family.Recovering||unexpectedPrivate)&&now.MetadataHash!=old.MetadataHash||
                        family.MetadataItems is not null&&!family.MetadataItems.Contains(id)&&now.MetadataHash!=old.MetadataHash)
                    {input.Mark("unitedFamilyUnexpectedNativeChanged");input.Mark("unitedFamilyUnexpectedMetadataChanged");input.Clear();return false;}
                    if(unexpectedPrivate)
                    {
                        input.Mark("unitedFamilyUnexpectedNativeChanged");input.Mark("unitedFamilyUnexpectedPrivateChanged");
                        family.UnexpectedRoots.Add(now.Root);
                        if(!family.Recovering){input.Clear();return false;}
                        if(family.UnexpectedRoots.Count>UnitedSourceClock.MaxPatchRoots){input.Mark("unitedFamilyRecoveryLimit");input.Clear();return false;}
                    }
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
        }
        if(recoveryPages is not null)
        {
            // All native pages, including those outside the journal, must have
            // been checked before any additional private scope is accepted.
            if(!family!.Seen.SetEquals(previous.NativeRows.Keys)){input.Mark("unitedFamilyRecoveryCoverageRejected");input.Clear();return false;}
            var known=previous.NativeRows.ToDictionary(x=>x.Key,x=>(x.Value.Root,x.Value.Type));
            var expanded=UnitedFamilyRecovery.Expand(family.Roots,family.UnexpectedRoots,known);
            if(expanded is null){input.Mark("unitedFamilyRecoveryLimit");input.Clear();return false;}
            if(family.UnexpectedRoots.Count>0)
            {
                // Re-select from this exact authenticated full audit, not a
                // second fetch or a mixture of different source generations.
                family.Roots.UnionWith(family.UnexpectedRoots);family.Selected.Clear();
                foreach(var items in recoveryPages)foreach(var item in items.EnumerateArray())
                {
                    cancel.ThrowIfCancellationRequested();
                    if(!Guid.TryParse(Text(Get(item,"Id")),out var id)||!expanded.Contains(id))continue;
                    family.Selected[id]=item.Clone();
                    if(Get(item,"UserData").ValueKind==JsonValueKind.Object)family.Ratings[id]=PersonalRating(item);else family.Ratings.Remove(id);
                }
                if(!expanded.SetEquals(family.Selected.Keys)){input.Mark("unitedFamilyRecoveryCoverageRejected");input.Clear();return false;}
                input.Work("unitedFamilyRecoveryExtraRoots",family.UnexpectedRoots.Count);
                input.Work("unitedFamilyRecoveryRows",expanded.Count);
            }
        }
        input.Time("unitedSourcePages",phaseStarted);phaseStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        // A batch is not an authorization grant. A normal audit compares every
        // physical path and membership digest. Scoped freshness checks compare
        // only selected rows, after the separate live access verifier.
        var membershipRows=scopedPages is null?previous.Memberships.AsEnumerable():previous.Memberships.Where(x=>family!.Selected.ContainsKey(x.Key));
        foreach(var batch in membershipRows.Chunk(192))
        {
            cancel.ThrowIfCancellationRequested();
            var ids=batch.Select(x=>x.Key).ToArray();var requested=ids.ToHashSet();
            input.Work("unitedSourceMembershipRows",ids.Length);
            var localStarted=System.Diagnostics.Stopwatch.GetTimestamp();
            var local=new Dictionary<Guid,BaseItem>();
            try
            {
                var items=_library.GetItemList(new InternalItemsQuery{ItemIds=ids,Recursive=true,EnableTotalRecordCount=false});
                foreach(var item in items)if(requested.Contains(item.Id))local.TryAdd(item.Id,item);
            }
            catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or NotSupportedException)
            {local.Clear();input.Mark("unitedSourceMembershipBatchRejected");}
            input.Time("unitedSourceMembershipBatch",localStarted);
            var physicalStarted=System.Diagnostics.Stopwatch.GetTimestamp();
            foreach(var (id,hash) in batch)
            {
                cancel.ThrowIfCancellationRequested();
                // Virtual items may be absent from the repository query.
                if(!local.TryGetValue(id,out var item))
                {
                    var at=System.Diagnostics.Stopwatch.GetTimestamp();
                    item=_library.GetItemById(id);input.Time("unitedSourceMembershipFallback",at);
                }
                if(item is null){input.Clear();return false;}
                var memberships=_library.GetCollectionFolders(item).Select(f=>f.Id.ToString("N")).ToArray();
                if(MembershipDigest(item.Path,memberships)!=hash){input.Mark("unitedSourceMembershipChanged");input.Clear();return false;}
                if(family?.Selected.ContainsKey(id)==true)family.PhysicalMemberships[id]=memberships;
            }
            input.Time("unitedSourceMembershipPhysical",physicalStarted);
        }
        input.Time("unitedSourceMembership",phaseStarted);phaseStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        // Resume/NextUp may contain episodes outside the root/season pages;
        // these must still be freshly checked by the existing authorized reader.
        var resume=family?.Resume??await ReadResumeAsync(origin,auth,uid,cancel).ConfigureAwait(false);input.Resume=resume;
        if(family is not null)
        {
            family.Resume=resume;
            if(scopedPages is null?family.Seen.Count!=previous.NativeRows.Count:!family.Seen.SetEquals(scopedPageIds!)){input.Clear();return false;}
        }
        else if(ResumeDigest(resume)!=previous.Resume){input.Mark("unitedSourceResumeChanged");if(UnitedExternalStamp(uid)!=expectedExternal)input.Clear();return false;}
        input.Time("unitedSourceResume",phaseStarted);phaseStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        var finalViews=await GetHomeLibrariesAsync(origin,auth,uid,cancel).ConfigureAwait(false);
        var (liveOrigin,liveAuth,liveUser)=await AuthenticatedUserAsync(caller,cancel).ConfigureAwait(false);
        if(liveOrigin!=origin||liveAuth!=auth||Guid.Parse(liveUser)!=scope.Profile)throw new UnauthorizedAccessException("United proof scope changed");
        var same=ViewsDigest(finalViews)==previous.Views&&UnitedExternalStamp(uid)==expectedExternal&&previous.Files.All(x=>UnitedFile(x.Key)==x.Value);
        // If a verified private patch cannot be applied, the full projection may
        // still reuse the authorized direct-view pages and resume result.
        input.Time("unitedSourceFinal",phaseStarted);if(!same)input.Mark("unitedSourceFinalChanged");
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
        return patch with {Proof=saved with {DiagnosticInputs=observation,SharedRevision=observation!.Clock.Shared,NfoIndependent=observation.Stamp(exceptSharedMetadata:true),NfoMalIndependent=observation.Stamp(exceptMal:true,exceptSharedMetadata:true)}};
    }
    private async Task<UnitedWatchlistPatch?> TryUnitedPrivatePatchCoreAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,UnitedInputPages input,IUnitedCatalogProof proof,UnitedPatchBaseline baseline,CancellationToken cancel)
    {
        if(proof is not UnitedProof previous)return null;
        var clock=UnitedSourceClock.Current(scope.Profile);
        if(!clock.Active){input.Mark("unitedPatchClockInactive");return null;}
        if(clock.Profile!=previous.ProfileRevision)input.Mark("unitedPatchProfileChanged");
        if(clock.Shared!=previous.SharedRevision)input.Mark("unitedPatchSharedChanged");
        if(clock.Native!=previous.NativeRevision)input.Mark("unitedPatchNativeChanged");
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
            {input.Mark("unitedPatchLanguage");return await TryUnitedLanguagePatchAsync(caller,origin,auth,uid,scope,input,previous,baseline,clock,cancel).ConfigureAwait(false);}
        if(clock.ManualWatchlist!=previous.ManualWatchlist&&previous.ManualIndependent is not null&&UnitedExternalStamp(uid,true)==previous.ManualIndependent)
            {input.Mark("unitedPatchWatchlist");return await TryUnitedWatchlistPatchAsync(caller,origin,auth,uid,scope,input,proof,cancel).ConfigureAwait(false);}
        if(previous.FamilyIndependent is not null&&UnitedExternalStamp(uid,exceptFamily:true)==previous.FamilyIndependent)
        {
            if(UnitedSourceClock.ChangedRoots(scope.Profile,previous.ProfileRevision,clock) is { } roots)
            {input.Mark("unitedPatchFamily");return await TryUnitedFamilyPatchAsync(caller,origin,auth,uid,scope,input,previous,baseline,clock,roots,cancel).ConfigureAwait(false);}
            input.Mark("unitedPatchFamilyRootsUnknown");
        }
        else input.Mark("unitedPatchFamilyIndependentMismatch");
        if(previous.NativeIndependent is null||clock.Native==previous.NativeRevision||UnitedExternalStamp(uid,exceptNativeRatings:true)!=previous.NativeIndependent){input.Mark("unitedPatchNoEligibleDomain");return null;}
        input.Mark("unitedPatchNativeRating");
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
