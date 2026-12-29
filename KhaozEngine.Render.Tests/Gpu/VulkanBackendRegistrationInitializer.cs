using System.Runtime.CompilerServices;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Registers native Vulkan at assembly load, so a filtered run of plain facts that never reaches the GPU gate still has it.</summary>
    internal static class VulkanBackendRegistrationInitializer
    {
        [ModuleInitializer]
        internal static void RegisterNativeVulkan()
        {
            if (!RendererPerfAssemblyAccess.OfflineVerifier) VulkanBackendRegistration.EnsureRegistered();
        }
    }
}
