using System;
using System.Diagnostics;

namespace KhaozEngine.Physics.Jolt;

internal enum ClothPhase { Material, Contact, Surface, Draw, Transport }

internal readonly record struct ClothPhaseSpan(string Phase, long? Start, long? End);
internal sealed record ClothPhaseWindow(long? Start, long? End, ClothPhaseSpan[] Spans);

internal sealed class ClothPhaseTrace
{
    [ThreadStatic] private static ClothPhaseTrace? _current;
    private static readonly Func<long> Timestamp = Stopwatch.GetTimestamp;
    private readonly ClothPhaseSpan[] _spans = new ClothPhaseSpan[768];
    private Func<long>? _clock;
    private int _count;
    private long? _start, _phaseStart;
    private ClothPhase? _phase;

    internal Frame Begin(bool timed, Func<long>? clock = null)
    {
        if (_current is not null)
            throw new InvalidOperationException("A cloth phase trace is already active on this thread.");
        _clock = timed ? clock ?? Timestamp : null;
        _start = _clock?.Invoke();
        _phase = null;
        _count = 0;
        _current = this;
        return new(this);
    }

    internal ClothPhaseWindow Finish()
    {
        if (_current != this || _phase is not null)
            throw new InvalidOperationException("The cloth phase trace has unfinished work.");
        var window = new ClothPhaseWindow(_start, _clock?.Invoke(), _spans.AsSpan(0, _count).ToArray());
        _current = null;
        _clock = null;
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

    private void Switch(ClothPhase? next)
    {
        long? now = _clock?.Invoke();
        if (_phase is { } finished)
        {
            if (_count == _spans.Length)
                throw new InvalidOperationException("The cloth phase trace exceeded its frame capacity.");
            _spans[_count++] = new(Name(finished), _phaseStart, now);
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
        _ => throw new ArgumentOutOfRangeException(nameof(phase)),
    };

    internal readonly struct Frame(ClothPhaseTrace trace) : IDisposable
    {
        public void Dispose()
        {
            if (trace is not null && _current == trace)
                _current = null;
        }
    }

    internal readonly struct Region(ClothPhaseTrace trace, ClothPhase? prior) : IDisposable
    {
        public void Dispose() => trace?.Switch(prior);
    }
}
