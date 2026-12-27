namespace KhaozEngine.Gpu.Vulkan.Internal;

/// <summary>What the log says when a window loses its surface.</summary>
internal static class VulkanSurfaceLoss
{
    /// <summary>The logger name of the report, which stays because players' logs already carry it.</summary>
    internal const string LoggerName = "VulkanPresentBoundary";

    internal static string Message(string call)
        => $"{call} reported the surface lost on the native Vulkan backend. Recreating the "
            + "swapchain against a lost surface fails the same way, so the boundary stops presenting "
            + "rather than spinning on a recreate that cannot succeed. Frames still record, submit and "
            + "complete into the orphan target, and the window will not update again.";
}
