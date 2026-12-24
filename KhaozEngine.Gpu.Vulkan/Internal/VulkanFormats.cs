using System;
using System.Globalization;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>The formats and sample counts of the engine as Vulkan spells them.</summary>
    internal static partial class VulkanFormats
    {
        /// <summary>
        /// The <c>VkFormat</c> for a pixel format. <paramref name="depthStencil"/> asks for the DEPTH reading,
        /// which is what the incumbent passed when the texture carries
        /// <see cref="GpuTextureUsage.DepthStencil"/>: it turns a single-channel float into a real depth format
        /// and leaves everything else alone. Reproduced from <c>VkFormats.VdToVkPixelFormat</c>.
        /// </summary>
        internal static Format ToVkFormat(GpuPixelFormat format, bool depthStencil) => format switch
        {
            GpuPixelFormat.R8UNorm => Format.R8Unorm,
            GpuPixelFormat.R32Float => depthStencil ? Format.D32Sfloat : Format.R32Sfloat,
            // Veldrid answered R16G16B16A16Sfloat here, twice the size VulkanStagingLayout copies per texel.
            GpuPixelFormat.R16G16Float => Format.R16G16Sfloat,
            GpuPixelFormat.R32G32B32A32Float => Format.R32G32B32A32Sfloat,
            GpuPixelFormat.R8G8B8A8UNorm => Format.R8G8B8A8Unorm,
            GpuPixelFormat.B8G8R8A8UNorm => Format.B8G8R8A8Unorm,
            GpuPixelFormat.R16G16B16A16Float => Format.R16G16B16A16Sfloat,
            // The two combined depth formats carry their own depth reading whatever the flag says, exactly as the
            // incumbent's switch does: neither has a colour spelling to fall back to.
            GpuPixelFormat.D32FloatS8UInt => Format.D32SfloatS8Uint,
            GpuPixelFormat.D24UNormS8UInt => Format.D24UnormS8Uint,
            _ => throw Unmapped(format),
        };

        /// <summary>
        /// Whether a pixel format carries a STENCIL plane as well as a depth one. Both depth formats the seam has
        /// are combined, so this is true for every depth format except the single-channel float a depth-stencil
        /// texture turns into <c>VK_FORMAT_D32_SFLOAT</c>.
        /// </summary>
        internal static bool IsStencilFormat(GpuPixelFormat format)
            => format is GpuPixelFormat.D32FloatS8UInt or GpuPixelFormat.D24UNormS8UInt;

        /// <summary>
        /// The sample-count bit for a requested count, reproduced from <c>VkFormats.VdToVkSampleCount</c> over the
        /// six counts the incumbent's own enum has.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">A count that is not one of 1, 2, 4, 8, 16 or 32. It
        /// THROWS rather than falling silently to 1, which is decision C4's departure inherited for the reason it
        /// gives: the engine clamps upstream (<c>AntiAliasing.ResolveFor</c>), so a count arriving here came from a
        /// caller that skipped it, and a silent downgrade presents as a golden mismatch that reads like a rendering
        /// bug.</exception>
        internal static SampleCountFlags ToSampleCount(uint sampleCount) => sampleCount switch
        {
            1 => SampleCountFlags.Count1Bit,
            2 => SampleCountFlags.Count2Bit,
            4 => SampleCountFlags.Count4Bit,
            8 => SampleCountFlags.Count8Bit,
            16 => SampleCountFlags.Count16Bit,
            32 => SampleCountFlags.Count32Bit,
            _ => throw new ArgumentOutOfRangeException(nameof(sampleCount), sampleCount,
                "A native Vulkan texture sample count must be 1, 2, 4, 8, 16 or 32. "
                + sampleCount.ToString(CultureInfo.InvariantCulture)
                + " is not a sample count any Vulkan device can be asked for, and rounding it down would make a "
                + "framebuffer quietly not multisampled rather than saying so."),
        };

        static ArgumentOutOfRangeException Unmapped<T>(T value) where T : struct
            => new(nameof(value), value,
                $"Unmapped {typeof(T).Name} on the native Vulkan backend. The seam gained a member that this "
                + "mapping has not been taught, and guessing would render the wrong thing rather than fail.");
    }
}
