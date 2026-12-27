using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D
{
    /// <summary>
    /// The point-light shadow PASS half of <see cref="Scene3D"/>: which queued instances a given light's six faces
    /// draw, and the recording that fills one light's atlas row. Everything about WHEN a row is rendered (the slot
    /// cache, the static and dynamic budgets, the per-light dirty signature) belongs to the integration half and
    /// is deliberately not here.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The casters come from the frame's <see cref="PointCasterIndex"/>, which holds every instance the cascade walk
    /// (<see cref="BuildShadowCasterSpans"/>) would draw, binned by where it stands, and answers a light with the ones
    /// whose world bounding sphere intersects the light sphere (design decision 8). They are grouped into spans
    /// exactly as <see cref="AppendCasterSpans"/> groups the cascade pass's, so "what a caster span is" still reads
    /// the same for both passes.
    /// </para>
    /// <para>
    /// SPACE. The cull runs in ABSOLUTE space against <c>_instanceData</c>, which stays absolute for its whole CPU
    /// life, exactly as the cascade cull does. The matrices handed to the GPU are RENDER-space, because the
    /// uploaded instance buffer is, so the light is reduced with <c>ToRender</c> before any face matrix is built
    /// and the frame origin rides in the uniform slot for the dissolve variants' world-anchored noise.
    /// </para>
    /// <para>
    /// Pure static bases keep Static rigid casters. Moving rigid and skinned casters share transient rows, while
    /// dynamic and compatibility fallback bases receive complete current geometry after their clear.
    /// </para>
    /// </remarks>
    public sealed partial class Scene3D
    {
        PointShadowAtlas? _pointShadowAtlas;
        PointShadowAtlas? _pointShadowTransientAtlas;
        PointShadowRenderer? _pointShadows;

        // Per-render scratch, reused rather than reallocated: the caster spans one light draws.
        readonly List<ShadowCasterSpan> _pointCasterSpans = new();

        /// <summary>RendererPerfPointTraceTests requires a nonempty packed layout before corrupting profiling metadata.</summary>
        internal int PackedPointSlotCountForTests => ManagedOnly()._packedPointSlots.Count;

        /// <summary>RendererPerfPointTraceTests faults only profiling request lookup, leaving rigid recording usable.</summary>
        internal void CorruptPointProfilingRequestsForTests(int requestIndex)
        {
            ManagedOnly();
            for (int i = 0; i < _packedPointSlots.Count; i++)
                _packedPointSlots[i] = _packedPointSlots[i] with
                { RequestIndex = requestIndex, Casters = PointShadowCasterSet.StaticRigid };
        }

        // The lights packed into this frame's slot ring, in the order they were packed. Cleared by
        // BeginPointShadowFrame and walked by RenderPointShadowSlots.
        readonly List<PackedPointShadowSlot> _packedPointSlots = new();

        /// <summary>The point-shadow atlas texture, or null when no atlas has been allocated. The receivers bind
        /// this (or their 1x1 default in its place).</summary>
        internal IGpuTexture? PointShadowTexture => ManagedOnly()._pointShadowAtlas?.Texture;
        internal IGpuTexture? PointShadowTransientTexture => ManagedOnly()._pointShadowTransientAtlas?.Texture;

        /// <summary>What the RECEIVERS are bound to, which is <see cref="PointShadowTexture"/> once a bind has
        /// landed and the 1x1 default before the first one. The two are separate questions and a reshape is where
        /// they can part company, so a test that only asked the first would not see a receiver left on a freed
        /// atlas.</summary>
        internal IGpuTexture BoundPointShadowTexture => ManagedOnly()._model.BoundPointShadowTexture;
        internal IGpuTexture BoundPointShadowTransientTexture => ManagedOnly()._model.BoundPointShadowTransientTexture;

        /// <summary>One cell's size per axis in the live atlas, or 0 when there is none.</summary>
        internal int PointShadowFaceResolution => ManagedOnly().ManagedFaceResolution;
        int ManagedFaceResolution => _pointShadowAtlas?.FaceResolution ?? 0;

        /// <summary>How many light rows the live atlas carries, or 0 when there is none.</summary>
        internal int PointShadowRows => ManagedOnly().ManagedPointRows;
        int ManagedPointRows => _pointShadowAtlas?.Rows ?? 0;
        internal int PointShadowTransientRows => ManagedOnly().ManagedTransientRows;
        int ManagedTransientRows => _pointShadowTransientAtlas?.Rows ?? 0;

        /// <summary>
        /// Make sure an atlas of exactly this layout exists, allocating one (or replacing a differently shaped one)
        /// on the spot. Returns false when the device refused the allocation, in which case the PREVIOUS atlas is
        /// left intact and drawable, mirroring how a refused cascade layout leaves the live one alone.
        /// <para>
        /// Build and commit in one step, for a caller that binds NOTHING against the result: a tool, a diagnostic
        /// or a GPU test reading the atlas directly. The reconfigure path takes the two halves apart
        /// (<see cref="BuildPointShadowReplacement"/> then <see cref="CommitPointShadowReplacement"/>) because it
        /// has receivers to rebind in between, and binding has to happen while the previous atlas is still live.
        /// </para>
        /// <para>
        /// Lazy by construction (design decision 6): a scene that never asks for a point shadow never calls this
        /// and pays no memory at all. The integration half decides when to call it in a real frame.
        /// </para>
        /// </summary>
        internal bool EnsurePointShadowAtlas(int faceResolution, int rows)
        {
            if (_pointShadowAtlas is { } live && live.MatchesLayout(faceResolution, rows)) return true;
            if (BuildPointShadowReplacement(faceResolution, rows) is not { } replacement) return false;
            CommitPointShadowReplacement(replacement);
            return true;
        }

        /// <summary>Allocate an atlas of this layout and the pass behind it, WITHOUT touching the live pair.
        /// Answers null when the device refused either half, having freed whatever the attempt had already built.
        /// The caller either commits the result or disposes it, and until it does one of those the scene is
        /// rendering exactly what it was rendering before.</summary>
        internal PointShadowReplacement? BuildPointShadowReplacement(int faceResolution, int rows)
        {
            PointShadowAtlas? atlas = PointShadowAtlas.TryCreate(_gd, faceResolution, rows);
            if (atlas is null) return null;
            using var construction = new ResourceConstruction(_gd.WaitForIdle);
            construction.Own(atlas);
            try
            {
                var renderer = construction.Own(new PointShadowRenderer(_gd, _model.SkinnedBonePaletteLayout, _retired));
                renderer.PrepareLayoutFaces(atlas.Rows);
                var replacement = new PointShadowReplacement(atlas, renderer, _pointSlotCache);
                construction.Commit();
                return replacement;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Make <paramref name="replacement"/> the live pair and retire the old one. Call it only once
        /// every receiver is bound to the new texture, because this is the moment the old one stops existing.</summary>
        internal void CommitPointShadowReplacement(PointShadowReplacement replacement)
        {
            RetirePointShadows();
            _pointShadowAtlas = replacement.Atlas;
            _pointShadowTransientAtlas = replacement.TransientAtlas;
            _pointShadows = replacement.Renderer;
            _pointSlotCache = replacement.Slots;
            _pointSlotCache.InvalidateEveryRow();
            _pointCasterSignatures = replacement.Signatures;
            _pointRigidLayers = replacement.Layers;
        }

        /// <summary>
        /// Open a frame's point-shadow work: forget the last frame's packed lights and make sure the slot ring
        /// holds <paramref name="slotCount"/> lights' worth of faces. Call ONCE per frame, before the first
        /// <see cref="PackPointShadowSlot"/>, because growing the ring mid-pack would strand what was already
        /// written into it.
        /// </summary>
        internal void BeginPointShadowFrame(int slotCount)
        {
            _packedPointSlots.Clear();
            _pointShadows?.EnsureFaceCapacity(slotCount);
            _pointShadows?.SetInteriorCut(_model.InteriorResources.Texture,
                InteriorCutUniforms.From(_viewInteriorCut, _currentFrameView.RenderOrigin));
        }

        /// <summary>
        /// Pack one light's six faces into slots <c>packedSlotIndex * 6 + face</c> of the ring, and remember the
        /// atlas <paramref name="slot"/> (the ROW it renders into), its position, its radius and its near radius
        /// for the draw. <paramref name="lightPosAbsolute"/> is in the same absolute space the consumer queued its
        /// geometry in, and <paramref name="radius"/> is the light's reach, which is also the face far plane.
        /// <paramref name="nearRadius"/> is how much geometry around the bulb is the light's own fixture and is
        /// left out of the map, in metres, zero for a light in open space.
        /// <paramref name="exclusionMin"/> and <paramref name="exclusionMax"/> are the same clearance as a box, in
        /// the same ABSOLUTE space as the light, and the zero pair is no box.
        /// <para>
        /// The packed index and the atlas row are two different numbers on purpose: the ring is packed densely for
        /// THIS frame's lights, while the row is the light's place in the atlas, which the slot cache owns.
        /// </para>
        /// <para>
        /// THE BOX IS REBASED WITH THE LIGHT. The caster fragments compare it against a render-space position, so
        /// a box left in absolute space would move out from under the fixture the moment a render origin is in
        /// force. A light with no box is given the EMPTY box, whose low corner is past its high corner on every
        /// axis, so the shader's containment test is false for every finite position without a branch.
        /// </para>
        /// </summary>
        internal void PackPointShadowSlot(int packedSlotIndex, int slot, Vector3 lightPosAbsolute, float radius,
            float nearRadius = 0f, Vector3 exclusionMin = default, Vector3 exclusionMax = default) =>
            PackPointShadowSlotForTarget(_pointShadowAtlas, packedSlotIndex, slot, lightPosAbsolute, radius,
                nearRadius, exclusionMin, exclusionMax);

        void PackPointShadowSlotForTarget(PointShadowAtlas? targetAtlas, int packedSlotIndex, int slot,
            Vector3 lightPosAbsolute, float radius, float nearRadius = 0f,
            Vector3 exclusionMin = default, Vector3 exclusionMax = default,
            int requestIndex = -1, PointShadowCasterSet casters = PointShadowCasterSet.Rigid)
        {
            if (_pointShadows is not { } renderer || targetAtlas is not { } atlas) return;

            ModelRenderer.PointLightData? anchoredLight = requestIndex >= 0 && _lights[_pointRequests[requestIndex].LightIndex].Anchor.HasValue
                ? _lights[_pointRequests[requestIndex].LightIndex] : null;
            Vector3 lightRender = anchoredLight is { } light ? AnchoredLightPosition(light, _frameOrigin) : ToRender(lightPosAbsolute);
            var localShadow = anchoredLight?.RelativeShadow(_frameOrigin);
            bool boxed = localShadow?.HasExclusionBox ?? IsExclusionBox(exclusionMin, exclusionMax);
            Vector3 exclusionMinRender = boxed ? localShadow?.ExclusionMin ?? ToRender(exclusionMin) : EmptyExclusionMin;
            Vector3 exclusionMaxRender = boxed ? localShadow?.ExclusionMax ?? ToRender(exclusionMax) : EmptyExclusionMax;
            // The dissolve noise cell is floored at a few atlas texels for the cascade pass's reason: below that a
            // dither stops resolving. A face texel is widest at the far plane, where it spans 2 * radius / res, so
            // the cascade helper answers this pass correctly with the light radius in the cascade radius's place.
            float noiseScale = ShadowDissolveNoise.ScaleForCascade(radius, atlas.FaceResolution);
            for (int face = 0; face < PointShadowMath.FaceCount; face++)
            {
                Matrix4x4 vp = GpuClip.Correct(
                    PointShadowMath.FaceViewProjection(face, slot, atlas.Rows, lightRender, radius),
                    _gd.Capabilities);
                renderer.PackFace(packedSlotIndex * PointShadowMath.FaceCount + face, vp, lightRender, radius,
                    noiseScale, _frameOrigin, nearRadius, exclusionMinRender, exclusionMaxRender);
            }
            _packedPointSlots.Add(new PackedPointShadowSlot(
                packedSlotIndex, atlas, slot, requestIndex, casters,
                lightPosAbsolute, radius, nearRadius, exclusionMin, exclusionMax));
        }

        /// <summary>The box a light with no box of its own is packed with: empty by construction, so the fragments'
        /// containment test is false for every finite position and the whole feature costs an unboxed light
        /// nothing. The corners survive a rebase: both move by the same origin, and a rebase big enough to
        /// saturate one of them saturates it to an infinity that is still empty.</summary>
        static readonly Vector3 EmptyExclusionMin = new(float.MaxValue);
        static readonly Vector3 EmptyExclusionMax = new(float.MinValue);

        /// <summary>Upload every light packed this frame in ONE whole-buffer write. Must run OUTSIDE the pass, so
        /// between the last <see cref="PackPointShadowSlot"/> and <see cref="RenderPointShadowSlots"/>, which is
        /// where the cascade pass's own upload sits.</summary>
        internal void UploadPointShadowFaces(IGpuCommandList cl)
        {
            ArgumentNullException.ThrowIfNull(cl);
            if (_pointShadows is null) return;
            _pointShadows.UploadFaces(cl);
            UploadFoliagePointShadowStreams(cl);
        }

        /// <summary>One light packed into this frame's ring: where its six faces sit in the ring, which atlas row
        /// it renders into, and the light itself, which the draw re-culls its casters against.</summary>
        readonly record struct PackedPointShadowSlot(
            int PackedIndex, PointShadowAtlas Atlas, int Row, int RequestIndex, PointShadowCasterSet Casters,
            Vector3 LightPosAbsolute, float Radius, float NearRadius,
            Vector3 ExclusionMin, Vector3 ExclusionMax);

        /// <summary>
        /// Build <see cref="_pointCasterSpans"/>: this light's caster draw list, in the exact order
        /// <see cref="RenderPointShadowSlots"/> draws it, for a static rebuild and a dynamic light alike. The casters
        /// are the frame's <see cref="PointCasterIndex"/> answer for this light. A stale handle, a receive-only splat
        /// mesh and anything the consumer opted out of casting are never in the index, and the light sphere, the
        /// near radius and the exclusion box are its exact test.
        /// </summary>
        void BuildPointCasterSpans(Vector3 lightPosAbsolute, float radius, float nearRadius,
            Vector3 exclusionMin, Vector3 exclusionMax, PointShadowCasterSet casters = PointShadowCasterSet.Rigid)
        {
            _pointCasterSpans.Clear();
            if (_instanceData.Count == 0) return;
            QueryPointCasters(lightPosAbsolute, radius, nearRadius, exclusionMin, exclusionMax);
            AppendPointCasterSpans(_pointCasterSpans, casters);
        }

        /// <summary>
        /// Diagnostic: render ONE light's row on a command list of this method's own, then fence. For a test or a
        /// tool that wants the pass without the frame around it. The queued instances must already be grouped and
        /// uploaded, which one ordinary rendered frame leaves behind. Returns the caster draw count, as
        /// <see cref="RenderPointShadowSlots"/> does.
        /// <para>
        /// A WRAPPER over the four-step frame surface rather than a path of its own, so what a test drives is what
        /// the integration half will drive: one begin, one pack, one upload outside the pass, one pass.
        /// </para>
        /// </summary>
        internal int DebugRenderPointShadowSlot(int slot, Vector3 lightPosAbsolute, float radius,
            float nearRadius = 0f, Vector3 exclusionMin = default, Vector3 exclusionMax = default)
        {
            ManagedOnly();
            if (_pointShadows is null) return 0;
            int draws;
            using (IGpuCommandList cl = _gd.Factory.CreateCommandList())
            {
                using (GpuRecording.Open(_gd, cl, "Scene3D.DebugRenderPointShadowSlot"))
                {
                    BeginPointShadowFrame(1);
                    PackPointShadowSlot(0, slot, lightPosAbsolute, radius, nearRadius, exclusionMin, exclusionMax);
                    UploadPointShadowFaces(cl);
                    draws = RenderPointShadowSlots(cl);
                }
                _gd.Submit(cl);
                _gd.WaitForIdle();
            }
            return draws;
        }

        /// <summary>Diagnostic: read the point-light shadow atlas (R32F linear distance over radius) back to the
        /// CPU as a float array, row-major, top-left. Lets a test verify the pass on a real device, which is what
        /// keeps the face convention here and the one the receiver samples with from drifting apart. Requires a
        /// mappable device and is not on the per-frame path. Mirrors <see cref="DebugReadShadowMap"/>. Empty when no
        /// atlas has been allocated.</summary>
        internal float[] DebugReadPointShadowAtlas(out int width, out int height, bool transient = false)
        {
            ManagedOnly();
            width = 0;
            height = 0;
            if ((transient ? _pointShadowTransientAtlas : _pointShadowAtlas) is not { } atlas)
                return Array.Empty<float>();
            IGpuTexture tex = atlas.Texture;
            width = (int)tex.Width;
            height = (int)tex.Height;
            IGpuResourceFactory f = _gd.Factory;
            using IGpuTexture staging = f.CreateTexture(GpuTextureDescription.Texture2D(
                tex.Width, tex.Height, GpuPixelFormat.R32Float, GpuTextureUsage.Staging));
            using (IGpuCommandList cl = f.CreateCommandList())
            {
                using (GpuRecording.Open(_gd, cl, "Scene3D.DebugReadPointShadowAtlas")) cl.CopyTexture(tex, staging);
                _gd.Submit(cl);
                _gd.WaitForIdle();
            }
            var outF = new float[width * height];
            var map = _gd.Map(staging, GpuMapMode.Read);
            unsafe
            {
                byte* data = (byte*)map.Data;
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                        outF[y * width + x] = *(float*)(data + y * (int)map.RowPitch + x * 4);
            }
            _gd.Unmap(staging);
            return outF;
        }

        // Model-owned and external material receivers must all relinquish the shared atlas pair.
        void DisposePointShadowResources(Internal.ResourceDisposal disposal, bool shadowReceiversReleased)
        {
            _pointRigidLayers.Reset(0);
            if (_pointShadowOwnersReleased && shadowReceiversReleased)
            {
                if (disposal.Release("pointShadow.transientAtlas", () => _pointShadowTransientAtlas?.Dispose())) _pointShadowTransientAtlas = null;
                if (disposal.Release("pointShadow.atlas", () => _pointShadowAtlas?.Dispose())) _pointShadowAtlas = null;
            }
            DisposeFoliagePointShadows(disposal);
        }

        /// <summary>Keep the outgoing pass and atlases until submitted readers complete.</summary>
        void RetirePointShadows()
        {
            _pointRigidLayers.Reset(0);
            _retired.Retire(_pointShadows, _pointShadowTransientAtlas, _pointShadowAtlas);
            _pointShadows = null;
            _pointShadowTransientAtlas = null;
            _pointShadowAtlas = null;
        }

        /// <summary>Keep row owners across equal layouts and invalidate their maps only after the receivers switch.</summary>
        internal sealed class PointShadowReplacement
        {
            internal PointShadowReplacement(PointShadowAtlas atlas, PointShadowRenderer renderer,
                PointShadowSlots? liveSlots)
            {
                Atlas = atlas;
                Renderer = renderer;
                Slots = liveSlots?.Capacity == atlas.Rows ? liveSlots : new PointShadowSlots(atlas.Rows);
                Signatures = new long[atlas.Rows];
                Layers.Reset(atlas.Rows);
            }

            internal PointShadowSlots Slots { get; }
            internal long[] Signatures { get; }
            internal PointRigidShadowLayers Layers { get; } = new();

            internal PointShadowAtlas Atlas { get; }
            internal PointShadowRenderer Renderer { get; }
            internal PointShadowAtlas? TransientAtlas { get; set; }
        }
    }
}
