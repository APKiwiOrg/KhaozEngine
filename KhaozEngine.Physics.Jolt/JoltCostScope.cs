using System;
using System.Diagnostics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_cost_metric;

namespace KhaozEngine.Physics.Jolt;

internal readonly record struct JoltCostObservation(ulong Updates, ulong Captures, ulong AbiCopies, ulong Publishes,
    ulong ShapeCooks, ulong UpdateNanoseconds, ulong CaptureNanoseconds, ulong CopyNanoseconds, ulong PublishNanoseconds,
    ulong CookNanoseconds, ulong? WorkerCpuNanoseconds, ulong JoltAllocations, ulong JoltBytes,
    ulong BridgeAllocations, ulong BridgeBytes, ulong ArenaRequests, ulong ArenaBytes, long ManagedCopyTicks,
    long ProofPublicationTicks);

internal ref struct JoltCostScope
{
    [ThreadStatic] private static bool _timed;
    [ThreadStatic] private static long _managedCopyTicks;
    [ThreadStatic] private static long _proofTicks;
    private bool _begun;

    internal JoltCostScope(bool enabled, bool timed)
    {
        _begun = enabled;
        if (!enabled)
            return;
        PhysicsBatch.Check(KhaozNative.khaoz_physics_cost_begin(timed ? 1u : 0u));
        _timed = timed;
        _managedCopyTicks = _proofTicks = 0;
    }

    internal static long Mark() => _timed ? Stopwatch.GetTimestamp() : 0;

    internal static void Copied(long start)
    {
        if (start != 0)
            _managedCopyTicks += Stopwatch.GetTimestamp() - start;
    }

    internal static void Published(long start, long initialCopyTicks)
    {
        if (start != 0)
            _proofTicks += Stopwatch.GetTimestamp() - start - (_managedCopyTicks - initialCopyTicks);
    }

    internal static long CopyTicks => _managedCopyTicks;

    internal unsafe JoltCostObservation? Finish()
    {
        if (!_begun)
            return null;
        _begun = false;
        _timed = false;
        Span<ulong> values = stackalloc ulong[(int)KHAOZ_COST_COUNT];
        fixed (ulong* destination = values)
            PhysicsBatch.Check(KhaozNative.khaoz_physics_cost_end(destination, (uint)values.Length));

        return new JoltCostObservation(values[(int)KHAOZ_COST_UPDATE_CALLS], values[(int)KHAOZ_COST_CAPTURE_CALLS],
            values[(int)KHAOZ_COST_COPY_CALLS], values[(int)KHAOZ_COST_PUBLISH_CALLS], values[(int)KHAOZ_COST_COOK_CALLS],
            values[(int)KHAOZ_COST_UPDATE_NS], values[(int)KHAOZ_COST_CAPTURE_NS], values[(int)KHAOZ_COST_COPY_NS],
            values[(int)KHAOZ_COST_PUBLISH_NS], values[(int)KHAOZ_COST_COOK_NS],
            values[(int)KHAOZ_COST_WORKER_WINDOWS] == 0 ? null : values[(int)KHAOZ_COST_WORKER_NS],
            values[(int)KHAOZ_COST_SOLVER_ALLOCS], values[(int)KHAOZ_COST_SOLVER_BYTES], values[(int)KHAOZ_COST_BRIDGE_ALLOCS],
            values[(int)KHAOZ_COST_BRIDGE_BYTES], values[(int)KHAOZ_COST_ARENA_REQUESTS],
            values[(int)KHAOZ_COST_ARENA_BYTES], _managedCopyTicks, _proofTicks);
    }

    public void Dispose() => Finish();
}
