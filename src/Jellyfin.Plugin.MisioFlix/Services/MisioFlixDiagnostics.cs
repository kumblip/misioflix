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
    private static bool _enabled;
    private static long _generation, _errors;
    private static long _started;
    private static double _cpuStartMs;
    private static int[] _gcStart = new int[3];
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
        { "catalog", "shelf", "shelves", "recommendationCards", "recommendationGenres", "resume", "libraries", "collections", "viewingHistory", "pendingMal", "carouselFacts", "viewingStatistics", "localWatch", "overlays", "languageFlags", "languageRevision", "carouselLayout", "preferences", "watchlist", "ratingOffers", "historyIndex", "recommendationOptions", "recommendationWatchStatus", "nativeResume", "itemRating", "malStatus", "malResolve", "malItem", "itemDetails" };

    public static void SetEnabled(bool enabled)
    {
        lock (Gate) { if (_enabled != enabled) { _enabled = enabled; ResetLocked(); } }
    }
    public static void Reset() { lock (Gate) ResetLocked(); }
    private static void ResetLocked()
    {
        _generation++; _errors = 0; Samples.Clear(); Counts.Clear(); Errors.Clear(); Canceled.Clear(); TotalMs.Clear();
        _started = _enabled ? Stopwatch.GetTimestamp() : 0;
        if (_enabled)
        {
            _cpuStartMs = -1;
            try { using var process = Process.GetCurrentProcess(); _cpuStartMs = process.TotalProcessorTime.TotalMilliseconds; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            _gcStart = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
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
        lock (Gate) return _enabled && Allowed.Contains(operation) ? _generation : null;
    }
    public static void Complete(string operation, long generation, double ms, bool error)
    {
        lock (Gate)
        {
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
        lock (Gate) if (_enabled && generation == _generation && Allowed.Contains(operation))
            Canceled[operation] = Canceled.GetValueOrDefault(operation) + 1;
    }
    public static object Snapshot()
    {
        lock (Gate) return new { enabled = _enabled, sampleCapacityPerMetric = Capacity, apiErrors = _errors, process = ProcessSnapshot(),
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
public sealed class MisioFlixMeasureAttribute : Attribute, IAsyncActionFilter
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
        }
        finally
        {
            if (!canceled && !context.HttpContext.RequestAborted.IsCancellationRequested)
                MisioFlixDiagnostics.Complete(_operation, generation.Value, Stopwatch.GetElapsedTime(started).TotalMilliseconds, error);
            else MisioFlixDiagnostics.Cancel(_operation, generation.Value);
        }
    }
}
