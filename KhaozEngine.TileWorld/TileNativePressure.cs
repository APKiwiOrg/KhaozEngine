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

    private long _held, _untold;

    internal long Held => Volatile.Read(ref _held);

    /// <summary>Runs once inside the next change, between its look at the total and its write.</summary>
    internal Action? WhileChangingForTests;

    internal void Hold(long bytes) => Change(bytes);

    internal void Drop(long bytes) => Change(-bytes);

    // Without a lock, because a wait can be interrupted, and a write or a rollback must not fail once its block has ended.
    private void Change(long bytes)
    {
        Interlocked.Add(ref _held, bytes);
        while (true)
        {
            long seen = Volatile.Read(ref _untold);
            long news = seen + bytes;
            bool tell = news is > 0 or < -Slack;
            if (WhileChangingForTests is { } meanwhile)
            {
                WhileChangingForTests = null;
                meanwhile();
            }
            if (Interlocked.CompareExchange(ref _untold, tell ? 0 : news, seen) != seen) continue;
            if (!tell) return;
            if (news > 0) add(news);
            else remove(-news);
            return;
        }
    }
}
