namespace Jellyfin.Plugin.MisioFlix.Services;

// A process-local invalidation clock, not a permission grant and not a durable
// revision. A restart, lost listener, overflow, or unknown mutation invalidates
// the proof and falls back to the full projection. Only IDs are retained.
internal static class UnitedSourceClock
{
    internal readonly record struct Stamp(bool Active,long Shared,long Profile,long Native,long NonManual,long ManualWatchlist,long History);
    private static readonly object Gate=new();
    private static readonly Dictionary<Guid,long> Profiles=new();
    private static readonly Dictionary<Guid,long> NativeProfiles=new();
    private static readonly Dictionary<Guid,long> NonManualProfiles=new();
    private static readonly Dictionary<Guid,long> ManualWatchlists=new();
    private static readonly Dictionary<Guid,long> HistoryProfiles=new();
    private static readonly Dictionary<Guid,Dictionary<Guid,long>> RootChanges=new();
    private static readonly Dictionary<Guid,long> UnknownChanges=new();
    private static void ClearProfiles(){RootChanges.Clear();UnknownChanges.Clear();Profiles.Clear();NativeProfiles.Clear();NonManualProfiles.Clear();ManualWatchlists.Clear();HistoryProfiles.Clear();}
    // Keep global invalidation semantics, but distinguish bounded, identified
    // item updates from structural, permission and unknown events.
    private static readonly Dictionary<Guid,long> MetadataChanges=new();
    private static long unknownShared;
    private static long shared,sequence;
    internal const int MaxPatchRoots=256;
    internal const int MaxPatchRows=4096;
    internal const int MaxMetadataItems=1024;
    private static readonly string ProcessId=Guid.NewGuid().ToString("N");
    private static long sharedNotice;
    private static readonly Dictionary<Guid,long> ProfileNotices=new();
    // Derived publications must not cause another background source rebuild.
    private static long backgroundShared;
    private static readonly Dictionary<Guid,long> BackgroundProfiles=new();
    internal static string BackgroundTicket(Guid id){lock(Gate)return $"{ProcessId}:{backgroundShared}:{BackgroundProfiles.GetValueOrDefault(id)}";}
    private static TaskCompletionSource<bool> pulse=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal sealed record Notification(string Revision,string AccessRevision);
    internal sealed record JournalEntry(string Epoch,long Sequence,DateTimeOffset At,string Kind,Guid Profile,Guid Item);
    private static readonly Queue<JournalEntry> Journal=new();
    private const int JournalLimit=4096;
    private static long journalVersion;
    internal static (long Version,JournalEntry[] Entries) JournalSnapshot(){lock(Gate)return(journalVersion,Journal.ToArray());}
    internal static void RestoreJournal(IEnumerable<JournalEntry> entries)
    {
        lock(Gate){foreach(var entry in entries.TakeLast(JournalLimit))Journal.Enqueue(entry);while(Journal.Count>JournalLimit)Journal.Dequeue();}
        // The previous process may have missed changes while stopped. Historical
        // entries are durable audit/recovery hints, never a recovered access proof.
    }
#if UNITED_ENGINE_DEVELOPMENT
    // All source notifications invalidate a captured host observation. Derived
    // publications do not alter source coverage; timed reads still check the
    // actual next boundary. This epoch is intentionally global and volatile.
    private static object EngineObservationEpoch=new();
    internal static Func<bool>? CaptureEngineObservationGuard()
    {
        var epoch=Volatile.Read(ref EngineObservationEpoch);
        bool Current()=>Volatile.Read(ref active)&&ReferenceEquals(Volatile.Read(ref EngineObservationEpoch),epoch);
        return Current()?Current:null;
    }
#endif
    private static void Notice(string kind,Guid profile=default,Guid item=default)
    {
#if UNITED_ENGINE_DEVELOPMENT
        if(kind is not ("united-prepared" or "united-background" or "carousel-time"))
            Volatile.Write(ref EngineObservationEpoch,new object());
#endif
        var version=++sequence;
        if(profile==Guid.Empty)sharedNotice=version;
        else if(ProfileNotices.Count>=256&&!ProfileNotices.ContainsKey(profile)){ProfileNotices.Clear();sharedNotice=version;}
        else ProfileNotices[profile]=version;
        if(kind is not ("united-prepared" or "carousel-time" or "united-background"))
        {
            if(profile==Guid.Empty)backgroundShared=version;
            else if(BackgroundProfiles.Count>=256&&!BackgroundProfiles.ContainsKey(profile)){BackgroundProfiles.Clear();backgroundShared=version;}
            else BackgroundProfiles[profile]=version;
        }
        Journal.Enqueue(new(ProcessId,version,DateTimeOffset.UtcNow,kind,profile,item));
        while(Journal.Count>JournalLimit)Journal.Dequeue();journalVersion++;
        var previous=pulse;pulse=new(TaskCreationOptions.RunContinuationsAsynchronously);previous.TrySetResult(true);
    }
    internal static void NotifyProfile(Guid id,string kind="mal"){lock(Gate)Notice(kind,id);}
    internal static void NotifyShared(string kind="language"){lock(Gate)Notice(kind);}
    internal static Notification Ticket(Guid id)
    {
        lock(Gate)return new($"{ProcessId}:{sharedNotice}:{ProfileNotices.GetValueOrDefault(id)}",$"{ProcessId}:{unknownShared}");
    }
    internal static Task<bool> WaitForNotificationAsync(Guid id,string revision,TimeSpan timeout,CancellationToken cancel)
    {
        lock(Gate)
        {
            if(Ticket(id).Revision!=revision)return Task.FromResult(true);
            return WaitPulseAsync(pulse.Task,timeout,cancel);
        }
        static async Task<bool> WaitPulseAsync(Task signal,TimeSpan timeout,CancellationToken cancel)
        {try{await signal.WaitAsync(timeout,cancel).ConfigureAwait(false);return true;}catch(TimeoutException){return false;}}
    }
    private static bool active;
    internal static void SetActive(bool value)
    {
        lock(Gate){active=value;shared=unknownShared=++sequence;MetadataChanges.Clear();ClearProfiles();ProfileNotices.Clear();BackgroundProfiles.Clear();Notice(value?"start":"stop");}
    }
    internal static void TouchShared(string kind="structure"){lock(Gate){shared=unknownShared=++sequence;MetadataChanges.Clear();Notice(kind);}}
    internal static void TouchMetadata(Guid id)
    {
        lock(Gate)
        {
            if(id==Guid.Empty||!MetadataChanges.ContainsKey(id)&&MetadataChanges.Count>=4096){TouchShared();return;}
            MetadataChanges[id]=shared=++sequence;Notice("metadata",item:id);
        }
    }
    internal static HashSet<Guid>? ChangedMetadata(long since,Stamp expected,Guid profile)
    {
        lock(Gate)
        {
            if(!active||Current(profile)!=expected||unknownShared>since)return null;
            var ids=MetadataChanges.Where(x=>x.Value>since).Select(x=>x.Key).ToHashSet();
            return ids.Count<=MaxMetadataItems?ids:null;
        }
    }
    internal static void TouchProfile(Guid id,Guid root=default)
    {
        lock(Gate)
        {
            if(id==Guid.Empty){TouchShared();return;}
            if(!Profiles.ContainsKey(id)&&Profiles.Count>=256){ClearProfiles();TouchShared();}
            Profiles[id]=NonManualProfiles[id]=HistoryProfiles[id]=++sequence;
            RecordRoot(id,root,sequence);Notice("history",id,root);
        }
    }
    internal static void TouchNativeProfile(Guid id,Guid root=default)
    {
        lock(Gate)
        {
            if(id==Guid.Empty){TouchShared();return;}
            if(!Profiles.ContainsKey(id)&&Profiles.Count>=256){ClearProfiles();TouchShared();}
            var stamp=++sequence;Profiles[id]=stamp;NativeProfiles[id]=stamp;NonManualProfiles[id]=stamp;
            RecordRoot(id,root,stamp);Notice("native",id,root);
        }
    }
    internal static void TouchManualWatchlist(Guid id,Guid root=default)
    {
        lock(Gate)
        {
            if(id==Guid.Empty){TouchShared();return;}
            if(!Profiles.ContainsKey(id)&&Profiles.Count>=256){ClearProfiles();TouchShared();}
            Profiles[id]=ManualWatchlists[id]=++sequence;
            RecordRoot(id,root,sequence);Notice("watchlist",id,root);
        }
    }
    internal static void TouchImportedWatchlist(Guid id,IReadOnlySet<Guid> roots)
    {
        lock(Gate)
        {
            if(id==Guid.Empty){TouchShared();return;}
            if(!Profiles.ContainsKey(id)&&Profiles.Count>=256){ClearProfiles();TouchShared();}
            var stamp=++sequence;Profiles[id]=NonManualProfiles[id]=stamp;
            foreach(var root in roots){RecordRoot(id,root,stamp);Notice("import-plan",id,root);}
            if(roots.Count==0)Notice("import-plan",id);
        }
    }
    private static void RecordRoot(Guid profile,Guid root,long stamp)
    {
        if(root==Guid.Empty){UnknownChanges[profile]=stamp;return;}
        if(!RootChanges.TryGetValue(profile,out var roots))RootChanges[profile]=roots=new();
        if(!roots.ContainsKey(root)&&roots.Count>=4096){roots.Clear();UnknownChanges[profile]=stamp;}
        roots[root]=stamp;
    }
    internal static HashSet<Guid>? ChangedRoots(Guid profile,long since,Stamp expected)
    {
        lock(Gate)
        {
            if(!active||Current(profile)!=expected||UnknownChanges.GetValueOrDefault(profile)>since)return null;
            var roots=RootChanges.TryGetValue(profile,out var found)?found.Where(x=>x.Value>since).Select(x=>x.Key).ToHashSet():new HashSet<Guid>();
            // A missing event identity or an excessively large family is never
            // treated as a proof that the rest of the profile is unchanged.
            return roots.Count is >0 and <=MaxPatchRoots?roots:null;
        }
    }
    internal static Stamp Current(Guid id){lock(Gate)return new(active,shared,Profiles.GetValueOrDefault(id),NativeProfiles.GetValueOrDefault(id),NonManualProfiles.GetValueOrDefault(id),ManualWatchlists.GetValueOrDefault(id),HistoryProfiles.GetValueOrDefault(id));}
}

