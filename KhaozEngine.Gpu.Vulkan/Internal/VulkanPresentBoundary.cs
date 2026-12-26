using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Internal;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>Owns image acquisition, swapchain recreation and presentation for a windowed device.</summary>
    internal sealed partial class VulkanPresentBoundary : IDisposable
    {
        static readonly ILogger log = Log.For<VulkanPresentBoundary>();

        const int NoImage = -1;

        readonly IVulkanSurfaceApi _surfaces;
        readonly IVulkanSwapchainApi _swapchains;
        readonly IVulkanOrphanTarget _orphan;
        readonly VulkanAcquireRing _ring;
        readonly WaitAccumulator _waits;
        readonly VulkanPresentPending _pending = new();
        readonly VulkanAcquireMode _mode;
        readonly object _submitLock;
        readonly Action _drain;
        readonly ILogger _log;
        readonly ulong _surface;

        VulkanSwapchainGeneration? _generation;
        (string Call, Exception Error)? _generationRetirementFailure;
        VulkanExtent _requested;
        GpuPixelFormat _seamFormat = GpuPixelFormat.B8G8R8A8UNorm;
        VulkanFrameSemaphores _frame;
        long _framesBegun;
        int _heldImage = NoImage;

        // WHETHER A SUBMIT THAT BOUND THE SWAPCHAIN FRAMEBUFFER HAS ARRIVED FOR THE HELD IMAGE. It is the "did
        // anything render this" flag AND the once-guard on the pair, because after #557 they are one event: the
        // pair is offered to exactly the submissions that rendered the image, and the first of those takes it.
        bool _swapchainSubmitted;
        bool _syncToVerticalBlank;
        bool _copySourceRequested;
        bool _surfaceLost;
        bool _orphanBound;
        // WHETHER THE ORPHAN TEXTURE EXISTS, which is a different question from whether the framebuffer is
        // currently pointing at it. A recreate that succeeds repoints the framebuffer at a real image inside the
        // submit lock, and the orphan must survive that instant: destroying it there would free the image the
        // framebuffer was on until one statement ago. It goes at the next successful ACQUIRE instead, which is
        // the point at which a real image is provably bound.
        bool _orphanLive;
        bool _disposed;
        bool _surfaceReleased;
        bool _saidNothingRendered;
        bool _saidUndecidable;

        /// <param name="surfaces">The surface seam, for the capability re-read every recreate does.</param>
        /// <param name="swapchains">The swapchain seam.</param>
        /// <param name="surface">The <c>VkSurfaceKHR</c>, which outlives every generation made against it.</param>
        /// <param name="requested">The backbuffer size the device was created at, used only while the surface
        /// dictates none.</param>
        /// <param name="syncToVerticalBlank">The initial vsync setting, which selects the present-mode ladder.</param>
        /// <param name="mode">Which of MV2's two acquire models this run uses.</param>
        /// <param name="framesInFlight">The device's pipeline depth, one half of the acquire ring's capacity.</param>
        /// <param name="submitLock">The device's ONE submit lock.</param>
        /// <param name="drain">Waits for the graphics timeline before the boundary drains presentation.</param>
        /// <param name="orphan">What an imageless frame binds.</param>
        /// <param name="waits">The device's acquire-wait accumulator, which is what MV2's gate reads.</param>
        /// <param name="logger">The sink, or null for this type's own category logger.</param>
        internal VulkanPresentBoundary(IVulkanSurfaceApi surfaces, IVulkanSwapchainApi swapchains, ulong surface,
            VulkanExtent requested, bool syncToVerticalBlank, VulkanAcquireMode mode, int framesInFlight,
            object submitLock, Action drain, IVulkanOrphanTarget orphan, WaitAccumulator waits,
            ILogger? logger = null)
        {
            ArgumentNullException.ThrowIfNull(surfaces);
            ArgumentNullException.ThrowIfNull(swapchains);
            ArgumentNullException.ThrowIfNull(submitLock);
            ArgumentNullException.ThrowIfNull(drain);
            ArgumentNullException.ThrowIfNull(orphan);
            ArgumentNullException.ThrowIfNull(waits);

            _surfaces = surfaces;
            _swapchains = swapchains;
            _surface = surface;
            _requested = requested;
            _syncToVerticalBlank = syncToVerticalBlank;
            _mode = mode;
            _submitLock = submitLock;
            _drain = drain;
            _orphan = orphan;
            _waits = waits;
            _log = logger ?? log;
            _ring = new VulkanAcquireRing(swapchains, framesInFlight);

            // THE FIRST GENERATION AND THE FIRST ACQUIRE BOTH HAPPEN HERE, which is what makes the swapchain
            // framebuffer valid from the moment the device exists rather than from the first present, and what
            // makes the image index known before the first recording starts.
            Recreate(firstGeneration: true);
            AcquireOnce();
            PublishAttachment();

            if (Framebuffer is null)
            {
                throw new InvalidOperationException(
                    "The native Vulkan present boundary finished construction with no framebuffer to publish, "
                    + "which is unreachable: either a swapchain was created or the orphan target was. This is a "
                    + "bug in the boundary rather than in the driver.");
            }
        }

        /// <summary>
        /// The swapchain's framebuffer, which is the SAME object for the whole life of the device (V-W5). This is
        /// what <c>IGpuDevice.SwapchainFramebuffer</c> hands back and it may be cached by anything: a recreate and
        /// an acquire both change what it points at and never its identity.
        /// </summary>
        internal VulkanSwapchainFramebuffer? Framebuffer { get; private set; }

        /// <summary>Frames this boundary has opened, including the ones whose present was skipped. The
        /// denominator every per-frame figure is divided by.</summary>
        internal long FramesBegun => _framesBegun;

        /// <summary>Whether an image is currently held, which is true in the steady state because the boundary
        /// acquires for the next frame before returning.</summary>
        internal bool HasImage => _heldImage != NoImage;

        /// <summary>The current generation's image count, or 0 while imageless. For the tests.</summary>
        internal ulong SwapchainGeneration { get; private set; }
        internal ulong QueuePresentCount { get; private set; }
        internal int? LastQueuePresent => (_swapchains as VulkanSwapchainApi)?.LastQueuePresent;
        internal int? ActivePresentMode => (int?)_generation?.Spec.PresentMode;
        internal int ImageCount => _generation?.ImageCount ?? 0;

        /// <summary>The acquire ring, for the tests that assert V-F5's counter indexing.</summary>
        internal VulkanAcquireRing AcquireRing => _ring;

        /// <summary>Whether the framebuffer currently points at the orphan target rather than at a swapchain
        /// image.</summary>
        internal bool IsOrphanBound => _orphanBound;

        /// <summary>Whether a recreate is queued and not yet applied.</summary>
        internal bool HasPendingRecreate => _pending.HasWork;

        /// <summary>
        /// Whether presentation syncs to the vertical blank. Settable live from any thread, which is what the
        /// settings screen needs, and unlike Direct3D 11 it reconfigures something: Vulkan cannot change a
        /// swapchain's present mode in place, so this QUEUES a recreate for the next boundary exactly as a resize
        /// does (V-W6).
        /// </summary>
        internal bool SyncToVerticalBlank
        {
            get => _syncToVerticalBlank;
            set
            {
                if (_syncToVerticalBlank == value) return;

                _syncToVerticalBlank = value;
                _pending.QueueRecreate();
            }
        }

        /// <summary>
        /// Whether a frame capture wants the swapchain images as copy sources. A swapchain image's usage is fixed
        /// at creation, so a change QUEUES a recreate for the next boundary exactly as a vsync change does, and
        /// every recreate passes the value to the policy, which adds <c>TRANSFER_SRC</c> only when the surface
        /// supports it. Setting the value already in force queues nothing.
        /// </summary>
        internal bool CopySourceRequested
        {
            get => _copySourceRequested;
            set
            {
                if (_copySourceRequested == value) return;

                _copySourceRequested = value;
                _pending.QueueRecreate();
            }
        }

        /// <summary>
        /// Whether the image the current frame renders into can be copied out: an image is held, it belongs to a
        /// real generation rather than the orphan target, and that generation was CREATED with
        /// <c>TRANSFER_SRC</c>. Read off the created spec rather than the request, so the frames between a request
        /// and its recreate, and a surface that could not honour it, both read false.
        /// </summary>
        internal bool CurrentGenerationCopyable
            => !_orphanBound && _heldImage != NoImage && _generation is { } generation
                && generation.Spec.IsCopySource;

        /// <summary>Queue a resize. Takes no lock, makes no native call and never blocks, so a window callback on
        /// any thread is safe. See <see cref="VulkanPresentPending"/>.</summary>
        internal void QueueResize(uint width, uint height)
        {
            if (_disposed) return;

            _pending.QueueResize(width, height);
        }

        /// <summary>Routes the semaphore pair to the first submit that uses the acquired image.</summary>
        internal VulkanFrameSemaphores TakeFrameSemaphores(bool boundSwapchainFramebuffer,
            PipelineStageFlags waitStage = PipelineStageFlags.ColorAttachmentOutputBit)
        {
            if (!boundSwapchainFramebuffer) return default;

            lock (_submitLock)
            {
                bool first = !_swapchainSubmitted;
                _swapchainSubmitted = true;

                return first && !_frame.IsEmpty ? _frame with { WaitStage = waitStage } : default;
            }
        }

        internal void Submit(VulkanSubmitQueue queue, VulkanCommandList list, VulkanGpuFence? fence,
            ReadOnlySpan<IGpuFence> completions)
        {
            lock (_submitLock)
            {
                bool wasSubmitted = _swapchainSubmitted;
                PipelineStageFlags waitStage = list.SwapchainAcquireStage;
                var frame = TakeFrameSemaphores(list.BoundSwapchainFramebuffer && waitStage != 0, waitStage);
                bool queued = false;
                try
                {
                    queued = queue.Submit(list, fence, frame, completions) != 0;
                }
                finally
                {
                    if (!queued) _swapchainSubmitted = wasSubmitted;
                }
            }
        }

        /// <summary>
        /// PRESENT, APPLY, ACQUIRE. The whole boundary, in that order, on the submit thread.
        /// </summary>
        internal void Present()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _framesBegun++;

            PresentHeldImage();

            // A HELD IMAGE NOTHING RENDERED INTO IS KEPT RATHER THAN PRESENTED, and it is the one path that does
            // not acquire. Presenting it would either need its render-finished semaphore, which nothing signalled
            // and which would hang the presentation engine, or no wait semaphore at all, which leaves the acquire
            // semaphore pending for a ring slot that comes round again. Keeping it costs one frame of nothing
            // happening on a frame where nothing happened. A pending recreate still applies below, which is what
            // stops a window resize from being held hostage by an idle frame.
            bool keptUnrendered = _heldImage != NoImage;
            if (keptUnrendered) SayNothingRenderedOnce();

            if (_pending.HasWork) ApplyPending();

            if (_heldImage == NoImage && !_surfaceLost)
            {
                // THE ONE FRESH ACQUIRE, then THE ONE RETRY, and no more.
                if (!AcquireOnce() && _pending.HasWork)
                {
                    ApplyPending();
                    AcquireOnce();
                }

                // A BOUNDARY THAT ENDS IMAGELESS ALWAYS LEAVES THE FLAG SET, which is what "tries again next
                // time" means and what stops the imageless state from being terminal. The retry above can end
                // with no generation at all and no flag, since an acquire against nothing sets none, and a
                // boundary that then never recreated would leave the window on the orphan target for the rest of
                // the run with no error anywhere. One flag, checked once, at the one place the state is known.
                if (_heldImage == NoImage && !_surfaceLost) _pending.QueueRecreate();
            }

            PublishAttachment();
        }

        /// <summary>Drains and releases the presentation objects and their surface.</summary>
        public void Dispose()
        {
            CloseDeviceObjects();
            if (_generationRetirementFailure is { } failure) ExceptionDispatchInfo.Throw(failure.Error);
            ReleaseSurface();
        }

        internal void CloseDeviceObjects(Action? waitForDevice = null, VulkanCloseSequence? close = null)
        {
            lock (_submitLock)
            {
                if (_disposed) return;

                DrainForRetirement(closing: close is not null);
                waitForDevice?.Invoke();
                if (close is null)
                {
                    RetireGeneration();
                    _ring.Dispose();
                    (_swapchains as IDisposable)?.Dispose();
                }
                else
                {
                    if (_generationRetirementFailure is { } failure) close.Record(failure.Call, failure.Error);
                    close.Release("release_swapchain_generation", () => RetireGeneration(close: close));
                    close.Release("release_acquire_semaphores", () => _ring.Dispose(close));
                    close.Release("release_swapchain_fences", () => _swapchains.ReleaseCloseFences(close));
                }
                _disposed = true;
            }

            if (close is null) _orphan.Release();
            else close.Release("release_orphan_attachment", _orphan.Release);
            _orphanLive = false;
        }

        internal void ReleaseSurface()
        {
            lock (_submitLock)
            {
                if (_surfaceReleased) return;

                _surfaces.DestroySurface(_surface);
                _surfaceReleased = true;
            }
        }

        // ---- The three phases ----

        void PresentHeldImage()
        {
            if (_heldImage == NoImage || _generation is null) return;

            // RENDERED MEANS A SUBMIT BOUND THIS IMAGE'S FRAMEBUFFER, a stronger reading than "the pair was
            // consumed, or the mode has no pair" (https://github.com/APKiwiOrg/KhaozEngine/issues/563): a frame
            // whose lists never bound it presented an image nothing drew into, which on a FRESHLY CREATED
            // generation is UNDEFINED with no transition to PRESENT_SRC_KHR recorded anywhere.
            if (!_swapchainSubmitted) return;

            // THE STALL MODE PRESENTS WITH NO WAIT SEMAPHORE, which is the incumbent's shape exactly and is the
            // specification violation the mode exists to reproduce.
            ulong wait = _mode == VulkanAcquireMode.Stall ? 0 : _frame.Signal;

            VulkanPresentOutcome outcome;
            lock (_submitLock)
            {
                outcome = _generation.Present((uint)_heldImage, wait);

                // INSIDE THE LOCK WITH THE PRESENT ITSELF, so the pair a submit on another thread could take is
                // cleared in the same critical section that consumed it.
                ForgetHeldImage();
                ++QueuePresentCount;
            }

            // CHECKED (V-W7). The incumbent ignored this result entirely, so it could never learn that the surface
            // it presented to had changed underneath it, which is how a window that was resized while occluded
            // comes back stretched.
            Interpret(outcome, "vkQueuePresentKHR");
        }

        void ApplyPending()
        {
            if (!_pending.Take(out VulkanExtent? size)) return;
            if (size is not null) _requested = size.Value;
            if (_surfaceLost) return;

            Recreate(firstGeneration: false);
        }

        // THE ONE ACQUIRE, in both of MV2's shapes. Answers whether an image is now held.
        bool AcquireOnce()
        {
            if (_generation is null || _surfaceLost) return false;

            VulkanPresentOutcome outcome;
            uint index;
            ulong semaphore = 0;

            if (_mode == VulkanAcquireMode.Stall)
            {
                // THE CPU BLOCKS BY CONSTRUCTION HERE, so every one of these is recorded. That is what makes the
                // stall side of the A/B read as a substantial fraction of the frame interval while the semaphore
                // side reads near zero.
                long started = Stopwatch.GetTimestamp();
                outcome = _swapchains.AcquireNextImageStalling(_generation.Handle, out index);
                _waits.Record(Stopwatch.GetTimestamp() - started);
            }
            else
            {
                semaphore = _ring.Next();

                // THE ZERO-TIMEOUT PROBE FIRST, which is what turns AcquireWaitCount into a reading rather than a
                // count of calls. A probe that comes back NotReady acquired nothing and signalled nothing, so the
                // blocking call that follows may legally reuse the same semaphore, and the time it spends is the
                // only time the CPU was actually blocked at the acquire.
                outcome = _swapchains.AcquireNextImage(_generation.Handle, semaphore, blockUntilReady: false,
                    out index);

                if (outcome == VulkanPresentOutcome.NotReady)
                {
                    long started = Stopwatch.GetTimestamp();
                    outcome = _swapchains.AcquireNextImage(_generation.Handle, semaphore, blockUntilReady: true,
                        out index);
                    _waits.Record(Stopwatch.GetTimestamp() - started);
                }
            }

            if (outcome is VulkanPresentOutcome.Success or VulkanPresentOutcome.Suboptimal)
            {
                // THE ACQUIRE CALL HELD NOTHING AND THIS PUBLICATION DOES, which is not a contradiction of V-W8:
                // what needs the lock is not the driver call, which touches no queue, but the three fields
                // TakeFrameSemaphores reads under the same lock from whatever thread a submit arrives on.
                lock (_submitLock)
                {
                    _heldImage = (int)index;
                    _frame = _mode == VulkanAcquireMode.Stall
                        ? default
                        : new VulkanFrameSemaphores(semaphore, _generation.RenderFinishedAt(_heldImage));
                    _swapchainSubmitted = false;
                }

                // SUBOPTIMAL REALLY DID ACQUIRE, so the image is kept and the recreate is queued for the next
                // boundary rather than run underneath a frame that is about to be recorded.
                if (outcome == VulkanPresentOutcome.Suboptimal) _pending.QueueRecreate();
                return true;
            }

            Interpret(outcome, "vkAcquireNextImageKHR");
            return false;
        }

        void DrainForRetirement(bool closing = false)
        {
            _drain();
            _generation?.DrainPresents();

            ulong abandonedSignal = _swapchainSubmitted ? _frame.Signal : _frame.Wait;
            if (abandonedSignal != 0) _swapchains.ConsumeAbandonedSemaphore(abandonedSignal, releaseFence: !closing);

            ForgetHeldImage();
        }

        void RetireGeneration(VulkanSwapchainGeneration? replacement = null, VulkanCloseSequence? close = null)
        {
            VulkanSwapchainGeneration? retiring = _generation;
            _generation = replacement;
            if (retiring is null) return;

            var releases = close ?? new VulkanCloseSequence();
            retiring.Dispose(releases);
            if (close is null && releases.Failure is { } failure)
            {
                _generationRetirementFailure ??= failure;
                ExceptionDispatchInfo.Throw(failure.Error);
            }
        }

        // THE HELD IMAGE AND THE FRAME'S SEMAPHORE PAIR, ABANDONED, and EVERY path that retires a generation goes
        // through this. The one that did not was reachable and its failure was silent: a frame that opens and
        // closes without drawing KEEPS its image (nothing rendered into it, so nothing may present it), and a
        // recreate underneath that frame left _heldImage naming an image of a destroyed generation and
        // _frame.Signal naming a destroyed VkSemaphore, which the next submit would then wait on. It also STRANDED
        // the boundary, because the imageless block in Present is guarded on _heldImage and could never run, so
        // there was no generation, no pending flag and no route back to one.
        //
        // ABANDONING THE IMAGE IS SAFE AND PRESENTING IT IS NOT. Its swapchain is being destroyed and the
        // presentation engine takes every one of its images back with it, so there is nothing left to hand back.
        void ForgetHeldImage()
        {
            _heldImage = NoImage;
            _frame = default;
            _swapchainSubmitted = false;
        }

        // ---- Publishing ----

        void PublishAttachment()
        {
            if (_heldImage != NoImage && _generation is not null)
            {
                Adopt(_generation, _heldImage);

                // THE ORPHAN GOES ONLY ONCE A REAL IMAGE IS BOUND AGAIN, which is this line and nowhere else.
                // Releasing it at the recreate would destroy the image the framebuffer was pointing at on exactly
                // the path that needed it.
                if (_orphanLive)
                {
                    _orphan.Release();
                    _orphanLive = false;
                }

                return;
            }

            // A LIVE GENERATION WITH NO IMAGE HELD keeps whatever the framebuffer already points at, which is a
            // view of that generation and is therefore alive. Nothing to publish and nothing to destroy.
            if (_orphanBound || _generation is not null) return;

            // IMAGELESS WITH NO GENERATION AT ALL.
            VulkanExtent extent = LastKnownExtent();
            AdoptOrphan(_orphan.Ensure(extent, _seamFormat), extent);
        }

        // The last size the framebuffer carried, clamped to at least one pixel, or the size the device was created
        // at while there is no framebuffer yet. What the orphan is sized on when no surface reading says otherwise.
        VulkanExtent LastKnownExtent()
            => (Framebuffer is null
                ? _requested
                : new VulkanExtent(Framebuffer.Width, Framebuffer.Height)).AtLeastOnePixel;

        void Adopt(VulkanSwapchainGeneration generation, int imageIndex)
        {
            VulkanAttachment attachment = generation.AttachmentAt(imageIndex);
            _orphanBound = false;

            if (Framebuffer is null)
            {
                Framebuffer = new VulkanSwapchainFramebuffer(
                    generation.SeamFormat, attachment, generation.Extent);
                return;
            }

            Framebuffer.Adopt(attachment, generation.Extent);
        }

        void AdoptOrphan(VulkanAttachment attachment, VulkanExtent extent)
        {
            _orphanBound = true;
            _orphanLive = true;

            if (Framebuffer is null)
            {
                Framebuffer = new VulkanSwapchainFramebuffer(attachment.Format, attachment, extent);
                return;
            }

            Framebuffer.Adopt(attachment, extent);
        }

        // ---- Results ----

        void Interpret(VulkanPresentOutcome outcome, string call)
        {
            switch (outcome)
            {
                case VulkanPresentOutcome.Success:
                case VulkanPresentOutcome.NotReady:
                    return;

                case VulkanPresentOutcome.Suboptimal:
                case VulkanPresentOutcome.OutOfDate:
                    _pending.QueueRecreate();
                    return;

                case VulkanPresentOutcome.SurfaceLost:
                    _surfaceLost = true;
                    _log.Error(SurfaceLostMessage(call));
                    return;

                case VulkanPresentOutcome.DeviceLost:
                    // Latched, logged and put in the telemetry session header at the call's own site (V-G4).
                    // Nothing more to say and nothing to throw: a lost device is not something this boundary can
                    // be retried past.
                    return;

                default:
                    _log.Warn($"{call} failed on the native Vulkan backend, which in practice means the process or "
                        + "the device is out of memory. The boundary queues a recreate and tries again next "
                        + "frame.");
                    _pending.QueueRecreate();
                    return;
            }
        }

        internal static string SurfaceLostMessage(string call)
            => $"{call} reported the surface lost on the native Vulkan backend. Recreating the "
                + "swapchain against a lost surface fails the same way, so the boundary stops presenting "
                + "rather than spinning on a recreate that cannot succeed. Frames still record, submit and "
                + "complete into the orphan target, and the window will not update again.";

        void SayNothingRenderedOnce()
        {
            if (_saidNothingRendered) return;
            _saidNothingRendered = true;

            _log.Debug("A native Vulkan present boundary found a swapchain image nothing had rendered into, so it "
                + "kept the image and skipped both the present and the next acquire. That is a frame with no "
                + "submit in it, which is legal and usually means the consumer opened a frame and closed it "
                + "without drawing.");
        }

        // BOTH OF THE RECREATE'S DECISION FAILURES ARE PERSISTENT CONDITIONS a boundary re-reads at every present,
        // so they are said ONCE rather than once per frame. One flag covers the pair because either one leaves the
        // window on the orphan target and neither is more actionable once the other has been reported.
        void SayUndecidableOnce(string detail)
        {
            if (_saidUndecidable) return;
            _saidUndecidable = true;

            _log.Error("The native Vulkan backend cannot decide a swapchain for its surface, so the window will "
                + "not update: " + detail + ". Frames still record, submit and complete into the orphan target, "
                + "and the boundary re-reads the surface at every present in case what it reports changes.");
        }
    }
}
