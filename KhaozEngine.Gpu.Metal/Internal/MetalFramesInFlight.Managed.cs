using System;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>
    /// <c>KE_METAL_FRAMES_IN_FLIGHT</c>, MM4'S KNOB: the ONE depth this backend pipelines at. Row 7 owns the
    /// constant (https://github.com/APKiwiOrg/KhaozEngine/issues/573) and
    /// <see cref="MetalRingAllocator"/> and <see cref="MetalStagingArena"/> read it.
    ///
    /// <para><b>IT BUYS RECORDINGS OF HEADROOM RATHER THAN FRAMES, AND THE NAME IS KEPT ANYWAY.</b> Both things
    /// this number sizes rotate at <c>MetalCommandList.Begin</c>, so the depth is how many RECORDINGS may be open
    /// or in flight before one has to wait, and a typical engine frame opens SEVERAL: the scene list, plus
    /// <c>Render3DPreview.Capture</c>, plus one per <c>OceanFftProducer</c> prime pass, plus one per
    /// <c>RetireBarrier.Submit</c> (which exists whenever completion fences are supported, and on this backend
    /// that is always). Frames of headroom is therefore this number DIVIDED BY the recordings a frame makes, which
    /// is a property of the consumer's frame rather than of this backend, so no number here can state it. The
    /// variable keeps the name <c>KE_METAL_FRAMES_IN_FLIGHT</c> because a consumer tuning it has met the same name
    /// on both sibling backends and renaming a field lever costs more than the vocabulary does, but nothing that
    /// reasons about depth may read "frames" literally. See <see cref="MetalRingAllocator"/> for the
    /// segment-per-recording model itself.</para>
    ///
    /// <para><b>ONE NUMBER, ONE WAIT, AND THAT IS THE DIFFERENCE FROM THE VULKAN SIBLING (M-R2).</b> There the
    /// same number governs two things that each BLOCK, a per-list command-pool slot and a per-frame ring segment,
    /// and conflating them is the mistake available. Here there is no command-buffer pool at all. An
    /// <c>MTLCommandBuffer</c> is single-use: the queue owns its memory, hands out a fresh one per <c>Begin</c>,
    /// and there is no reset, no pool object and no allocator to choose between, so V-R2's command-buffer ring
    /// has nothing to hold. The uniform ring's segment acquire is the ONLY thing on this backend that ever waits
    /// on the GPU during a recording, so <c>BackpressureStallCount</c> means one thing here where it means two on
    /// Vulkan. The per-list staging arena is cut to the same depth and rotates on the same index, and it
    /// deliberately never waits: a slot whose blocks the GPU has not finished with keeps them until a later
    /// visit, which is what keeps that number single-sourced.</para>
    ///
    /// <para><b>THE HEADLESS FLOOR IS 1 HERE AND 2 ON VULKAN, and that is a derived difference rather than a copied
    /// constant drifting.</b> The Vulkan floor is 2 because at 1 every list would own ONE command pool, so every
    /// <c>Begin</c> would advance onto the slot it had just used and wait for its own previous record to finish
    /// on the GPU: a synchronous round trip per RECORD rather than a frame of latency. That argument needs a
    /// per-list pool ring to be true and this backend has none, so what is left at 1 is the shape the Direct3D 11
    /// backend already calls its honest degenerate case: one recording of latency, one stall per recording, and a
    /// configuration that proves the backpressure counter counts something real. It is a legal setting to
    /// MEASURE at and a terrible one to ship, which is what a floor is for.
    /// <b>ONE THING BEHAVES DIFFERENTLY THERE AND IT IS DELIBERATE:</b> the device-level every-segment write
    /// (<see cref="MetalRingAllocator.UpdateBuffer"/>) BLOCKS at this depth. It never blocks at any other, because
    /// it copies the current segment ungated and defers the rest, and at a depth of one the current segment is the
    /// only one there is, so an ungated copy would be M-M7's race with nothing between it and the GPU. Correct but
    /// slow is the right direction at a debugging depth, and it is the reason a capture taken at 1 is evidence
    /// about backpressure rather than about the cost of a device-level uniform write.</para>
    ///
    /// <para>Presenting devices accept only 2 or 3, because M-W4 uses the same depth for the uniform ring and
    /// <c>CAMetalLayer.maximumDrawableCount</c>, whose supported counts are 2 and 3. The host is known before
    /// the ring is sized, and swapchain attachment is private to creation. A nonblank environment override
    /// outside the device's range WARNs with that range and uses the default, without clamping. An explicit
    /// programmatic setting outside the range is refused with <see cref="ArgumentOutOfRangeException"/>,
    /// carrying the setting's name and rejected value, before the layer is configured.</para>
    ///
    /// <para><b>THE BET THIS TURNS OFF.</b> MM4 says 3 is enough that ring backpressure never blocks the CPU and
    /// that a drawable acquire does not become the frame's pacing, and its exit criterion is
    /// <c>BackpressureStallCount</c> zero across a full capture window. A non-zero count means 3 is the wrong
    /// number and not that the design is wrong, so the lever raises it rather than disabling anything. The
    /// deadline is rollout gate 4, and the tuning-knob survival rule applies: a knob may outlive its gate, but
    /// only if the exit criterion was met AT ITS DEFAULT, which is what stops "it is only a knob" from becoming a
    /// way to keep a failed default.
    /// <b>THE CRITERION HAS TO BE READ AGAINST THE RECORDINGS-PER-FRAME COUNT</b> of the scene it was measured on,
    /// for the reason above: three segments against a frame that opens four recordings is under one frame of
    /// headroom, so a zero there says something much stronger than a zero against a frame that opens one, and a
    /// non-zero may say the frame opens more lists than anyone counted rather than that the depth is wrong.</para>
    ///
    /// <para><b>COST OF RAISING IT</b>, so a field session knows what it is trading. Every uniform buffer in the
    /// process is allocated at its 256-aligned size times this number, each command list's staging arena keeps
    /// one more slot of pooled blocks, and a windowed device's <c>maximumDrawableCount</c> is set to it (M-W4),
    /// so raising a headless depth from three to four costs a third more uniform memory. Presenting devices
    /// can raise the depth only from two to three, adding one drawable with it. No command buffer anywhere is
    /// allocated per frame in flight, which is the whole of M-R2.</para>
    ///
    /// <para>Everything here is pure except <see cref="FromEnvironment"/>, so the parse is headless-testable on
    /// any operating system, matching <see cref="MetalValidation"/> and <see cref="MetalDeviceSelection"/>.</para>
    /// </summary>
    internal static partial class MetalFramesInFlight
    {
        /// <summary>
        /// THE UNCOMMITTED-COMMAND-BUFFER BOUND (section 6.1), which is <see cref="Default"/> plus one and is the
        /// one place this number says anything about command buffers at all.
        /// <para>
        /// <c>MTLCommandQueue</c> has a maximum number of UNCOMMITTED command buffers and <c>-commandBuffer</c>
        /// BLOCKS when it is reached. That is a real bound with a real block and it is not the ring's, so the
        /// backend keeps it out of reach rather than relying on it: <c>Begin</c> waits on the ring's frame slot
        /// first, which bounds how far ahead the frame loop can get, and
        /// <see cref="MetalUncommittedBuffers"/> asserts the count device-free. The PLUS ONE is the present
        /// command buffer M-W6 keeps on its own, and row 15 is what OCCUPIES it: until the swapchain landed the
        /// peak observed was one below the bound.
        /// </para>
        /// </summary>
        internal static int UncommittedBufferBound(int framesInFlight) => framesInFlight + 1;
    }
}
