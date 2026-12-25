using Silk.NET.Core.Loader;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal static unsafe class VulkanInstanceVersion
{
    internal const string EntryPoint = "vkEnumerateInstanceVersion";

    internal static uint Require(Vk vk)
    {
        if (!TryQuery(vk, out Result result, out uint version, out VulkanMissingRequirement missing))
            throw VulkanBackendProvider.ThisMachineCannot(missing);

        VulkanResultCodes.Require(result, EntryPoint);
        if (version < VulkanDeviceRequirements.MinimumApiVersion)
            throw VulkanBackendProvider.ThisMachineCannot(BelowFloor(version));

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
