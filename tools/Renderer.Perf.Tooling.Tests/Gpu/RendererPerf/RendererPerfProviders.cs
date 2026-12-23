using System.Runtime.CompilerServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.TestKit;
using KhaozEngine.Gpu.Vulkan;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

/// <summary>Runs this tool on the managed Vulkan and Metal providers, whose devices report the adapter identity its admission reads.</summary>
internal static class RendererPerfProviders
{
    static readonly IGpuBackendProvider Vulkan = KhaozEngineVulkan.CreateControl();
    static readonly IGpuBackendProvider Metal = KhaozEngineMetal.CreateControl();

    [ModuleInitializer]
    internal static void Initialize()
    {
        GpuTestRegistration.RegisterVulkan = RegisterVulkan;
        GpuTestRegistration.RegisterMetal = () => GpuBackendProviders.Register(GpuBackendKind.MetalNative, Metal);
    }

    internal static void RegisterVulkan() => GpuBackendProviders.Register(GpuBackendKind.VulkanNative, Vulkan);
}
