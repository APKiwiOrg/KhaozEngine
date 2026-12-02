using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Vulkan.Internal;
using Silk.NET.Vulkan;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

internal static unsafe class PinnedVulkanSamplerSupport
{
    internal static bool Read(string adapterKey, VulkanValidationMode validation)
    {
        using var lease = VulkanInstance.Acquire(new(false, default, validation));
        var instance = lease.Value;
        uint count = 0;
        Assert.Equal(Result.Success, instance.Api.EnumeratePhysicalDevices(instance.Handle, &count, null));
        var devices = new PhysicalDevice[count];
        fixed (PhysicalDevice* handles = devices)
            Assert.Equal(Result.Success, instance.Api.EnumeratePhysicalDevices(instance.Handle, &count, handles));

        var device = Assert.Single(devices, handle => AdapterKey(instance.Api, handle) == adapterKey);
        uint extensionCount = 0;
        Assert.Equal(Result.Success, instance.Api.EnumerateDeviceExtensionProperties(device, (byte*)null, &extensionCount, null));
        var extensions = new ExtensionProperties[extensionCount];
        fixed (ExtensionProperties* entries = extensions)
            Assert.Equal(Result.Success, instance.Api.EnumerateDeviceExtensionProperties(device, (byte*)null, &extensionCount, entries));
        if (Array.FindIndex(extensions, IsPortabilitySubset) < 0)
            return true;

        var portability = new PhysicalDevicePortabilitySubsetFeaturesKHR
        {
            SType = StructureType.PhysicalDevicePortabilitySubsetFeaturesKhr,
        };
        var features = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &portability };
        instance.Api.GetPhysicalDeviceFeatures2(device, &features);
        return portability.SamplerMipLodBias;
    }

    static bool IsPortabilitySubset(ExtensionProperties extension)
        => Marshal.PtrToStringUTF8((nint)extension.ExtensionName) == "VK_KHR_portability_subset";

    static string AdapterKey(Vk vk, PhysicalDevice device)
    {
        var id = new PhysicalDeviceIDProperties { SType = StructureType.PhysicalDeviceIDProperties };
        var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &id };
        vk.GetPhysicalDeviceProperties2(device, &properties);
        return "uuid:" + Convert.ToHexStringLower(new ReadOnlySpan<byte>(id.DeviceUuid, 16));
    }
}
