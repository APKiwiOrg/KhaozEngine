using System;
using System.Collections.Generic;
using System.Runtime;
using System.Runtime.CompilerServices;

namespace KhaozEngine.Tests;

/// <summary>Protects synchronous allocation counters from collection-time allocation-context reconciliation.
/// The budget is process-wide, so a window opens only in a collection that runs alone, and the assembly reports
/// through <see cref="SerializedReportingTestFramework"/> so no reporter backlog drains into it.</summary>
internal sealed class AllocationRegion : IDisposable
{
    internal const long DefaultBudget = 4 * 1024 * 1024;
    const int MostOpenings = 4;

    static readonly object StartGate = new();
    readonly string description;
    readonly long budget;
    long processBefore, threadBefore, reportedBefore;
    int gen0, gen1, gen2;
    bool active;

    /// <summary>Runs between the last counter and the end of the region, for the tests of this class.</summary>
    internal Action? Closing { get; set; }

    AllocationRegion(string description, long budget)
    {
        this.description = description;
        this.budget = budget;
    }

    internal static AllocationRegion Start(string description, long totalSize = DefaultBudget, bool enabled = true,
        Action? opened = null)
    {
        var region = new AllocationRegion(description, totalSize);
        if (!enabled) return region;
        if (!CollectionIsolation.RunsAlone)
            throw new AllocationMeasurementException(AllocationMeasurementRefusal.CollectionNotIsolated, description,
                $"{description}: allocation measurement must run in a collection defined with " +
                "DisableParallelization = true, in an assembly that imports test-shared/AllocationMeasurement.props. " +
                "The no-GC budget is process-wide, so a concurrent test invalidates the window.");
        for (int openings = 1; ; openings++)
        {
            Open(description, totalSize);
            opened?.Invoke();
            // The collection above can queue pool trimming and finish unloading collectible types.
            GC.WaitForPendingFinalizers();
            RefillRuntimeCaches();
            region.ReadCounters();
            // Any collection since the opening, such as one by a finalizer, has ended the region before the window.
            if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion) break;
            if (openings == MostOpenings)
                throw new AllocationMeasurementException(AllocationMeasurementRefusal.RegionEnded, description,
                    $"{description}: allocation measurement could not start because collections ended its no-GC region " +
                    $"{openings} times before the window opened.")
                { Budget = totalSize };
        }
        region.active = true;
        return region;
    }

    static void Open(string description, long totalSize)
    {
        lock (StartGate)
        {
            // A failed nested runtime start can discard the outer region's bookkeeping.
            if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
                throw new AllocationMeasurementException(AllocationMeasurementRefusal.RegionAlreadyActive, description,
                    $"{description}: allocation measurement could not start because another no-GC region is active.")
                { Budget = totalSize };
            NativeImports.Link();
            bool started;
            try { started = GC.TryStartNoGCRegion(totalSize, disallowFullBlockingGC: false); }
            catch (InvalidOperationException error)
            {
                throw new AllocationMeasurementException(AllocationMeasurementRefusal.RuntimeStartFailed, description,
                    $"{description}: allocation measurement could not start its no-GC region. {error.Message}", error)
                { Budget = totalSize, RuntimeReason = error.Message };
            }
            if (!started)
                throw new AllocationMeasurementException(AllocationMeasurementRefusal.BudgetReservationFailed, description,
                    $"{description}: allocation measurement could not reserve its {totalSize}-byte process-wide no-GC budget.")
                { Budget = totalSize };
        }
    }

    void ReadCounters()
    {
        gen0 = GC.CollectionCount(0);
        gen1 = GC.CollectionCount(1);
        gen2 = GC.CollectionCount(2);
        reportedBefore = ReportedMessages();
        processBefore = GC.GetTotalAllocatedBytes(precise: true);
        threadBefore = GC.GetAllocatedBytesForCurrentThread();
    }

    static long ReportedMessages() => SerializedMessageBus.AssemblyDelivered ?? 0;

    // A type unload drops the runtime's tables for casts and generic virtual calls, and the next use allocates them again.
    // Unoptimised, or the JIT could skip both. https://github.com/dotnet/runtime/blob/v10.0.16/src/coreclr/vm/loaderallocator.cpp#L631
    [MethodImpl(MethodImplOptions.NoOptimization)]
    static void RefillRuntimeCaches()
    {
        object list = new List<string>();
        CacheProbe probe = new DerivedCacheProbe();
        GC.KeepAlive(list is IEnumerable<object> ? probe.Answer<string>() : null);
    }

    class CacheProbe
    {
        internal virtual object Answer<T>() => typeof(T);
    }

    sealed class DerivedCacheProbe : CacheProbe
    {
        internal override object Answer<T>() => typeof(T);
    }

    public void Dispose()
    {
        if (!active) return;
        active = false;
        long processBytes = GC.GetTotalAllocatedBytes(precise: true) - processBefore;
        long threadBytes = GC.GetAllocatedBytesForCurrentThread() - threadBefore;
        long reported = ReportedMessages() - reportedBefore;
        int collections0 = GC.CollectionCount(0) - gen0;
        int collections1 = GC.CollectionCount(1) - gen1;
        int collections2 = GC.CollectionCount(2) - gen2;
        // Read last, a region that still stands proves every counter above, whatever collects before its end.
        bool intact = GCSettings.LatencyMode == GCLatencyMode.NoGCRegion;
        Closing?.Invoke();
        string? runtimeReason = null;
        try { GC.EndNoGCRegion(); }
        catch (InvalidOperationException error) { runtimeReason = error.Message; }
        if (intact && collections0 == 0 && collections1 == 0 && collections2 == 0 && processBytes <= budget) return;
        AllocationMeasurementRefusal reason = processBytes >= budget ? AllocationMeasurementRefusal.BudgetExhausted :
            collections0 != 0 || collections1 != 0 || collections2 != 0 ? AllocationMeasurementRefusal.CollectionInterrupted :
            AllocationMeasurementRefusal.RegionEnded;
        string cause = reason switch
        {
            AllocationMeasurementRefusal.BudgetExhausted => "the process-wide allocation budget was exhausted",
            AllocationMeasurementRefusal.CollectionInterrupted => "a garbage collection interrupted the window",
            _ => "the no-GC region ended before the window completed",
        };
        throw new AllocationMeasurementException(reason, description, $"{description}: invalid allocation measurement because {cause}. " +
            $"Budget={budget} bytes, process={processBytes} bytes, thread={threadBytes} bytes, " +
            $"other threads={processBytes - threadBytes} bytes, test messages reported in the window={reported}, " +
            $"collections(gen0/gen1/gen2)={collections0}/{collections1}/{collections2}. Runtime reason: {runtimeReason ?? "none"}")
        {
            Budget = budget,
            ProcessBytes = processBytes,
            ThreadBytes = threadBytes,
            ReportedMessages = reported,
            Collections = (collections0, collections1, collections2),
            RuntimeReason = runtimeReason,
        };
    }
}
