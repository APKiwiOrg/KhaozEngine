using Silk.NET.Core.Loader;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal static class VulkanInstanceVersion
{
    internal const string EntryPoint = "vkEnumerateInstanceVersion";

    internal static uint Require(Vk vk)
    {
        uint version = 0;
        Result result;
        try
        {
            result = vk.EnumerateInstanceVersion(ref version);
        }
        catch (SymbolLoadingException exception)
        {
            throw VulkanBackendProvider.ThisMachineCannot(MissingExport(exception.GetType().Name));
        }

        VulkanResultCodes.Require(result, EntryPoint);
        if (version < VulkanDeviceRequirements.MinimumApiVersion)
            throw VulkanBackendProvider.ThisMachineCannot(BelowFloor(version));

        return VulkanDeviceRequirements.MinimumApiVersion;
    }

    internal static string QueryFailed(int result)
        => $"the Vulkan loader could not report its instance version ({EntryPoint} returned {(Result)result})";

    internal static string MissingExport(string exceptionName = nameof(SymbolLoadingException))
        => $"the Vulkan loader exposes no {EntryPoint}, which means a 1.0 loader, and "
            + $"this backend needs 1.3 ({exceptionName})";

    internal static string BelowFloor(uint version)
        => $"the Vulkan loader reports instance version {VulkanDeviceRequirements.FormatApiVersion(version)}, "
            + "below the 1.3 floor this backend is built on";
}
