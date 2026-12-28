using System;
using System.Globalization;
using KhaozEngine.Gpu.Metal.Internal.ObjC;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>What a finished Metal command buffer reported. The driver localizes the description, so only the code is stable.</summary>
    internal readonly partial record struct MetalCommandBufferFault(
        MTLCommandBufferStatus Status,
        MTLCommandBufferError Code,
        string Description)
    {
        /// <summary>The healthy answer: a buffer that completed with a nil error.</summary>
        internal static MetalCommandBufferFault Completed
            => new(MTLCommandBufferStatus.Completed, MTLCommandBufferError.None, "");

        /// <summary>
        /// Whether this reading is a FAILURE, which is the whole of what the latch acts on.
        /// <para>
        /// EITHER SIGNAL COUNTS, deliberately. Metal sets <c>status</c> to <c>Error</c> and hands back a non-nil
        /// <c>error</c> together, so in practice these agree, and requiring both would let a driver that reported
        /// only one of them slip a failure past the latch silently. Requiring either costs nothing on the healthy
        /// path, where both are absent.
        /// </para>
        /// </summary>
        internal bool IsFailure
            => Status == MTLCommandBufferStatus.Error || Code != MTLCommandBufferError.None;

        /// <summary>
        /// The STABLE token for this failure, which is what the telemetry session header carries so a capture can
        /// group across sessions. A code this build does not name still gets a token, as its number, because an
        /// unrecognised code is exactly the case where a reader most needs something to search for.
        /// </summary>
        internal string Token()
        {
            if (Code != MTLCommandBufferError.None)
            {
                return Enum.IsDefined(Code)
                    ? "MTLCommandBufferError" + Code
                    : "MTLCommandBufferError(" + ((long)Code).ToString(CultureInfo.InvariantCulture) + ")";
            }

            // Status said Error and the driver gave no code. Rare, and it still needs a token rather than
            // reporting as a healthy buffer.
            return "MTLCommandBufferStatusError";
        }
    }
}
