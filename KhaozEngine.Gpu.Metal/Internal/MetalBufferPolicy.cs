namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>What a Metal buffer is at creation, and the one usage combination this backend refuses.</summary>
    internal static partial class MetalBufferPolicy
    {
        /// <summary>
        /// Whether a buffer of <paramref name="usage"/> is backed by the uniform ring. U3's first creation-time
        /// invariant, adopted verbatim (M-M6): ONLY <see cref="GpuBufferUsage.UniformBuffer"/> usage is
        /// ring-backed, so a structured buffer's own binding stays correct.
        /// </summary>
        internal static bool IsRingBacked(GpuBufferUsage usage) => (usage & GpuBufferUsage.UniformBuffer) != 0;

        /// <summary>
        /// U3's SECOND creation-time invariant (M-M6): a ring-backed buffer that ALSO declares a structured
        /// binding throws at creation.
        ///
        /// <para><b>THIS IS A DOCUMENTED BACKEND-DIVERGENT CREATION FAILURE rather than a defect.</b> The
        /// combination is legal on the seam, and it is vacuous in this engine today: nothing creates a buffer with
        /// a uniform bit and a structured bit at once. The ring rebases every
        /// bind of a ring-backed buffer by a per-frame offset, and a structured binding of the same buffer would
        /// read whichever segment the frame happened to land on. Refusing at creation is what turns that into a
        /// message at the call site instead of a wrong buffer read three subsystems away. The package README
        /// records it, which is the point of the decision: it should be found in the documentation rather than
        /// discovered by a consumer.</para>
        /// </summary>
        /// <exception cref="GpuBufferUsageArgumentException">The usage is ring-backed and declares a structured binding.</exception>
        internal static void RequireCreatable(GpuBufferUsage usage)
        {
            const GpuBufferUsage Structured =
                GpuBufferUsage.StructuredBufferReadOnly | GpuBufferUsage.StructuredBufferReadWrite;

            if (!IsRingBacked(usage) || (usage & Structured) == 0) return;

            throw new GpuBufferUsageArgumentException(GpuBufferUsageRefusal.UniformBindingCombination,
                "The native Metal backend cannot create a buffer that is both a uniform buffer and a structured "
                + "buffer (asked for "
                + usage.ToString()
                + "). A uniform buffer here is backed by the frame ring, which rebases every bind of it by a "
                + "per-frame offset, and a structured binding of the same buffer would read whichever segment "
                + "that frame happened to land on. The seam allows the combination and nothing in this engine "
                + "creates it, so this is a documented creation failure of this backend rather than a gap: "
                + "create two buffers.",
                nameof(usage))
            {
                Usage = usage,
                ConflictingUsage = usage & Structured,
            };
        }
    }
}
