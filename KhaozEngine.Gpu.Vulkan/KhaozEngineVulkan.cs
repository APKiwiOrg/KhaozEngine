using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;

namespace KhaozEngine.Gpu.Vulkan
{
    /// <summary>Registers the engine's Vulkan backend, the default on every system except macOS.</summary>
    public static class KhaozEngineVulkan
    {
        static readonly CppVulkanProvider _provider = new();

        /// <summary>Makes <see cref="GpuBackendKind.VulkanNative"/> creatable. It is safe on every system, loads nothing native, and a repeated call registers the same provider.</summary>
        public static void Register() => GpuBackendProviders.Register(GpuBackendKind.VulkanNative, _provider);

        /// <summary>Creates the managed Vulkan provider that the comparison suites and probes measure the C++ one against.</summary>
        internal static IGpuBackendProvider CreateControl() => new VulkanBackendProvider();
    }
}
