using System;
using System.Linq;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed record VulkanWindowInstanceFeatures(uint ApiVersion, bool Surface, string? SurfaceExtension, bool SyncValidation)
{
    internal static VulkanWindowInstanceFeatures Read(VulkanInstance instance)
    {
        var extensions = instance.EnabledExtensions;
        string? platform = extensions.SingleOrDefault(name => name is "VK_KHR_win32_surface" or "VK_KHR_xlib_surface"
            or "VK_KHR_wayland_surface");
        return new(instance.ApiVersion, extensions.Contains("VK_KHR_surface"), platform,
            instance.ValidationConfiguration.EnabledFeatures.Contains(ValidationFeatureEnableEXT.SynchronizationValidationExt));
    }
}

internal readonly record struct VulkanWindowDeviceFeatures(
    bool Swapchain, bool DynamicRendering, bool Synchronization2, bool TimelineSemaphore, string? PresentFence = null,
    bool PresentQueueIdle = false);

internal sealed partial class VulkanGpuDevice
{
    internal VulkanWindowInstanceFeatures? WindowInstanceFeatures { get; private set; }
    internal VulkanWindowDeviceFeatures WindowDeviceFeatures { get; private set; }
    VulkanSurfaceApi? _observedWindowSurface;

    internal int[]? WindowSupportedPresentModes => _observedWindowSurface?.ObservedPresentModes;
}
