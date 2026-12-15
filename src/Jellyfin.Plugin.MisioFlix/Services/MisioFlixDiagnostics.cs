using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Jellyfin.Plugin.MisioFlix.Services;

// Process-local, opt-in aggregate metrics. No URLs, IDs, tokens or payloads.
public static class MisioFlixDiagnostics
{
    private const int Capacity = 256;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Queue<double>> Samples = new();
    private static readonly Dictionary<string, long> Counts = new();
    private static readonly Dictionary<string, long> Errors = new(), Canceled = new();
    private static readonly Dictionary<string, double> TotalMs = new();
    private static readonly Dictionary<string, long> WorkCounts = new();
    private static readonly HashSet<string> AllowedWork = new(StringComparer.Ordinal)
    { "unitedFamilyRecoveryExtraRoots", "unitedFamilyRecoveryRows", "unitedFamilyAccessCandidateRows", "unitedSourcePagesRead", "unitedSourceNativeRowsRead", "unitedSourceMembershipRows", "unitedFamilyAffectedRoots", "unitedFamilyAffectedRows", "unitedFamilyScopedPages", "unitedFamilySkippedPages", "unitedFamilyProjectedRows", "unitedProjectionDecorationHits", "unitedProjectionDecorationReads", "unitedResponseRows", "unitedResponseChangedRows", "unitedResponseRemovedRows", "unitedResponseHeaderEdits", "unitedResponseCarouselViews", "unitedStartupLocalCalls", "unitedStartupLocalSkipped", "unitedStartupPhysicalCalls", "unitedStartupCollectionCalls", "unitedStartupDirectEdges", "unitedStartupRows", "unitedStartupReferencesCount", "watchlistPlans", "watchlistNoPlanImports", "watchlistReconcileRoots", "watchlistMapScans", "watchlistMappedRoots", "watchlistCandidates", "watchlistEmptyCandidates", "watchlistSeasonRows", "watchlistSkippedSeasons", "watchlistSharedCatalog", "watchlistTargetedRoots" };
    private static bool _enabled;
    private static long _generation, _errors;
    private static long _started;
    private static System.Threading.Timer? _expiry;
    private static DateTimeOffset? _startedUtc, _stoppedUtc;
    private static string? _stopReason;
    private static object? _finalProcess;
    private static readonly TimeSpan Limit = TimeSpan.FromHours(1);
    private static double _cpuStartMs;
    private static int[] _gcStart = new int[3];
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
        { "unitedHttpAction", "unitedHttpResult", "unitedFamilyAccessPolicy", "unitedFamilyAccessViews", "unitedFamilyAccessReferences", "unitedFamilyAccessIds", "unitedFamilyAccessRelations", "unitedFamilyAccessDirectScope", "unitedFamilyAccessLocalLookup", "unitedFamilyAccessPhysicalLookup", "unitedFamilyAccessCollectionLookup", "unitedFamilyAccessScopedIds", "unitedFamilyAccessBadges", "unitedFamilyAccessFinalPolicy", "unitedFamilyScopedAccess", "unitedFamilyScopedVerified", "unitedFamilyScopedFallback", "unitedFamilyScopedIndexUnavailable", "unitedFamilyScopedIneligible", "unitedSourceMembershipBatchRejected", "unitedSourceMembershipPhysical", "unitedSourceMembershipBatch", "unitedSourceMembershipFallback", "unitedSaveGate", "unitedSaveOpen", "unitedSaveDelta", "unitedSaveFull", "unitedSaveSplitHeader", "unitedSaveProfile", "unitedSaveRows", "unitedSaveHeader", "unitedSaveCarousels", "unitedSaveEvidence", "unitedSaveCommit", "unitedProjectionSuperseded", "unitedFamilyGenerationRace", "unitedFamilyPageStructureChanged", "unitedFamilyUnexpectedNativeChanged", "unitedFamilyUnexpectedIdentityChanged", "unitedFamilyUnexpectedMetadataChanged", "unitedFamilyUnexpectedPrivateChanged", "unitedFamilyRecoveryAttempt", "unitedFamilyRecoveryLimit", "unitedFamilyRecoveryCoverageRejected", "unitedFamilyRecoveryRejected", "unitedFamilyRecoveryVerified", "unitedFamilyRecoveryPrepared", "unitedExternalUnavailable", "unitedExternalBaselineUnknown", "unitedExternalSharedChanged", "unitedExternalProfileChanged", "unitedExternalNativeChanged", "unitedExternalMalLinkChanged", "unitedExternalMalArchiveChanged", "unitedExternalLanguageChanged", "unitedExternalConfigChanged", "unitedExternalCarouselChanged", "unitedExternalResumeFilesChanged", "unitedTrackedDirectoryChanged", "unitedTrackedNfoChanged", "unitedTrackedMediaChanged", "unitedPatchClockInactive", "unitedPatchProfileChanged", "unitedPatchSharedChanged", "unitedPatchNativeChanged", "unitedPatchFamilyRootsUnknown", "unitedPatchFamilyIndependentMismatch", "unitedRequestNoRevision", "unitedRequestWithRevision", "unitedRequestStartup", "unitedRequestFresh", "unitedRequestFullCheck", "unitedStartupDirectScope", "unitedStartupLocalLookup", "unitedStartupPhysicalLookup", "unitedStartupCollectionLookup", "unitedProofExternal", "unitedProofExternalMismatch", "unitedSourceFilesChanged", "unitedSourceViewsChanged", "unitedSourceViews", "unitedSourcePageMismatch", "unitedSourcePages", "unitedSourceMembershipChanged", "unitedSourceMembership", "unitedSourceResumeChanged", "unitedSourceResume", "unitedSourceFinal", "unitedSourceFinalChanged", "unitedPatchLanguage", "unitedPatchWatchlist", "unitedPatchFamily", "unitedPatchNoEligibleDomain", "unitedPatchNativeRating", "unitedFamilyExternalChanged", "unitedFamilyRootsOrClock", "unitedFamilyRowScope", "unitedFamilySourcesRejected", "unitedFamilySelectionRejected", "unitedExternalStamp", "unitedResponseFull", "unitedResponseDelta", "unitedResponseUnchanged", "unitedScopeWait", "unitedSqliteBusy", "unitedSqliteReadOnly", "unitedSqliteCorrupt", "unitedSqliteFull", "unitedSqliteCannotOpen", "unitedSqliteConstraint", "unitedSqliteOther", "unitedDiskIoFailed", "unitedDiskDataFailed", "unitedSaveOpenFailed", "unitedSaveHeaderFailed", "unitedSaveRowsFailed", "unitedSaveCarouselFailed", "unitedSaveEvidenceFailed", "unitedSaveCommitFailed", "unitedProofRejected", "unitedProofAbsent", "unitedColdPatchRejected", "unitedPrivatePatchApplied", "unitedPrivatePatchRejected", "unitedStartupRamMiss", "unitedStartupRamHeadMiss", "unitedStartupRamHit", "unitedDiskReadOk", "unitedAuth", "unitedIdentity", "unitedStartupPolicy", "unitedStartupViews", "unitedStartupReferences", "unitedStartupIds", "unitedStartupRelations", "unitedStartupScopedIds", "unitedStartupBadges", "unitedStartupFinalPolicy", "unitedDiskOpenFailed", "unitedDiskProfileFailed", "unitedDiskMissingFile", "unitedDiskMissingProfile", "unitedDiskHeaderFailed", "unitedDiskRowsFailed", "unitedDiskValidationFailed", "unitedDiskRevisionMismatch", "unitedStartupNoSnapshot", "unitedStartupDenied", "unitedStartupHeadChanged", "unitedSaveFailed", "unitedStartupDisk", "unitedStartupAccess", "unitedStartupServed", "unitedStartupRejected", "unitedColdPatch", "unitedSync", "unitedStorage", "unitedDiskRead", "unitedColdReuse", "unitedColdRejected", "unitedEvidenceMissing", "unitedEvidenceCreated", "unitedProjection", "unitedProjectionSetup", "unitedProjectionMedia", "unitedProjectionShelves", "unitedProjectionImport", "unitedProjectionFacts", "unitedProjectionResume", "unitedProjectionWatch", "unitedProjectionLocalWatch", "unitedProjectionRelations", "unitedProjectionBadges", "unitedProjectionPending", "unitedProjectionRows", "unitedProjectionFinal", "unitedProjectionEvidence", "unitedBuild", "unitedSave", "unitedSaveDeferred", "unitedSaveDeferredCompleted", "unitedSaveDeferredRejected", "unitedSaveDeferredSuperseded", "catalog", "catalogAuthorization", "catalogViews", "catalogQuery", "catalogProjection", "shelf", "shelves", "recommendationCards", "libraryCards", "recommendationGenres", "resume", "libraries", "collections", "viewingHistory", "pendingMal", "carouselFacts", "finishFacts", "viewingStatistics", "localWatch", "overlays", "languageFlags", "languageRevision", "carouselLayout", "preferences", "watchlist", "watchlistArchive", "watchlistMapping", "watchlistMappingQuery", "watchlistMappingMembership", "watchlistMappingNfo", "watchlistIndexReuse", "watchlistIndexBuild", "watchlistIndexDelta", "ratingOffers", "historyIndex", "recommendationOptions", "recommendationWatchStatus", "recommendationWatchResume", "recommendationWatchQuery", "recommendationWatchProjection", "nativeResume", "actualResume", "itemRating", "malStatus", "malResolve", "malItem", "itemDetails" };

