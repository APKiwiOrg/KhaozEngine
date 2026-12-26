using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering
{
    /// <summary>
    /// The key-light directional CASCADED shadow map: a depth-only pass that renders the instanced casters into an
    /// orthographic light-space depth ATLAS - one R32F colour target holding <see cref="CascadeCount"/> frustum-slice
    /// cascades side by side, one column per cascade (tightest near slice in column 0, growing outward). Storing all cascades in one texture
    /// keeps the receivers sampling a plain texture2D and manual-PCF depth-comparing (no depth-sampling /
    /// comparison-sampler seam) - the single-texture binding model already proven on Metal/D3D11/Vulkan. The receivers
    /// (<see cref="ModelRenderer"/>'s model + splat fragments) bind this atlas + a clamp sampler and shadow the key
    /// light through the shared lighting block, picking the tightest cascade containing each fragment.
    /// </summary>
    /// <remarks>
    /// There is no viewport in the command-list seam, so each cascade is placed into its atlas column by BAKING an
    /// X-only clip-space column transform into the depth-pass matrix (see <see cref="ShadowMapMath.AtlasColumnTransform"/>)
    /// and clipping the overflow with a per-column scissor rect (the depth pipelines enable scissor test). The
    /// per-cascade world-&gt;light-clip matrices ride in ONE dynamic-offset uniform buffer (a 256-byte-aligned slot per
    /// cascade), so a cascade is selected by a per-draw dynamic offset - the same one-buffer pattern the skinned crowd
    /// uses, avoiding interleaved buffer updates mid-pass. The atlas is allocated once for the configured
    /// resolution/count and reused every frame. A live layout change builds a complete replacement while this graph
    /// remains drawable, then swaps only after every receiver binding is ready. It is
    /// created up front (even before the tier is switched on) so the material resource sets can bind a STABLE texture
    /// handle - the shader gates on <c>ShadowParams.y</c> (strength), so an inactive frame never taps it and stays
    /// byte-identical to ShadowMode.Off. The depth pass reuses the model pass's instance buffer (no second upload).
    /// </remarks>
    internal sealed partial class ShadowMapRenderer : IDisposable
    {
        /// <summary>Default per-cascade shadow-map resolution per axis (a game may scale it down via
        /// <see cref="ShadowSettings.ShadowMapResolution"/>).</summary>
        public const int DefaultResolution = 2048;
        const int MinResolution = 256;
        /// <summary>Maximum cascade columns (mirrors <see cref="ModelRenderer.MaxCascades"/> / the shader arrays).</summary>
        internal const int MaxCascades = ModelRenderer.MaxCascades;
        // One 256-byte-aligned dynamic slot per cascade in the rigid depth light UBO (each slot holds one mat4).
        const uint CascadeSlotBytes = 256;

        // The palette is shared with the model pass so each caster's bones upload once per frame.
        internal static readonly uint SkinnedDepthSlotBytes = Align256(64);   // one mat4 -> 256
        static uint Align256(uint n) => (n + 255u) & ~255u;

        internal const int SkinnedDissolveModelOffset = 64;
        internal const int SkinnedDissolveOriginOffset = 128;
        internal const int SkinnedDissolveParamsOffset = 144;
        internal const int SkinnedDissolvePayloadBytes = 160;

        readonly IGpuDevice _gd;
        readonly IGpuShaderSet _shaders;
        readonly IGpuResourceLayout _layout;    // set 0: the per-cascade light matrix (dynamic-offset UBO, vertex only)
        readonly IGpuBuffer _lightUbo;          // MaxCascades * 256: one light-clip matrix + the render origin per cascade slot
        // CPU mirror of _lightUbo, uploaded whole once per depth pass (see BeginDepthPass).
        readonly byte[] _lightImage = new byte[MaxCascades * CascadeSlotBytes];
        readonly IGpuResourceSet _set;          // 64-byte window over _lightUbo, rebased per cascade by a dynamic offset
        readonly IGpuSampler _sampler;          // clamp/POINT sampler the RECEIVERS use to PCF-sample the atlas (owned)

        // Dissolve-aware depth pipeline (issue #287): the same layout/outputs/raster state as _pipeline, with the
        // instance layout extended to the model pass's locations 12..13 and a fragment that noise-discards by the
        // per-instance dissolve. Bound ONLY for caster spans that carry a dissolve, so a scene with none never
        // touches it and its depth pass is byte-identical to before. Its set is a FULL-slot (256-byte) window over
        // the same _lightUbo, because this vertex also reads the RenderOrigin (offset 64) and this cascade's
        // dissolve noise scale (offset 80).
        readonly IGpuShaderSet _dissolveShaders;
        readonly IGpuResourceSet _dissolveSet;

        // INVERTED dissolve depth pipeline (issue #391): the same vertex, layout, outputs, raster state and UBO
        // window as _dissolvePipeline, differing ONLY in a fragment that keeps what the plain one discards. Bound
        // for the merged half of an HLOD crossfade, so the two halves' dithers complement instead of nesting and
        // their union covers the whole mask across the band. A scene that never marks a caster inverted never
        // binds it. Shares _dissolveSet (same UBO window) - only the pipeline differs.
        readonly IGpuShaderSet _dissolveInvertedShaders;

        // Alpha-cutout depth pipelines (issue #15): the dissolve pipelines' vertex extended with the cutout
        // interpolants, and a fragment that also alpha-tests the caster's albedo. Bound ONLY for the spans of a MASK
        // mesh that has an albedo texture, so an opaque caster never samples a texture in this pass. They share
        // _dissolveSet (same UBO window), and add a per-mesh set 1 { Albedo, Samp } built by CreateCutoutMaterialSet.
        readonly IGpuShaderSet _cutoutShaders;
        readonly IGpuShaderSet _cutoutInvertedShaders;
        readonly IGpuResourceLayout _cutoutMaterialLayout;   // set 1: the caster's albedo + sampler, fragment only

        // GPU-skinning depth pipeline (mirrors _pipeline for skinned casters) + its light-matrix grow-with-retire buffer.
        readonly IGpuShaderSet _skinnedShaders;
        readonly IGpuShaderSet _skinnedDissolveShaders;
        readonly IGpuShaderSet _skinnedDissolveInvertedShaders;
        readonly IGpuResourceLayout _skinnedLayout;   // set 0: { LightMvp } dynamic UBO, vertex only
        readonly SkinnedBonePalette _bonePalette;     // set 1: the shared per-caster palette, OWNED BY ModelRenderer
        IGpuBuffer? _skinnedUbo; uint _skinnedSlots; IGpuResourceSet? _skinnedSet;
        // Persistent CPU image of the complete skinned-depth UBO. D3D11 takes its cheap UpdateSubresource route only
        // for a whole uniform-buffer write from offset 0, so every cascade/caster slot is packed here before one
        // upload records the entire buffer.
        byte[] _skinnedImage = Array.Empty<byte>();
        readonly GpuRetireQueue _retired;

        ShadowLayoutReplacement _graph = null!;

        /// <summary>The shadow atlas the receivers sample (R32F light-space depth, <see cref="CascadeCount"/> columns).
        /// Stable handle across frames, replaced only by a committed layout transaction.</summary>
        public IGpuTexture ShadowTexture => _graph.ShadowTexture;

        /// <summary>The clamp/POINT sampler the receivers PCF-sample the atlas with (owned here). Point is required,
        /// not preferred: the receivers compare depths themselves, so any pre-compare filtering blends the clear
        /// value into a tap and only ever lightens. See the ctor note.</summary>
        public IGpuSampler ShadowSampler => _sampler;

        /// <summary>The current per-cascade allocated resolution per axis (one atlas column).</summary>
        public int Resolution => _graph.Resolution;

        /// <summary>The current number of cascade columns in the atlas.</summary>
        public int CascadeCount => _graph.CascadeCount;

        internal GpuOutputDescription Outputs => _graph.Framebuffer.Outputs;
        internal IGpuResourceLayout CutoutMaterialLayout => _cutoutMaterialLayout;
        internal IGpuBuffer CascadeUniformBuffer => _lightUbo;

        // bonePalette is the frame's shared GPU-skinned bone palettes, created and disposed by ModelRenderer. This
        // pass binds the same layout and the same set the model pass does, so a caster's palette is uploaded once
        // and read by the main pass and every cascade (#407).
        public ShadowMapRenderer(IGpuDevice gd, int resolution, int cascadeCount, SkinnedBonePalette bonePalette,
            GpuRetireQueue retired)
        {
            _gd = gd;
            _retired = retired;
            _bonePalette = bonePalette;
            var f = gd.Factory;

            using var construction = new ResourceConstruction();
            _shaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.cascade")));
            _layout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("U", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex, dynamic: true))));
            _lightUbo = construction.Own(f.CreateBuffer(new GpuBufferDescription((uint)MaxCascades * CascadeSlotBytes, GpuBufferUsage.UniformBuffer)));
            _set = construction.Own(f.CreateResourceSet(new GpuResourceSetDescription(_layout, new GpuBufferRange(_lightUbo, 0, 64))));

            _dissolveShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.cascade-dissolve")));
            _dissolveInvertedShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.cascade-dissolve-inverted")));
            _interiorFrameLayout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("U", GpuResourceKind.UniformBuffer,
                    GpuShaderStages.Vertex | GpuShaderStages.Fragment, dynamic: true))));
            _interiorCutLayout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("InteriorCut", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment))));
            _interiorCutBinding = construction.Own(new InteriorCutBinding(gd, _interiorCutLayout));
            _dissolveSet = construction.Own(f.CreateResourceSet(new GpuResourceSetDescription(_interiorFrameLayout, new GpuBufferRange(_lightUbo, 0, CascadeSlotBytes))));

            _cutoutShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.cascade-cutout")));
            _cutoutInvertedShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.cascade-cutout-inverted")));
            _cutoutMaterialLayout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("Albedo", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment))));

            _skinnedShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.cascade-skinned")));
            _skinnedDissolveShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.cascade-skinned-dissolve")));
            _skinnedDissolveInvertedShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.cascade-skinned-dissolve-inverted")));
            _skinnedLayout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("VBlock", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex, dynamic: true))));

            // PCF averages depth comparisons. Filtering the stored depths would mix casters with the clear value.
            _sampler = construction.Own(f.CreateSampler(new GpuSamplerDescription(
                GpuSamplerFilter.MinPointMagPointMipPoint,
                GpuSamplerAddress.Clamp, GpuSamplerAddress.Clamp, GpuSamplerAddress.Clamp)));

            _graph = construction.Own(BuildReplacement(resolution, cascadeCount));
            construction.Commit();
        }

        internal bool MatchesLayout(int resolution, int cascadeCount) =>
            Resolution == NormalizeResolution(resolution) && CascadeCount == NormalizeCascadeCount(cascadeCount);

        internal ShadowLayoutReplacement BuildReplacement(int resolution, int cascadeCount)
        {
            int res = NormalizeResolution(resolution);
            int count = NormalizeCascadeCount(cascadeCount);
            uint w = (uint)(res * count);   // atlas width = one column per cascade
            uint h = (uint)res;
            var f = _gd.Factory;
            using var construction = new ResourceConstruction(_gd.WaitForIdle);
            var atlas = construction.Own(f.CreateTexture(GpuTextureDescription.Texture2D(
                w, h, GpuPixelFormat.R32Float, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled)));
            var depthStencil = construction.Own(f.CreateTexture(GpuTextureDescription.Texture2D(
                w, h, GpuPixelFormat.D32FloatS8UInt, GpuTextureUsage.DepthStencil)));
            var framebuffer = construction.Own(f.CreateFramebuffer(depthStencil, atlas));
            var outputs = framebuffer.Outputs;
            var pipeline = construction.Own(BuildPipeline(f, outputs));
            var dissolve = construction.Own(BuildPipeline(f, outputs, dissolve: true));
            var dissolveInverted = construction.Own(BuildPipeline(f, outputs, dissolve: true, invertedDissolve: true));
            var cutout = construction.Own(BuildPipeline(f, outputs, dissolve: true, cutout: true));
            var cutoutInverted = construction.Own(BuildPipeline(
                f, outputs, dissolve: true, invertedDissolve: true, cutout: true));
            var skinned = construction.Own(BuildSkinnedPipeline(f, outputs));
            var skinnedDissolve = construction.Own(BuildSkinnedPipeline(f, outputs, dissolve: true));
            var skinnedDissolveInverted = construction.Own(BuildSkinnedPipeline(
                f, outputs, dissolve: true, invertedDissolve: true));
            var replacement = new ShadowLayoutReplacement(res, count, atlas, depthStencil, framebuffer, pipeline,
                dissolve, dissolveInverted, cutout, cutoutInverted, skinned, skinnedDissolve, skinnedDissolveInverted);
            construction.Commit();
            return replacement;
        }

        internal ShadowLayoutReplacement CommitReplacement(ShadowLayoutReplacement replacement)
        {
            ShadowLayoutReplacement previous = _graph;
            _graph = replacement;
            return previous;
        }

        internal static int NormalizeResolution(int resolution) => Math.Max(MinResolution, resolution);
        internal static int NormalizeCascadeCount(int cascadeCount) => Math.Clamp(cascadeCount, 1, MaxCascades);

        IGpuPipeline BuildSkinnedPipeline(IGpuResourceFactory f, GpuOutputDescription outputs, bool dissolve = false,
            bool invertedDissolve = false)
        {
            var vertexLayout = new GpuVertexLayoutDescription(
                new GpuVertexElement("Position", GpuVertexElementFormat.Float3),
                new GpuVertexElement("Normal", GpuVertexElementFormat.Float3),
                new GpuVertexElement("Color", GpuVertexElementFormat.Float4),
                new GpuVertexElement("TexCoord", GpuVertexElementFormat.Float2),
                new GpuVertexElement("BoneIndices", GpuVertexElementFormat.Float4),
                new GpuVertexElement("BoneWeights", GpuVertexElementFormat.Float4),
                new GpuVertexElement("Tangent", GpuVertexElementFormat.Float4));
            return f.CreateGraphicsPipeline(new GpuPipelineDescription
            {
                BlendFactor = Vector4.Zero,
                BlendAttachments = new[] { GpuBlendAttachment.OverrideBlend },
                DepthStencil = GpuDepthStencilState.DepthOnlyLessEqual,
                Rasterizer = new GpuRasterizerState(GpuFaceCull.Front, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, depthClipEnabled: true, scissorTestEnabled: true),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _skinnedLayout, _bonePalette.Layout },
                ShaderSet = dissolve ? (invertedDissolve ? _skinnedDissolveInvertedShaders : _skinnedDissolveShaders)
                    : _skinnedShaders,
                VertexLayouts = new List<GpuVertexLayoutDescription> { vertexLayout },
                Outputs = outputs,
            });
        }

        // Build a rigid caster depth pipeline. <paramref name="dissolve"/> false is the plain depth-only pipeline,
        // unchanged. True is the issue #287 dissolve-aware variant, which differs ONLY in its shader set and in
        // declaring the model pass's trailing instance elements (locations 12..14) so its vertex can read the
        // per-instance dissolve. Everything else - raster state, outputs, resource layout, the shared instance
        // stride - is identical, so a span drawn through either records the same depth when the dissolve is 0.
        // <paramref name="invertedDissolve"/> picks the issue #391 fragment that keeps what the plain dissolve
        // fragment discards (the complementary half of an HLOD crossfade); it is meaningless without dissolve.
        // <paramref name="cutout"/> (issue #15, with dissolve) swaps in the alpha-cutout shader set, adds the
        // per-mesh albedo layout at set 1 and turns culling OFF. The vertex and instance layouts are the dissolve
        // variant's.
        IGpuPipeline BuildPipeline(IGpuResourceFactory f, GpuOutputDescription outputs, bool dissolve = false,
            bool invertedDissolve = false, bool cutout = false)
        {
            // Slot 0: per-vertex geometry (locations 0..4) - same layout the model pass uses, so the shared model
            // vertex buffer binds unchanged (only Position is read).
            var vertexLayout = new GpuVertexLayoutDescription(
                new GpuVertexElement("Position", GpuVertexElementFormat.Float3),
                new GpuVertexElement("Normal", GpuVertexElementFormat.Float3),
                new GpuVertexElement("Color", GpuVertexElementFormat.Float4),
                new GpuVertexElement("TexCoord", GpuVertexElementFormat.Float2),
                new GpuVertexElement("Tangent", GpuVertexElementFormat.Float4));
            // Slot 1: the model pass's per-instance stream (locations 5..11, plus 12..14 on the dissolve variant),
            // reused verbatim - no second upload. The stride is the full InstanceData either way, so the trailing
            // elements the plain pipeline omits are simply not fetched.
            var instanceElements = new List<GpuVertexElement>
            {
                new GpuVertexElement("IModel0", GpuVertexElementFormat.Float4),
                new GpuVertexElement("IModel1", GpuVertexElementFormat.Float4),
                new GpuVertexElement("IModel2", GpuVertexElementFormat.Float4),
                new GpuVertexElement("IModel3", GpuVertexElementFormat.Float4),
                new GpuVertexElement("ITint", GpuVertexElementFormat.Float4),
                new GpuVertexElement("IEmissive", GpuVertexElementFormat.Float4),
                new GpuVertexElement("ISpecParams", GpuVertexElementFormat.Float4),
            };
            if (dissolve)
            {
                instanceElements.Add(new GpuVertexElement("IDynamic", GpuVertexElementFormat.Float1));
                instanceElements.Add(new GpuVertexElement("IDissolve", GpuVertexElementFormat.Float2));
                instanceElements.Add(new GpuVertexElement("IDissolveComplement", GpuVertexElementFormat.Float1));
            }
            var instanceLayout = new GpuVertexLayoutDescription(
                stride: ModelRenderer.InstanceData.SizeInBytes,
                instanceStepRate: 1,
                elements: instanceElements.ToArray());

            return f.CreateGraphicsPipeline(new GpuPipelineDescription
            {
                BlendFactor = Vector4.Zero,
                BlendAttachments = new[] { GpuBlendAttachment.OverrideBlend },
                DepthStencil = GpuDepthStencilState.DepthOnlyLessEqual,
                // Back faces give solid meshes second-depth bias. Cutout cards are two-sided.
                // The vertex clamps the near plane, so hardware clipping can still reject casters beyond the far plane.
                Rasterizer = new GpuRasterizerState(cutout ? GpuFaceCull.None : GpuFaceCull.Front, GpuPolygonFill.Solid,
                    GpuFrontFace.Clockwise, depthClipEnabled: true, scissorTestEnabled: true),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = cutout ? new[] { _interiorFrameLayout, _cutoutMaterialLayout, _interiorCutLayout }
                    : dissolve ? new[] { _interiorFrameLayout, _interiorCutLayout } : new[] { _layout },
                ShaderSet = cutout ? (invertedDissolve ? _cutoutInvertedShaders : _cutoutShaders)
                    : dissolve ? (invertedDissolve ? _dissolveInvertedShaders : _dissolveShaders) : _shaders,
                VertexLayouts = new List<GpuVertexLayoutDescription> { vertexLayout, instanceLayout },
                Outputs = outputs,
            });
        }

        /// <summary>Begin the cascaded depth pass: bind + clear the whole atlas, upload each cascade's DEPTH matrix
        /// (world-&gt;light-clip already GPU-clip-corrected AND column-transformed), this frame's
        /// <paramref name="renderOrigin"/> and that cascade's dissolve <paramref name="noiseScales"/> entry into its
        /// dynamic slot, and bind the rigid depth pipeline. Clear the R32F atlas to 1.0 (far plane) so an unwritten
        /// texel reads "nothing in front" = unshadowed. Follow with <see cref="BeginCascadeRigid"/> (or
        /// <see cref="BeginCascadeRigidDissolve"/> / <see cref="BeginCascadeRigidDissolveInverted"/>) per cascade to
        /// draw casters, then <see cref="EndDepthPass"/>. The origin rides at slot offset 64 and the noise scale at
        /// 80, both read only by the dissolve variants' vertex (the plain depth vertex declares just the matrix).
        /// A short <paramref name="noiseScales"/> falls back to the base scale for the cascades it does not cover.
        /// Set <paramref name="discardWorkingDepth"/> false when anything in the pass may end the native pass.</summary>
        public void BeginDepthPass(IGpuCommandList cl, ReadOnlySpan<Matrix4x4> depthMats, int cascadeCount,
            Vector3 renderOrigin, ReadOnlySpan<float> noiseScales, bool discardWorkingDepth = true)
        {
            int count = Math.Min(cascadeCount, CascadeCount);
            var origin = new Vector4(renderOrigin, 0f);
            Span<byte> image = _lightImage;
            for (int i = 0; i < count; i++)
            {
                Matrix4x4 m = depthMats[i];
                float scale = i < noiseScales.Length ? noiseScales[i] : ShadowDissolveNoise.BaseScale;
                var dissolveParams = new Vector4(scale, 0f, 0f, 0f);
                Span<byte> slotBytes = image.Slice((int)((uint)i * CascadeSlotBytes), (int)CascadeSlotBytes);
                MemoryMarshal.Write(slotBytes, in m);
                MemoryMarshal.Write(slotBytes.Slice(64), in origin);
                MemoryMarshal.Write(slotBytes.Slice(80), in dissolveParams);
                PackInteriorCut(slotBytes);
            }
            // ONE upload of the whole cascade buffer instead of three writes per cascade (twelve at four cascades).
            // _lightImage is the CPU mirror of _lightUbo and nothing else writes that buffer, so carrying it across
            // frames keeps every byte identical to what the per-slot writes left behind - including the slots past
            // `count` and the unread tail of each slot, which the depth shaders never declare (the dissolve block
            // stops at 128 of the 256 slot bytes). Covering offset 0 to SizeInBytes also matters on D3D11: only a
            // whole-buffer write escapes the partial-uniform-write staging route the incumbent had, which Mapped the
            // immediate context and stalled on the GPU (see the _frameImage note in ModelRenderer.FrameUbo.cs).
            cl.UpdateBuffer(_lightUbo, 0, (ReadOnlySpan<byte>)_lightImage);
            // No caster upload may follow this bind, because a transfer can end the native pass and drop discarded
            // depth. Timestamp markers and the barrier of a coverage draw end it too, so those passes keep it.
            cl.SetFramebufferWithStoreActions(_graph.Framebuffer,
                new GpuAttachmentStoreActions(DiscardDepth: discardWorkingDepth, DiscardStencil: discardWorkingDepth));
            cl.ClearColorTarget(0, new Color(1f, 1f, 1f, 1f));  // 1.0 = far plane = no caster (whole atlas)
            cl.ClearDepthStencil(1f);
            cl.SetPipeline(_graph.Pipeline);
        }

        /// <summary>Bind cascade <paramref name="cascade"/> for the RIGID (and CPU-skinned) caster draws: scissor the
        /// output to that cascade's atlas column and rebase the light UBO window to that cascade's slot. Call before
        /// each cascade's caster runs. <see cref="BeginDepthPass"/> must be bound.</summary>
        public void BeginCascadeRigid(IGpuCommandList cl, int cascade)
        {
            cl.SetPipeline(_graph.Pipeline);
            SetCascadeScissor(cl, cascade);
            cl.SetGraphicsResourceSet(0, _set, (uint)cascade * CascadeSlotBytes);
        }

        /// <summary>As <see cref="BeginCascadeRigid"/>, but binds the DISSOLVE-AWARE depth pipeline (issue #287) for
        /// the caster spans that carry a per-instance dissolve: same cascade scissor, same light slot, a full-slot
        /// UBO window (the vertex also reads the render origin), and a fragment that noise-discards by the dissolve.
        /// Switch back with <see cref="BeginCascadeRigid"/> for the plain spans.</summary>
        public void BeginCascadeRigidDissolve(IGpuCommandList cl, int cascade)
        {
            cl.SetPipeline(_graph.DissolvePipeline);
            SetCascadeScissor(cl, cascade);
            cl.SetGraphicsResourceSet(0, _dissolveSet, (uint)cascade * CascadeSlotBytes);
            cl.SetGraphicsResourceSet(1, _interiorCutBinding.Set!);
        }

        /// <summary>As <see cref="BeginCascadeRigidDissolve"/>, but binds the INVERTED dissolve fragment (issue
        /// #391): same cascade scissor, same light slot, same UBO window, and a discard test that keeps exactly
        /// what the plain dissolve fragment throws away. For the merged half of an HLOD crossfade, whose dither
        /// must complement the fading props' rather than nest inside it.</summary>
        public void BeginCascadeRigidDissolveInverted(IGpuCommandList cl, int cascade)
        {
            cl.SetPipeline(_graph.DissolveInvertedPipeline);
            SetCascadeScissor(cl, cascade);
            cl.SetGraphicsResourceSet(0, _dissolveSet, (uint)cascade * CascadeSlotBytes);
            cl.SetGraphicsResourceSet(1, _interiorCutBinding.Set!);
        }

        /// <summary>As <see cref="BeginCascadeRigidDissolve"/>, but binds an ALPHA-CUTOUT depth pipeline (issue #15)
        /// for the spans of a MASK mesh: <paramref name="inverted"/> picks the fragment carrying the issue #391
        /// inverted dither. Same cascade scissor and light slot. Each span then binds its mesh's albedo with
        /// <see cref="BindCutoutMaterial"/> before drawing.</summary>
        public void BeginCascadeRigidCutout(IGpuCommandList cl, int cascade, bool inverted)
        {
            cl.SetPipeline(inverted ? _graph.CutoutInvertedPipeline : _graph.CutoutPipeline);
            SetCascadeScissor(cl, cascade);
            cl.SetGraphicsResourceSet(0, _dissolveSet, (uint)cascade * CascadeSlotBytes);
            cl.SetGraphicsResourceSet(2, _interiorCutBinding.Set!);
        }

        /// <summary>Bind one MASK caster's albedo set (from <see cref="CreateCutoutMaterialSet"/>) at set 1 for the
        /// cutout pipeline bound by <see cref="BeginCascadeRigidCutout"/>.</summary>
        public void BindCutoutMaterial(IGpuCommandList cl, IGpuResourceSet cutoutMaterial)
            => cl.SetGraphicsResourceSet(1, cutoutMaterial);

        /// <summary>Build a MASK caster's cutout set: its <paramref name="albedo"/> and the device's linear sampler,
        /// the pair the colour pass alpha-tests. It names no shadow resource, so a shadow layout replacement never
        /// has to rebuild it. Owned by the caller (Scene3D keeps one per MASK mesh and frees it with the mesh).</summary>
        public IGpuResourceSet CreateCutoutMaterialSet(IGpuTexture albedo)
            => _gd.Factory.CreateResourceSet(new GpuResourceSetDescription(_cutoutMaterialLayout, albedo, _gd.LinearSampler));

        internal void SetCascadeScissor(IGpuCommandList cl, int cascade)
        {
            uint res = (uint)Resolution;
            cl.SetScissorRect(0, (uint)cascade * res, 0, res, res);
        }

        /// <summary>Reset the scissor to the full framebuffer after the cascaded pass (the next pass expects a full
        /// scissor). Call once after all cascades are drawn.</summary>
        public void EndDepthPass(IGpuCommandList cl) => cl.SetFullScissorRects();

        /// <summary>Draw one caster run into the CURRENTLY-BOUND cascade: <paramref name="instanceCount"/> instances
        /// from <paramref name="instanceStart"/> of the shared model instance buffer. The mesh's own vertex + index
        /// buffers supply geometry.</summary>
        public void DrawCasterRun(IGpuCommandList cl, IGpuBuffer vb, IGpuBuffer ib, int indexCount,
            GpuIndexFormat indexFormat, IGpuBuffer instanceBuffer, uint instanceStart, uint instanceCount)
        {
            cl.SetVertexBuffer(0, vb);
            cl.SetVertexBuffer(1, instanceBuffer);
            cl.SetIndexBuffer(ib, indexFormat);
            cl.DrawIndexed((uint)indexCount, instanceCount, 0, 0, instanceStart);
        }

        /// <summary>Draw one CPU-skinned caster into the CURRENTLY-BOUND cascade: its deformed vertices live at
        /// <paramref name="baseVertex"/>.. in the shared skinned vertex buffer, and its instance data is element
        /// <paramref name="drawIndex"/> of the skinned instance buffer (both supplied by the model pass).</summary>
        public void DrawSkinnedCaster(IGpuCommandList cl, IGpuBuffer skinnedVb, IGpuBuffer skinnedInstanceBuffer,
            IGpuBuffer ib, int indexCount, GpuIndexFormat indexFormat, int baseVertex, uint drawIndex)
        {
            cl.SetVertexBuffer(0, skinnedVb);
            cl.SetVertexBuffer(1, skinnedInstanceBuffer);
            cl.SetIndexBuffer(ib, indexFormat);
            cl.DrawIndexed((uint)indexCount, 1, 0, baseVertex, drawIndex);
        }

        // ---- GPU-skinning shadow casters (the default). Each caster still gets ONE slot per cascade, because its
        //      LightMvp folds that cascade's own column-transformed matrix, but the slot is that matrix ALONE since
        //      #407. The bones live once per caster in the shared SkinnedBonePalette, bound at set 1. ----

        /// <summary>Ensure the skinned-depth light-matrix UBO holds at least <paramref name="slotCount"/> slots (each
        /// <see cref="SkinnedDepthSlotBytes"/>), growing geometrically + retiring the old buffer + its window set.
        /// With cascades a caster needs one slot per cascade, so pass <c>casterCount * cascadeCount</c>. The palette
        /// is sized separately, once per caster, by <c>ModelRenderer.EnsureSkinnedBonePaletteCapacity</c>.</summary>
        public void EnsureSkinnedShadowCapacity(uint slotCount)
        {
            if (_skinnedUbo != null && _skinnedSlots >= slotCount) return;
            if (_skinnedUbo != null) _retired.Retire(_skinnedUbo);
            if (_skinnedSet != null) _retired.Retire(_skinnedSet);
            _skinnedSlots = Math.Max(slotCount, _skinnedSlots == 0 ? 8u : _skinnedSlots * 2);
            var image = new byte[checked((int)(_skinnedSlots * SkinnedDepthSlotBytes))];
            _skinnedImage.AsSpan().CopyTo(image);
            _skinnedImage = image;
            _skinnedUbo = _gd.Factory.CreateBuffer(
                new GpuBufferDescription(_skinnedSlots * SkinnedDepthSlotBytes, GpuBufferUsage.UniformBuffer));
            _skinnedSet = _gd.Factory.CreateResourceSet(new GpuResourceSetDescription(
                _skinnedLayout, new GpuBufferRange(_skinnedUbo, 0, SkinnedDepthSlotBytes)));
        }

        /// <summary>Pack the folded light matrix into the caster's cascade slot.</summary>
        public void PackSkinnedShadowSlot(uint slot, in Matrix4x4 model, in Matrix4x4 cascadeDepthMat)
        {
            Matrix4x4 lightMvp = model * cascadeDepthMat;   // System.Numerics order: p * model * cascadeDepthMat
            MemoryMarshal.Write(
                _skinnedImage.AsSpan(checked((int)(slot * SkinnedDepthSlotBytes)), checked((int)SkinnedDepthSlotBytes)),
                in lightMvp);
        }

        /// <summary>Pack the cascade matrix, model transform and world-anchored dissolve data for one skinned draw.</summary>
        public void PackSkinnedShadowSlot(uint slot, in Matrix4x4 model, in Matrix4x4 cascadeDepthMat,
            Vector3 renderOrigin, float noiseScale, float dissolveThreshold, float dissolveComplement = 0f)
        {
            PackSkinnedShadowSlot(slot, model, cascadeDepthMat);
            Span<byte> slotBytes = _skinnedImage.AsSpan(
                checked((int)(slot * SkinnedDepthSlotBytes)), checked((int)SkinnedDepthSlotBytes));
            var origin = new Vector4(renderOrigin, 0f);
            var dissolveParams = new Vector4(noiseScale, dissolveThreshold, dissolveComplement, 0f);
            MemoryMarshal.Write(slotBytes.Slice(SkinnedDissolveModelOffset), in model);
            MemoryMarshal.Write(slotBytes.Slice(SkinnedDissolveOriginOffset), in origin);
            MemoryMarshal.Write(slotBytes.Slice(SkinnedDissolveParamsOffset), in dissolveParams);
        }

        /// <summary>Read back one packed skinned depth slot's bytes. Internal so the headless tests can pin the
        /// dissolve slot layout against the shader block without a device.</summary>
        internal ReadOnlySpan<byte> SkinnedShadowSlotBytes(uint slot) => _skinnedImage.AsSpan(
            checked((int)(slot * SkinnedDepthSlotBytes)), checked((int)SkinnedDepthSlotBytes));

        /// <summary>Upload every packed GPU-skinned shadow slot in one whole-buffer write. Slots not selected by a
        /// depth draw this pass may retain old bytes because no dynamic offset binds them.</summary>
        public void UploadSkinnedShadowSlots(IGpuCommandList cl)
            => cl.UpdateBuffer(_skinnedUbo!, 0, (ReadOnlySpan<byte>)_skinnedImage);

        /// <summary>Bind cascade <paramref name="cascade"/> for the GPU-SKINNED caster draws: scissor to that cascade's
        /// atlas column and switch to the skinned depth pipeline, or to its dissolve-aware sibling when
        /// <paramref name="dissolve"/> is set (issue #387), inverted when <paramref name="invertedDissolve"/>
        /// is set. Call after the rigid caster runs, before the skinned
        /// casters (<see cref="BeginDepthPass"/> must be bound). Both window sets are bound per draw.</summary>
        public void BindCascadeSkinned(IGpuCommandList cl, int cascade, bool dissolve = false,
            bool invertedDissolve = false)
        {
            cl.SetPipeline(dissolve
                ? invertedDissolve ? _graph.SkinnedDissolveInvertedPipeline : _graph.SkinnedDissolvePipeline
                : _graph.SkinnedPipeline);
            SetCascadeScissor(cl, cascade);
            cl.SetGraphicsResourceSet(0, _skinnedSet!, 0);   // rebound per draw with the slot's dynamic offset below
            cl.SetGraphicsResourceSet(1, _bonePalette.Set, 0);   // likewise, with the caster's palette offset
        }

        /// <summary>Draw one GPU-skinned caster into the CURRENTLY-BOUND cascade: its rest-pose <paramref name="restVb"/>
        /// at slot 0, this (caster, cascade) pair's light-matrix window at set 0 selected by <paramref name="slot"/>'s
        /// dynamic offset, and the shared palette at set 1 selected by <paramref name="paletteSlot"/>, which is the
        /// CASTER index and therefore the same slot every cascade of this caster reads. One instance.</summary>
        public void DrawGpuSkinnedCaster(IGpuCommandList cl, IGpuBuffer restVb, IGpuBuffer ib, int indexCount,
            GpuIndexFormat indexFormat, uint slot, uint paletteSlot)
        {
            cl.SetGraphicsResourceSet(0, _skinnedSet!, slot * SkinnedDepthSlotBytes);
            cl.SetGraphicsResourceSet(1, _bonePalette.Set, SkinnedBonePalette.OffsetFor(paletteSlot));
            cl.SetVertexBuffer(0, restVb);
            cl.SetIndexBuffer(ib, indexFormat);
            cl.DrawIndexed((uint)indexCount, 1, 0, 0, 0);
        }

        public void Dispose() => ResourceRelease.DisposeAll(
            _graph, _skinnedSet, _skinnedUbo, _sampler, _skinnedLayout, _skinnedDissolveInvertedShaders,
            _skinnedDissolveShaders, _skinnedShaders, _cutoutMaterialLayout, _cutoutInvertedShaders,
            _cutoutShaders, _dissolveSet, _interiorCutBinding, _interiorCutLayout, _interiorFrameLayout,
            _dissolveInvertedShaders, _dissolveShaders, _set, _lightUbo, _layout, _shaders);

        internal sealed class ShadowLayoutReplacement : IDisposable
        {
            internal ShadowLayoutReplacement(int resolution, int cascadeCount, IGpuTexture shadowTexture,
                IGpuTexture depthStencil, IGpuFramebuffer framebuffer, IGpuPipeline pipeline,
                IGpuPipeline dissolvePipeline, IGpuPipeline dissolveInvertedPipeline, IGpuPipeline cutoutPipeline,
                IGpuPipeline cutoutInvertedPipeline, IGpuPipeline skinnedPipeline, IGpuPipeline skinnedDissolvePipeline,
                IGpuPipeline skinnedDissolveInvertedPipeline)
            {
                Resolution = resolution;
                CascadeCount = cascadeCount;
                ShadowTexture = shadowTexture;
                DepthStencil = depthStencil;
                Framebuffer = framebuffer;
                Pipeline = pipeline;
                DissolvePipeline = dissolvePipeline;
                DissolveInvertedPipeline = dissolveInvertedPipeline;
                CutoutPipeline = cutoutPipeline;
                CutoutInvertedPipeline = cutoutInvertedPipeline;
                SkinnedPipeline = skinnedPipeline;
                SkinnedDissolvePipeline = skinnedDissolvePipeline;
                SkinnedDissolveInvertedPipeline = skinnedDissolveInvertedPipeline;
            }

            internal int Resolution { get; }
            internal int CascadeCount { get; }
            internal IGpuTexture ShadowTexture { get; }
            internal IGpuTexture DepthStencil { get; }
            internal IGpuFramebuffer Framebuffer { get; }
            internal IGpuPipeline Pipeline { get; }
            internal IGpuPipeline DissolvePipeline { get; }
            internal IGpuPipeline DissolveInvertedPipeline { get; }
            internal IGpuPipeline CutoutPipeline { get; }
            internal IGpuPipeline CutoutInvertedPipeline { get; }
            internal IGpuPipeline SkinnedPipeline { get; }
            internal IGpuPipeline SkinnedDissolvePipeline { get; }
            internal IGpuPipeline SkinnedDissolveInvertedPipeline { get; }

            public void Dispose() => ResourceRelease.DisposeAll(
                SkinnedDissolveInvertedPipeline, SkinnedDissolvePipeline, SkinnedPipeline, CutoutInvertedPipeline,
                CutoutPipeline, DissolveInvertedPipeline, DissolvePipeline, Pipeline, Framebuffer, ShadowTexture, DepthStencil);
        }
    }
}
