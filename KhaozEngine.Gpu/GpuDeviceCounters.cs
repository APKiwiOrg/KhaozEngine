namespace KhaozEngine.Gpu
{
    /// <summary>
    /// THE SOAK COUNTERS A DEVICE KEEPS ABOUT ITSELF, cumulative since it was created and read LIVE, so a
    /// telemetry session can carry the numbers a field soak is judged on. Surfaced on
    /// <see cref="IGpuDevice.Counters"/>, <see cref="GpuDeviceContext.Counters"/> and <c>AppWindow.Counters</c>,
    /// and projected into a session's sample rows by <see cref="GpuTelemetryChannels"/>.
    /// <para>
    /// WHY CUMULATIVE AND NOT PER FRAME, which is the one design question here. A telemetry session has two
    /// channels: a header written once at the start, and a sample row written whenever the consumer decides. A
    /// per-frame value belongs to neither. The header is a snapshot of creation-time facts, and a sample row
    /// carrying "the frame that just ended" reports only the frames the sampler happened to land on, which for a
    /// counter whose pass condition is ZERO ACROSS A WHOLE WINDOW is the wrong question answered precisely. A
    /// cumulative counter sampled at any cadence settles it by subtraction: the window's stalls are the last row
    /// minus the first, exactly, and the per-frame figure is that difference over
    /// <see cref="FramesBegun"/>'s difference. The backend keeps its per-frame rolls for the debug overlay and for
    /// its own tests. What crosses the seam is the shape that survives sampling.
    /// </para>
    /// <para>
    /// ABSENT IS NOT ZERO, and <see cref="HasValue"/> is the whole reason this is not a bag of nullable longs.
    /// Zero stalls IS the passing result, so a backend that keeps no counters must not report the same numbers as
    /// a backend that kept them and never stalled. The default value answers false and is what every incumbent
    /// Veldrid path gave, Veldrid Metal included. Native Direct3D 11, both Vulkan providers and Metal report
    /// populated snapshots. Direct3D 11 reports zero for acquisition because its present has no acquire step.
    /// Headless Vulkan devices report zero for swapchain acquisitions and frames begun.
    /// </para>
    /// <para>
    /// THE TWO BACKPRESSURE READINGS ARE SEPARATE MEMBERS AND MUST STAY SEPARATE
    /// (https://github.com/APKiwiOrg/KhaozEngine/issues/499). <see cref="BackpressureStallCount"/> is the wait
    /// that blocked when the CPU reached a busy ring segment. The managed Vulkan provider also counts waits
    /// for a command list's oldest pool slot. The frames-in-flight count sizes both rings on that provider.
    /// <see cref="OffTimelineDeferred"/> is a device-level buffer write that met a segment an earlier frame was
    /// still using and queued its bytes behind that work. A non-zero off-timeline count beside a zero stall count is a specific
    /// diagnosis, namely that the segment count is fine and a caller is writing off-timeline against in-flight
    /// work. Folding them would destroy that reading and make the zero-stall criterion unreachable for a reason
    /// that has nothing to do with pipeline depth.
    /// </para>
    /// </summary>
    public readonly struct GpuDeviceCounters
    {
        /// <summary>
        /// Build a populated counter set. Every backend that HAS these numbers calls this, and every backend that
        /// does not leaves the default, so calling it with all zeros is a deliberate statement that the device
        /// counted and found nothing.
        /// </summary>
        /// <param name="framesBegun">Frames the device has opened, the denominator for any per-frame figure.</param>
        /// <param name="drainCount">Waits for the GPU to go idle that actually blocked.</param>
        /// <param name="drainMs">Milliseconds those drains spent blocked, summed.</param>
        /// <param name="backpressureStallCount">Frame boundaries that blocked on a busy ring segment.</param>
        /// <param name="backpressureStallMs">Milliseconds those stalls spent blocked, summed.</param>
        /// <param name="offTimelineDeferred">Off-timeline buffer writes queued against an in-flight segment.</param>
        /// <param name="offTimelineOutstanding">Those queued writes still waiting for a segment to be reopened.</param>
        /// <param name="acquireWaitCount">Recorded swapchain acquisition entries since device creation.
        /// See <see cref="AcquireWaitCount"/> for backend-specific recording rules.</param>
        /// <param name="acquireWaitMs">Full API-call durations of the recorded acquisition entries, summed in
        /// milliseconds. These durations include API work, not only blocking time.</param>
        public GpuDeviceCounters(
            long framesBegun,
            long drainCount,
            double drainMs,
            long backpressureStallCount,
            double backpressureStallMs,
            long offTimelineDeferred,
            long offTimelineOutstanding,
            long acquireWaitCount,
            double acquireWaitMs)
        {
            HasValue = true;
            FramesBegun = framesBegun;
            DrainCount = drainCount;
            DrainMs = drainMs;
            BackpressureStallCount = backpressureStallCount;
            BackpressureStallMs = backpressureStallMs;
            OffTimelineDeferred = offTimelineDeferred;
            OffTimelineOutstanding = offTimelineOutstanding;
            AcquireWaitCount = acquireWaitCount;
            AcquireWaitMs = acquireWaitMs;
        }

        /// <summary>
        /// True when this device counted, false on the default value every backend without counters answers with.
        /// Test it before reading anything else: a false here and an all-zero counter set are opposite facts, and
        /// the whole gate turns on telling them apart.
        /// </summary>
        public bool HasValue { get; }

        /// <summary>
        /// Frames this device has OPENED since it was created. It is the denominator: a per-frame drain cost is
        /// the difference in <see cref="DrainMs"/> between two sampled rows divided by the difference here, which
        /// is what the M2 criterion (under 0.2 ms of drain per frame) is stated against.
        /// </summary>
        public long FramesBegun { get; }

        /// <summary>
        /// Waits for the GPU to go idle that ACTUALLY BLOCKED, since device creation. A wait that a kill switch
        /// or a dead device turned into an immediate return is never counted, because counting those would report
        /// a run that never drained as having drained constantly for no time at all.
        /// <para>
        /// THE ALREADY-CAUGHT-UP EXEMPTION IS SCOPED TO THE BACKENDS THAT CAN HONOUR IT, and this member is not
        /// comparable across the two native backends without knowing which shape a backend has
        /// (https://github.com/APKiwiOrg/KhaozEngine/issues/545). A backend that can determine caught-up WITHOUT
        /// flushing does not count that call: the native Vulkan drain compares the timeline counter to the last
        /// SUBMITTED value, and on Vulkan that comparison genuinely means idle, because every GPU operation rides
        /// a <c>vkQueueSubmit</c> that took a timeline value. A backend whose drain must SIGNAL A FRESH POINT AND
        /// FLUSH counts every call instead, and the native Direct3D 11 one must: its immediate context can hold
        /// unflushed device-level work, from an <c>UpdateBuffer</c> or a map and unmap, that no fence value
        /// describes, so an early return there would report idle with work still buffered. Both are locally
        /// correct, and the consequence is that the same consumer call pattern reads higher on Direct3D 11 for a
        /// reason that is not a stall. <see cref="DrainMs"/> is barely affected, since a skipped drain costs about
        /// nothing, which is why the ms figure is the one to compare across backends and this count is not.
        /// </para>
        /// </summary>
        public long DrainCount { get; }

        /// <summary>Milliseconds those drains spent blocked, summed. The M2 number.</summary>
        public double DrainMs { get; }

        /// <summary>
        /// Waits that BLOCKED because the CPU ran further ahead of the GPU than this device's pipeline depth
        /// allows, since device creation. The M3 and MV3 number, and its exit criterion on both is that this does
        /// not move across a whole capture window. A non-zero reading says the pipeline is deeper than the
        /// frames-in-flight count allows on that machine, which is a tuning fact rather than a fault.
        /// <para>
        /// The managed Vulkan provider also counts command-list <c>Begin</c> waits for a busy pool slot.
        /// The C++ Vulkan provider and Metal allocate a command buffer for each recording and count ring stalls here.
        /// </para>
        /// </summary>
        public long BackpressureStallCount { get; }

        /// <summary>Milliseconds those stalls spent blocked, summed. Carried beside the count because a count with
        /// no cost attached cannot be weighed against raising the segment count, which costs memory in every
        /// uniform buffer at once.</summary>
        public double BackpressureStallMs { get; }

        /// <summary>
        /// Device-level buffer writes queued against busy ring segments since device creation, counted per segment.
        /// The C++ Vulkan provider orders the upload behind earlier GPU work on the queue. That deferral does
        /// not contribute to <see cref="BackpressureStallCount"/>.
        /// </summary>
        public long OffTimelineDeferred { get; }

        /// <summary>
        /// Deferred writes still outstanding. The C++ Vulkan provider removes them from the gauge when it
        /// retires their upload submissions. The managed Vulkan provider removes patches when it applies,
        /// coalesces or drops them.
        /// </summary>
        public long OffTimelineOutstanding { get; }

        /// <summary>
        /// Recorded swapchain acquisition entries since device creation. Metal records every current-frame
        /// drawable-resolution API attempt, including nonblocking and nil results, at the first swapchain bind
        /// or on demand for a present-only call. Repeated binds reuse the resolved result, including nil.
        /// Construction and Present do not pre-acquire the next frame. Metal's <see cref="FramesBegun"/>
        /// separately counts present boundaries, including skipped presents.
        /// <para>
        /// Managed Vulkan's semaphore path probes with a zero timeout and records only the subsequent blocking call
        /// when the probe reports not ready. Its explicit CPU-stall path records each stalling acquire.
        /// </para>
        /// <para>
        /// Direct3D 11 has no acquire step and reports zero, as does a headless device with no swapchain.
        /// <see cref="HasValue"/> distinguishes a device that keeps counters from one that reports none.
        /// </para>
        /// </summary>
        public long AcquireWaitCount { get; }

        /// <summary>
        /// Full API-call durations of the entries counted by <see cref="AcquireWaitCount"/>, summed in
        /// milliseconds. The durations include API work and are not isolated CPU blocking time. Interpret them
        /// with the backend-specific recording rules and count, rather than as GPU execution time.
        /// </summary>
        public double AcquireWaitMs { get; }
    }
}