// Resume order is view state. A root is a projection dependency only when its
// own entries (including hidden/visible state) differ, not when another entry
// changes its position in the global list.
internal static class UnitedResumeDependencies
{
    internal static HashSet<Guid> Changed(IEnumerable<(Guid Root,string Value)> before,IEnumerable<(Guid Root,string Value)> after)
    {
        static Dictionary<Guid,string[]> Index(IEnumerable<(Guid Root,string Value)> values)=>values.GroupBy(x=>x.Root).ToDictionary(g=>g.Key,g=>g.Select(x=>x.Value).OrderBy(x=>x,StringComparer.Ordinal).ToArray());
        var old=Index(before);var current=Index(after);
        return old.Keys.Concat(current.Keys).Distinct().Where(id=>!old.TryGetValue(id,out var left)||!current.TryGetValue(id,out var right)||!left.SequenceEqual(right,StringComparer.Ordinal)).ToHashSet();
    }
}

// A MAL entry may map to more than one Jellyfin root; callers resolve every
// changed ID against the authorized mapping, never a global account cache.
internal static class UnitedMalDependencies
{
    internal static bool AcceptObservation(int id,DateTimeOffset at,IReadOnlyDictionary<int,DateTimeOffset>? confirmations)
        =>confirmations is null||!confirmations.TryGetValue(id,out var confirmed)||at>confirmed;
    internal static HashSet<int> Changed(IReadOnlyDictionary<int,string> before,IReadOnlyDictionary<int,string> after)
        =>before.Keys.Concat(after.Keys).Distinct().Where(id=>before.GetValueOrDefault(id)!=after.GetValueOrDefault(id)).ToHashSet();
}

