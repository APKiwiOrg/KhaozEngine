using KhaozEngine.Gpu.TestKit;

namespace KhaozEngine.Tests.Gpu;

public static class VulkanBackendRegistration
{
    /// <summary>Registers the process's Vulkan test provider before discovery and capability probes.</summary>
    public static void EnsureRegistered() => VulkanTestProvider.Register();
}
