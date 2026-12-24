using System;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

namespace KhaozEngine.Gpu.Metal.Internal.ObjC
{
    /// <summary>
    /// An <c>MTLCommandBuffer</c> handle, with the members this row needs: commit, a blocking wait, and the
    /// status and error pair decision M-G4's latch is built on.
    /// <para>
    /// IT ARRIVES AUTORELEASED, from <see cref="MTLCommandQueue.CommandBuffer"/>, so every caller is inside an
    /// <see cref="ObjCAutoreleasePool"/> scope. A buffer used and committed INSIDE one pool scope needs nothing
    /// else, and calling <see cref="Release"/> on one would be an over-release, which is a crash somewhere else
    /// entirely.
    /// </para>
    /// <para>
    /// <b>A BUFFER HELD ACROSS POOL SCOPES IS THE EXCEPTION, AND IT NEEDS <see cref="Retain"/>.</b> The setup
    /// command buffer of M-M9 accumulates uploads from separate calls and commits once, so it outlives the pool
    /// the queue handed it out in, and the pop of that pool would release it: the next append would then message
    /// a freed object. That is a use-after-free rather than a leak, and it is the failure this pair exists to
    /// prevent. The rule is the ordinary Objective-C one, written down because the surrounding rule is the
    /// opposite: whoever holds an autoreleased object past its pool retains it, and releases it once when done.
    /// </para>
    /// <para>
    /// THE THREE ENCODER FACTORIES ARE HERE AND THEY ALL HAND BACK AUTORELEASED OBJECTS TOO. Exactly one encoder
    /// may be open on a buffer at a time, which is Metal's rule rather than a policy this backend invents, and
    /// <c>MetalEncoderScope</c> is the one type that owns the transitions. These members do not enforce that: a
    /// handle type reproduces the API and the state machine sits above it.
    /// </para>
    /// <para>
    /// THE COMPLETION HANDLER IS NOT HERE. <c>-addCompletedHandler:</c> and the <c>[UnmanagedCallersOnly]</c>
    /// block behind it belong to the timeline row
    /// (https://github.com/APKiwiOrg/KhaozEngine/issues/571), whose handler's ONLY job is to read
    /// <see cref="Status"/> and <see cref="Error"/> and hand them to this row's latch (M-F2). Row 1's spike
    /// already proved the handler fires from a global block literal with no delegate and no GC handle on the
    /// path, so what row 5 adds is the wiring rather than the answer.
    /// </para>
    /// </summary>
    /// <param name="Handle">The Objective-C object, or <see cref="IntPtr.Zero"/> for nil.</param>
    internal readonly record struct MTLCommandBuffer(IntPtr Handle)
    {
        /// <summary>True when the queue would not make one, which is a device that is already in trouble.</summary>
        internal bool IsNull => Handle == IntPtr.Zero;

        /// <summary>Retain this buffer, for a holder that keeps it past the autorelease pool it was created in.
        /// See the type summary: the only holder that does is the device's setup command buffer.</summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void Retain()
        {
            if (Handle != IntPtr.Zero) ObjCRuntime.ObjcRetain(Handle);
        }

        /// <summary>Release a buffer that was <see cref="Retain"/>ed. Never called on one that was not: an
        /// autoreleased object released by hand is an over-release.</summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void Release()
        {
            if (Handle != IntPtr.Zero) ObjCRuntime.ObjcRelease(Handle);
        }

        /// <summary><c>-commit</c>. Enqueues the buffer if it was not already enqueued, so commit order IS
        /// execution order when commits are serialised (M-N2).</summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void Commit() => ObjCMsgSend.SendVoid(Handle, ObjCRuntime.Sel("commit"));

        /// <summary>
        /// <c>-waitUntilCompleted</c>: block this thread until the GPU has finished this buffer AND everything
        /// committed to the queue before it, because a queue executes in enqueue order.
        /// <para>
        /// That property is the whole of what makes <c>MetalQueueDrain</c> a real drain without a shared
        /// event, which is why this row can honour M-F6's "drain BEFORE teardown" while the timeline is still
        /// another row's work.
        /// </para>
        /// </summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void WaitUntilCompleted()
            => ObjCMsgSend.SendVoid(Handle, ObjCRuntime.Sel("waitUntilCompleted"));

        /// <summary><c>-status</c>.</summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal MTLCommandBufferStatus Status()
            => (MTLCommandBufferStatus)ObjCMsgSend.SendNInt(Handle, ObjCRuntime.Sel("status"));

        /// <summary><c>-error</c>, nil on every buffer that did not fail.</summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal NSError Error() => new(ObjCMsgSend.Send(Handle, ObjCRuntime.Sel("error")));

        /// <summary>
        /// <c>-renderCommandEncoderWithDescriptor:</c>. The ONE native call the deferred begin is (M-A1), taking
        /// the <c>MTLRenderPassDescriptor</c> that carries the attachments, the folded clears and the explicit
        /// store actions. Nil when Metal will not encode into this buffer, which M-W5's orphan-target rule is the
        /// answer to rather than a throw.
        /// </summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal IntPtr RenderCommandEncoder(IntPtr descriptor)
            => ObjCMsgSend.SendPtr(Handle, Selectors.RenderCommandEncoder, descriptor);

        /// <summary>
        /// <c>-blitCommandEncoder</c>: a new blit encoder, AUTORELEASED like the buffer that made it.
        /// <para>
        /// TWO CALLERS AND THEY WANT DIFFERENT THINGS FROM IT, which is why it hands back the typed handle rather
        /// than a raw pointer. The device-owned setup buffer opens one, records its copy and ends it in a single
        /// call (M-M9, <c>MetalSetupCommands</c>), so it wants <see cref="MTLBlitCommandEncoder"/>'s copy member.
        /// A command list opens one through <c>MetalEncoderSink</c> and holds it across calls under the
        /// one-encoder-at-a-time invariant, so it wants the bare handle and takes <c>.Handle</c>. One member
        /// serves both, because the difference is what the caller does with the encoder and not what
        /// <c>-blitCommandEncoder</c> returns.
        /// </para>
        /// <para>
        /// THE KIND WHOSE COST SECTION 2.1 IS ABOUT: opening one ENDS a render encoder, so a record-time upload
        /// that takes this path costs the next draw a full re-activation.
        /// </para>
        /// </summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal MTLBlitCommandEncoder BlitCommandEncoder()
            => new(ObjCMsgSend.Send(Handle, Selectors.BlitCommandEncoder));

        /// <summary>
        /// <c>-computeCommandEncoderWithDispatchType:</c> with <see cref="MTLDispatchType.Serial"/> (M-H4).
        /// <para>
        /// SERIAL IS WHAT MAKES THIS BACKEND NEED NO DEPENDENT-DISPATCH HAZARD MACHINERY: dispatches inside one
        /// serial encoder do not overlap, so a dispatch that reads what an earlier one wrote is ordered without a
        /// barrier. The dispatch type is passed rather than defaulted because
        /// <c>-computeCommandEncoder</c> is the concurrent-capable form on some paths and the difference is
        /// invisible until a chain reads stale data.
        /// </para>
        /// </summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal IntPtr ComputeCommandEncoder(MTLDispatchType dispatchType)
            => ObjCMsgSend.SendPtrNInt(Handle, Selectors.ComputeCommandEncoder, (nint)dispatchType);

        /// <summary>
        /// <c>-presentDrawable:</c>: schedule <paramref name="drawable"/> to be presented when this buffer
        /// completes. The ONE thing M-W6's separate present command buffer carries.
        /// <para>
        /// ITS ORDERING IS THE QUEUE's AND NOTHING ELSE. A Metal queue executes in enqueue order and
        /// <c>-commit</c> enqueues, so a present committed after the frame's own buffer runs after it, which is
        /// the same guarantee encoding the present ONTO the frame's buffer would give. That is the whole reason
        /// 11.2 can decline the idiomatic form without giving anything up.
        /// </para>
        /// <para>
        /// THIS BUFFER SIGNALS NO TIMELINE VALUE, deliberately, which is why teardown drains the QUEUE rather than
        /// the timeline (M-F5, <see cref="MetalQueueDrain"/>): a counted drain cannot see a buffer the timeline
        /// allocated no value for.
        /// </para>
        /// </summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void PresentDrawable(IntPtr drawable)
            => ObjCMsgSend.SendVoidPtr(Handle, ObjCRuntime.Sel("presentDrawable:"), drawable);

        /// <summary>The three encoder factories' selectors, resolved once per process (#1114) because every encoder
        /// boundary sends one. The buffer's other selectors are once per submit and stay on
        /// <see cref="ObjCRuntime.Sel"/>.</summary>
        [SupportedOSPlatform("macos")]
        static class Selectors
        {
            internal static readonly IntPtr RenderCommandEncoder =
                ObjCRuntime.Sel("renderCommandEncoderWithDescriptor:");
            internal static readonly IntPtr BlitCommandEncoder = ObjCRuntime.Sel("blitCommandEncoder");
            internal static readonly IntPtr ComputeCommandEncoder =
                ObjCRuntime.Sel("computeCommandEncoderWithDispatchType:");
        }
    }
}
