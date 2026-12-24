using System;
using KhaozEngine.Gpu;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

static class SmokeRun
{
    internal static SmokeClose Run(Func<AppWindow> open, Action<AppWindow> exercise,
        Func<string> operation, Func<bool> validationClosed)
    {
        AppWindow? window = null;
        IGpuDevice? device = null;
        SmokeFailure? bodyError = null;
        Exception? cleanupError = null;
        try
        {
            window = open();
            device = window.GpuDevice;
            exercise(window);
        }
        catch (Exception failure)
        {
            bodyError = SmokeFailure.FromException(operation(), failure);
            Console.Error.WriteLine(failure);
        }
        finally
        {
            try { window?.Dispose(); }
            catch (Exception failure)
            {
                cleanupError = failure;
                Console.Error.WriteLine(failure);
            }
        }

        return SmokeClose.Read(validationClosed(), device, cleanupError, bodyError);
    }
}
