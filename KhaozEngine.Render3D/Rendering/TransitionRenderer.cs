using KhaozEngine.Render3D.Diagnostics;
using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering
{
    /// <summary>Blends a solid fill or the frozen previous frame over the final post image.</summary>
    internal sealed class TransitionRenderer : IDisposable
    {
        internal RenderPassProfiling? Profiling { get; set; }

        struct SolidUbo { public Vector4 ColorAlpha; }   // rgb = fill colour, a = opacity
        struct CrossfadeUbo { public Vector4 Params; }   // .x = frozen-frame opacity (Cover)

        readonly IGpuDevice _gd;
        readonly IGpuShaderSet _solidShaders, _crossShaders;
        readonly IGpuResourceLayout _solidLayout, _crossLayout;
        readonly IGpuPipeline _solidPipe, _crossPipe;
        readonly IGpuBuffer _solidBuf, _crossBuf;
        internal IGpuBuffer SolidBuffer => _solidBuf;
        internal IGpuBuffer CrossfadeBuffer => _crossBuf;

        // The captured pre-teleport frame (a copy of the resolved ColorTex's base level), sized to the render target
        // and rebuilt on resize. Its colour format follows ColorTex (float16 in HDR mode, UNorm in legacy) so the
        // BeginFrame copy stays format-matched. Single-mip on purpose: the frozen frame is only ever sampled 1:1, so
        // it carries no chain even when ColorTex does, and BeginFrame copies mip 0 rather than the whole resource.
        // Only allocated/used by the crossfade style.
        IGpuTexture? _frozen;
        IGpuResourceSet _solidSet = null!;
        IGpuResourceSet? _crossSet;
        int _w, _h;
        GpuPixelFormat _frozenFmt;

        (bool Active, bool Valid) _previous, _pending;

        public TransitionRenderer(IGpuDevice gd, GpuOutputDescription targetOutput, PreparedPostShaders? prepared = null)
        {
            _gd = gd;
            var f = gd.Factory;

            _solidBuf = f.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.UniformBuffer));   // 1 vec4
            _crossBuf = f.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.UniformBuffer));   // 1 vec4

            _solidShaders = prepared is null ? f.CreateShaders(Render3DShaderBundle.Get(PostProgramIds.TransitionSolid))
                : prepared.Take(PostProgramIds.TransitionSolid);
            _crossShaders = prepared is null ? f.CreateShaders(Render3DShaderBundle.Get(PostProgramIds.TransitionCrossfade))
                : prepared.Take(PostProgramIds.TransitionCrossfade);

            _solidLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("Fill", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment)));
            _crossLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("Src", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("Params", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment)));

            _solidPipe = Pipeline(f, _solidShaders, _solidLayout, targetOutput);
            _crossPipe = Pipeline(f, _crossShaders, _crossLayout, targetOutput);

            _solidSet = f.CreateResourceSet(new GpuResourceSetDescription(_solidLayout, _solidBuf));
        }

        static IGpuPipeline Pipeline(IGpuResourceFactory f, IGpuShaderSet shaders, IGpuResourceLayout layout,
            GpuOutputDescription outputs) =>
            f.CreateGraphicsPipeline(new GpuPipelineDescription
            {
                BlendFactor = Vector4.Zero,
                BlendAttachments = new[] { GpuBlendAttachment.AlphaBlend },   // over the final image
                DepthStencil = GpuDepthStencilState.Disabled,
                Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise,
                    depthClipEnabled: false, scissorTestEnabled: false),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { layout },
                ShaderSet = shaders,
                VertexLayouts = new List<GpuVertexLayoutDescription>(),
                Outputs = outputs,
            });

        static GpuPixelFormat ColorFormat(bool hdr) =>
            hdr ? GpuPixelFormat.R16G16B16A16Float : GpuPixelFormat.R8G8B8A8UNorm;

        bool Fits(int width, int height, bool hdr) =>
            _frozen != null && _w == width && _h == height && _frozenFmt == ColorFormat(hdr);

        bool Fits(RenderResources res) => Fits(res.Width, res.Height, res.HdrColor);

        /// <summary>End a captured snapshot before the scene targets are replaced at another size or color format.</summary>
        public void NoteSceneTargets(int width, int height, bool hdr)
        {
            if (!Fits(width, height, hdr)) _previous.Valid = false;
        }

        /// <summary>Keep an existing snapshot while its dimensions and color format still match the scene.</summary>
        public void BindTargets(RenderResources res, GpuRetireQueue? retired = null)
        {
            if (Fits(res)) return;
            _previous.Valid = false;
            var colorFmt = ColorFormat(res.HdrColor);
            var frozen = _gd.Factory.CreateTexture(new GpuTextureDescription((uint)res.Width, (uint)res.Height,
                colorFmt, GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget, 1, 1, 1));
            IGpuResourceSet crossSet;
            try
            {
                crossSet = _gd.Factory.CreateResourceSet(
                    new GpuResourceSetDescription(_crossLayout, frozen, _gd.LinearSampler, _crossBuf));
            }
            catch
            {
                frozen.Dispose();
                throw;
            }
            ResourceRetirement.Free(_crossSet, retired);
            ResourceRetirement.Free(_frozen, retired);
            _frozen = frozen;
            _crossSet = crossSet;
            _w = res.Width;
            _h = res.Height;
            _frozenFmt = colorFmt;
        }

        /// <summary>Capture the previous resolved color on the first active crossfade frame, before scene clear.</summary>
        public void BeginFrame(IGpuCommandList cl, RenderResources res, IScreenTransition? t)
        {
            bool frozenActive = t is { IsActive: true, Style: ScreenTransitionStyle.FrozenCrossfade };
            bool starting = frozenActive && !_previous.Active;
            bool fits = Fits(res);
            bool capture = starting && res.HasResolvedColor && fits;
            using (Profiling?.Pass(cl, "copy.transition-snapshot", executed: capture) ?? default)
            {
                // The scene can have a mip chain while the snapshot has only its base level.
                if (capture) cl.CopyTextureSubresource(res.ColorTex, 0, 0, _frozen!, _frozen!.Width, _frozen.Height);
            }
            _pending = (frozenActive, capture || (frozenActive && fits && _previous.Valid));
        }

        public void NoteFrameRecorded(RenderResources res)
        {
            res.HasResolvedColor = true;
            _previous = _pending;
        }

        /// <summary>Drops any captured frozen-frame state so a later transition starts clean. Called by
        /// <c>Scene3D.ClearScreenTransition</c> when a consumer tears the overlay down mid-transition.</summary>
        public void Reset()
        {
            _previous = _pending = default;
        }

        /// <summary>Draw the active screen transition over <paramref name="target"/> (the final post image). No-op when
        /// <paramref name="t"/> is null, not active, or fully revealed. The frozen frame for a crossfade is captured in
        /// <see cref="BeginFrame"/> (the previous frame), not here. Uploads its uniform BEFORE binding
        /// <paramref name="target"/>, mirroring the overlay renderers' between-pass upload.</summary>
        public void Render(IGpuCommandList cl, RenderResources res, IGpuFramebuffer target, IScreenTransition? t)
        {
            using var profile = Profiling?.Pass(cl, "display.transition", executed: t is { IsActive: true, Cover: > 0f }) ?? default;
            if (t is null || !t.IsActive) return;
            float cover = t.Cover;
            // Cover == 0 is FULLY REVEALED (the live view): nothing to draw, byte-identical to no pass. This is NOT the
            // "cover ramp at zero" case - an instant-cover (coverSeconds 0) transition reports Cover == 1 on its cut
            // frame (see Transition.Cover), so the opaque first frame is drawn, never skipped here.
            if (cover <= 0f) return;

            // A frozen crossfade with a VALID captured frame blends frozen (origin) -> live by the cover weight. Without
            // one (the crossfade began the first frame after a resize, ColorTex blank), degrade to a plain solid-black
            // fade rather than sampling a blank frozen image - still masks the cut, just without the origin crossfade.
            if (t.Style == ScreenTransitionStyle.FrozenCrossfade && _pending.Valid)
            {
                var ubo = new CrossfadeUbo { Params = new Vector4(cover, 0f, 0f, 0f) };
                cl.UpdateBuffer(_crossBuf, 0, in ubo);
                cl.SetFramebuffer(target);
                cl.SetPipeline(_crossPipe);
                cl.SetGraphicsResourceSet(0, _crossSet!);
                cl.Draw(3);
            }
            else
            {
                // Solid fill: HardBlink (its Color), or the invalid-frozen crossfade fallback (opaque black).
                Color c = t.Style == ScreenTransitionStyle.FrozenCrossfade ? Color.Black : t.Color;
                var ubo = new SolidUbo { ColorAlpha = new Vector4(c.R, c.G, c.B, cover * c.A) };
                cl.UpdateBuffer(_solidBuf, 0, in ubo);
                cl.SetFramebuffer(target);
                cl.SetPipeline(_solidPipe);
                cl.SetGraphicsResourceSet(0, _solidSet);
                cl.Draw(3);
            }
        }

        public void Dispose()
        {
            _solidPipe.Dispose(); _crossPipe.Dispose();
            _solidSet.Dispose(); _crossSet?.Dispose();
            _solidLayout.Dispose(); _crossLayout.Dispose();
            _solidShaders.Dispose(); _crossShaders.Dispose();
            _solidBuf.Dispose(); _crossBuf.Dispose();
            _frozen?.Dispose();
        }
    }
}
