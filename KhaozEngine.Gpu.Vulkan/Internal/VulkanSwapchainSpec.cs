using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>The create-info values <see cref="VulkanSwapchainPolicy"/> decides for one swapchain.</summary>
    internal readonly record struct VulkanSwapchainSpec(
        uint ImageCount,
        Format Format,
        ColorSpaceKHR ColourSpace,
        VulkanExtent Extent,
        PresentModeKHR PresentMode,
        SurfaceTransformFlagsKHR PreTransform,
        CompositeAlphaFlagsKHR CompositeAlpha,
        ImageUsageFlags Usage,
        bool Clipped)
    {
        /// <summary>The composite alpha every swapchain this backend creates asks for.</summary>
        internal const CompositeAlphaFlagsKHR Opaque = CompositeAlphaFlagsKHR.OpaqueBitKhr;

        /// <summary>The usage bits every swapchain this backend creates asks for when no capture is requested.
        /// </summary>
        internal const ImageUsageFlags ColourAndTransferDst =
            ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferDstBit;

        /// <summary>The usage bits a swapchain asks for while a frame capture is requested: the base bits plus
        /// <c>TRANSFER_SRC</c>, which is what makes a swapchain image a copy source.</summary>
        internal const ImageUsageFlags ColourTransferDstAndSrc =
            ColourAndTransferDst | ImageUsageFlags.TransferSrcBit;

        /// <summary>
        /// Whether this spec can actually be handed to <c>vkCreateSwapchainKHR</c>. False on a zero extent, which
        /// a minimised window produces through its surface and which the specification forbids. The present
        /// boundary reads this instead of calling in and getting an error back, which is what makes a minimise
        /// a quiet frame rather than a validation failure.
        /// </summary>
        internal bool IsCreatable => Extent.IsPresentable && ImageCount != 0;

        /// <summary>Whether images made from this spec can be a copy source, which is the
        /// <c>TRANSFER_SRC</c> bit a frame capture needs.</summary>
        internal bool IsCopySource => (Usage & ImageUsageFlags.TransferSrcBit) != 0;
    }
}
