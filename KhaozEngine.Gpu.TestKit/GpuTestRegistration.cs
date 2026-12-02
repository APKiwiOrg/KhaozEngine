using System;
using KhaozEngine.Gpu.Vulkan;

namespace KhaozEngine.Gpu.TestKit;

internal static class GpuTestRegistration
{
    internal static Action RegisterVulkan { get; set; } = KhaozEngineVulkan.Register;
}
