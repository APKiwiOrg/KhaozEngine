using System;
using System.Threading;

namespace KhaozEngine.TileWorld;

/// <summary>Tells the garbage collector how much native memory its objects hold.</summary>
// GCInterface::AddMemoryPressure of the runtime adds up what it is told since its last full collection, never takes off what
// was given back, and collects at a limit. So memory that replaces other memory must not be told again.
internal sealed class TileNativePressure(Action<long> add, Action<long> remove)
{
    internal const long Slack = 4L << 20;
    internal static readonly TileNativePressure Process = new(GC.AddMemoryPressure, GC.RemoveMemoryPressure);

    private readonly Lock _change = new();
    private long _held, _told;

    internal long Held => Volatile.Read(ref _held);

    /// <summary>Runs inside the next change, after it was decided and before it is noted.</summary>
    internal Action? WhileChangingForTests;

    internal void Hold(long bytes) => Change(bytes);

    internal void Drop(long bytes) => Change(-bytes);

    private void Change(long bytes)
    {
        long news;
        lock (_change)
        {
            _held += bytes;
            news = _held - _told;
            WhileChangingForTests?.Invoke();
            if (news is <= 0 and >= -Slack) return;
            _told = _held;
        }
        if (news > 0) add(news);
        else remove(-news);
    }
}
