using System;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

/// <summary>Applies the managed backend's startup rules around one native device open.</summary>
internal static class CppVulkanStartup
{
    /// <summary>Opens the device, and once more without validation when only CI would need the layer this machine lacks.</summary>
    internal static GpuProviderDevice Open(VulkanValidationMode mode, ILogger log, Func<bool, GpuProviderDevice> open)
    {
        try
        {
            return open(true);
        }
        catch (VulkanValidationException refusal) when (refusal.Reason == VulkanValidationRefusal.MessengerUnavailable)
        {
            if (VulkanValidationRequirements.IsCi(Environment.GetEnvironmentVariable("CI")) || !CppValidationLayer.IsMissing())
                throw;
        }

        log.Warn(VulkanValidation.LayerUnavailableWarning(mode));
        return open(false);
    }
}
