using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal static unsafe class VulkanInstanceVersion
{
    internal const string EntryPoint = "vkEnumerateInstanceVersion";

    internal static uint Require(Vk vk)
    {
        if (!TryQuery(vk, out Result result, out uint version))
            throw VulkanBackendProvider.ThisMachineCannot(MissingExport());

        VulkanResultCodes.Require(result, EntryPoint);
        if (version < VulkanDeviceRequirements.MinimumApiVersion)
            throw VulkanBackendProvider.ThisMachineCannot(BelowFloor(version));

        return VulkanDeviceRequirements.MinimumApiVersion;
    }

    internal static bool TryQuery(Vk vk, out Result result, out uint version)
    {
        var query = (delegate* unmanaged<uint*, Result>)VulkanGlobalEntryPoints.Resolve(vk, EntryPoint);
        version = 0;
        if (query == null)
        {
            result = default;
            return false;
        }

        fixed (uint* output = &version)
            result = query(output);

        return true;
    }

    internal static string QueryFailed(int result)
        => $"the Vulkan loader could not report its instance version ({EntryPoint} returned {(Result)result})";

    internal static string MissingExport()
        => $"the Vulkan loader exposes no {EntryPoint}. A Vulkan 1.0 loader is below the 1.3 floor";

    internal static string BelowFloor(uint version)
        => $"the Vulkan loader reports instance version {VulkanDeviceRequirements.FormatApiVersion(version)}, "
            + "below the 1.3 floor this backend is built on";
}
