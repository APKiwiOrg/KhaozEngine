using System;
using System.Threading;
using KhaozEngine.Gpu;

namespace KhaozEngine.Windowing;

/// <summary>Repeats a GPU close whose outcome is still open, for a bounded time.</summary>
internal sealed class GpuCloseRetry
{
    // On hosted Macs the last pictures of a hidden window came back within 48 ms. A loaded machine needs more room.
    internal int LimitMilliseconds { get; init; } = 2000;
    internal Func<long> Clock { get; init; } = static () => Environment.TickCount64;
    internal Action<int> Pause { get; init; } = Thread.Sleep;

    /// <summary>Runs the close. While its outcome stays open, hides the window once and lets the system's events through.</summary>
    internal void Run(Action close, Action hide, Action processEvents)
    {
        long? start = null;
        while (true)
        {
            try
            {
                close();
                return;
            }
            catch (Exception failure) when (IsInconclusive(failure))
            {
                if (start is null)
                {
                    start = Clock();
                    // Before the next attempt, because Core Animation can keep the drawables of a visible window for seconds.
                    hide();
                }
                if (Clock() - start >= LimitMilliseconds) throw;
            }
            Pause(1);
            processEvents();
        }
    }

    internal static bool IsInconclusive(Exception failure) => failure is IGpuCloseOutcome { CloseInconclusive: true };
}
