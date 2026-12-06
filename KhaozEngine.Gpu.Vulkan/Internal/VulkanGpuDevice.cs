using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Internal;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>
    /// The engine's native Vulkan device as the GPU seam sees it: a real <c>VkDevice</c> and a real graphics
    /// queue, on the shared refcounted instance, that creates and destroys cleanly.
    /// <para>
    /// <b>EVERY MEMBER ON THIS TYPE IS BUILT.</b> The type began as work-breakdown row 4 of
    /// <c>docs/design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md</c> (the instance, the device, the queue, the
    /// selective feature enable, the device-loss latch, the liveness token and the validation pump) with each
    /// unbuilt member naming the row that builds it, and the swapchain pair was the last of those: row 17
    /// (https://github.com/APKiwiOrg/KhaozEngine/issues/527) made <see cref="ResizeSwapchain"/> and
    /// <see cref="Present"/> real, so nothing on this type refuses by naming a row any more. There are no
    /// recording rows left open either: row 15 (https://github.com/APKiwiOrg/KhaozEngine/issues/525) filled in
    /// the last of <c>VulkanCommandList</c>'s content, and that type's own doc is the ledger for it.
    /// The Direct3D 11 package's <c>D3D11ResourceFactory</c> landed the same way and its doc paragraph was
    /// rewritten at every fill-in, which is the discipline this paragraph is under too: it is a ledger, and a
    /// stale one is worse than none.
    /// </para>
    /// <para>
    /// <b>THE MEMBERS THAT ARE LIVE:</b> <see cref="Backend"/>, <see cref="Capabilities"/> (every member but the
    /// MSAA limit, see below), <see cref="Diagnostics"/> with both of its fields, <see cref="Counters"/> (every
    /// field, each off the subsystem that owns it, see below), both <c>Submit</c> overloads, all three
    /// <c>UpdateBuffer</c> overloads at BOTH levels, <see cref="Factory"/>, <see cref="PointSampler"/>,
    /// <see cref="LinearSampler"/>, both <c>UpdateTexture</c> overloads, both <c>Map</c> and <c>Unmap</c> pairs,
    /// <see cref="WaitForIdle"/>, <see cref="Dispose"/>, and since row 17 the swapchain pair too:
    /// <see cref="ResizeSwapchain"/> queues into the present boundary and <see cref="Present"/> IS the frame
    /// boundary.
    /// </para>
    /// <para>
    /// <b>RESOURCES ARE LIVE, AND SO IS THE SETUP COMMAND BUFFER THEY APPEND TO</b> (row 9,
    /// https://github.com/APKiwiOrg/KhaozEngine/issues/519). <see cref="Factory"/> hands out real buffers (a
    /// uniform buffer arrives ring-backed, everything else with device-local memory), real textures (a
    /// <c>VkImage</c> with every image view it will ever need already made and its canonical resting layout
    /// assigned, or a <c>VkBuffer</c> with the incumbent's software subresource layout when it is a staging
    /// texture), real samplers, real command lists and real fences. Every other member of that seam has since
    /// landed too, so the factory refuses nothing at all any more.
    /// NO CREATION SUBMITS ANYTHING: the clear and the first-ever
    /// transition go into ONE device-owned setup command buffer under its own short lock, flushed at the next
    /// submit or at any device-level read. See <c>VulkanGpuDevice.Resources.cs</c> and
    /// <see cref="VulkanSetupCommands"/>.
    /// </para>
    /// <para>
    /// <b>DESCRIPTORS ARE LIVE TOO</b> (row 10, https://github.com/APKiwiOrg/KhaozEngine/issues/520). The device
    /// owns one <see cref="VulkanDescriptors"/>: content-deduplicated <c>VkDescriptorSetLayout</c>s and
    /// <c>VkPipelineLayout</c>s (V-D5, which is what makes row 11's compatibility test a pointer compare), and
    /// descriptor pools sized from actual demand whose free path restores EVERY counted type including both
    /// dynamic ones (V-D3). <c>CreateResourceLayout</c> and <c>CreateResourceSet</c> hand out real objects: one
    /// <c>VkDescriptorSet</c> allocated and written once at creation with the bind window as its range (V-M6).
    /// The subsystem hangs off THIS object and off the resource factory and off nothing a recorder can reach,
    /// which is decision V-D2's structural enforcement rather than a preference.
    /// </para>
    /// <para>
    /// <b>AND SO ARE PIPELINES</b> (row 13, https://github.com/APKiwiOrg/KhaozEngine/issues/523). The device owns
    /// one <see cref="VulkanPipelines"/>: the pipeline seam and a <c>VkPipelineCache</c> created WITH the device,
    /// seeded from a disk blob keyed on <c>(pipelineCacheUUID, driverVersion, engine version)</c> and written back
    /// in the teardown window below (V-S7). It is the first caller of the descriptors' pipeline-layout cache and
    /// of the dynamic-uniform limit check that lives with it, and it hangs off this object and the resource
    /// factory and nothing a recorder can reach, for a reason of its own: creating a pipeline is a shader compile,
    /// so a recorder able to reach one could compile inside a frame. A command list gets the one-call
    /// <see cref="IVulkanPipelineBinder"/> instead.
    /// </para>
    /// <para>
    /// <b>THE COMMAND PATH IS LIVE, LIFECYCLE AND RECORDING BOTH</b> (rows 7 and 8,
    /// https://github.com/APKiwiOrg/KhaozEngine/issues/517 and
    /// https://github.com/APKiwiOrg/KhaozEngine/issues/518). <c>CreateCommandList</c> hands out a real
    /// <see cref="VulkanCommandList"/> with its own per-slot <c>VkCommandPool</c>s, <c>Begin</c> and <c>End</c>
    /// work, <c>Submit</c> is ONE <c>vkQueueSubmit</c> under one short lock that allocates and signals the
    /// timeline value inside it, and a record-time <c>UpdateBuffer</c> on a ring-backed uniform buffer is a memcpy
    /// into that frame's segment. Everything else a list could record landed on top of that, the last of it in
    /// row 15 (https://github.com/APKiwiOrg/KhaozEngine/issues/525), so no member of that type names a row any
    /// more either. A list is
    /// reachable through the SEAM from row 9 onward, as <c>IGpuResourceFactory.CreateCommandList</c>, and it now
    /// arrives with its own staging arena so a record-time write to a NON-uniform buffer stages and copies rather
    /// than refusing. See <c>VulkanGpuDevice.Submit.cs</c>.
    /// </para>
    /// <para>
    /// <b>THE UNIFORM RING IS LIVE AND HAS BUFFERS IN IT</b> (row 8,
    /// https://github.com/APKiwiOrg/KhaozEngine/issues/518). The device owns one
    /// <see cref="VulkanRingAllocator"/>: the device-wide frame segment, the completion gate that recycles it into
    /// the same backpressure accumulator the command lists stall into, and the off-timeline write's pending-patch
    /// queue. Row 9's <c>CreateBuffer</c> cuts a ring for every uniform buffer, after
    /// <see cref="VulkanBufferRingPolicy.ForBuffer"/> has answered. The FRAME BOUNDARY that rotates the segment
    /// is <see cref="Present"/>, live since row 17, and a headless device rotates it there too.
    /// </para>
    /// <para>
    /// <b>THE COMPLETION TIMELINE IS LIVE AND IS NOW REACHABLE THROUGH THE SEAM</b> (row 5,
    /// https://github.com/APKiwiOrg/KhaozEngine/issues/515). The device owns one timeline <c>VkSemaphore</c>, a
    /// real <c>IGpuFence</c> over it and the deferred-disposal retire list, and <see cref="WaitForIdle"/> is the
    /// counted <c>vkWaitSemaphores</c> drain on it. Row 9's <c>IGpuResourceFactory.CreateFence</c> hands out
    /// <see cref="VulkanTimeline.CreateFence"/>'s fences, which is the last thing that subsystem was waiting for.
    /// <c>SupportsCompletionFences</c> was already true in this device's partial capability read, and it is now
    /// backed by a real primitive rather than by a promise about one.
    /// </para>
    /// <para>
    /// <b>THE BLOCK SUBALLOCATOR IS LIVE AND EVERY RESOURCE ALLOCATES OUT OF IT</b> (row 6,
    /// https://github.com/APKiwiOrg/KhaozEngine/issues/516). The device owns one
    /// <see cref="VulkanMemoryAllocator"/>: chunks pooled by <c>(memoryTypeIndex, linear|optimal)</c>, first-fit
    /// with alignment correction and coalescing free, persistent whole-chunk mapping, dedicated allocations on
    /// driver preference or above a size threshold, and flush and invalidate on the non-coherent path. Row 9 binds
    /// every <c>VkBuffer</c> and every <c>VkImage</c> to one of its offsets, on the ladder
    /// <see cref="VulkanViewPolicy.MemoryFor"/> chooses. The retire path was wired from that row, so a chunk that
    /// empties is returned behind the timeline rather than freed underneath a submission.
    /// </para>
    /// <para>
    /// <b><see cref="Capabilities"/> IS <see cref="VulkanCapabilityRead"/>'s ANSWER
    /// FINAL</b> (row 18, https://github.com/APKiwiOrg/KhaozEngine/issues/528). The assembly moved off this
    /// creation path into a device-free type, so the five constants, the device-name normalisation and the
    /// sample-count floor are all plain <c>[Fact]</c>s on a machine with no loader, and
    /// <c>NativeVsVeldridVulkanCapabilityParityTests</c> held the whole set against the incumbent's with ZERO
    /// permitted differences (V-G1), a stricter bar than the Direct3D 11 backend's because there was no
    /// incumbent capability defect to correct here. That test went away with the incumbent in 18.0.0.
    /// <c>SupportedMsaaSampleCounts</c> now preserves the per-format mask intersection. The compatibility
    /// <c>MaxMsaaSampleCount</c> is its highest member. See <see cref="VulkanMsaaLimit"/>.
    /// </para>
    /// </summary>
    internal sealed unsafe partial class VulkanGpuDevice : IGpuDevice
    {
        static readonly ILogger log = Log.For<VulkanGpuDevice>();

        // NULL ON THE DEVICE-FREE TEST HOOK'S DEVICE AND NOWHERE ELSE. Every shipped path comes through
        // VulkanGpuDevice.Create.cs with a real lease, and the one caller that passes null is CreateOverSeams,
        // which builds a device with no Vulkan loader under it at all. Read through Instance, which refuses by
        // name rather than by a NullReferenceException. See VulkanGpuDevice.OverSeams.cs.
        readonly VulkanInstanceLease<VulkanInstance>? _instance;
        readonly DeviceLiveness _liveness;
        readonly DeviceLiveness _ownership;
        readonly GpuWindowKind? _windowKind;
        readonly VulkanDeviceLossLatch _loss;
        readonly VulkanTimeline _timeline;
        readonly VulkanRetireList _retired = new();
        readonly VulkanMemoryAllocator _memory;
        readonly IVulkanCommandApi _commands;
        readonly VulkanSubmitQueue _submits;
        readonly WaitAccumulator _backpressure = new();
        readonly VulkanRingAllocator _rings;
        readonly VulkanResourceOwner _resources;
        readonly VulkanStagingSource _staging;
        readonly VulkanSetupCommands _setup;
        readonly VulkanDescriptors _descriptors;
        readonly VulkanShaderModuleCache _modules;
        readonly VulkanPipelines _pipelines;
        readonly VulkanResourceFactory _factory;
        readonly VulkanStagingMaps _maps;
        readonly VulkanSampler _pointSampler;
        readonly VulkanSampler _linearSampler;
        readonly WaitAccumulator _acquireWaits = new();
        readonly VulkanPresentBoundary? _present;
        readonly int _framesInFlight;
        readonly GpuDispatchLimits _dispatchLimits;
        readonly Device _device;
        readonly bool _softwareAdapter;
        readonly object _lifecycle = new();

        // THE ONE SUBMIT LOCK (V-W8), owned here rather than by the submit queue because TWO subsystems need the
        // same one: vkQueueSubmit's ordering and the uniform ring's off-timeline write (9.2). Two locks over one
        // queue is not a serialisation at all, and a ring on its own lock could not make its segment-owner read
        // exact, since the window it depends on is inside this lock.
        readonly object _submitLock = new();

        volatile bool _disposed;
        bool _syncToVerticalBlank;

        /// <summary>
        /// The shared <c>VkInstance</c> this device leased, for the members that need the loaded entry points or
        /// the validation rung. Refuses BY NAME on a device the test hook built, which holds no lease because
        /// there is no loader under it. It lives here rather than with that hook because the members that read it
        /// are shipped ones: <see cref="Dispose"/> routes past it on the null rather than reading it, and
        /// <c>CreateCommandList</c> is the refusal itself.
        /// </summary>
        /// <exception cref="InvalidOperationException">This device was built by <c>CreateOverSeams</c> and has no
        /// instance.</exception>
        VulkanInstance Instance
            => _instance?.Value ?? throw new VulkanDeviceWiringException(VulkanDeviceWiringRefusal.InstanceMissing,
                "This native Vulkan device was built over fake seams by the test hook, so it holds no VkInstance "
                + "and no loaded entry points. The members that need them (command-list creation, and the "
                + "teardown that destroys the real device) are not reachable on such a device. Drive the device's "
                + "own wiring instead, or take a real device through VulkanGpuDevice.CreateHeadless.")
            {
                NativeObjectKind = "VkInstance",
            };

        VulkanGpuDevice(VulkanInstanceLease<VulkanInstance>? instance, Device device, Queue graphicsQueue,
            uint graphicsQueueFamily, GpuCapabilities capabilities, bool softwareAdapter,
            DeviceLiveness liveness, VulkanDeviceLossLatch loss, VulkanTimeline timeline,
            IVulkanDeviceMemoryApi memoryApi, VulkanMemoryFacts memoryFacts, IVulkanCommandApi commands,
            IVulkanResourceApi resourceApi, IVulkanSetupSink setupSink, IVulkanDescriptorApi descriptorApi,
            IVulkanShaderApi shaderApi, IVulkanPipelineApi pipelineApi,
            VulkanPipelineCacheFile? pipelineCache, SpirvBytesCache? spirvBytes,
            uint maxDynamicUniformBuffers, int framesInFlight, GpuDispatchLimits dispatchLimits,
            VulkanWindowedParts? windowed, Func<IVulkanTimestampApi>? createTimestampApi = null,
            VulkanTimestampSupport timestamps = default, SpirvCompileCache? compileCache = null,
            VulkanStagingMaps? stagingMaps = null)
        {
            _instance = instance;
            _device = device;
            GraphicsQueue = graphicsQueue;
            GraphicsQueueFamily = graphicsQueueFamily;
            _softwareAdapter = softwareAdapter;
            _liveness = liveness;
            _ownership = windowed?.Ownership ?? liveness;
            _windowKind = windowed?.Kind;
            _loss = loss;
            _timeline = timeline;
            _maps = stagingMaps ?? new();
            _commands = commands;
            _framesInFlight = framesInFlight;
            _dispatchLimits = dispatchLimits;
            Capabilities = capabilities;
            TimestampSupport = timestamps;

            // BUILT HERE for the same reason the allocator below is: the lock that orders vkQueueSubmit and the
            // timeline it allocates values from are both this device's, and a submit queue handed in would either
            // need the timeline before the device exists or bring a second lock, and two locks over one queue is
            // not a serialisation at all.
            _submits = new VulkanSubmitQueue(commands, timeline, _submitLock);

            // BUILT HERE, on the SAME lock and the SAME backpressure accumulator the submit path and the command
            // lists use. The ring's segment gate reads this device's one timeline, its off-timeline write takes
            // this device's one submit lock, and its stalls land in the one accumulator MV3 reads, so all three
            // have to be the device's rather than the ring's own.
            _rings = new VulkanRingAllocator(framesInFlight, timeline, _backpressure, _submitLock);

            // BUILT HERE rather than handed in, because the retire list its chunk destroys go through is this
            // object's own field. Passing the allocator in would mean either handing that list out before the
            // device exists or building a second one, and a second retire list splits the deferred destroys in
            // two so that neither drain sees all of them.
            _memory = new VulkanMemoryAllocator(memoryApi, memoryFacts, new VulkanTimelineRetirement(
                timeline, _retired));

            // THE RESOURCE SUBSYSTEM (row 9), built here for the reason everything else on this line is: it is
            // assembled out of four things only the device has (the native resource seam, the one allocator, the
            // one timeline and the one retire list), and a resource created against a second allocator or a second
            // retire list would free memory into a pool nobody drains.
            _resources = new VulkanResourceOwner(resourceApi, _memory, timeline, _retired);
            _staging = new VulkanStagingSource(_resources, _ownership);

            // THE SETUP COMMAND BUFFER (V-M10) AND ITS OWN LOCK (V-W8), on the device's frame depth, its own
            // command pools and its own staging arena. Its flush takes the submit lock UNDER its own lock, which
            // is why it is handed the submit queue rather than the raw lock.
            _setup = new VulkanSetupCommands(
                new VulkanCommandPoolRing(commands, framesInFlight, timeline, _backpressure),
                setupSink,
                new VulkanStagingArena(_staging, framesInFlight),
                _submits,
                liveness);

            // THE DESCRIPTOR SUBSYSTEM (row 10), on its OWN owner rather than on _resources. That separation is
            // decision V-D2's enforcement: the recording type's field graph legitimately reaches
            // VulkanResourceOwner through the staging block lifetime edge, so a descriptor pool hung off that
            // record would sit on the far side of the one allowance the unreachability walk makes.
            _descriptors = new VulkanDescriptors(
                new VulkanDescriptorOwner(descriptorApi, timeline, _retired), maxDynamicUniformBuffers);

            // THE SHADER MODULE CACHE (row 16), on the device rather than on the factory, so the dedup is per
            // VkDevice: a module handle is a child of one device and sharing one across two would be a use of a
            // handle the other device never made. It takes no timeline and no retire list, because nothing here
            // is ever destroyed mid-life. Every handle is shared and they all go at teardown.
            _modules = new VulkanShaderModuleCache(shaderApi);

            // THE PIPELINE SUBSYSTEM (row 13), on its OWN owner for the reason the descriptors have one: creating
            // a pipeline is a shader compile, so the seam that can do it must not sit anywhere a recorder's field
            // graph reaches. It takes the DESCRIPTORS' pipeline-layout cache rather than making one, because a
            // second cache would hand out two handles for one set-layout array and silently break the pointer
            // compare row 11's compatibility prefix is. The disk cache is RESOLVED BY THE CALLER rather than
            // here, so a test can hand it a directory it owns or no cache at all: the environment read is also a
            // PRUNE, and a device-free test building a device must not sweep a developer's cache folder as a side
            // effect. The shipped path resolves it as an ARGUMENT in the constructor call, so the prune happens
            // inside the same expression that builds the device: see VulkanGpuDevice.Create.cs.
            _pipelines = new VulkanPipelines(
                new VulkanPipelineOwner(pipelineApi, timeline, _retired),
                _descriptors.PipelineLayouts,
                pipelineCache);

            _factory = new VulkanResourceFactory(_resources, _rings, _setup, _descriptors, _modules, _pipelines,
                () => CreateCommandList(), () => _timeline.CreateFence(), capabilities,
                memoryFacts.MinUniformBufferOffsetAlignment, spirvBytes, createTimestampApi, timestamps, compileCache);

            // THE SHARED PAIR WRAPS ON ALL THREE AXES (section 14), built from VulkanSharedSamplers and NOT from
            // the identically named GpuSamplerDescription statics, which default every axis to CLAMP. Neither
            // wrapper owns its VkSampler, so a consumer that disposes one destroys nothing.
            _pointSampler = new VulkanSampler(
                _resources, VulkanSharedSamplers.Point, capabilities.SamplerAnisotropy, ownsSampler: false);
            _linearSampler = new VulkanSampler(
                _resources, VulkanSharedSamplers.Linear, capabilities.SamplerAnisotropy, ownsSampler: false);

            // THE PRESENT BOUNDARY IS BUILT LAST, and it has to be: its orphan target is created through THIS
            // object's resource factory, and its drain is this object's timeline. It creates the first swapchain
            // and takes the first acquire inside its own constructor, which is what makes SwapchainFramebuffer
            // valid from the moment the device exists rather than from the first present.
            if (windowed is not null)
            {
                _syncToVerticalBlank = windowed.SyncToVerticalBlank;
                _present = new VulkanPresentBoundary(
                    windowed.Surfaces, windowed.Swapchains, windowed.Surface, windowed.Requested,
                    windowed.SyncToVerticalBlank, windowed.Acquire, framesInFlight, _submitLock,
                    // THE TIMELINE DRAIN AND NOTHING ELSE. Not this device's WaitForIdle, which also flushes the
                    // setup command buffer: that flush takes the SETUP lock, the boundary calls this holding the
                    // SUBMIT lock, and setup-under-submit is the one lock order V-W8 forbids.
                    () => _timeline.WaitForIdle(),
                    new VulkanOrphanTarget(CreateOrphanTarget),
                    _acquireWaits);
            }
        }

        // WHAT AN IMAGELESS FRAME RENDERS INTO (V-W4): an ordinary render-target texture at the swapchain's own
        // format, so a pipeline built against the swapchain framebuffer is validated against the same output
        // description whether a real image or this is bound. One mip, one layer, one sample, no depth, matching
        // the swapchain framebuffer's shape exactly.
        IGpuTexture CreateOrphanTarget(VulkanExtent extent, GpuPixelFormat format)
            => _factory.CreateTexture(new GpuTextureDescription(
                extent.Width, extent.Height, format, GpuTextureUsage.RenderTarget));

        /// <inheritdoc/>
        public GpuBackendKind Backend => GpuBackendKind.VulkanNative;

        /// <inheritdoc/>
        public GpuCapabilities Capabilities { get; }
        internal VulkanTimestampSupport TimestampSupport { get; }

        /// <summary>The ONE queue this device has, graphics and (on a windowed device) presentation both (V-N5).
        /// Held here because it is the device's, and read by the command-list row
        /// (https://github.com/APKiwiOrg/KhaozEngine/issues/517) and the swapchain row
        /// (https://github.com/APKiwiOrg/KhaozEngine/issues/527), which are the two that submit and present
        /// through it. The timeline row deliberately does NOT: a semaphore wait needs no queue, which is half the
        /// argument for it being the drain (V-F4).</summary>
        internal Queue GraphicsQueue { get; }

        /// <summary>The family that queue came from. Command pools are created against it, which is why it
        /// travels with the device rather than being re-derived per pool.</summary>
        internal uint GraphicsQueueFamily { get; }

        /// <summary>
        /// The device's ONE completion timeline (V-F1). Every submission takes its next value, every fence holds
        /// one, and the drain waits on the last one handed out. Exposed because it is the primitive rows 7, 8 and
        /// 9 are all built on: the submit path allocates and signals, the uniform ring gates a segment on it, and
        /// the resource factory hands out fences from it.
        /// </summary>
        internal VulkanTimeline Timeline => _timeline;

        /// <summary>
        /// The deferred-disposal retire list (V-F9). A resource's <c>Dispose</c> records
        /// <see cref="VulkanTimeline.LastAllocated"/> here with its own native destroy, and the destroy runs once
        /// the counter passes that value. Its depositors are row 7's command lists, whose per-slot
        /// <c>VkCommandPool</c>s go here when a list is disposed with submissions outstanding, row 9's buffers,
        /// textures and samplers, row 9's staging blocks, and the allocator's own emptied chunks. Every entry is
        /// TERMINAL: it ends its own children inline rather than retiring them, which is what bounds the
        /// retirement depth at the two generations the teardown drains twice for. See
        /// <see cref="VulkanResourceOwner.RetireTerminal"/>.
        /// </summary>
        internal VulkanRetireList Retired => _retired;

        /// <summary>
        /// The device's ONE block suballocator (V-M1, section 9.1). Every <c>vkAllocateMemory</c> this backend
        /// ever makes goes through it, and its chunk destroys are already routed through <see cref="Retired"/>, so
        /// memory returns to the driver only once the timeline has passed the value recorded at free time.
        /// <para>
        /// Every buffer, every image and every staging block comes out of it. It is created with the device rather
        /// than with the first resource for the reason the timeline was: a device-owned primitive that every later
        /// row can assume exists needs no lazy-creation rule, and its teardown slot in <see cref="Dispose"/> is
        /// decided once here instead of by whichever row first allocated something.
        /// </para>
        /// </summary>
        internal VulkanMemoryAllocator Memory => _memory;

        /// <summary>
        /// The device's ONE uniform ring allocator (V-M5, section 9.2): the frame segment every ring-backed uniform
        /// buffer writes into, the completion gate that recycles it, and the off-timeline write's pending-patch
        /// queue.
        /// <para>
        /// Every uniform buffer cuts a ring out of it, at the point <see cref="VulkanBufferRingPolicy.ForBuffer"/>
        /// answers yes inside <c>CreateBuffer</c>. Everything a ring needs from the device is this object's:
        /// the segment index, the timeline its gate reads, the submit lock its off-timeline write takes, and the
        /// backpressure accumulator its stalls land in.
        /// </para>
        /// <para>
        /// AND ITS FRAME BOUNDARY IS <see cref="Present"/>, live since row 17
        /// (https://github.com/APKiwiOrg/KhaozEngine/issues/527), which calls
        /// <see cref="VulkanRingAllocator.BeginFrame"/> and then <see cref="DrainRetiredResources"/> AFTER the
        /// present has released the submit lock, which the allocator refuses a caller by name for.
        /// </para>
        /// </summary>
        internal VulkanRingAllocator Rings => _rings;

        /// <inheritdoc/>
        /// <remarks>Decision V-G2's <c>softwareAdapter</c> and V-G4's <c>deviceLossReason</c>, both filled from
        /// this row: the first from the chosen device's type and driver id, the second from the latch, which is
        /// null until something is latched and is the header field #427 asks for.</remarks>
        public GpuDeviceDiagnostics Diagnostics => new(_softwareAdapter, _loss.HeaderValue);

        /// <inheritdoc/>
        /// <remarks>
        /// EVERY FIELD IS NOW A MEASUREMENT TAKEN FROM THE SUBSYSTEM THAT OWNS IT, and which subsystem that is
        /// matters enough to say here. <c>DrainCount</c> and <c>DrainMs</c> come off
        /// <see cref="VulkanTimeline.TotalDrain"/> and are the M2 numbers (V-F4). <c>BackpressureStallCount</c>
        /// and <c>BackpressureStallMs</c> come off the device's BACKPRESSURE <see cref="WaitAccumulator"/> and
        /// are MV3's, counting BOTH of that accumulator's meanings on one number: a command list's <c>Begin</c>
        /// blocking on its own oldest pool slot, and a uniform ring's frame boundary finding its segment still in
        /// flight (row 8). The two are
        /// folded deliberately, because both say the pipeline is deeper than
        /// <c>KE_VULKAN_FRAMES_IN_FLIGHT</c> allows and both are fixed by the same lever.
        /// <c>OffTimelineDeferred</c> and <c>OffTimelineOutstanding</c> come off
        /// <see cref="VulkanRingAllocator.OffTimelinePatches"/> and are deliberately NOT folded into that number:
        /// a deferred patch is not a stall at all (see <see cref="RingPatchStats"/>).
        /// <c>FramesBegun</c> and the <c>AcquireWait</c> pair come off the present boundary (row 17), so both read
        /// 0 on a HEADLESS device, which has no swapchain and opens no frame at this seam. That zero is literally
        /// true about such a device rather than a placeholder, which is the bar the struct's own "absent is not
        /// zero" rule sets for reporting <c>HasValue</c> at all.
        /// <para>
        /// WHAT A READER STILL MUST NOT DO is divide by <c>FramesBegun</c> while it is 0, which on a headless
        /// device it stays, or compare <c>DrainCount</c> against the Direct3D 11 native backend's. That one
        /// counts EVERY <c>WaitForIdle</c>, because its drain has to signal and flush to know it is idle, and
        /// this one counts only the drains with outstanding submissions, because comparing the timeline counter
        /// against the last submitted value genuinely means idle here. Both are locally right and the two
        /// numbers are not the same measurement. <c>DrainMs</c> is comparable, because the drains this one skips
        /// cost about nothing. Scoping the seam doc's own wording to match is
        /// https://github.com/APKiwiOrg/KhaozEngine/issues/545.
        /// </para>
        /// </remarks>
        public GpuDeviceCounters Counters
        {
            get
            {
                WaitTotals drain = _timeline.TotalDrain;
                WaitTotals stalls = _backpressure.Totals;
                RingPatchStats patches = _rings.OffTimelinePatches;

                // Named, because the two longs and the two doubles sit next to each other: a transposed pair here
                // compiles, passes every test, and reports a stall count as a drain count in the field.
                WaitTotals acquires = _acquireWaits.Totals;

                return new GpuDeviceCounters(
                    framesBegun: _present?.FramesBegun ?? 0,
                    drainCount: drain.Count,
                    drainMs: drain.TotalMs,
                    backpressureStallCount: stalls.Count,
                    backpressureStallMs: stalls.TotalMs,
                    offTimelineDeferred: patches.Deferred,
                    offTimelineOutstanding: patches.Outstanding,
                    acquireWaitCount: acquires.Count,
                    acquireWaitMs: acquires.TotalMs);
            }
        }

        /// <inheritdoc/>
        /// <remarks>
        /// THE OFF-TIMELINE WRITE (V-M8, section 9.2), which is the device-level half of the split. On a
        /// RING-BACKED uniform buffer it reaches EVERY segment, so a value written once at load time or when a
        /// setting changes persists for the buffer's life exactly as it did on the Veldrid leg, where the buffer
        /// has one copy. It NEVER BLOCKS: a segment an earlier frame is still reading takes the bytes as a pending
        /// patch that the frame boundary opening that segment replays, so a caller already holding the submit lock
        /// is legal.
        /// <para>
        /// A NON-UNIFORM buffer takes the other path: its bytes go into the DEVICE-OWNED staging arena and a
        /// <c>vkCmdCopyBuffer</c> plus a narrowed barrier are appended to the setup command buffer of V-M10, which
        /// is what off-timeline means for anything that is not persistently mapped. Nothing is submitted here
        /// either: that batch flushes at the next submit or at the next device-level read.
        /// </para>
        /// </remarks>
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
            => UpdateOffTimeline(b, offsetBytes, MemoryMarshal.AsBytes(data));

        /// <inheritdoc/>
        /// <remarks>Same routing as the span overload. A null array is refused rather than treated as empty,
        /// because a caller that meant "write nothing" passes an empty span.</remarks>
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, T[] data) where T : unmanaged
        {
            ArgumentNullException.ThrowIfNull(data);
            UpdateOffTimeline(b, offsetBytes, MemoryMarshal.AsBytes<T>(data));
        }

        /// <inheritdoc/>
        /// <remarks>Same routing as the span overload.</remarks>
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged
            => UpdateOffTimeline(b, offsetBytes,
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in data), 1)));

        // Says how many mappings were still open when the device was torn down. A correct consumer closes every
        // one, and a non-zero count is a readback that held a pointer across teardown.
        static void ReportForgottenMaps(int open)
        {
            if (open == 0) return;

            log.Warn($"{open} native Vulkan staging mappings were still open when the device was disposed. The "
                + "memory behind them went with the device, so they are forgotten rather than closed, and an "
                + "Unmap after this point is a call about a resource with nothing under it.");
        }

        // Says what the descriptor subsystem released. Logged at debug rather than warn because none of these
        // numbers is a defect: a non-zero pool count at teardown is a program that built resource sets, and the
        // gap between the layouts asked for and the set layouts created is decision V-D5's dedup working.
        static void ReportDescriptorTeardown((int PipelineLayouts, int SetLayouts, int Pools) destroyed)
        {
            if (destroyed.PipelineLayouts == 0 && destroyed.SetLayouts == 0 && destroyed.Pools == 0) return;

            log.Debug($"The native Vulkan device destroyed {destroyed.PipelineLayouts} shared pipeline layouts, "
                + $"{destroyed.SetLayouts} shared descriptor set layouts and {destroyed.Pools} descriptor pools "
                + "at teardown. Both layout kinds are CONTENT-SHARED, so these counts are distinct shapes rather "
                + "than distinct IGpuResourceLayout objects.");
        }

        // Persists the VkPipelineCache and destroys it, and says what happened. Debug rather than warn because
        // none of it is a defect: a cold start with nothing written back is what a run that created no pipeline
        // looks like, and a run whose disk cache was turned off says so through the same line.
        void ReportPipelineTeardown()
        {
            _pipelines.DestroyAll();

            ReportPipelineTeardownDiagnostics();
        }

        void ReportPipelineTeardownDiagnostics()
            => log.Debug("The native Vulkan device tore down " + _pipelines.Describe() + ".");

        // Says how many VkShaderModules the device destroyed, which is a count of DISTINCT SPIR-V rather than of
        // IGpuShaderSet objects: the shipped programs share stages heavily, so the two numbers differ on purpose
        // and the gap is decision V-S7's dedup working. Debug rather than warn, since none of it is a defect.
        void ReportShaderTeardown(int destroyed)
        {
            if (destroyed == 0) return;

            log.Debug($"The native Vulkan device destroyed {destroyed} shared VkShaderModules at teardown: "
                + _modules.Describe() + ". A module is shared by every program compiled from the same SPIR-V, so "
                + "this is a count of distinct modules rather than of shader sets.");
        }

        static void ReportAbandoned(int dropped, int chunks)
        {
            if (dropped == 0 && chunks == 0) return;

            log.Warn($"{dropped} deferred native Vulkan destroys and {chunks} device memory chunks were dropped "
                + "without running native releases on the non-presenting teardown path.");
        }

        // NOTHING ON THIS TYPE REFUSES BY NAMING A ROW ANY MORE. The swapchain pair was the last pair that did,
        // and the helper that built those messages went with it rather than being left standing for a future
        // caller: an unbuilt-member helper on a type with no unbuilt members is an invitation to add one.
        // VulkanCommandList and VulkanResourceFactory still carry their own, for the rows that really are open.
    }
}
