using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal sealed class SnapshotGpuTiming(IGpuTimestampPool pool, IGpuFence completion, IGpuCommandListTimestampEnd tail)
{
    bool _pending;

    internal bool Begin(IGpuCommandList commands)
    {
        if (_pending)
        {
            Resolve();
            if (_pending) return false;
        }
        completion.Reset();
        commands.BeginTimestamps(pool, 2);
        commands.WriteTimestamp(pool, 0);
        return true;
    }

    internal void End()
    {
        tail.FinishTimestampsOnEnd(pool, 1);
        _pending = true;
    }

    internal double? Resolve()
    {
        Span<ulong> ticks = stackalloc ulong[2];
        var status = pool.TryResolve(completion, ticks, out double period);
        _pending = status == GpuTimestampStatus.Pending;
        return status == GpuTimestampStatus.Ready ? ticks[1] * period / 1e6 : null;
    }
}
