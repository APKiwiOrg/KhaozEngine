using System;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed record VulkanWindowDriver(uint Version, uint DriverId, uint ApiVersion, string DeviceUuid, string DriverUuid)
{
    internal static unsafe VulkanWindowDriver Read(Vk vk, PhysicalDevice device)
    {
        var driver = new PhysicalDeviceDriverProperties { SType = StructureType.PhysicalDeviceDriverProperties };
        var id = new PhysicalDeviceIDProperties { SType = StructureType.PhysicalDeviceIDProperties, PNext = &driver };
        var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &id };
        vk.GetPhysicalDeviceProperties2(device, &properties);
        return new(properties.Properties.DriverVersion, (uint)driver.DriverID, properties.Properties.ApiVersion,
            Convert.ToHexStringLower(new ReadOnlySpan<byte>(id.DeviceUuid, 16)),
            Convert.ToHexStringLower(new ReadOnlySpan<byte>(id.DriverUuid, 16)));
    }
}
