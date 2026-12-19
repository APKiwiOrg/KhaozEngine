using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D
{
    public sealed partial class Scene3D
    {
        /// <summary>
        /// Record the scene (model pass over all queued instances -> post chain -> blit) into
        /// <paramref name="cl"/>, ending on <paramref name="target"/>. The caller owns Begin/End/Submit of
        /// <paramref name="cl"/>. <paramref name="viewportW"/>/<paramref name="viewportH"/> are the target size.
        /// </summary>
        void RecordManagedFrame(IGpuCommandList cl, int viewportW, int viewportH, IGpuFramebuffer target)
        {
            // Reset the always-on frame counters here (not in Begin), so they are finalized per rendered frame the
            // same way DrawnInstances / PassTimingsMs are - a Begin without a render leaves the last render's totals,
            // and a re-render never double-counts.
            _frameStats.Reset();
            EnsurePreparedRenderSize(viewportW, viewportH);
            LatchFrameView(viewportW, viewportH);   // this render's view snapshot, now that the size and the camera are final
            // The caps-resolved FXAA decision (FXAA alone, opted in after MSAA, or an unsupported MSAA request
            // falling back to FXAA). Must be the same value for PrepareUniforms (flip parity) and Run.
            bool runFxaa = ResolvedAa().UsesFxaa;
            // Distortion is lazily allocated per frame (unlike bloom, which is a resize-time decision): whether any
            // distortion sprite is queued is known now (queues fill between Begin and Render). (Re)allocate the
            // offset field at half res (Full) or quarter res (Reduced) when sprites are queued, free it when none,
            // then rebind the post apply set over it if that bumped the target generation (a cheap early-out
            // otherwise). Byte-neutral when never used. The apply-pass parity is stable from here through Run.
            bool distortionActive = _distortionSprites.Count > 0;
            _res.EnsureDistortion(distortionActive, DistortionQuality == DistortionQuality.Full ? 2 : 4);
            var (postChain, postTargets) = PrepareTemporalResolve(cl, viewportW, viewportH);   // _post over _res unless the frame resolves
            postChain.BindTargets(postTargets, _retired);
            // The edge pass's depth convention (perspective or ortho, near and far), from the unjittered projection.
            var camDepth = Internal.OutlineMath.ExtractCameraDepth(_currentFrameView.Projection);
            postChain.PrepareUniforms(cl, postTargets, Post, camDepth, runFxaa, distortionActive, _retired);

            // Frozen-frame capture for a screen crossfade must read the PREVIOUS frame (the origin view, before the
            // teleport cut). Snapshot ColorTex here, at the top of the frame, before the model pass overwrites it. No-op
            // unless a FrozenCrossfade transition just went active. See TransitionRenderer.BeginFrame.
            _transitions.BeginFrame(cl, _res, ScreenTransition);

            // The frame's snapshot: jittered for everything rasterised into the internal target, unjittered for what
            // draws at display size after post, absolute for CPU culling. Then the eye in the render frame.
            Matrix4x4 vp = _currentFrameView.JitteredViewProjection, absVp = _currentFrameView.AbsoluteViewProjection;
            Matrix4x4 displayVp = _currentFrameView.ViewProjection;
            Vector3 eye = ToRender(ActiveCamera.Eye);
            RecordAtmosphere(cl, eye);
            FrustumPlanes camFrustum = FrustumCulling ? FrustumPlanes.Extract(absVp) : default;

            // GPU instancing: group queued instances by mesh into a flat instance array (ordered by mesh) + a
            // run per unique mesh. Reuses member buffers (cleared, not realloc) to stay per-frame alloc-free. Done
            // BEFORE the model pass so the (optional) shadow depth pass can reuse the same uploaded instance buffer.
            using (ProfileCpu("cpu.geometry.grouping"))
            {
                GroupInstances(_instances.Items, _instanceData, _runs, _meshRunIndex, _instanceCastKinds, CullOptedOutInstances(camFrustum),
                    _groupWriteCursors, _instanceShadowOnly, _res.MotionAllocated ? _instanceMotionKeys : null, _interiorCutPartition, _instanceShadowMobilities, _instanceAnchors);
                // Fold each mesh's alpha-cutout threshold into its instances' SpecParams.z (the model fragment discards
                // texels below it, so MASK foliage renders as its silhouette). A mesh with cutoff 0 (OPAQUE, the default)
                // is untouched, so the instance data - and the render - stays byte-identical to the pre-cutout path.
                ApplyAlphaCutoffs(_instanceData, _runs);
            }
            // Reduced into a staging copy, so _instanceData stays absolute for the culling + caster reads below.
            using (ProfileCpu("cpu.geometry.upload-packing"))
            using (ProfilePass(cl, "geometry.uploads", executed: _instanceData.Count > 0 || _res.MotionAllocated
                || _foliageDraws.Count > 0 || _foliageShadowDraws.Count > 0))
            {
                UploadInstancesRelative(cl);
                PrepareMotionFrame(cl);
                PrepareFoliageFrame(cl, camFrustum);
            }

            // Main-pass visibility is aligned to the grouped stream. Shadows retain offscreen casters.
            using (ProfileCpu("cpu.geometry.visibility")) ComputeMainPassVisibility(camFrustum);

            // Resolve the shadow tier + (when active) this frame's cascade fit BEFORE the skinned recording below, so an
            // off-camera skinned draw's shadow-caster visibility can be decided up front (see
            // ClassifySkinnedVisibility): a character camera-culled from the main pass but still inside the shadow
            // volume must still be recorded so its shadow lands on-screen. RenderShadowDepthPass (below) reuses the
            // fitted cascades instead of recomputing them, so the two passes can never disagree on the fit. Under the
            // frustum-slice fit no single cascade bounds the rest, so the caster-visibility test unions ALL cascades'
            // frustums (extracted here), and a degenerate camera (count 0) drops shadows for the frame.
            PrepareGeometryShadowVisibility(out bool shadowMapActive, out int shadowCascadeCount, out bool hasPointShadowRequests);
            using (ProfileCpu("cpu.skinned.visibility-upload-packing"))
                PrepareSkinnedDraws(cl, camFrustum, shadowMapActive, shadowCascadeCount, hasPointShadowRequests);
            int skinnedCasterCount = CountSkinnedCasters();   // opted-out skinned draws neither cast nor dirty the atlas

            float shadowDepthMs = RenderCascadeShadowPass(cl, shadowMapActive, skinnedCasterCount);
            float modelMs = 0f, transparentsMs = 0f, waterSyncMs = 0f, postMs = 0f;
            long timingStart = 0;

            // Point-light shadow maps (Scene3D.PointShadows.cs): after the key light's pass, because it reuses the
            // same uploaded instances, and before the model pass, which binds the material sets a first atlas
            // allocation rebuilds and uploads the receiver tail written here.
            using (ProfileCpu("cpu.shadow.point-scheduling")) PreparePointShadows(cl);

            timingStart = EnableTiming ? Stopwatch.GetTimestamp() : 0;
            RecordWaterCausticsAndLightClusters(cl, vp, eye);
            _model.BeginModelPass(cl, _res, Post, _profiling);
            using (ProfilePass(cl, "opaque.frame-uniforms"))
            {
                _model.SetFrameUniforms(cl, vp, eye, Post, CollectionsMarshal.AsSpan(_lights), _frameOrigin, MaterialLod());
                _model.BindPass(cl);
            }

            DrawOpaqueRigidGeometry(cl);
            DrawFoliagePass(cl);

            // Blob shadows (receiver-only): with the resolved tier at Blob, turn each queued ShadowBlob into a dark
            // Circle GroundDecal and draw it HERE - after the opaque RECEIVER geometry (terrain/props/splat) wrote
            // depth, but BEFORE the skinned character pass below. Drawing before the characters makes each caster
            // opaquely occlude its OWN blob, so the ground-Y band (groundY-YTolerance .. groundY+MaxStep) is never
            // repainted onto the caster's own lower body (legs/shins) the way the old after-model placement was -
            // while the blob still conforms to terrain slopes across that band (no BlobGroundMaxStep clamp needed).
            // The decal frag reconstructs the surface from the resolved linear depth, so resolve it now (no-op single-
            // sample); the decal pass binds ColorDepthFB, so re-bind ModelFB + the model pipeline afterwards to continue
            // the pass with the skinned draws. Off / empty queue => skipped entirely, so a no-blob frame renders
            // byte-identical (same ModelFB binding, no extra resolve). ShadowMap resolves to itself on capable devices
            // (that branch stays idle); ResolveFor only lands here when the device lacks shadow-map support and
            // ShadowMap degrades to Blob.
            _shadowDecals.Clear();
            if (_shadowBlobs.Count > 0 && Post.Quality.Shadows.ResolveFor(_gd.Capabilities).Effective == ShadowMode.Blob)
            {
                var shadows = Post.Quality.Shadows;
                for (int i = 0; i < _shadowBlobs.Count; i++)
                    if (shadows.TryBuildDecal(_shadowBlobs[i], out GroundDecal blobDecal))
                        _shadowDecals.Add(blobDecal);
                if (_shadowDecals.Count > 0)
                {
                    // DEPTH ONLY, deliberately. This pass runs early, before the textured billboards / beams / trails /
                    // overlay meshes have written the MRT normal, so resolving the normal here would publish an
                    // incomplete one. Safe because FramePass.BlobShadow disables the main-pass receiver gate and
                    // never samples NormalTex. The MAIN decal pass, which sits after every normal writer, takes
                    // ResolveDepthNormal instead.
                    using (ProfilePass(cl, "copy.blob-depth-resolve", executed: _res.Msaa)) _res.ResolveDepth(cl);
                    // Batched decal pass: one instanced draw per blend run, so count the runs it issued (not a flat 1).
                    // Blob-shadow decals are legacy Solid fills (no pattern/energy/feather), so time+quality are inert here.
                    // FramePass.BlobShadow: runs BEFORE the skinned draws and resolves only depth (not the normal
                    // target the reject reads), and it reads its OWN frame-UBO slot rather than a shared range (#483).
                    using (ProfilePass(cl, "effects.blob-decals", 0))
                    {
                        _frameStats.DrawCalls += _decalRenderer.Draw(cl, _res, vp, EffectTimeSeconds, DecalQuality, Post.Hdr.Enabled, Rendering.GroundDecalRenderer.FramePass.BlobShadow, _frameOrigin, RelativeDecals(_shadowDecals));
                        cl.SetFramebuffer(_res.OpaqueModelFB);
                        _model.BindPass(cl);
                    }
                }
            }

            // Skinned draws: an entry with VisibleMain false is retained for a key or point shadow only, so it
            // must not draw here. The GPU path's loop
            // lives in Scene3D.GpuSkinning.cs, beside the palette upload it depends on.
            DrawSkinnedGeometry(cl);

            if (EnableTiming) modelMs = ElapsedMs(timingStart);
            timingStart = EnableTiming ? Stopwatch.GetTimestamp() : 0;
            CaptureOpaqueForTemporal(cl);   // resolving renders only: the background, then the opaque-only copy

            // Textured billboards: drawn into the SAME model framebuffer (still bound), after the meshes, with the
            // depth test on (no write). This is what gives mesh/sprite depth interleaving; then the whole MRT
            // (meshes + textured billboards) goes through the post chain together.
            DrawTexturedBillboards(cl);

            // Beams: same model FB (still bound), after the textured billboards, before the post chain - so they
            // depth-interleave with the meshes and go through the pixel post like everything else in the model pass.
            DrawBeams(cl);

            // Trails: same model FB (still bound), right after the beams - depth-interleaved with the meshes and
            // through the pixel post like the rest of the model pass.
            DrawTrails(cl);

            // Overlay meshes (collision proxies etc.): the queued translucent unlit proxies go into the SAME model
            // FB, packed and uploaded once before their draws. See Scene3D.OverlayMeshPass.cs.
            DrawOverlayMeshes(cl, vp);
            DrawSilhouettes(cl, vp);   // per-entity inverted hulls, same FB (Scene3D.SilhouettePass.cs)

            // Under MSAA the geometry passes wrote a MULTISAMPLED MRT, so resolve the depth AND the encoded normal into
            // the single-sample DepthColorTex / NormalTex now - before the decals, which SAMPLE both (the depth to
            // reconstruct the surface, the normal so a void-fallback decal can tell a terrain dip from the top of a
            // cliff face), and before the post edge pass which also samples them. Every normal writer binds ModelFB
            // and is complete by this line. Nothing after it does. No-op when not multisampled.
            using (ProfilePass(cl, "copy.depth-normal-resolve", executed: _res.Msaa)) _res.ResolveDepthNormal(cl);

            // Background pass, before the decals (Scene3D.TemporalResolve.cs). When this render resolves it already ran,
            // before the transparent model-pass writers, so the opaque-only copy holds it.
            if (!_resolveThisRender) DrawBackground(cl);

            // Ground decals: after the model pass wrote depth (meshes + textured billboards + beams), paint the
            // queued decals onto the reconstructed surface into ColorTex, BEFORE post - so they conform to the
            // ground, are occluded by geometry (Y-band), and flow through the pixel post like the meshes.
            using (ProfilePass(cl, "effects.decals", executed: _decals.Count > 0))
                if (_decals.Count > 0)
                    // Batched decal pass: one instanced draw per blend run (see GroundDecalRenderer), so add the run count.
                    // FramePass.Main: after ResolveDepthNormal, so the normal target carries the model pass's dynamic tags -
                    // reject skinned pixels so decals stay off characters (#235) - and it reads its OWN UBO slot (#483).
                    _frameStats.DrawCalls += _decalRenderer.Draw(cl, _res, vp, EffectTimeSeconds, DecalQuality, Post.Hdr.Enabled, Rendering.GroundDecalRenderer.FramePass.Main, _frameOrigin, RelativeDecals(_decals));

            DrawWaterWithColumnInputs(cl, vp, displayVp, eye, ref waterSyncMs);

            // Modern particle sprites: after the sky + decals + water (so effects composite over water surfaces),
            // before the post chain, into ColorDepthFB with the depth test on (no write) so geometry occludes
            // them. ONE premultiplied instanced draw over the back-to-front sorted queue: alpha smoke and additive
            // glow interleave correctly, and additive energy feeds bloom. The fragment samples the resolved
            // DepthColorTex (valid via the ResolveDepthNormal call above the sky pass) for the soft fade, skipping
            // samples that equal the background clear marker (Post.BackgroundColor red channel) so sprites never
            // dim against empty sky. Fully skipped when nothing is queued, so a frame with no DrawParticle call
            // renders byte-identical to before this pass existed.
            using (ProfilePass(cl, "effects.particles", executed: _particleSprites.Count > 0))
                if (_particleSprites.Count > 0)
                {
                    BuildSortedParticles();
                    BillboardGeometry.CameraBasis(ActiveCamera.Forward, out Vector3 pRight, out Vector3 pUp);
                    _particleTexResolver ??= ResolveTextureByListIndex;
                    _frameStats.DrawCalls += _particleRenderer.Draw(cl, _res, vp, eye, pRight, pUp,
                        EffectTimeSeconds, ParticleSoftFade, ParticleQuality, Post.BackgroundColor.R,
                        CollectionsMarshal.AsSpan(_particleSorted), _particleTexResolver);
                    _frameStats.Instances += _particleSorted.Count;
                }

            // Depth-tested debug wire volumes (DebugDepthMode.DepthTested): drawn into ColorDepthFB after the sky +
            // decals + water, which still holds the opaque meshes' depth, so terrain/props occlude the buried parts.
            // Depth test less-or-equal, NO depth write (never touches the MRT normal/linear-depth the outline pass
            // reads). Alpha blend. Drawing AFTER the sky pass (not with the beams before it) is deliberate: the sky
            // fills every far-plane background pixel, and these lines don't write depth, so an earlier draw would be
            // painted over where a volume rises above the horizon. Flows through the post chain like the model pass.
            // The always-on-top variant instead feeds the post-pass line overlay below (_lineVerts). No-op when empty.
            using (ProfilePass(cl, "effects.depth-lines", executed: _depthLineVerts.Count > 0))
                if (_depthLineVerts.Count > 0)
                {
                    _depthLines.Draw(cl, vp, CollectionsMarshal.AsSpan(_depthLineVerts), _res.ColorDepthFB);
                    _frameStats.DrawCalls++;
                }

            // Resolve the multisampled lit COLOUR into the single-sample target the post chain samples (after all
            // colour writers: geometry + decals + water). The encoded normal is NOT resolved here: it lands earlier,
            // with the depth, because the ground-decal pass reads it. No-op when not multisampled.
            using (ProfilePass(cl, "copy.color-resolve", executed: _res.Msaa)) _res.ResolveColor(cl);
            // ColorTex now holds this frame's resolved colour: mark it so next frame's crossfade capture knows a real
            // previous frame exists (guards against sampling a blank target the frame right after a resize).
            _transitions.NoteFrameResolved();

            // Screen-space distortion offset field: accumulate the queued distortion sprites into the (lazily
            // allocated above) half/quarter-res target, reading the resolved scene depth (via the ResolveDepthNormal above
            // the sky pass) for occlusion, BEFORE the post chain re-samples the scene colour through it (the apply
            // pass is _post.Run's FIRST pass). Same camera basis + background marker as the particle pass. resRatio
            // (the full-res/offset-res divisor) matches EnsureDistortion's divisor so the fragment scales its
            // half/quarter-res gl_FragCoord to the full-res depth texel. Fully skipped when nothing is queued.
            using (ProfilePass(cl, "effects.distortion", executed: distortionActive && _res.DistortAllocated))
                if (distortionActive && _res.DistortAllocated)
                {
                    BillboardGeometry.CameraBasis(ActiveCamera.Forward, out Vector3 dRight, out Vector3 dUp);
                    float resRatio = DistortionQuality == DistortionQuality.Full ? 2f : 4f;
                    _frameStats.DrawCalls += _distortionRenderer.Draw(cl, _res, displayVp, eye, dRight, dUp,
                        EffectTimeSeconds, ParticleSoftFade, DistortionQuality, Post.BackgroundColor.R, resRatio,
                        RelativeDistortionSprites());
                }

            // Pure encode cost now: the ocean-FFT prime stall this bracket used to swallow (issue #374) is paid in
            // PrepareFrame, outside the frame's list and outside this bracket, so there is nothing to subtract.
            // WaterSyncMs still reports it, from the same measured span (#423).
            if (EnableTiming) transparentsMs += ElapsedMs(timingStart);
            timingStart = EnableTiming ? Stopwatch.GetTimestamp() : 0;
            RunTemporalResolve(cl);   // resolving renders only: internal to display history, then the depth store
            postChain.Run(cl, postTargets, target, Post, runFxaa, distortionActive);
            DrawDebugView(cl, target);   // a development view replaces the final image (Scene3D.DebugView.cs)
            DrawTargetOutlines(cl, displayVp, target);
            if (EnableTiming) postMs = ElapsedMs(timingStart);
            timingStart = EnableTiming ? Stopwatch.GetTimestamp() : 0;

            // Filled overlay: rebind `target` and draw the accumulated translucent triangles over the post image,
            // BEFORE the lines so an outline on a fill reads crisp. Depth off, alpha blend, unjittered like picking.
            using (ProfilePass(cl, "display.fills", executed: _fillVerts.Count > 0))
                if (_fillVerts.Count > 0)
                {
                    _fills.Draw(cl, displayVp, CollectionsMarshal.AsSpan(_fillVerts), target);
                    _frameStats.DrawCalls++;
                }

            // Debug overlay: rebind `target` and draw the accumulated lines over the post image, depth off, alpha
            // blend, unjittered so they line up with ScreenToGround picking.
            using (ProfilePass(cl, "display.lines", executed: _lineVerts.Count > 0))
                if (_lineVerts.Count > 0)
                {
                    _lines.Draw(cl, displayVp, CollectionsMarshal.AsSpan(_lineVerts), target);
                    _frameStats.DrawCalls++;
                }

            // Billboards: after the line pass, additive first (glow) then alpha, same overlay framebuffer +
            // ViewProjection. Each rebinds `target` (no clear) and uploads its own vertex span. Additive is
            // order-independent (kept in submission order); the alpha stream is built back-to-front so overlapping
            // translucent billboards composite far-to-near regardless of the order the host queued them.
            using (ProfilePass(cl, "display.billboards-additive", executed: _billboardAdditive.Count > 0))
                if (_billboardAdditive.Count > 0)
                {
                    _billboards.Draw(cl, displayVp, CollectionsMarshal.AsSpan(_billboardAdditive), target, additive: true);
                    _frameStats.DrawCalls++;
                }
            BuildSortedAlphaBillboards();
            using (ProfilePass(cl, "display.billboards-alpha", executed: _billboardAlpha.Count > 0))
                if (_billboardAlpha.Count > 0)
                {
                    _billboards.Draw(cl, displayVp, CollectionsMarshal.AsSpan(_billboardAlpha), target, additive: false);
                    _frameStats.DrawCalls++;
                }

            // Screen-space teleport transition (blink / frozen-frame crossfade): a fullscreen pass over everything,
            // last so it masks the whole 3D frame. No-op (and byte-identical) when none is active.
            _transitions.Render(cl, _res, target, ScreenTransition);
            RecordPointShadowTransientDemand(_pointTransientDemandThisFrame);

            if (EnableTiming)
            {
                transparentsMs += ElapsedMs(timingStart);
                _passTimingsMs = new Scene3DPassTimingsMs(shadowDepthMs, modelMs, transparentsMs, waterSyncMs, postMs);
            }
        }
    }
}
