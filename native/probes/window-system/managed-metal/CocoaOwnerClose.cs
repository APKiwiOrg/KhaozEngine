using System;
using System.Diagnostics;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.MetalWindow;

internal static class CocoaOwnerClose
{
    internal static int Finish(AppWindow window, Action pump)
    {
        if (window.IsDisposed) return 0;
        var clock = Stopwatch.StartNew();
        int attempts = 0;
        while (true)
        {
            pump();
            ++attempts;
            try
            {
                window.Dispose();
                return attempts;
            }
            catch (MetalPresentationException refusal) when (refusal.Reason == MetalPresentationRefusal.CloseInconclusive)
            {
                if (clock.Elapsed >= TimeSpan.FromSeconds(10))
                    throw new TimeoutException("Timed out waiting to finish closing on the AppKit owner.", refusal);
            }
        }
    }
}
