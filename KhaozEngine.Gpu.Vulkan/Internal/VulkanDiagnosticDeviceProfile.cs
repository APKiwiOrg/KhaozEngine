using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Vulkan.Internal;

/// <summary>Compiler capability discovery and the shared lifetime of its logical device.</summary>
internal sealed class VulkanDiagnosticDeviceProfile
{
    internal VulkanDiagnosticDeviceProfile(VulkanPipelineDiagnostics diagnostics)
    {
        Diagnostics = diagnostics;
        Loss = new(Liveness);
    }

    internal VulkanPipelineDiagnostics Diagnostics { get; }
    internal DeviceLiveness Liveness { get; } = new();
    internal VulkanDeviceLossLatch Loss { get; }
}
