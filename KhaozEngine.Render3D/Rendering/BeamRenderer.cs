using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering
{
    /// <summary>
    /// Draws additive glowing BEAMS (lasers/thrusters/tethers) INTO the model MRT framebuffer alongside the lit
    /// meshes, so they interleave in depth: the depth test (less-or-equal, no write) reads the meshes' depth, so a
    /// nearer mesh occludes the beam and a beam in front draws over a farther mesh. Attachment 0 is additive;
    /// attachments 1 &amp; 2 (normal, depth) preserve their destination so the edge post-pass ignores the beam. A
    /// camera-facing strip per beam (built by <see cref="BeamGeometry"/>); all beams in ONE draw - the per-beam
    /// style is baked into the vertex, so there is no per-draw uniform rebinding (the Metal/Veldrid mid-list
    /// uniform hazard the skinned-bone path documents).
    /// </summary>
    internal sealed class BeamRenderer : IDisposable
    {
        /// <summary>One beam vertex: world position, (across,along) UV, split core/glow colours, and two packed
        /// param vectors (shape: coreFrac/glowSoftness/taper; anim: pulseSpeed/pulseAmount/scrollSpeed). 84 bytes.</summary>
        internal struct BeamVertex
        {
            public Vector3 Position;
            public Vector2 Uv;
            public Vector4 CoreColor;
            public Vector4 GlowColor;
            public Vector4 Shape;
            public Vector4 Anim;
            public BeamVertex(Vector3 position, Vector2 uv, Vector4 coreColor, Vector4 glowColor, Vector4 shape, Vector4 anim)
            { Position = position; Uv = uv; CoreColor = coreColor; GlowColor = glowColor; Shape = shape; Anim = anim; }
            public const uint SizeInBytes = 84;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FrameUniforms { public Matrix4x4 ViewProj; public Vector4 Time; }

        readonly AtmosphereBindings _atmosphere;
        readonly bool _ownsAtmosphere;
        readonly IGpuDevice _gd;
        readonly IGpuBuffer _ubo;              // mat4 ViewProj + vec4 Time (80 bytes)
        readonly IGpuResourceLayout _layout;   // UBO (vertex + fragment)
        readonly IGpuResourceSet _set;
        readonly IGpuShaderSet _shaders;
        readonly CompiledModelOutputShaders _shaderVariants;
        IGpuShaderSet? _motionShaders;
        IGpuPipeline _pipeline;                // rebuilt by SetOutputs when the MRT sample count (MSAA) changes
        IGpuBuffer? _vb;
        uint _vbCapacity;                      // capacity in vertices

        public BeamRenderer(IGpuDevice gd, GpuOutputDescription modelOutputs, AtmosphereBindings? atmosphere = null)
        {
            _gd = gd;
            var factory = gd.Factory;
            _shaderVariants = new(factory, Render3DShaderBundle.Source);
            _shaders = factory.CreateShaders(Render3DShaderBundle.Get("effects.beam"));
            IGpuShaderSet shaders;
            try
            {
                shaders = SelectShaders(modelOutputs);
            }
            catch
            {
                _shaders.Dispose();
                throw;
            }

            _ownsAtmosphere = atmosphere is null;
            _atmosphere = atmosphere ?? new AtmosphereBindings(gd);

            _ubo = factory.CreateBuffer(new GpuBufferDescription(80, GpuBufferUsage.UniformBuffer)); // mat4 + vec4
            _layout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(AtmosphereBindings.AppendLayout(
                new GpuResourceLayoutElement("U", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex | GpuShaderStages.Fragment))));
            _set = factory.CreateResourceSet(new GpuResourceSetDescription(_layout, _atmosphere.AppendResources(_ubo)));

            _pipeline = BuildPipeline(factory, modelOutputs, shaders);
        }

        /// <summary>Rebuild the pipeline for a new model-MRT output description.</summary>
        public void SetOutputs(GpuOutputDescription modelOutputs, GpuRetireQueue? retired = null)
        {
            IGpuShaderSet shaders = SelectShaders(modelOutputs);
            if (!ShadowVisibilityTargets.HasVisibility(modelOutputs)) _shaderVariants.Release(retired);
            ResourceRetirement.Free(_pipeline, retired);
            _pipeline = BuildPipeline(_gd.Factory, modelOutputs, shaders);
            if (MotionMath.IsTemporal(modelOutputs)) return;
            // The old pipeline and its temporal program share the completion boundary.
            ResourceRetirement.Free(_motionShaders, retired);
            _motionShaders = null;
        }

        /// <summary>Whether the temporal program is held. For tests.</summary>
        internal bool HoldsMotionShadersForTests => _motionShaders is not null;

        IGpuShaderSet SelectShaders(in GpuOutputDescription outputs) =>
            _shaderVariants.Select(outputs, "effects.beam", "effects.beam-motion", () => _shaders,
                () => _motionShaders ??= _gd.Factory.CreateShaders(Render3DShaderBundle.Get("effects.beam-motion")));

        IGpuPipeline BuildPipeline(IGpuResourceFactory factory, GpuOutputDescription modelOutputs, IGpuShaderSet shaders)
        {
            var vertexLayout = new GpuVertexLayoutDescription(
                new GpuVertexElement("Position", GpuVertexElementFormat.Float3),
                new GpuVertexElement("Uv", GpuVertexElementFormat.Float2),
                new GpuVertexElement("CoreColor", GpuVertexElementFormat.Float4),
                new GpuVertexElement("GlowColor", GpuVertexElementFormat.Float4),
                new GpuVertexElement("Shape", GpuVertexElementFormat.Float4),
                new GpuVertexElement("Anim", GpuVertexElementFormat.Float4));

            // Attachment 0 is additive (glow accumulation). Normal, depth and, while temporal rendering is active,
            // motion keep their destination, so the edge pass reads the meshes' normal and depth, not the beam's (no
            // outline traced around the strip), and the resolve reads the meshes' motion.
            var blends = ModelTargetBlends.Transparent(GpuBlendAttachment.Additive, modelOutputs);

            return factory.CreateGraphicsPipeline(new GpuPipelineDescription
            {
                BlendFactor = Vector4.Zero,
                BlendAttachments = blends,
                // Read the meshes' depth (interleave/occlude) but don't write it: additive glow must not occlude.
                DepthStencil = GpuDepthStencilState.DepthTestLessEqualNoWrite,
                Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, depthClipEnabled: true, scissorTestEnabled: false),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _layout },
                ShaderSet = shaders,
                VertexLayouts = new List<GpuVertexLayoutDescription> { vertexLayout },
                Outputs = modelOutputs,
            });
        }

        /// <summary>Upload this frame's view-projection (clip-Y corrected) + time once before the draw.</summary>
        public void SetFrameUniforms(IGpuCommandList cl, Matrix4x4 viewProj, float timeSeconds)
        {
            var u = new FrameUniforms
            {
                ViewProj = GpuClip.Correct(viewProj, _gd.Capabilities),
                Time = new Vector4(timeSeconds, 0f, _atmosphere.Enabled ? 1f : 0f, 1f),
            };
            cl.UpdateBuffer(_ubo, 0, in u);
        }

        /// <summary>Draw <paramref name="verts"/> (all beams' strips) into <paramref name="target"/> (the model FB,
        /// no clear). <see cref="SetFrameUniforms"/> must have run this frame. No-op when empty.</summary>
        public void Draw(IGpuCommandList cl, ReadOnlySpan<BeamVertex> verts, IGpuFramebuffer target)
        {
            if (verts.Length == 0) return;

            EnsureCapacity((uint)verts.Length);
            cl.UpdateBuffer(_vb!, 0, verts);

            cl.SetFramebuffer(target);
            cl.SetPipeline(_pipeline);
            cl.SetGraphicsResourceSet(0, _set);
            cl.SetVertexBuffer(0, _vb!);
            cl.Draw((uint)verts.Length, 1, 0, 0);
        }

        void EnsureCapacity(uint vertexCount)
        {
            if (_vb != null && _vbCapacity >= vertexCount) return;
            _vb?.Dispose();
            _vbCapacity = Math.Max(vertexCount, _vbCapacity == 0 ? 64u : _vbCapacity * 2);
            _vb = _gd.Factory.CreateBuffer(new GpuBufferDescription(_vbCapacity * BeamVertex.SizeInBytes, GpuBufferUsage.VertexBuffer));
        }

        public void Dispose()
        {
            _pipeline.Dispose();
            _shaders.Dispose(); _shaderVariants.Dispose();
            _motionShaders?.Dispose();
            _set.Dispose();
            _layout.Dispose();
            _ubo.Dispose();
            _vb?.Dispose();
            if (_ownsAtmosphere) _atmosphere.Dispose();
        }
    }
}
