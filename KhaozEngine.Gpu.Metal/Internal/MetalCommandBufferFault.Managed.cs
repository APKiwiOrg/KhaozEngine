using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.Metal.Internal.ObjC;

namespace KhaozEngine.Gpu.Metal.Internal
{
    internal readonly partial record struct MetalCommandBufferFault
    {
        /// <summary>
        /// Read <paramref name="buffer"/>'s status and error. Called AFTER the buffer has finished, which for
        /// this row means after a blocking wait and for the timeline row
        /// (https://github.com/APKiwiOrg/KhaozEngine/issues/571) means inside the completion handler M-F2 keeps
        /// for exactly this job.
        /// <para>
        /// NOT <c>[Conditional("DEBUG")]</c> AND NOT BEHIND A KNOB, which is phase 3's <c>CheckResult</c> lesson
        /// arriving here: a latch built on checks that compile away in Release never fires in the only
        /// configuration anybody ships. M-G4 says every command buffer, in EVERY configuration, and the cost is
        /// two message sends per completed buffer.
        /// </para>
        /// </summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static MetalCommandBufferFault Read(MTLCommandBuffer buffer)
        {
            if (buffer.IsNull) return Completed;

            MTLCommandBufferStatus status = buffer.Status();
            NSError error = buffer.Error();
            if (error.IsNull) return new MetalCommandBufferFault(status, MTLCommandBufferError.None, "");

            return new MetalCommandBufferFault(status, (MTLCommandBufferError)error.Code(),
                error.LocalizedDescription());
        }
    }
}
