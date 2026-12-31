using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KhaozEngine.Tests;

/// <summary>A clock whose timers end only when a test advances it, on the thread of the test.</summary>
internal sealed class ManualClock : TimeProvider
{
    readonly List<ManualTimer> _timers = new();
    TimeSpan _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (period != Timeout.InfiniteTimeSpan) throw new NotSupportedException("This clock runs a timer once.");
        var timer = new ManualTimer(this, () => callback(state), _now + dueTime);
        _timers.Add(timer);
        return timer;
    }

    /// <summary>Moves the time on and returns how many timers ended by it.</summary>
    public int Advance(TimeSpan by)
    {
        _now += by;
        List<ManualTimer> due = _timers.FindAll(timer => timer.Due <= _now);
        foreach (ManualTimer timer in due)
        {
            _timers.Remove(timer);
            timer.End();
        }
        return due.Count;
    }

    sealed class ManualTimer(ManualClock clock, Action end, TimeSpan due) : ITimer
    {
        public TimeSpan Due => due;

        public void End() => end();

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        public void Dispose() => clock._timers.Remove(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
