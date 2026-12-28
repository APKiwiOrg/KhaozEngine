using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Windowing;

/// <summary>Holds rendered frames that reach no window to the display's rate, because only a presented frame waits for it.</summary>
internal sealed class UnshownFramePace
{
    internal const int UnknownDisplayHz = 60;

    ulong _presents;

    /// <summary>The refresh rate of the window's display, or 0 when it is unknown.</summary>
    internal int DisplayHz { get; set; }

    /// <summary>The cap after a rendered frame, given the cap that applies when the device presented it.</summary>
    internal int CapAfter(IGpuDevice device, int capHz)
    {
        if (device is not IGpuPresentCount { Presents: var presents }) return capHz;
        bool shown = presents != _presents;
        _presents = presents;
        if (shown) return capHz;
        int display = DisplayHz > 0 ? DisplayHz : UnknownDisplayHz;
        return capHz > 0 ? Math.Min(capHz, display) : display;
    }
}
