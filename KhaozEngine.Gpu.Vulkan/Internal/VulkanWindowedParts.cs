using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>Carries the construction inputs for the windowed device and its presentation boundary.</summary>
    internal sealed record VulkanWindowedParts(
        IVulkanSurfaceApi Surfaces,
        IVulkanSwapchainApi Swapchains,
        ulong Surface,
        VulkanExtent Requested,
        bool SyncToVerticalBlank,
        VulkanAcquireMode Acquire,
        GpuWindowKind Kind = default,
        DeviceLiveness? Ownership = null);

    /// <summary>
    /// WHAT THE CREATION PATH CARRIES FROM THE PROVIDER DOWN TO THE DEVICE on the windowed path: the seam's own
    /// request plus the acquire model this run resolved from the environment.
    /// <para>
    /// The acquire model is read ONCE, at creation, rather than at each boundary. Two reads of an environment
    /// variable that moved mid-process would give one device two acquire models, and MV2's A/B is a comparison of
    /// two captures each taken wholly in one position.
    /// </para>
    /// </summary>
    /// <param name="Request">The seam's windowed request: the window handle, the backbuffer size and the initial
    /// vsync setting.</param>
    /// <param name="Acquire">Which of MV2's two acquire models this run uses.</param>
    internal sealed record VulkanWindowRequest(GpuWindowedDeviceRequest Request, VulkanAcquireMode Acquire);
}
