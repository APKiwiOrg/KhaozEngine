using System;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>The capabilities that are the same on every Vulkan device, and the device name as the seam reports it.</summary>
    internal static partial class VulkanCapabilityRead
    {
        /// <summary>
        /// FALSE, and it is the one capability that flips every image. Vulkan's clip space really does point Y the
        /// other way, and this backend answers false because it corrects for that at the source: the viewport it
        /// emits on a framebuffer change carries NEGATIVE height (7.2, row 12), which puts the rendered image the
        /// same way up as Direct3D's and leaves <c>GpuClip.Correct</c> as the identity. The incumbent answered
        /// false for the same reason through Veldrid's own negative-height viewport, so this is a reproduction
        /// rather than a divergence.
        /// </summary>
        internal const bool ClipSpaceYInverted = false;

        /// <summary>Vulkan normalized device depth is [0, 1], not the legacy GL [-1, 1].</summary>
        internal const bool DepthRangeZeroToOne = true;

        /// <summary>What the driver reported, untrimmed, or an empty string when it reported nothing.</summary>
        internal static string ReportedDeviceName(string? name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;

            int terminator = name.IndexOf('\0', StringComparison.Ordinal);
            return terminator >= 0 ? name.Substring(0, terminator) : name;
        }
    }
}
