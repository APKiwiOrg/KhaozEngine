using System;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

static class SmokeRun
{
    internal static SmokeClose Run(Func<AppWindow> open, Action<AppWindow> exercise,
        Func<string> operation, Func<bool> validationClosed)
    {
        AppWindow? window = null;
        VulkanGpuDevice? managed = null;
        SmokeFailure? bodyError = null;
        Exception? cleanupError = null;
        try
        {
            window = open();
            managed = window.GpuDevice as VulkanGpuDevice;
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

        return SmokeClose.Read(validationClosed(), managed, cleanupError, bodyError);
    }
}
