using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Silk.NET.Windowing;   // WindowExtensions.Run(this IView), the blocking loop entry point below

namespace KhaozEngine.Windowing
{
    /// <summary>
    /// The frame loop half of <see cref="AppWindow"/>: the two <c>Run</c> overloads and the pacing idle. It is here
    /// rather than in <c>AppWindow.cs</c> because that file is at its size ceiling, and because the loop is a
    /// distinct concern from window/device construction, sizing and input wiring. The per-frame phase ORDER itself
    /// lives in <see cref="FramePhases"/>, which is what makes it assertable without a window.
    /// </summary>
    public sealed partial class AppWindow
    {
        bool _insideFrame;
        internal event Action<Frame>? PreparingFrame;

        /// <summary>
        /// Opt in to renderer-owned swapchain initialization. Default false preserves the host's initial output
        /// bind and <see cref="ClearColor"/> clear. When true, the host omits both, allowing offscreen work before
        /// the first swapchain bind. The renderer must bind and initialize the full output in this frame's recording
        /// before any 2D draws or capture taps, including empty, loading and menu frames. Keep false for partial
        /// renderers or callbacks that rely on the host clear. This does not remove the renderer's final clear.
        /// </summary>
        public bool RendererInitializesSwapchain { get; set; }

        /// <summary>Run the frame loop until the window closes, calling <paramref name="onFrame"/> each frame. The loop
        /// is paced to the resolved <see cref="FrameCapHz"/> with a monotonic-clock limiter after present (independent
        /// of the swapchain's vsync). The <see cref="BackgroundThrottle"/> policy adjusts pacing when the window is
        /// backgrounded: an unfocused-but-visible window drops to a low cap, and a minimized window skips render +
        /// present entirely (<see cref="Frame.RenderSuppressed"/> is set) while still running <paramref name="onFrame"/>
        /// each idle tick so update-side simulation keeps advancing.</summary>
        public void Run(Action<Frame> onFrame) => Run(onFrame, null);

        /// <summary>
        /// Run the frame loop with a PRE-RECORD phase: <paramref name="onPrepare"/> is invoked each frame after the
        /// frame's dt / input / size are latched and BEFORE the frame's command list is opened, then
        /// <paramref name="onFrame"/> is invoked with that list recording. Everything the single-callback overload
        /// documents still holds, and passing <c>null</c> for <paramref name="onPrepare"/> is exactly that overload.
        /// <para>
        /// Reach for it when something in the frame has to submit GPU work on a command list of its OWN: opening one
        /// while the frame's list is recording is the nested recording the GPU seam refuses by name on every backend
        /// (see <see cref="FramePhases"/> and
        /// <see href="https://github.com/APKiwiOrg/KhaozEngine/issues/429">#429</see>). <c>GameApp</c> uses this
        /// overload, so a game on <c>GameApp</c> / <c>GameApp3D</c> already has the phase and needs no change.
        /// </para>
        /// <para>
        /// <b>Do not record into <see cref="Frame.Commands"/> from <paramref name="onPrepare"/>.</b> The frame's list
        /// has not been begun yet during that callback (and on a render-suppressed frame it is never begun at all).
        /// Draws belong in <paramref name="onFrame"/>. The prepare phase is for work that owns its own list, plus the
        /// update-side work that has to precede the frame's queues being filled.
        /// </para>
        /// <para>
        /// Both callbacks run on a render-suppressed (minimized) frame, so simulation keeps advancing while iconified.
        /// </para>
        /// </summary>
        public void Run(Action<Frame> onFrame, Action<Frame>? onPrepare)
        {
            Action<Frame> prepare = frame =>
            {
                PreparingFrame?.Invoke(frame);
                onPrepare?.Invoke(frame);
            };
            if (UsesNativeWindow)
            {
                RunNative(onFrame, prepare);
                return;
            }

            Show();
            ApplyLaunchPlacement();
            var clock = Stopwatch.StartNew();
            Action<Frame> record = FrameRecorder(onFrame);
            ExceptionDispatchInfo? frameFailure = null;
            void Render(double dt)
            {
                if (DisposalStarted || frameFailure is not null) return;
                try
                {
                    ApplyPointerCapture();
                    FollowSilkEvents();
                    var drawable = SilkWindow.FramebufferSize;
                    var size = SilkWindow.Size;
                    var scale = WindowContentScale();
                    RunFrame(dt, BuildInput(), drawable.X, drawable.Y, size.X, size.Y, scale, scale,
                        clock, prepare, record);
                }
                catch (Exception failure) { frameFailure = ExceptionDispatchInfo.Capture(failure); }
            }

            var render = CreateSilkFrameHandler(Render);
            SilkWindow.Render += render;
            WatchSilkWindow(true);
            try { RunSilkLoop(() => frameFailure); }
            finally
            {
                WatchSilkWindow(false);
                SilkWindow.Render -= render;
            }
        }

        Action<Frame> FrameRecorder(Action<Frame> onFrame) =>
            frame => { onFrame(frame); _rumble?.Tick(frame.Dt); };

        void RunFrame(double dt, InputState input, int width, int height, int windowWidth, int windowHeight,
            float contentScaleX, float contentScaleY, Stopwatch clock, Action<Frame>? onPrepare, Action<Frame> record)
        {
            double begun = clock.Elapsed.TotalSeconds;
            var throttle = _backgroundThrottle;
            bool noDrawable = UsesNativeWindow && (_minimized || width <= 0 || height <= 0);
            if (noDrawable) throttle = throttle with { PauseRenderWhenMinimized = true };
            FramePlan plan = throttle.Plan(new WindowActivity(_accumulator.IsFocused, _minimized || noDrawable),
                _effectiveBaseCapHz);

            _insideFrame = true;
            try
            {
                _frame.Dt = (float)Math.Min(dt, 0.1);
                _frame.Input = ApplyInputFilter(_inputFilter, input);
                _frame.SetMetrics(width, height, windowWidth, windowHeight, contentScaleX, contentScaleY);
                _frame.Commands = _cl;
                _frame.RenderSuppressed = !plan.RenderAndPresent;

                FramePhases.Run(_frame, plan.RenderAndPresent, _device, _cl, ClearColor, onPrepare, record, _captureTaps,
                    dt * 1000.0, RendererInitializesSwapchain);
            }
            finally { _insideFrame = false; }

            Pace.Follow(plan, _device, begun);
            double wait = Pace.WaitBeforeNext(clock.Elapsed.TotalSeconds);
            if (wait > 0) PreciseIdle(clock, wait);

            if (_maxFrames > 0 && ++_frameCount >= _maxFrames) Close();
        }

        /// <summary>Idle for <paramref name="seconds"/> using the monotonic <paramref name="clock"/>: sleep the bulk
        /// (leaving a ~1 ms margin so the OS timer granularity can't overshoot the cap), then spin the remainder.</summary>
        static void PreciseIdle(System.Diagnostics.Stopwatch clock, double seconds)
        {
            double deadline = clock.Elapsed.TotalSeconds + seconds;
            int bulkMs = (int)(seconds * 1000.0) - 1;
            if (bulkMs > 0) System.Threading.Thread.Sleep(bulkMs);
            while (clock.Elapsed.TotalSeconds < deadline) System.Threading.Thread.SpinWait(64);
        }
    }
}
