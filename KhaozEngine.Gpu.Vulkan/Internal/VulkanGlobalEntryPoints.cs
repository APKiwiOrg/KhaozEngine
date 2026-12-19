using System.Diagnostics.CodeAnalysis;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed unsafe class VulkanGlobalEntryPoints
{
    internal const string BootstrapName = "vkGetInstanceProcAddr";
    internal const string EnumerateLayersName = "vkEnumerateInstanceLayerProperties";
    internal const string CreateInstanceName = "vkCreateInstance";
    internal const string EnumerateExtensionsName = "vkEnumerateInstanceExtensionProperties";

    readonly delegate* unmanaged<InstanceCreateInfo*, AllocationCallbacks*, Instance*, Result> _create;
    readonly delegate* unmanaged<byte*, uint*, ExtensionProperties*, Result> _enumerateExtensions;

    VulkanGlobalEntryPoints(nint create, nint extensions)
    {
        _create = (delegate* unmanaged<InstanceCreateInfo*, AllocationCallbacks*, Instance*, Result>)create;
        _enumerateExtensions = (delegate* unmanaged<byte*, uint*, ExtensionProperties*, Result>)extensions;
    }

    internal static nint Resolve(Vk vk, string name) => vk.GetInstanceProcAddr(default(Instance), name);

    internal static bool TryLoad(Vk vk, [NotNullWhen(true)] out VulkanGlobalEntryPoints? globals,
        [NotNullWhen(false)] out string? missing)
    {
        nint create = Resolve(vk, CreateInstanceName);
        nint extensions = Resolve(vk, EnumerateExtensionsName);
        missing = create == 0 ? MissingEntryPoint(CreateInstanceName)
            : extensions == 0 ? MissingEntryPoint(EnumerateExtensionsName) : null;
        if (missing is not null)
        {
            globals = null;
            return false;
        }

        globals = new(create, extensions);
        return true;
    }

    internal static string MissingEntryPoint(string name) => $"the Vulkan loader does not expose {name}";

    internal Result CreateInstance(in InstanceCreateInfo info, out Instance instance)
    {
        instance = default;
        fixed (InstanceCreateInfo* request = &info)
        fixed (Instance* handle = &instance)
            return _create(request, null, handle);
    }

    internal Result EnumerateExtensions(uint* count, ExtensionProperties* properties)
        => _enumerateExtensions(null, count, properties);

    internal static delegate* unmanaged<uint*, LayerProperties*, Result> RequireLayerEnumerator(Vk vk)
    {
        var enumerate = (delegate* unmanaged<uint*, LayerProperties*, Result>)Resolve(vk, EnumerateLayersName);
        if (enumerate == null)
            throw VulkanBackendProvider.ThisMachineCannot(MissingEntryPoint(EnumerateLayersName));
        return enumerate;
    }
}
