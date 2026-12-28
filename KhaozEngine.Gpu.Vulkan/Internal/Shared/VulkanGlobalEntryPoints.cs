namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed partial class VulkanGlobalEntryPoints
{
    internal const string BootstrapName = "vkGetInstanceProcAddr";
    internal const string EnumerateLayersName = "vkEnumerateInstanceLayerProperties";
    internal const string CreateInstanceName = "vkCreateInstance";
    internal const string EnumerateExtensionsName = "vkEnumerateInstanceExtensionProperties";

    internal static VulkanMissingRequirement MissingEntryPoint(string name)
        => new(VulkanBackendCreationRefusal.MachineUnsupported, $"the Vulkan loader does not expose {name}");
}
