using System;
using Xunit;

namespace KhaozEngine.Tests;

/// <summary>Measures synchronous workloads in checked no-GC regions.</summary>
internal static class AllocationMeasurement
{
    /// <summary>Returns the bytes a single workload allocated on the current thread.</summary>
    internal static long Measure(string description, Action workload, long budget = AllocationRegion.DefaultBudget)
    {
        using var region = AllocationRegion.Start(description, budget);
        long allocated = MeasureStep(workload);
        region.Dispose();
        return allocated;
    }

    /// <summary>Returns each step's allocated bytes in order after warming inside the same checked region.</summary>
    internal static long[] Measure(string description, Action warmUp, ReadOnlySpan<Action> steps,
        long budget = AllocationRegion.DefaultBudget)
    {
        if (steps.IsEmpty)
            throw new ArgumentException("At least one measured step is required.", nameof(steps));

        var allocated = new long[steps.Length];
        using var region = AllocationRegion.Start(description, budget);
        // Region startup can queue ArrayPool trimming on the finalizer thread.
        GC.WaitForPendingFinalizers();
        warmUp();
        for (int i = 0; i < steps.Length; i++)
            allocated[i] = MeasureStep(steps[i]);
        return allocated;
    }

    static long MeasureStep(Action step)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        step();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    internal static void NoPerCallAllocation(string description, Action workload)
    {
        long allocated = Measure(description, workload);
        Assert.True(allocated == 0, $"{description} allocated {allocated} bytes, expected zero.");
    }
}
