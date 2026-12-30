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

    private long _held, _told;

    internal long Held => Volatile.Read(ref _held);

    internal void Hold(long bytes)
    {
        long held = Interlocked.Add(ref _held, bytes);
        for (long told = Volatile.Read(ref _told); held > told;)
        {
            long seen = Interlocked.CompareExchange(ref _told, held, told);
            if (seen == told)
            {
                add(held - told);
                return;
            }
            told = seen;
        }
    }

    internal void Drop(long bytes)
    {
        long held = Interlocked.Add(ref _held, -bytes);
        for (long told = Volatile.Read(ref _told); told - held > Slack;)
        {
            long seen = Interlocked.CompareExchange(ref _told, held, told);
            if (seen == told)
            {
                remove(told - held);
                return;
            }
            told = seen;
        }
    }
}
