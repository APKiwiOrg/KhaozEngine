using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Windowing;

/// <summary>Holds each frame to its cap, and a rendered frame that the device did not present to the display's rate as well.</summary>
internal sealed class FramePace(Func<int> displayHz)
{
    internal const int UnknownDisplayHz = 60;

    FrameLimiter _limiter = new(0);
    ulong _presents;
    int _unshownHz;

    /// <summary>The cap the last frame was held to, 0 for none.</summary>
    internal int Hz { get; private set; }

    /// <summary>Gives the seconds to idle after a frame. The times are those of one monotonic clock.</summary>
    internal double WaitAfter(FramePlan plan, IGpuDevice device, double begun, double now)
    {
        int hz = CapFor(plan, device);
        if (hz != Hz) (Hz, _limiter) = (hz, new FrameLimiter(hz, begun));
        return _limiter.WaitBeforeNext(now);
    }

    // Only a frame that takes a drawable waits for the display.
    int CapFor(FramePlan plan, IGpuDevice device)
    {
        if (!plan.RenderAndPresent || Presented(device))
        {
            _unshownHz = 0;
            return plan.CapHz;
        }
        if (_unshownHz == 0) _unshownHz = displayHz() is > 0 and var hz ? hz : UnknownDisplayHz;
        return plan.CapHz > 0 ? Math.Min(plan.CapHz, _unshownHz) : _unshownHz;
    }

    bool Presented(IGpuDevice device)
    {
        if (device is not IGpuPresentCount { Presents: var presents }) return true;
        bool rose = presents != _presents;
        _presents = presents;
        return rose;
    }
}
