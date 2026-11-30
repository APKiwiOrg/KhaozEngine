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

internal ref struct ClothCostCapture
{
    private readonly ClothPhaseTrace? _trace;
    private readonly ClothPhaseTrace.Frame _phaseFrame;
    private JoltCostScope _work;
    private readonly long? _start;
    private readonly long? _cpuStart;
    private readonly long _callerBytes;
    private readonly long _processBytes;

    internal ClothCostCapture(ClothPhaseTrace? trace, bool observe, bool timed, bool native)
    {
        _trace = observe ? trace : null;
        _work = new JoltCostScope(_trace is not null && native, timed && observe);
        try
        {
            _phaseFrame = _trace is null ? default : _trace.Begin(timed, native);
            if (timed && observe)
            {
                _cpuStart = ThreadCpuClock.Read();
                _processBytes = GC.GetTotalAllocatedBytes(precise: true);
                _callerBytes = GC.GetAllocatedBytesForCurrentThread();
                _start = Stopwatch.GetTimestamp();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal ClothFrameCapture Finish()
    {
        ClothCostWindow window = default;
        if (_start is { } start)
        {
            long end = Stopwatch.GetTimestamp();
            long? cpu = ThreadCpuClock.Read() - _cpuStart;
            long callerBytes = GC.GetAllocatedBytesForCurrentThread() - _callerBytes;
            long processBytes = GC.GetTotalAllocatedBytes(precise: true) - _processBytes;
            window = new(start, end, cpu, callerBytes, processBytes);
        }
        var phases = _trace?.Finish();
        ClothTraceRefusal? refusal = phases?.Refusal is { } error
            ? new(error.Reason.ToString(), error.Phase) : null;
        return new(window, phases?.Totals, refusal, _work.Finish());
    }

    public void Dispose()
    {
        _phaseFrame.Dispose();
        _work.Dispose();
    }
}
