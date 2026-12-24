using Silk.NET.Core.Loader;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal static unsafe partial class VulkanInstanceVersion
{
    internal static uint Require(Vk vk)
    {
        if (!TryQuery(vk, out Result result, out uint version, out VulkanMissingRequirement missing))
            throw VulkanBackendCreationChecks.ThisMachineCannot(missing);

        VulkanResultCodes.Require(result, EntryPoint);
        if (version < VulkanDeviceRequirements.MinimumApiVersion)
            throw VulkanBackendCreationChecks.ThisMachineCannot(BelowFloor(version));

        return VulkanDeviceRequirements.MinimumApiVersion;
    }

    internal static bool TryQuery(Vk vk, out Result result, out uint version,
        out VulkanMissingRequirement missing)
    {
        result = default;
        version = 0;
        delegate* unmanaged<uint*, Result> query;
        try
        {
            query = (delegate* unmanaged<uint*, Result>)VulkanGlobalEntryPoints.Resolve(vk, EntryPoint);
        }
        catch (SymbolLoadingException)
        {
            missing = VulkanGlobalEntryPoints.MissingEntryPoint(VulkanGlobalEntryPoints.BootstrapName);
            return false;
        }

        if (query == null)
        {
            missing = MissingExport();
            return false;
        }

        fixed (uint* output = &version)
            result = query(output);

        missing = default;
        return true;
    }
}
