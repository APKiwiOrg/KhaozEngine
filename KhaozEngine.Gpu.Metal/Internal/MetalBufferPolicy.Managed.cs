using System;
using System.Globalization;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>
    /// WHAT A BUFFER IS AT CREATION: its real allocation size, and the one usage combination this backend refuses.
    ///
    /// <para><b>THERE IS NO USAGE MAP HERE, AND THAT IS THE WHOLE OF M-M1 AND M-M2 IN ONE SENTENCE.</b> The Vulkan
    /// sibling derives seven <c>VkBufferUsageFlags</c> bits and a memory ladder from the seam's usage, and
    /// Direct3D 11 derives bind flags and a CPU access mode.
    /// Metal's <c>-newBufferWithLength:options:</c> takes a length and a
    /// storage mode and nothing else, so a buffer here has no declared use at all: what it is used for is decided
    /// entirely by where it gets bound. The value is inherited rather than chosen: the Veldrid Metal backend the
    /// engine shipped until <c>18.0.0</c> passed a literal <c>0</c> for the options of every buffer it created,
    /// which is Shared storage with the default cache mode, and this backend passes that same value spelled out
    /// (<c>MTLResourceOptions.SharedDefaultCache</c>).</para>
    ///
    /// <para><b>THE RING IS NOT BUILT HERE AND THE PREDICATE IT READS IS.</b> <see cref="IsRingBacked"/> is the
    /// creation-time question M-M6's two invariants are stated in terms of, and the uniform ring itself (one
    /// buffer of <c>stride * FramesInFlight</c>, the segment gate, the bind-time base) is
    /// <see cref="MetalUniformRing"/> and <see cref="MetalRingAllocator"/>. What that means for
    /// <see cref="AllocationBytes"/> is that a ring-backed buffer does NOT take it: its allocation is
    /// <see cref="MetalRingStride.TotalBytesFor"/> instead, and the 256-byte stride subsumes the four-byte
    /// rounding rather than stacking with it. The refusal below lives here rather than beside the ring because it
    /// is a CREATION failure and creation is where a consumer finds out.</para>
    /// </summary>
    internal static partial class MetalBufferPolicy
    {
        /// <summary>
        /// The real allocation size for a buffer the seam asked <paramref name="sizeInBytes"/> bytes for:
        /// <c>size + (4 - size % 4) % 4</c>, which is <c>MTLBuffer.ActualCapacity</c> reproduced exactly.
        /// <para>
        /// THE ROUNDING IS REPRODUCED RATHER THAN DROPPED, and the reason is a copy rather than an allocation.
        /// Section 9.3 keeps the size-rounding half of the <c>CopyBuffer</c> alignment handling this backend
        /// inherited: a copy whose SIZE is not a multiple of 4 is padded up on the aligned path, and it can only
        /// be padded up into bytes the destination buffer really owns. A buffer allocated at its exact requested
        /// size would make that pad a write past the end. The engine creates plenty of buffers whose size is not
        /// a multiple of 4 (a byte-per-texel upload staging buffer is the obvious one), so this is reached rather
        /// than theoretical.
        /// </para>
        /// <para>
        /// <see cref="IGpuBuffer.SizeInBytes"/> STILL REPORTS THE REQUESTED SIZE, which is the same split
        /// <c>Veldrid.MTL.MTLBuffer</c> drew in 2025 and the shape this one was taken from: <c>SizeInBytes</c> is
        /// what was asked for and <c>ActualCapacity</c> is what was allocated. A caller that saw the rounded size
        /// would compute a different element count from the same
        /// buffer on this backend than on the other two.
        /// </para>
        /// </summary>
        internal static uint AllocationBytes(uint sizeInBytes) => sizeInBytes + ((4 - (sizeInBytes % 4)) % 4);

        /// <summary>
        /// Refuse a write that runs off the end of a buffer, carrying its offset, write size and capacity
        /// on <see cref="GpuBufferTransferRangeException"/>. The write itself is
        /// an unguarded copy into <c>contents()</c>, so without this refusal the same mistake is a silent write
        /// into whatever the allocator put next.
        /// </summary>
        internal static void RequireWriteFits(uint offsetBytes, uint writeBytes, uint sizeInBytes)
        {
            if ((ulong)offsetBytes + writeBytes <= sizeInBytes) return;

            throw new GpuBufferTransferRangeException(GpuBufferTransferRefusal.WindowOutsideBuffer, nameof(writeBytes), writeBytes,
                "A native Metal buffer write of "
                + writeBytes.ToString(CultureInfo.InvariantCulture)
                + " bytes at offset "
                + offsetBytes.ToString(CultureInfo.InvariantCulture)
                + " runs past the end of a buffer of "
                + sizeInBytes.ToString(CultureInfo.InvariantCulture)
                + " bytes. The copy underneath is into contents() with no bound check of its own, so without "
                + "this refusal the same call overwrites whatever the driver placed after this allocation.")
            {
                OffsetBytes = offsetBytes,
                SizeBytes = writeBytes,
                BufferBytes = sizeInBytes,
            };
        }
    }
}
