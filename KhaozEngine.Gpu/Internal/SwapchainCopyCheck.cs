using System;
using System.Globalization;

namespace KhaozEngine.Gpu.Internal
{
    /// <summary>
    /// The destination rule of <see cref="IGpuSwapchainCapture.CopySwapchainColor"/>, in one place for the three
    /// native backends. A whole copy demands two identical shapes: Direct3D 11's <c>CopyResource</c> and the Metal
    /// and Vulkan whole-image copies all refuse or misbehave on a mismatch, so it is refused here, by name and
    /// identically, before anything is recorded.
    /// </summary>
    internal static class SwapchainCopyCheck
    {
        /// <summary>
        /// Refuse <paramref name="destination"/> unless it has <paramref name="swapchain"/>'s width, height and
        /// colour format, one mip and one sample.
        /// </summary>
        /// <exception cref="GpuSwapchainCopyArgumentException">The colour count or shapes differ. The reason and shape properties identify the refusal.</exception>
        internal static void RequireDestination(IGpuFramebuffer swapchain, IGpuTexture destination)
        {
            ArgumentNullException.ThrowIfNull(swapchain);
            ArgumentNullException.ThrowIfNull(destination);

            GpuPixelFormat[] colour = swapchain.Outputs.Colour;
            if (colour.Length != 1)
            {
                throw new GpuSwapchainCopyArgumentException(GpuSwapchainCopyRefusal.ColourAttachmentCount,
                    "A swapchain copy needs a swapchain framebuffer with exactly one colour attachment, and this one "
                    + "has " + colour.Length.ToString(CultureInfo.InvariantCulture) + ".", nameof(swapchain))
                {
                    ColourAttachmentCount = colour.Length,
                };
            }

            RequireDestination(swapchain.Width, swapchain.Height, colour[0], destination);
        }

        internal static void RequireDestination(uint width, uint height, GpuPixelFormat format, IGpuTexture destination)
        {
            if (destination.Width != width || destination.Height != height || destination.Format != format
                || destination.MipLevels != 1 || destination.SampleCount != 1)
                throw DestinationMismatch(width, height, format, destination);
        }

        internal static GpuSwapchainCopyArgumentException DestinationMismatch(uint width, uint height,
            GpuPixelFormat format, IGpuTexture destination)
            => new(GpuSwapchainCopyRefusal.DestinationShapeMismatch,
                "A swapchain copy is a whole copy, so the destination must match the swapchain image exactly. The "
                + "destination is " + Shape(destination.Width, destination.Height, destination.Format,
                    destination.MipLevels, destination.SampleCount)
                + " and the swapchain image is " + Shape(width, height, format, 1, 1) + ".",
                nameof(destination))
            {
                SourceWidth = width,
                SourceHeight = height,
                SourceFormat = format,
                DestinationWidth = destination.Width,
                DestinationHeight = destination.Height,
                DestinationFormat = destination.Format,
                DestinationMipLevels = destination.MipLevels,
                DestinationSampleCount = destination.SampleCount,
            };

        /// <summary>The refusal every backend gives a swapchain copy recorded in a list that never bound the
        /// swapchain framebuffer.</summary>
        internal const string NotBoundMessage =
            "CopySwapchainColor needs a command list that bound the swapchain framebuffer in this recording. Record "
            + "the copy in the frame's own list, after it binds SwapchainFramebuffer.";

        /// <summary>
        /// Refuse a swapchain copy unless the list bound the swapchain framebuffer in its current recording. Only
        /// that list is ordered after the image's acquire and holds its rendered contents. Each backend supplies
        /// the fact from its own command list.
        /// </summary>
        /// <exception cref="InvalidOperationException"><paramref name="boundThisRecording"/> is false.</exception>
        internal static void RequireSwapchainBound(bool boundThisRecording)
        {
            if (!boundThisRecording) throw new GpuSwapchainCopyStateException(GpuSwapchainCopyRefusal.SwapchainNotBound, NotBoundMessage)
            {
                Command = "CopySwapchainColor",
            };
        }

        static string Shape(uint width, uint height, GpuPixelFormat format, uint mipLevels, uint sampleCount)
            => string.Create(CultureInfo.InvariantCulture,
                $"{width}x{height} {format}, {mipLevels} mip(s), {sampleCount} sample(s)");
    }
}
