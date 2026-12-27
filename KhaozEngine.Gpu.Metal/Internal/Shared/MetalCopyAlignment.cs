using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>The multiple of four macOS requires of a buffer copy. The seam owns the check and its wording.</summary>
    internal static partial class MetalCopyAlignment
    {
        /// <summary>The multiple macOS requires of both offsets and of the size. The offset half of that is the
        /// seam's <see cref="GpuCopyAlignment.Bytes"/>, the same four, and
        /// <c>CopyBufferOffsetContractTests</c> pins the two together.</summary>
        internal const ulong Bytes = 4;

        /// <summary>Whether <paramref name="offsetBytes"/> can be passed to the copy selector as it stands.
        /// </summary>
        internal static bool IsAligned(ulong offsetBytes) => GpuCopyAlignment.IsAligned(offsetBytes);

        /// <summary>
        /// Refuse an offset the copy selector cannot take, naming which side of which command it came from.
        /// THE SEAM'S RULE AND THE SEAM'S WORDING (<see cref="GpuCopyAlignment.RequireAlignedOffset"/>), so a
        /// caller who hits this on macOS reads the same sentence a caller hits on the other three backends.
        /// </summary>
        /// <param name="offsetBytes">The caller's offset.</param>
        /// <param name="parameterName">The entry point's own parameter name, for the exception.</param>
        /// <param name="what">What the caller was doing, as a sentence opener ("A native Metal buffer copy").
        /// </param>
        /// <param name="side">Which end of the copy the offset belongs to ("source" or "destination").</param>
        /// <param name="payloadBytes">The upload payload size, if this is an upload refusal.</param>
        /// <exception cref="GpuCopyAlignmentException">The offset is not a multiple of
        /// <see cref="Bytes"/>.</exception>
        internal static void RequireAlignedOffset(ulong offsetBytes, string parameterName, string what,
            string side, uint? payloadBytes = null)
            => GpuCopyAlignment.RequireAlignedOffset(offsetBytes, parameterName, what, side, payloadBytes);
    }
}