    public static void SetEnabled(bool enabled)
    {
        lock (Gate)
        {
            ExpireLocked();
            // Explicit disable-and-clear also discards a previously captured report.
            if (!enabled || !_enabled) { _enabled = enabled; ResetLocked(); }
        }
    }
    public static void Reset() { lock (Gate) { ExpireLocked(); ResetLocked(); } }
    public static object StopAndSnapshot()
    {
        lock (Gate) { ExpireLocked(); StopLocked("user"); return SnapshotLocked(); }
    }
    private static void ExpireLocked()
    {
        if (_enabled && Stopwatch.GetElapsedTime(_started) >= Limit) StopLocked("time-limit");
    }
    private static void StopLocked(string reason)
    {
        if (!_enabled) return;
        _finalProcess = ProcessSnapshot();
        _enabled = false; _generation++; _stoppedUtc = DateTimeOffset.UtcNow; _stopReason = reason;
        _expiry?.Dispose(); _expiry = null;
    }
    private static void ResetLocked()
    {
        _expiry?.Dispose(); _expiry = null; _finalProcess = null; _startedUtc = _stoppedUtc = null; _stopReason = null;
        _generation++; _errors = 0; Samples.Clear(); Counts.Clear(); Errors.Clear(); Canceled.Clear(); TotalMs.Clear(); WorkCounts.Clear();
        _started = _enabled ? Stopwatch.GetTimestamp() : 0;
        if (_enabled)
        {
            _cpuStartMs = -1;
            try { using var process = Process.GetCurrentProcess(); _cpuStartMs = process.TotalProcessorTime.TotalMilliseconds; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            _gcStart = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
            _startedUtc = DateTimeOffset.UtcNow;
            var generation = _generation;
            _expiry = new System.Threading.Timer(_ => { lock (Gate) { if (_enabled && generation == _generation) StopLocked("time-limit"); } }, null, Limit, System.Threading.Timeout.InfiniteTimeSpan);
        }
    }
    private static object? ProcessSnapshot()
    {
        if (!_enabled || _started == 0 || _cpuStartMs < 0) return null;
        try
        {
        using var process = Process.GetCurrentProcess();
        var elapsed = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
        var cpu = Math.Max(0, process.TotalProcessorTime.TotalMilliseconds - _cpuStartMs);
        var gc = GC.GetGCMemoryInfo();
        return new { elapsedMs = elapsed, cpuMs = cpu,
            cpuPercentOfOneCore = elapsed > 0 ? cpu * 100 / elapsed : 0,
            logicalCores = Environment.ProcessorCount, workingSetBytes = process.WorkingSet64,
            privateMemoryBytes = process.PrivateMemorySize64, managedBytes = GC.GetTotalMemory(false),
            gcHeapBytes = gc.HeapSizeBytes, gcFragmentedBytes = gc.FragmentedBytes,
            gcCollections = Enumerable.Range(0,3).Select(i => GC.CollectionCount(i) - _gcStart[i]).ToArray(),
            threadPoolThreads = System.Threading.ThreadPool.ThreadCount,
            threadPoolPendingWork = System.Threading.ThreadPool.PendingWorkItemCount };
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }
    public static long? Begin(string operation)
    {
        lock (Gate) { ExpireLocked(); return _enabled && Allowed.Contains(operation) ? _generation : null; }
    }
    public static void Complete(string operation, long generation, double ms, bool error)
    {
        lock (Gate)
        {
            ExpireLocked();
            if (!_enabled || generation != _generation || !Allowed.Contains(operation)) return;
            if (error) { _errors++; Errors[operation] = Errors.GetValueOrDefault(operation) + 1; return; }
            if (!double.IsFinite(ms) || ms < 0) return;
            if (!Samples.TryGetValue(operation, out var queue)) Samples[operation] = queue = new Queue<double>(Capacity);
            if (queue.Count == Capacity) queue.Dequeue();
            queue.Enqueue(ms);
            Counts[operation] = Counts.GetValueOrDefault(operation) + 1;
            TotalMs[operation] = TotalMs.GetValueOrDefault(operation) + ms;
        }
    }
    public static void Cancel(string operation, long generation)
    {
        lock (Gate)
        {
            ExpireLocked();
            if (_enabled && generation == _generation && Allowed.Contains(operation))
                Canceled[operation] = Canceled.GetValueOrDefault(operation) + 1;
        }
    }
    public static void CountWork(long generation, params (string Name, long Count)[] counts)
    {
        lock (Gate)
        {
            ExpireLocked();
            if (!_enabled || generation != _generation) return;
            foreach (var (name, count) in counts)
                if (count >= 0 && AllowedWork.Contains(name)) WorkCounts[name] = WorkCounts.GetValueOrDefault(name) + count;
        }
    }
    public static object Snapshot()
    {
        lock (Gate) { ExpireLocked(); return SnapshotLocked(); }
    }
    private static object SnapshotLocked()
    {
        return new { enabled = _enabled, startedUtc = _startedUtc, stoppedUtc = _stoppedUtc, stopReason = _stopReason, sampleCapacityPerMetric = Capacity, apiErrors = _errors, process = _enabled ? ProcessSnapshot() : _finalProcess,
            workCounts = new Dictionary<string, long>(WorkCounts),
            operations = Allowed.OrderBy(x => x).Select(operation => new { operation, success = Counts.GetValueOrDefault(operation), errors = Errors.GetValueOrDefault(operation), canceled = Canceled.GetValueOrDefault(operation), totalSuccessMs = TotalMs.GetValueOrDefault(operation) }).ToArray(),
            metrics = Samples.OrderBy(pair => pair.Key).Select(pair => {
                var values = pair.Value.OrderBy(v => v).ToArray();
                return new { operation = pair.Key, totalCount = Counts[pair.Key], sampleCount = values.Length,
                    meanMs = values.Average(), maxMs = values[^1], p95Ms = values[(int)Math.Ceiling(values.Length * .95) - 1] };
            }).ToArray() };
    }
}

// Runs only on explicitly annotated, authenticated controller actions. Does not
// modify results, catch application errors, or add work when disabled beyond a lock.
[AttributeUsage(AttributeTargets.Method)]
public sealed class MisioFlixMeasureAttribute : Attribute, IAsyncActionFilter, IAsyncResultFilter
{
    private readonly string _operation;
    public MisioFlixMeasureAttribute(string operation) => _operation = operation;
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var generation = MisioFlixDiagnostics.Begin(_operation);
        if (generation is null) { await next(); return; }
        var started = Stopwatch.GetTimestamp();
        bool error = true;
        bool canceled = false;
        try
        {
            var result = await next();
            if (result.Canceled || context.HttpContext.RequestAborted.IsCancellationRequested) { canceled = true; return; }
            error = result.Exception is not null || (result.Result is IStatusCodeActionResult status && status.StatusCode >= 400);
            if(!error&&!context.HttpContext.Response.HasStarted)
            {
                // Per-response correlation, not an identifier. No payload or server internals.
                var value="mf-action;dur="+Stopwatch.GetElapsedTime(started).TotalMilliseconds.ToString("0.0",System.Globalization.CultureInfo.InvariantCulture);
                var headers=context.HttpContext.Response.Headers;
                var previous=headers["Server-Timing"].ToString();
                headers["Server-Timing"]=string.IsNullOrEmpty(previous)?value:previous+", "+value;
            }
        }
        finally
        {
            if (!canceled && !context.HttpContext.RequestAborted.IsCancellationRequested)
                MisioFlixDiagnostics.Complete(_operation, generation.Value, Stopwatch.GetElapsedTime(started).TotalMilliseconds, error);
            else MisioFlixDiagnostics.Cancel(_operation, generation.Value);
        }
    }
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if(_operation!="unitedHttpAction"){await next();return;}
        var generation=MisioFlixDiagnostics.Begin("unitedHttpResult");
        if(generation is null){await next();return;}
        var started=Stopwatch.GetTimestamp();bool error=true,canceled=false;
        try{var result=await next();canceled=result.Canceled||context.HttpContext.RequestAborted.IsCancellationRequested;error=result.Exception is not null||context.HttpContext.Response.StatusCode>=400;}
        finally
        {
            if(canceled||context.HttpContext.RequestAborted.IsCancellationRequested)MisioFlixDiagnostics.Cancel("unitedHttpResult",generation.Value);
            else MisioFlixDiagnostics.Complete("unitedHttpResult",generation.Value,Stopwatch.GetElapsedTime(started).TotalMilliseconds,error);
        }
    }
}
