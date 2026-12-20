using Silk.NET.Core.Contexts;
using Silk.NET.Core.Loader;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal static class VulkanInstanceBinding
{
    internal static Vk Open(LibraryLoader? loader = null)
    {
        var exports = new DefaultNativeContext(new LoaderNames().GetLibraryNames(),
            loader ?? LibraryLoader.GetPlatformDefaultLoader());
        try
        {
            Vk? vk = null;
            vk = new Vk(new MultiNativeContext(exports, new LamdaNativeContext(name => Resolve(vk, name))));
            return vk;
        }
        catch
        {
            exports.Dispose();
            throw;
        }
    }

    static nint Resolve(Vk? vk, string name)
    {
        if (vk is null || name == VulkanGlobalEntryPoints.BootstrapName)
            return 0;

        // An instance lookup also returns device commands that dispatch through the loader for its child devices.
        // https://docs.vulkan.org/refpages/latest/refpages/source/vkGetInstanceProcAddr.html
        return name switch
        {
            VulkanInstanceVersion.EntryPoint or
            VulkanGlobalEntryPoints.CreateInstanceName or
            VulkanGlobalEntryPoints.EnumerateExtensionsName or
            VulkanGlobalEntryPoints.EnumerateLayersName => VulkanGlobalEntryPoints.Resolve(vk, name),
            _ when vk.CurrentInstance is { } instance => vk.GetInstanceProcAddr(instance, name),
            _ => 0,
        };
    }

    // Keep Silk's Vulkan loader names while supplying our own dispatch context.
    sealed class LoaderNames : SearchPathContainer
    {
        public override string[] Windows64 => ["vulkan-1.dll"];
        public override string[] Windows86 => Windows64;
        public override string[] Linux => ["libvulkan.so.1"];
        public override string[] MacOS => ["libvulkan.dylib", "libMoltenVK.dylib"];
        public override string[] Android => ["libvulkan.so"];
        public override string[] IOS => ["__Internal"];
    }
}