// Page selection is a freshness optimization only, never an access proof.
// A complete, disjoint index is required; any ambiguity takes the original path.
internal static class UnitedFamilyPagePlan
{
    internal static HashSet<string>? Select(IReadOnlyDictionary<string,Guid[]?> pages,IReadOnlySet<Guid> known,IReadOnlySet<Guid> affected)
    {
        if(affected.Count==0||!affected.IsSubsetOf(known)||pages.Count==0)return null;
        var seen=new HashSet<Guid>();var selected=new HashSet<string>(StringComparer.Ordinal);
        foreach(var (path,ids) in pages)
        {
            if(ids is null)return null;
            foreach(var id in ids)
            {
                if(id==Guid.Empty||!known.Contains(id)||!seen.Add(id))return null;
                if(affected.Contains(id))selected.Add(path);
            }
        }
        return seen.SetEquals(known)&&selected.Count>0?selected:null;
    }
}

// Recovery may enlarge the private scope only to existing, complete families.
// This helper does not grant access or accept structural mutations.
internal static class UnitedFamilyRecovery
{
    internal static HashSet<Guid>? Expand(IReadOnlySet<Guid> original,IReadOnlySet<Guid> discovered,
        IReadOnlyDictionary<Guid,(Guid Root,string Type)> known)
    {
        var roots=new HashSet<Guid>(original);roots.UnionWith(discovered);
        if(roots.Count is 0 or >UnitedSourceClock.MaxPatchRoots)return null;
        foreach(var root in roots)
            if(root==Guid.Empty||!known.TryGetValue(root,out var row)||row.Root!=root||row.Type is not ("Movie" or "Series"))return null;
        var affected=new HashSet<Guid>();
        foreach(var (id,row) in known)
        {
            if(!roots.Contains(row.Root))continue;
            if(id==Guid.Empty||row.Type is not ("Movie" or "Series" or "Season")||
                (id==row.Root?row.Type=="Season":row.Type!="Season")||
                (row.Type=="Season"&&known[row.Root].Type!="Series"))return null;
            affected.Add(id);
            if(affected.Count>UnitedSourceClock.MaxPatchRows)return null;
        }
        return roots.IsSubsetOf(affected)?affected:null;
    }
}
