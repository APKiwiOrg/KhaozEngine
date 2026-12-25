using System;
using System.Collections.Generic;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

[Flags]
internal enum VulkanSurfaceMaintenance
{
    None = 0,
    Khr = 1,
    Ext = 2,
}

internal static unsafe class VulkanPresentFenceSupport
{
    internal const string UnavailableWarning = "Vulkan swapchain maintenance is unavailable. Present retirement uses "
        + "best-effort present queue idle, which cannot guarantee presentation engine completion.";

    const string SurfaceCapabilities2 = "VK_KHR_get_surface_capabilities2";
    const string KhrSurfaceMaintenance = "VK_KHR_surface_maintenance1";
    const string ExtSurfaceMaintenance = "VK_EXT_surface_maintenance1";
    const string KhrSwapchainMaintenance = "VK_KHR_swapchain_maintenance1";
    const string ExtSwapchainMaintenance = "VK_EXT_swapchain_maintenance1";

    internal static VulkanSurfaceMaintenance EnableInstanceExtensions(
        List<string> enabled, IReadOnlySet<string> available)
    {
        if (!available.Contains(SurfaceCapabilities2) || !enabled.Contains("VK_KHR_surface"))
            return VulkanSurfaceMaintenance.None;

        VulkanSurfaceMaintenance support = VulkanSurfaceMaintenance.None;
        if (available.Contains(KhrSurfaceMaintenance))
        {
            enabled.Add(KhrSurfaceMaintenance);
            support |= VulkanSurfaceMaintenance.Khr;
        }
        if (available.Contains(ExtSurfaceMaintenance))
        {
            enabled.Add(ExtSurfaceMaintenance);
            support |= VulkanSurfaceMaintenance.Ext;
        }
        if (support != VulkanSurfaceMaintenance.None) enabled.Add(SurfaceCapabilities2);
        return support;
    }

    internal static string? FindDeviceExtension(Vk vk, PhysicalDevice device, VulkanSurfaceMaintenance surface)
    {
        if (surface == VulkanSurfaceMaintenance.None) return null;

        uint count = 0;
        if (vk.EnumerateDeviceExtensionProperties(device, (byte*)null, &count, null) != Result.Success
            || count == 0)
            return null;

        var names = new HashSet<string>(StringComparer.Ordinal);
        var extensions = new ExtensionProperties[count];
        fixed (ExtensionProperties* properties = extensions)
        {
            if (vk.EnumerateDeviceExtensionProperties(device, (byte*)null, &count, properties) != Result.Success)
                return null;

            for (int i = 0; i < count; i++)
            {
                if (SilkMarshal.PtrToString((nint)properties[i].ExtensionName) is { } name) names.Add(name);
            }
        }

        var maintenance = new PhysicalDeviceSwapchainMaintenance1FeaturesKHR
        {
            SType = StructureType.PhysicalDeviceSwapchainMaintenance1FeaturesKhr,
        };
        string? extension = SelectDeviceExtension(surface, names);
        if (extension is null) return null;

        var features = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &maintenance };
        vk.GetPhysicalDeviceFeatures2(device, &features);
        return maintenance.SwapchainMaintenance1 ? extension : null;
    }

    static string? SelectDeviceExtension(VulkanSurfaceMaintenance surface, IReadOnlySet<string> available)
    {
        if ((surface & VulkanSurfaceMaintenance.Khr) != 0 && available.Contains(KhrSwapchainMaintenance))
            return KhrSwapchainMaintenance;
        return (surface & VulkanSurfaceMaintenance.Ext) != 0 && available.Contains(ExtSwapchainMaintenance)
            ? ExtSwapchainMaintenance
            : null;
    }
}
