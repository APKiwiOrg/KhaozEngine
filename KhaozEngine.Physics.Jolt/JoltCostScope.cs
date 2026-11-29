using System;
#if KHAOZ_MANAGED_COST_PROBES
using System.Diagnostics;
#endif
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_cost_metric;

namespace KhaozEngine.Physics.Jolt;

internal readonly record struct JoltCostObservation(ulong Updates, ulong Captures, ulong AbiCopies, ulong Publishes,
    ulong ShapeCooks, ulong UpdateNanoseconds, ulong CaptureNanoseconds, ulong CopyNanoseconds, ulong PublishNanoseconds,
    ulong CookNanoseconds, ulong? WorkerCpuNanoseconds, ulong JoltAllocations, ulong JoltBytes,
    ulong BridgeAllocations, ulong BridgeBytes, ulong ArenaRequests, ulong ArenaBytes, long ManagedCopyTicks,
    long ProofPublicationTicks, ulong NativeClothMaterialScopes, ulong NativeClothContactScopes,
    VendorClothWork VendorClothPhases);

internal readonly record struct VendorClothWork(ulong CollisionScopes, ulong SolveScopes, ulong WorkerCollisionScopes,
    ulong WorkerSolveScopes, ulong? WorkerCollisionCpuNanoseconds, ulong? WorkerSolveCpuNanoseconds,
    ulong? UnattributedWorkerCpuNanoseconds);

internal ref struct JoltCostScope
{
#if KHAOZ_MANAGED_COST_PROBES
    [ThreadStatic] private static bool _timed;
#endif
    [ThreadStatic] private static long _managedCopyTicks;
    [ThreadStatic] private static long _proofTicks;
    private bool _begun;
    private readonly bool _measureCpu;

    internal JoltCostScope(bool enabled, bool timed)
    {
        _begun = enabled;
        _measureCpu = timed;
        if (!enabled)
            return;
        if (!ProbesAvailable)
            throw new InvalidOperationException("This managed adapter was built without cost probes.");
        PhysicsBatch.Check(KhaozNative.khaoz_physics_cost_begin(timed ? 1u : 0u));
#if KHAOZ_MANAGED_COST_PROBES
        _timed = timed;
#endif
        _managedCopyTicks = _proofTicks = 0;
    }

#if KHAOZ_MANAGED_COST_PROBES
    internal static bool ProbesAvailable => true;
    internal static long Mark() => _timed ? Stopwatch.GetTimestamp() : 0;
    internal static long CopyTicks => _managedCopyTicks;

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

#else
    internal static bool ProbesAvailable => false;
#endif

    internal unsafe JoltCostObservation? Finish()
    {
        if (!_begun)
            return null;
        _begun = false;
#if KHAOZ_MANAGED_COST_PROBES
        _timed = false;
#endif
        Span<ulong> values = stackalloc ulong[(int)KHAOZ_COST_COUNT];
        fixed (ulong* destination = values)
            PhysicsBatch.Check(KhaozNative.khaoz_physics_cost_end(destination, (uint)values.Length));

        bool cpu = _measureCpu && values[(int)KHAOZ_COST_WORKER_CPU_MISSES] == 0;
        ulong? workerCpu = values[(int)KHAOZ_COST_WORKER_WINDOWS] == 0 ? null : values[(int)KHAOZ_COST_WORKER_NS];
        ulong? collisionCpu = cpu ? values[(int)KHAOZ_COST_WORKER_COLLISION_CPU_NS] : null;
        ulong? solveCpu = cpu ? values[(int)KHAOZ_COST_WORKER_SOLVE_CPU_NS] : null;
        ulong? attributed = collisionCpu + solveCpu;
        var vendor = new VendorClothWork(values[(int)KHAOZ_COST_VENDOR_COLLISION], values[(int)KHAOZ_COST_VENDOR_SOLVE],
            values[(int)KHAOZ_COST_WORKER_COLLISION], values[(int)KHAOZ_COST_WORKER_SOLVE],
            collisionCpu, solveCpu, workerCpu >= attributed ? workerCpu - attributed : null);
        return new JoltCostObservation(values[(int)KHAOZ_COST_UPDATE_CALLS], values[(int)KHAOZ_COST_CAPTURE_CALLS],
            values[(int)KHAOZ_COST_COPY_CALLS], values[(int)KHAOZ_COST_PUBLISH_CALLS], values[(int)KHAOZ_COST_COOK_CALLS],
            values[(int)KHAOZ_COST_UPDATE_NS], values[(int)KHAOZ_COST_CAPTURE_NS], values[(int)KHAOZ_COST_COPY_NS],
            values[(int)KHAOZ_COST_PUBLISH_NS], values[(int)KHAOZ_COST_COOK_NS],
            workerCpu,
            values[(int)KHAOZ_COST_SOLVER_ALLOCS], values[(int)KHAOZ_COST_SOLVER_BYTES], values[(int)KHAOZ_COST_BRIDGE_ALLOCS],
            values[(int)KHAOZ_COST_BRIDGE_BYTES], values[(int)KHAOZ_COST_ARENA_REQUESTS],
            values[(int)KHAOZ_COST_ARENA_BYTES], _managedCopyTicks, _proofTicks,
            values[(int)KHAOZ_COST_CLOTH_MATERIAL], values[(int)KHAOZ_COST_CLOTH_CONTACT], vendor);
    }

    public void Dispose() => Finish();
}
