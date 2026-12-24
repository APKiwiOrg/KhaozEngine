using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal static partial class VulkanInstanceVersion
{
    internal const string EntryPoint = "vkEnumerateInstanceVersion";

    internal static VulkanMissingRequirement QueryFailed(int result)
        => new(VulkanBackendCreationRefusal.MachineUnsupported,
            $"the Vulkan loader could not report its instance version ({EntryPoint} returned {(Result)result})");

    internal static VulkanMissingRequirement MissingExport()
        => new(VulkanBackendCreationRefusal.DriverTooOld,
            $"the Vulkan loader exposes no {EntryPoint}. A Vulkan 1.0 loader is below the 1.3 floor");

    internal static VulkanMissingRequirement BelowFloor(uint version)
        => new(VulkanBackendCreationRefusal.DriverTooOld,
            $"the Vulkan loader reports instance version {VulkanDeviceRequirements.FormatApiVersion(version)}, "
            + "below the 1.3 floor this backend is built on");
}
