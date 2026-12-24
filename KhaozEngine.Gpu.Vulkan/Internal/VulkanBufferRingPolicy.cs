using System;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>Which buffers have a segment per frame. A uniform buffer takes no other binding, which would read another frame's segment.</summary>
    internal static class VulkanBufferRingPolicy
    {
        /// <summary>The bits that describe HOW a buffer's bytes are bound, as opposed to where its memory lives.
        /// <see cref="GpuBufferUsage.Dynamic"/> and <see cref="GpuBufferUsage.Staging"/> are deliberately not
        /// here.</summary>
        const GpuBufferUsage BindingBits =
            GpuBufferUsage.VertexBuffer
            | GpuBufferUsage.IndexBuffer
            | GpuBufferUsage.UniformBuffer
            | GpuBufferUsage.StructuredBufferReadOnly
            | GpuBufferUsage.StructuredBufferReadWrite
            | GpuBufferUsage.IndirectBuffer;

        /// <summary>
        /// Whether a buffer of <paramref name="usage"/> is ring-backed, refusing the combination V-M7 forbids.
        /// </summary>
        /// <param name="usage">The description's usage flags, exactly as the seam's caller wrote them.</param>
        /// <returns>True for a uniform buffer, which is cut into <see cref="VulkanFramesInFlight"/> segments.
        /// False for everything else, whose <c>VkBuffer</c> is the caller's own size.</returns>
        /// <exception cref="ArgumentException">The uniform bit is combined with any other binding bit. See the
        /// class note: this is a documented backend divergence, not a bug.</exception>
        internal static bool ForBuffer(GpuBufferUsage usage)
        {
            if ((usage & GpuBufferUsage.UniformBuffer) == 0) return false;

            GpuBufferUsage others = usage & BindingBits & ~GpuBufferUsage.UniformBuffer;
            if (others == GpuBufferUsage.None) return true;

            throw new GpuBufferUsageArgumentException(GpuBufferUsageRefusal.UniformBindingCombination,
                $"A buffer was created as GpuBufferUsage.UniformBuffer | {others} on the native Vulkan backend, "
                + "which refuses that combination at creation. A uniform buffer here is RING-BACKED: it holds one "
                + "segment per frame in flight and the frame's base offset is supplied at the bind, as the dynamic "
                + "uniform descriptor's pDynamicOffsets entry. No other binding carries that base, so the "
                + $"{others} bind would address the first segment while the uniform bind addressed the current "
                + "one, and one frame's data would be read as another's with nothing thrown. The seam allows "
                + "the combination, so this is a documented divergence of GpuBackendKind.VulkanNative rather "
                + "than a defect. Create two buffers instead.",
                nameof(usage))
            {
                Usage = usage,
                ConflictingUsage = others,
            };
        }

        /// <summary>
        /// The same question WITHOUT the throw, for a caller that is auditing a usage rather than creating a
        /// buffer. A refused combination answers false here, because it is not ring-backed either.
        /// </summary>
        internal static bool IsRingBacked(GpuBufferUsage usage)
            => (usage & GpuBufferUsage.UniformBuffer) != 0
                && (usage & BindingBits & ~GpuBufferUsage.UniformBuffer) == GpuBufferUsage.None;

        /// <summary>Whether <paramref name="usage"/> is the combination <see cref="ForBuffer"/> refuses. Present so
        /// a diagnostic and a test can name the divergence without provoking the exception.</summary>
        internal static bool IsRefusedCombination(GpuBufferUsage usage)
            => (usage & GpuBufferUsage.UniformBuffer) != 0
                && (usage & BindingBits & ~GpuBufferUsage.UniformBuffer) != GpuBufferUsage.None;
    }
}
