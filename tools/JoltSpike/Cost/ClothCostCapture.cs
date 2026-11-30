using System;
using System.Diagnostics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Render3D;

namespace JoltSpike.Cost;

internal enum ClothCostPass { Smoke, Scoring, Attribution }

internal readonly record struct ClothCostWindow(long? Start, long? End, long? CallerCpuNanoseconds,
    long? CallerManagedBytes, long? ProcessManagedBytes);

internal readonly record struct ClothTraceRefusal(string Reason, string Phase);

internal readonly record struct ClothFrameCapture(ClothCostWindow Window, ClothPhaseTotal[]? PhaseTotals,
    ClothTraceRefusal? AttributionRefusal, JoltCostObservation? NativeWork);

internal readonly struct ClothCostInstrumentation
{
#if KHAOZ_MANAGED_COST_PROBES
    private readonly ClothPhaseTrace? _trace;
    internal static bool ProbesAvailable => true;

    internal ClothCostInstrumentation(bool attribute) => _trace = attribute ? new ClothPhaseTrace() : null;

    internal ClothCostCapture Begin(bool observe, bool timed, bool native) => new(observe, timed, _trace, native);
#else
    internal static bool ProbesAvailable => false;

    internal ClothCostInstrumentation(bool attribute) { }

    internal ClothCostCapture Begin(bool observe, bool timed, bool native) => new(observe, timed);
#endif
}

internal ref struct ClothCostCapture
{
#if KHAOZ_MANAGED_COST_PROBES
    private readonly ClothPhaseTrace? _trace;
    private readonly ClothPhaseTrace.Frame _phaseFrame;
    private JoltCostScope _work;
#endif
    private readonly CallerClock _clock;

#if KHAOZ_MANAGED_COST_PROBES
    internal ClothCostCapture(bool observe, bool timed, ClothPhaseTrace? trace, bool native)
    {
        _trace = observe ? trace : null;
        _work = new JoltCostScope(_trace is not null && native, timed && observe);
        try
        {
            _phaseFrame = _trace is null ? default : _trace.Begin(timed, native);
            _clock = new(timed && observe);
        }
        catch
        {
            Dispose();
            throw;
        }
    }
#else
    internal ClothCostCapture(bool observe, bool timed) => _clock = new(timed && observe);
#endif

    internal ClothFrameCapture Finish()
    {
        var window = _clock.Finish();
#if KHAOZ_MANAGED_COST_PROBES
        var phases = _trace?.Finish();
        ClothTraceRefusal? refusal = phases?.Refusal is { } error
            ? new(error.Reason.ToString(), error.Phase) : null;
        JoltCostObservation? work = _work.Finish();
        if (_trace is not null && work is null)
            work = default(JoltCostObservation);
        return new(window, phases?.Totals, refusal, work);
#else
        return new(window, null, null, null);
#endif
    }

    public void Dispose()
    {
#if KHAOZ_MANAGED_COST_PROBES
        _phaseFrame.Dispose();
        _work.Dispose();
#endif
    }

    private readonly struct CallerClock
    {
        private readonly long? _start;
        private readonly long? _cpuStart;
        private readonly long _callerBytes;
        private readonly long _processBytes;

        internal CallerClock(bool timed)
        {
            if (!timed)
                return;
            _cpuStart = ThreadCpuClock.Read();
            _processBytes = GC.GetTotalAllocatedBytes(precise: true);
            _callerBytes = GC.GetAllocatedBytesForCurrentThread();
            _start = Stopwatch.GetTimestamp();
        }

        internal ClothCostWindow Finish()
        {
            if (_start is not { } start)
                return default;
            long end = Stopwatch.GetTimestamp();
            long? cpu = ThreadCpuClock.Read() - _cpuStart;
            long callerBytes = GC.GetAllocatedBytesForCurrentThread() - _callerBytes;
            long processBytes = GC.GetTotalAllocatedBytes(precise: true) - _processBytes;
            return new(start, end, cpu, callerBytes, processBytes);
        }
    }
}
