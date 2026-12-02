using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D
{
    /// <summary>
    /// The temporal resolve's frame wiring (docs/design/TEMPORAL-RESOLVE.md, sections 1 and
    /// 2). <see cref="AntiAliasing.Temporal"/> turns temporal rendering on, sizes the internal target as a fraction of the
    /// display, and sets the jitter cycle from the display over internal scale. It also owns the resolve's renderer and
    /// display targets, runs the resolve, and reorders the background ahead of the transparent model-pass writers while
    /// it runs. A partial of its own because <c>Scene3D.cs</c> is frozen by the file-size ratchet.
    /// <para>
    /// A frame resolves on its first render only, which fixes the decision for the frame as it fixes the temporal state
    /// (<see cref="TemporalActive"/>). A later render inside the frame, such as an offscreen capture, may use another
    /// camera or size, while its motion pairs its own view with the previous view the frame's first render latched, so
    /// reading history through that motion would smear. It never resolves and looks like a render without temporal
    /// anti-aliasing at the internal size: unjittered (<see cref="LatchFrameView"/>), through the internal post chain,
    /// bloom included, on a post chain of its own, so neither chain is rebound per frame. It leaves the history targets,
    /// their pair and their contents alone (docs/design/TEMPORAL-FOUNDATIONS-DESIGN.md, section 2: a second
    /// render does not advance history).
    /// </para>
    /// <para>
    /// Under the resolve the internal targets carry no bloom or ping pair, since the display chain has its own, except
    /// the ping pair while the edge outline runs ahead of the resolve, which outlines the lit colour and the opaque copy
    /// into it for the resolve to read (PixelPostProcess.TemporalOutline.cs). The first later render at the same internal
    /// size adds both in place, and they then stay until temporal anti-aliasing turns off, with that render's post
    /// chain. A host that captures every frame at that size then reallocates nothing per frame, and one that never
    /// captures pays for neither. A later render at another size goes through <c>RenderResources.Resize</c>, which
    /// recreates the internal targets (<see href="https://github.com/APKiwiOrg/KhaozEngine/issues/1167">#1167</see>).
    /// </para>
    /// </summary>
    public sealed partial class Scene3D
    {
        // The display size the frame's first render latched, for the jitter cycle and the history key.
        int _latchedDisplayWidth, _latchedDisplayHeight;

        /// <summary>Whether temporal anti-aliasing is in effect: the effective anti-aliasing mode is
        /// <see cref="AntiAliasingMode.Temporal"/>, which <see cref="PixelPostProcessSettings.Pixelated"/> refuses. It
        /// requests temporal rendering and sizes the internal target by
        /// <see cref="PixelPostProcessSettings.EffectiveUpscaleRatio"/>. A live read of the settings. The frame's
        /// resolve decision is the value this had at the frame's first render.</summary>
        internal bool TemporalResolveActive => Post.EffectiveAaMode == AntiAliasingMode.Temporal;

        /// <summary>The display over internal scale per axis for the latched display size, which sets the jitter
        /// sequence length. <see cref="LatchFrameView"/> reads it on the frame's first render and fixes the sequence
        /// length it gives for the frame, which <see cref="LastTemporalDiagnostics"/> reports. 1 unless temporal
        /// anti-aliasing is in effect.</summary>
        float DisplayOverInternalRatio => TemporalDisplayOverInternal(_latchedDisplayWidth, _latchedDisplayHeight);

        /// <summary>The display over internal scale per axis for a display of <paramref name="displayWidth"/> by
        /// <paramref name="displayHeight"/> while temporal anti-aliasing is in effect, else exactly 1. The scale the
        /// jitter cycle needs, unrounded with the render cap included, as <see cref="TemporalJitter.PhaseCount"/>
        /// defines it.</summary>
        internal float TemporalDisplayOverInternal(int displayWidth, int displayHeight)
        {
            if (!TemporalResolveActive || displayWidth <= 0 || displayHeight <= 0) return 1f;
            return 1f / (Post.EffectiveUpscaleRatio * ScaledViewport(Post, displayWidth, displayHeight).CapScale);
        }

        // The resolve's renderer and display targets, created on the first frame the resolve runs. The first frame
        // without it releases the display targets and the renderer's sets and keeps both objects.
        TemporalResolveRenderer? _temporalResolve;
        TemporalPostTargets? _temporalPost;

        /// <summary>The resolve's renderer, null until the first frame that resolves. Internal, for the tests.
        /// Borrowed for observation and identity checks. Never dispose or mutate it.</summary>
        internal TemporalResolveRenderer? TemporalResolveRendererForTests => _temporalResolve;

        /// <summary>The display post targets, null until the first frame that resolves and released, but kept, by a frame
        /// that does not. Internal, for the tests.</summary>
        internal TemporalPostTargets? TemporalPostTargetsForTests => _temporalPost;

        /// <summary>TemporalTestResolve installs rewritten shader sources before the first resolve for paired controls.</summary>
        internal void InstallTemporalResolveForTests(Func<string, string> rewrite,
            TemporalDetailStores detailStores = TemporalDetailStores.Folded) =>
            _temporalResolve = new TemporalResolveRenderer(_gd, rewrite, detailStores);

        internal void InstallTemporalResolveForTests(Internal.TemporalProgramResolver resolver,
            TemporalDetailStores detailStores = TemporalDetailStores.Folded) =>
            _temporalResolve = new TemporalResolveRenderer(_gd, detailStores: detailStores, programResolverForTests: resolver);

        /// <summary>RendererPerfColdLifecycleTests prepares owned post targets before injecting fake disposal failures.</summary>
        internal void PrepareTemporalPostForTests(int width, int height)
        {
            _temporalPost = new TemporalPostTargets(_gd);
            _temporalPost.Ensure(_res, TemporalHistory, width, height, false);
        }

        // Whether this frame resolves, fixed by its first render.
        bool _frameResolves;

        // Whether the render in progress runs the resolve: the first render of a resolving frame.
        bool _resolveThisRender;

        // Whether a later render inside a resolving frame has presented through the internal chain. It keeps the internal
        // bloom and ping pairs and _laterRenderPost until temporal anti-aliasing turns off, so a host that captures every
        // frame does not reallocate them every frame.
        bool _internalChainKept;

        // The post chain a later render of a resolving frame runs over the internal targets. _post stays on the display
        // targets for as long as the resolve runs, so neither chain is rebound per frame. Created by the first later
        // render and retired when temporal anti-aliasing turns off.
        PixelPostProcess? _laterRenderPost;

        /// <summary>Whether the later renders' post chain exists: from the first later render of a resolving frame until
        /// temporal anti-aliasing turns off. Internal, for the tests.</summary>
        internal bool LaterRenderPostCreatedForTests => _laterRenderPost is not null;

        /// <summary>Whether the last render ran the resolve. Internal, for the tests.</summary>
        internal bool ResolvedLastRenderForTests => _resolveThisRender;

        /// <summary>Whether the internal targets carry the post chain's ping pair. Internal, for the tests.</summary>
        internal bool InternalPingsAllocatedForTests => _res.PingsAllocated;

        // The internal targets' bloom pair, which a resolving frame needs only for a later render's internal chain.
        bool InternalBloomWanted => Post.Bloom.Enabled && (!_frameResolves || _internalChainKept);

        // The internal targets' ping pair, likewise, and on a resolving frame while the outline runs ahead of the
        // resolve, which writes the outlined images into it (PixelPostProcess.TemporalOutline.cs).
        bool InternalPingsWanted => !_frameResolves || _internalChainKept || PixelPostProcess.TemporalOutlineRuns(Post);

        /// <summary>From <c>EnsureSize</c> at the start of every render, before anything is sized or latched: fix the
        /// frame's resolve decision on its first render, and whether this render runs it. The first render reads the
        /// live selection, as <see cref="LatchFrameView"/> reads the live temporal requesters right after, so the two
        /// agree. A later render reads the fixed value.</summary>
        void LatchResolveForRender()
        {
            bool first = !_frameViewLatchedThisFrame;
            if (first) _frameResolves = TemporalResolveActive;
            _resolveThisRender = first && _frameResolves;
            if (!_frameResolves) _internalChainKept = false;
            else if (!first) _internalChainKept = true;
        }

        /// <summary>
        /// Before any framebuffer is bound this render: size the history and the display targets, choose the history
        /// pair, bind the resolve's inputs and upload its uniforms, and hand back the post chain and the targets it runs
        /// over. Every target the chain reads is final when this returns, so it can bind them next and run them
        /// unchanged. On a frame without the resolve it lets go of whatever a previous resolving frame left and hands back
        /// <c>_post</c> over <c>_res</c>, the internal chain. A later render inside a resolving frame gets
        /// <c>_laterRenderPost</c> over <c>_res</c> and leaves the history alone.
        /// </summary>
        (PixelPostProcess Chain, IPostChainTargets Targets) PrepareTemporalResolve(IGpuCommandList cl, int displayWidth,
            int displayHeight)
        {
            PrepareAmbientOcclusion(cl);
            if (!_frameResolves)
            {
                ReleaseTemporalResolve();
                return (_post, _res);
            }
            if (!_resolveThisRender)
            {
                _laterRenderPost ??= new PixelPostProcess(_gd, _res.PingAFB.Outputs, _targetOutput);
                _laterRenderPost.Profiling = _profiling;
                return (_laterRenderPost, _res);
            }

            FrameView current = _currentFrameView;
            _temporalResolve ??= new TemporalResolveRenderer(_gd);
            _temporalResolve.Profiling = _profiling;
            _temporalPost ??= new TemporalPostTargets(_gd);
            // New targets hold nothing. A new display or internal size already reset the history through the frame key,
            // so this catches a replacement the key cannot see, and the resolve never reads new targets as history.
            if (EnsureTemporalHistoryTargets(_temporalResolve, displayWidth, displayHeight) && TemporalHistory.IsValid)
            {
                TemporalHistory.Invalidate(TemporalResetReason.Resize);
                _lastTemporalDiagnostics = _lastTemporalDiagnostics.WithHistoryReset(TemporalHistory.LastReset);
            }
            _temporalPost.Ensure(_res, TemporalHistory, displayWidth, displayHeight, Post.Bloom.Enabled, _retired);

            TemporalHistory.BeginResolve(current.FrameIndex);
            IGpuTexture motion = _res.MotionTex ?? throw new InvalidOperationException(
                "The temporal resolve runs only while temporal rendering is active, which allocates the motion target.");
            _temporalResolve.SelectEntry(ChooseTemporalEntry(), _retired);   // TemporalEntry
            // With the outline on, RunTemporalResolve outlines the lit colour into PingA and the opaque copy into PingB
            // first, and the resolve reads those (PixelPostProcess.TemporalOutline.cs). Both entry points key their
            // sets on the input textures, so turning the outline on or off rebinds them.
            bool outline = PixelPostProcess.TemporalOutlineRuns(Post);
            if (!outline) _post.ReleaseTemporalOutline(_retired);   // the outline turned off: let the pass go
            var inputs = new TemporalResolveInputs(outline ? _res.PingA : _res.ColorTex,
                outline ? _res.PingB : _temporalPost.OpaqueColor, _res.DepthColorTex, motion, _res.LitVisibilityTex);
            _temporalResolve.BindInputs(inputs, TemporalHistory, _retired);
            ConfirmTemporalDetailStores(_temporalResolve, inputs);

            // The previous view is the one the motion target reprojects with (Scene3D.MotionTarget.cs): the last frame's
            // first render rebased to this frame's origin, or null without history. The starfield places its stars by
            // pixel, not by direction, so it reprojects in place.
            FrameView? previous = PreviousFrameView;
            TemporalResolveUniforms uniforms = TemporalResolveMath.BuildUniforms(ViewInput(current),
                previous is { } last ? ViewInput(last) : null, current.JitterPixels, current.Width, current.Height,
                displayWidth, displayHeight, TemporalHistory.IsValid,
                screenFixedBackground: Post.Background == BackgroundMode.Starfield);
            _temporalResolve.PrepareUniforms(cl, uniforms, TemporalResolveMath.BuildDepthStore(current.Projection));
            return (_post, _temporalPost);
        }

        /// <summary>
        /// When this render resolves, after the opaque passes and before the transparent model-pass writers: draw the
        /// background, copy the lit colour for the reactive estimate, and rebind the model target for the writers that
        /// follow. The background moves up because the copy must hold the sky, and the sky's Equal depth test and
        /// override blend would otherwise paint over any transparent drawn before it
        /// (docs/design/TEMPORAL-RESOLVE.md, section 1).
        /// </summary>
        void CaptureOpaqueForTemporal(IGpuCommandList cl)
        {
            ApplyAmbientOcclusion(cl);
            if (!_resolveThisRender) { SkipProfilePass(cl, "copy.opaque-temporal"); return; }
            DrawBackground(cl);
            // A framebuffer change ends the model pass, so a clear with no draw after it (a Solid background with
            // nothing opaque) lands before the copy. A blit alone leaves a clear-only pass's clear owed.
            using (ProfilePass(cl, "copy.opaque-temporal", 0))
            {
                cl.SetFramebuffer(_res.ColorDepthFB);
                _temporalPost!.CopyOpaque(cl);
                cl.SetFramebuffer(_res.ModelFB);
            }
        }

        /// <summary>
        /// Background pass: whichever mode is selected paints the no-geometry pixels and marks them alpha 1. Mutually
        /// exclusive by construction (Post.Background derives the sky-over-starfield precedence), so at most one of these
        /// runs, and Solid runs neither. The far-plane sky triangle passes the Equal read-only depth test ONLY where the
        /// stored depth still EQUALS the cleared far plane (background where no mesh drew), so it fills the gradient + sun
        /// there and geometry pixels (depth &lt; 1) reject it. Both passes write only the colour attachment (never the MRT
        /// normal/linear-depth the outline pass reads) with alpha 1, marking those pixels as opaque painted background.
        /// Fully skipped when Solid, so a Solid frame renders byte-identical to before this pass existed. Moved here from
        /// <c>RenderInternal</c> unchanged.
        /// </summary>
        void DrawBackground(IGpuCommandList cl)
        {
            using (ProfilePass(cl, "background.sky", executed: Post.Background == BackgroundMode.Sky))
                if (Post.Background == BackgroundMode.Sky)
                {
                    _sky.Draw(cl, _res, _currentFrameView.View, _currentFrameView.JitteredProjection, Post.LightDirection, Post.Sky, Post.Atmosphere.Enabled);
                    _frameStats.DrawCalls++;
                }
            using (ProfilePass(cl, "background.starfield", executed: Post.Background == BackgroundMode.Starfield))
                if (Post.Background == BackgroundMode.Starfield)
                {
                    _starfield.Draw(cl, _res, Post.BackgroundColor);
                    _frameStats.DrawCalls++;
                }
        }

        /// <summary>When this render resolves, after every internal-resolution colour writer and the distortion field and
        /// before the post chain: resolve into the history write pair, then store this frame's depth. With the outline
        /// on, the outline pass's one draw runs first on the internal images the resolve reads.</summary>
        void RunTemporalResolve(IGpuCommandList cl)
        {
            if (!_resolveThisRender)
            {
                SkipProfilePass(cl, "temporal.outline-inputs");
                SkipProfilePass(cl, "temporal.resolve");
                SkipProfilePass(cl, "temporal.depth-store");
                SkipProfilePass(cl, "temporal.visibility-store");
                return;
            }
            using (ProfilePass(cl, "temporal.outline-inputs", executed: PixelPostProcess.TemporalOutlineRuns(Post)))
                if (PixelPostProcess.TemporalOutlineRuns(Post))
                {
                    _post.RunTemporalOutline(cl, _res, _temporalPost!.OpaqueColor, _retired);
                    _frameStats.DrawCalls += PixelPostProcess.TemporalOutlineDrawCalls;
                }
            _temporalResolve!.Run(cl, TemporalHistory, ResolvedVisibilityFullyLit);
            _frameStats.DrawCalls += TemporalResolveRenderer.DrawCallsPerFrame - (_temporalResolve.LastRunFoldedDepthStore ? 1 : 0);
            UpdateTemporalDetail(cl);
        }

        // A frame without the resolve holds none of its targets. The history targets, the resolve's sets that name them,
        // the outline pass ahead of the resolve and the later renders' post chain go to the retire queue, since the last
        // frame's commands may still read them. The display targets use that queue too.
        // Kept until the scene is disposed, because they are small and would only be rebuilt the next time the resolve
        // runs: the resolve's pipelines, uniform buffers and sampler (both entry points'), the debug-view pass, the
        // count probe's textures and the post chain's sharpen pass.
        void ReleaseTemporalResolve()
        {
            _temporalResolve?.ReleaseSets(_retired);
            TemporalHistory.ReleaseTargets(_retired);
            _post.ReleaseTemporalOutline(_retired);
            _temporalPost?.Release(_retired);
            if (_laterRenderPost is null) return;
            _retired.Retire(_laterRenderPost);
            _laterRenderPost = null;
        }

        /// <summary>From <c>Dispose</c>, after the device drained and the retire queue was disposed, so the history is
        /// released with no queue.</summary>
        void DisposeTemporalResolve(Internal.ResourceDisposal disposal)
        {
            bool postReleased = disposal.Release("temporal.post", () => _temporalPost?.Dispose());
            bool postSafe = postReleased || _temporalPost?.DisposalSafeForDependants == true;
            if (postReleased) _temporalPost = null;
            // The resolve's sets borrow history targets. Keep those targets if that owner retains its sets.
            // The resolve also owns the layouts the detail store's sets and pipelines were built over, and it goes
            // first. That is safe on every backend: a layout's Dispose only marks it (Vulkan's set layout handles
            // live in a device cache until teardown), it is checked only when a set or pipeline is created from it,
            // and releasing what was built over it reads nothing of it.
            bool resolveReleased = postSafe && disposal.Release("temporal.resolve", () => _temporalResolve?.Dispose());
            if (resolveReleased) _temporalResolve = null;
            if (disposal.Release("temporal.laterPost", () => _laterRenderPost?.Dispose())) _laterRenderPost = null;
            if (postSafe && resolveReleased) disposal.Release("temporal.history", () => TemporalHistory.ReleaseTargets());
        }

        static TemporalViewInput ViewInput(in FrameView view) => new(view.View, view.Projection);
    }
}
