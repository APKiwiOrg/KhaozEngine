using System;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>
    /// The buffer usage bits, same shape and same reason as <see cref="VulkanImageUsage"/>.
    /// </summary>
    [Flags]
    internal enum VulkanBufferBinding
    {
        /// <summary>Nothing.</summary>
        None = 0,

        /// <summary><c>VK_BUFFER_USAGE_TRANSFER_SRC_BIT</c>. On every buffer, matching the incumbent.</summary>
        TransferSrc = 1 << 0,

        /// <summary><c>VK_BUFFER_USAGE_TRANSFER_DST_BIT</c>. On every buffer, matching the incumbent.</summary>
        TransferDst = 1 << 1,

        /// <summary><c>VK_BUFFER_USAGE_VERTEX_BUFFER_BIT</c>.</summary>
        Vertex = 1 << 2,

        /// <summary><c>VK_BUFFER_USAGE_INDEX_BUFFER_BIT</c>.</summary>
        Index = 1 << 3,

        /// <summary><c>VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT</c>.</summary>
        Uniform = 1 << 4,

        /// <summary>The Vulkan storage-buffer bit shared by both structured buffer kinds.</summary>
        Storage = 1 << 5,

        /// <summary><c>VK_BUFFER_USAGE_INDIRECT_BUFFER_BIT</c>.</summary>
        Indirect = 1 << 6,
    }

    internal static partial class VulkanViewPolicy
    {
        /// <summary>
        /// The buffer usage bits for <paramref name="usage"/>, reproduced from the incumbent's <c>VkBuffer</c>
        /// constructor.
        /// <para>
        /// THE RING COMBINATION IS NOT REFUSED HERE. <see cref="VulkanBufferRingPolicy.ForBuffer"/> owns that
        /// refusal and is the factory's FIRST statement, so this function is reached only for a usage that has
        /// already been accepted. Two throws for one rule is how the two drift apart.
        /// </para>
        /// </summary>
        internal static VulkanBufferBinding ForBuffer(GpuBufferUsage usage)
        {
            // TransferSrc | TransferDst on EVERY buffer, matching the incumbent, and load-bearing on both ends: a
            // staged upload copies INTO one and a readback copies OUT of one, and the seam declares neither.
            VulkanBufferBinding binding = VulkanBufferBinding.TransferSrc | VulkanBufferBinding.TransferDst;

            // A STAGING BUFFER TAKES THE TRANSFER BITS AND NOTHING ELSE. It is CPU-mapped and never bound, so a
            // binding bit on it would describe a use it cannot have. The incumbent reached the same set by the
            // longer road of testing each bit against a usage that carries none of them.
            if ((usage & GpuBufferUsage.Staging) != 0) return binding;

            if ((usage & GpuBufferUsage.VertexBuffer) != 0) binding |= VulkanBufferBinding.Vertex;
            if ((usage & GpuBufferUsage.IndexBuffer) != 0) binding |= VulkanBufferBinding.Index;
            if ((usage & GpuBufferUsage.UniformBuffer) != 0) binding |= VulkanBufferBinding.Uniform;
            if ((usage & (GpuBufferUsage.StructuredBufferReadOnly | GpuBufferUsage.StructuredBufferReadWrite)) != 0)
                binding |= VulkanBufferBinding.Storage;
            if ((usage & GpuBufferUsage.IndirectBuffer) != 0) binding |= VulkanBufferBinding.Indirect;

            return binding;
        }

        /// <summary>
        /// Which memory ladder a buffer of <paramref name="usage"/> allocates from (section 9.1). A staging buffer
        /// is READBACK, because the seam's only documented use for one is
        /// <see cref="IGpuDevice.Map(IGpuBuffer,GpuMapMode)"/> after a copy, and readback is the one rung that
        /// prefers a CACHED type and makes row 6's invalidate real code. A ring-backed uniform buffer is RING,
        /// which has no fallback at all (V-M4). Everything else is device-local.
        /// <para>
        /// <see cref="GpuBufferUsage.Dynamic"/> deliberately does NOT make a buffer host-visible here, which is one
        /// place this backend differs from the incumbent. On the incumbent a dynamic buffer is host-visible so its
        /// <c>Map</c> can write it, and the only dynamic buffers the engine creates are uniform buffers, which are
        /// RING-BACKED here and host-visible for a better reason. A dynamic vertex buffer would be written through
        /// the staging arena like any other, which costs a copy and buys the device-local read.
        /// </para>
        /// </summary>
        internal static VulkanMemoryUsage MemoryFor(GpuBufferUsage usage)
        {
            if ((usage & GpuBufferUsage.Staging) != 0) return VulkanMemoryUsage.Readback;
            if (VulkanBufferRingPolicy.IsRingBacked(usage)) return VulkanMemoryUsage.Ring;
            return VulkanMemoryUsage.DeviceLocal;
        }
    }
}
