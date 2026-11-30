#if KHAOZ_MANAGED_COST_PROBES
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
#endif

namespace KhaozEngine.Physics.Jolt;

internal static class ClothPhaseProbes
{
#if KHAOZ_MANAGED_COST_PROBES
    internal static bool Available => true;
#else
    internal static bool Available => false;
#endif
}

internal readonly record struct ClothPhaseTotal(string Phase, long? ExclusiveWallTicks, ulong SwitchCount);

#if KHAOZ_MANAGED_COST_PROBES
internal enum ClothPhase { Material, Contact, Surface, Draw, Transport, Unattributed }

internal enum ClothAttributionRefusalReason { SwitchCountOverflow }

internal readonly record struct ClothAttributionRefusal(ClothAttributionRefusalReason Reason, string Phase);
internal readonly record struct ClothPhaseAttribution(ClothPhaseTotal[] Totals, ClothAttributionRefusal? Refusal);

internal sealed class ClothPhaseTrace
{
    [ThreadStatic] private static ClothPhaseTrace? _current;
    private static readonly ClothPhase[] Phases = Enum.GetValues<ClothPhase>();
    private readonly PhaseTotal[] _totals = new PhaseTotal[Phases.Length];
    private ClothPhase? _phase;
    private ClothAttributionRefusal? _refusal;
    private long _phaseStart;
    private bool _native;
    private bool _timed;

    internal Frame Begin(bool timed, bool native)
    {
        if (_current is not null)
            throw new InvalidOperationException("A cloth phase trace is already active on this thread.");
        Array.Clear(_totals);
        _phase = null;
        _refusal = null;
        _native = native;
        _timed = timed;
        if (_native)
            ObserveNative(true);
        _current = this;
        return new(this);
    }

    internal ClothPhaseAttribution Finish()
    {
        if (_current != this || _phase is not null)
            throw new InvalidOperationException("The cloth phase trace has unfinished work.");
        Close();
        var totals = new ClothPhaseTotal[Phases.Length];
        for (int index = 0; index < totals.Length; index++)
        {
            var total = _totals[index];
            totals[index] = new(Name(Phases[index]), _timed ? total.Ticks : null, total.Switches);
        }
        return new(totals, _refusal);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Region Enter(ClothPhase phase)
    {
        var trace = _current;
        if (trace is not null && trace._phase != phase)
        {
            var prior = trace._phase;
            trace.Switch(phase);
            return new(trace, prior);
        }
        return default;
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
    }

    private void Switch(ClothPhase? next)
    {
        long now = _timed ? Stopwatch.GetTimestamp() : 0;
        if (_phase is { } finished)
        {
            ref var total = ref _totals[(int)finished];
            if (total.Switches == ulong.MaxValue)
                _refusal ??= new(ClothAttributionRefusalReason.SwitchCountOverflow, Name(finished));
            else
                total.Switches++;
            total.Ticks += now - _phaseStart;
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

    private struct PhaseTotal
    {
        internal long Ticks;
        internal ulong Switches;
    }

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
#endif
