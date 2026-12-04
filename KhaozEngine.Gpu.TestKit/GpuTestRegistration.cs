using System;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Vulkan;

namespace KhaozEngine.Gpu.TestKit;

internal static class GpuTestRegistration
{
    internal static Action RegisterMetal { get; set; } = KhaozEngineMetal.Register;
    internal static Func<IDisposable>? SuppressProbeObservation { get; set; }
    internal static Action RegisterVulkan { get; set; } = KhaozEngineVulkan.Register;
}
