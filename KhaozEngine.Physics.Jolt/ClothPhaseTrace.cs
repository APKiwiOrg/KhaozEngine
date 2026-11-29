using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal enum ClothPhase { Material, Contact, Surface, Draw, Transport, Unattributed }

internal readonly record struct ClothPhaseSpan(string Phase, long? Start, long? End);
internal sealed record ClothPhaseWindow(long? Start, long? End, ClothPhaseSpan[] Spans,
    long? CallerCpuNanoseconds, long? CallerManagedBytes, long? ProcessManagedBytes);

internal sealed class ClothPhaseTrace
{
    [ThreadStatic] private static ClothPhaseTrace? _current;
    private static readonly Func<long> Timestamp = Stopwatch.GetTimestamp;
    private readonly ClothPhaseSpan[] _spans = new ClothPhaseSpan[32768];
    private Func<long>? _clock;
    private Func<long?>? _callerCpu;
    private long? _cpuStart;
    private long _callerBytes, _processBytes;
    private int _count;
    private long? _start, _phaseStart;
    private ClothPhase? _phase;
    private uint _seen;
    private bool _native, _overflow;

    internal Frame Begin(bool timed, bool native = false, Func<long>? clock = null, Func<long?>? callerCpu = null)
    {
        if (_current is not null)
            throw new InvalidOperationException("A cloth phase trace is already active on this thread.");
        _clock = timed ? clock ?? Timestamp : null;

        _phase = null;
        _count = 0;
        _seen = 0;
        _overflow = false;
        _native = native;
        _current = this;
        if (_native)
            ObserveNative(true);
        _callerCpu = timed ? callerCpu : null;
        _cpuStart = _callerCpu?.Invoke();
        if (timed)
        {
            _processBytes = GC.GetTotalAllocatedBytes(precise: true);
            _callerBytes = GC.GetAllocatedBytesForCurrentThread();
        }
        _start = _clock?.Invoke();
        return new(this);
    }

    internal ClothPhaseWindow Finish()
    {
        long? end = _clock?.Invoke();
        long? cpu = _callerCpu?.Invoke() - _cpuStart;
        long? callerBytes = end.HasValue ? GC.GetAllocatedBytesForCurrentThread() - _callerBytes : null;
        long? processBytes = end.HasValue ? GC.GetTotalAllocatedBytes(precise: true) - _processBytes : null;
        if (_current != this || _phase is not null)
            throw new InvalidOperationException("The cloth phase trace has unfinished work.");
        if (_overflow)
            throw new InvalidOperationException("The cloth phase trace exceeded its frame capacity.");
        var window = new ClothPhaseWindow(_start, end, _spans.AsSpan(0, _count).ToArray(), cpu, callerBytes, processBytes);
        Close();
        return window;
    }

    internal static Region Enter(ClothPhase phase)
    {
        var trace = _current;
        if (trace is null || trace._phase == phase)
            return default;
        var prior = trace._phase;
        trace.Switch(phase);
        return new(trace, prior);
    }

    internal static int SwitchExternal(int phase)
    {
        var trace = _current;
        if (trace is null)
            return -1;
        int prior = trace._phase is { } current ? (int)current : -1;
        if (prior != phase)
            trace.Switch(phase < 0 ? null : (ClothPhase)phase);
        return prior;
    }

    private static unsafe void ObserveNative(bool enabled) =>
        KhaozNative.khaoz_physics_cost_cloth_observer(enabled ? &NativePhase : null);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int NativePhase(int phase) => SwitchExternal(phase);

    private void Close()
    {
        if (_native)
            ObserveNative(false);
        _current = null;
        _clock = null;
    }

    private void Switch(ClothPhase? next)
    {
        long? now = _clock?.Invoke();
        if (_phase is { } finished)
        {
            uint bit = 1u << (int)finished;
            if (_clock is not null || (_seen & bit) == 0)
            {
                if (_count == _spans.Length)
                    _overflow = true;
                else
                    _spans[_count++] = new(Name(finished), _phaseStart, now);
                _seen |= bit;
            }
        }
        _phase = next;
        _phaseStart = now;
    }

    private static string Name(ClothPhase phase) => phase switch
    {
        ClothPhase.Material => "material",
        ClothPhase.Contact => "contact",
        ClothPhase.Surface => "surface",
        ClothPhase.Draw => "draw",
        ClothPhase.Transport => "transport",
        ClothPhase.Unattributed => "unattributed",
        _ => throw new ArgumentOutOfRangeException(nameof(phase)),
    };

    internal readonly struct Frame(ClothPhaseTrace trace) : IDisposable
    {
        public void Dispose()
        {
            if (trace is not null && _current == trace)
                trace.Close();
        }
    }

    internal readonly struct Region(ClothPhaseTrace trace, ClothPhase? prior) : IDisposable
    {
        public void Dispose() => trace?.Switch(prior);
    }
}
