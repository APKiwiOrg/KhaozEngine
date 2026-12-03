using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal
{
    /// <summary>The transient internal targets written by the bundled prepare pass and sampled by the bundled accumulation pass.</summary>
    internal static class TemporalSplitFormats
    {
        /// <summary>The weighted Y, Co and Cg and the reactive difference (step 7), rounded to half float by both
        /// entry points.</summary>
        public const GpuPixelFormat Prepared = GpuPixelFormat.R16G16B16A16Float;

        /// <summary>The motion the display pixels centred on the texel reproject by, the surface's flags and the
        /// visibility decision's current mask.</summary>
        public const GpuPixelFormat Surface = GpuPixelFormat.R16G16B16A16Float;

        /// <summary>The expected depth of the surface those pixels reproject by.</summary>
        public const GpuPixelFormat Expected = GpuPixelFormat.R32Float;

        /// <summary>Step 6's edge motion, how far the dilated and centre motions lie apart.</summary>
        public const GpuPixelFormat Edge = GpuPixelFormat.R32Float;

        /// <summary>The targets in the first pass's output order: prepared, surface, expected and edge.</summary>
        public static readonly GpuPixelFormat[] Targets = [Prepared, Surface, Expected, Edge];

        /// <summary>Colour attachments the first pass writes: the targets and the history's previous depth.</summary>
        public static int FirstPassAttachments => Targets.Length + 1;

        /// <summary>Bytes a texel across the targets.</summary>
        public const int BytesPerTexel = 8 + 8 + 4 + 4;

        /// <summary>What the targets hold at an internal size.</summary>
        public static long Bytes(int internalWidth, int internalHeight) =>
            (long)internalWidth * internalHeight * BytesPerTexel;
    }
}
