using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering
{
    /// <summary>
    /// Draws motion-trail ribbons (weapon swings, thruster streaks, tracers) INTO the model MRT framebuffer
    /// alongside the lit meshes, so they interleave in depth: the depth test (less-or-equal, no write) reads the
    /// meshes' depth, so a nearer mesh occludes the trail and a trail in front draws over farther geometry.
    /// Attachment 0 blends (additive OR alpha, one pipeline each); attachments 1 &amp; 2 (normal, depth) preserve
    /// their destination so the edge post-pass ignores the trail. Sibling to <see cref="BeamRenderer"/> - a trail is
    /// a beam generalised to N points with per-sample width and alpha; the strip is built by <see cref="TrailGeometry"/>
    /// and the per-vertex colour/soft-edge is baked in, so all verts of a given blend draw in ONE call with no
    /// per-draw uniform rebinding.
    /// </summary>
    internal sealed class TrailRenderer : IDisposable
    {
        /// <summary>One trail vertex: world position, (across,along,softEdge) UV, and premultipliable RGBA (the tint
        /// with its alpha already folded with the per-sample alpha). 40 bytes.</summary>
        internal struct TrailVertex
        {
            public Vector3 Position;
            public Vector3 Uv;       // x=across [0,1], y=along [0,1], z=softEdge [0,1]
            public Vector4 Color;    // rgb tint; a = style.alpha * sample.alpha
            public TrailVertex(Vector3 position, Vector3 uv, Vector4 color)
            { Position = position; Uv = uv; Color = color; }
            public const uint SizeInBytes = 40;
        }

        readonly AtmosphereBindings _atmosphere;
        readonly bool _ownsAtmosphere;
        readonly IGpuDevice _gd;
        readonly IGpuBuffer _ubo;              // ViewProj + alpha FogBlend and frame enable flag (80 bytes)
        readonly IGpuBuffer _additiveUbo;
        readonly IGpuResourceLayout _layout;   // UBO (vertex)
        readonly IGpuResourceSet _set;
        readonly IGpuResourceSet _additiveSet;
        readonly IGpuShaderSet _shaders;
        readonly CompiledModelOutputShaders _shaderVariants;
        IGpuShaderSet? _motionShaders;
        IGpuPipeline _additive;                // rebuilt by SetOutputs when the MRT sample count (MSAA) changes
        IGpuPipeline _alpha;
        IGpuBuffer? _vb;
        uint _vbCapacity;                      // capacity in vertices

        public TrailRenderer(IGpuDevice gd, GpuOutputDescription modelOutputs, AtmosphereBindings? atmosphere = null)
        {
            _gd = gd;
            var factory = gd.Factory;
            _shaderVariants = new(factory, Render3DShaderBundle.Source);
            _shaders = factory.CreateShaders(Render3DShaderBundle.Get("effects.trail"));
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

            _ubo = factory.CreateBuffer(new GpuBufferDescription(80, GpuBufferUsage.UniformBuffer));
            _additiveUbo = factory.CreateBuffer(new GpuBufferDescription(80, GpuBufferUsage.UniformBuffer));
            var uniforms = new AtmosphereBindings.FogBlendUniforms { ViewProj = Matrix4x4.Identity, FogBlend = Vector4.Zero };
            gd.UpdateBuffer(_ubo, 0, in uniforms);
            uniforms.FogBlend = Vector4.UnitX;
            gd.UpdateBuffer(_additiveUbo, 0, in uniforms);
            _layout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(AtmosphereBindings.AppendLayout(
                new GpuResourceLayoutElement("U", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex | GpuShaderStages.Fragment))));
            _set = factory.CreateResourceSet(new GpuResourceSetDescription(_layout, _atmosphere.AppendResources(_ubo)));
            _additiveSet = factory.CreateResourceSet(new GpuResourceSetDescription(_layout, _atmosphere.AppendResources(_additiveUbo)));

            _additive = BuildPipeline(factory, modelOutputs, shaders, GpuBlendAttachment.Additive);
            _alpha = BuildPipeline(factory, modelOutputs, shaders, GpuBlendAttachment.AlphaBlend);
        }

        /// <summary>Rebuild both pipelines for a new model-MRT output description.</summary>
        public void SetOutputs(GpuOutputDescription modelOutputs, GpuRetireQueue? retired = null)
        {
            IGpuShaderSet shaders = SelectShaders(modelOutputs);
            if (!ShadowVisibilityTargets.HasVisibility(modelOutputs)) _shaderVariants.Release(retired);
            ResourceRetirement.Free(_additive, retired);
            ResourceRetirement.Free(_alpha, retired);
            _additive = BuildPipeline(_gd.Factory, modelOutputs, shaders, GpuBlendAttachment.Additive);
            _alpha = BuildPipeline(_gd.Factory, modelOutputs, shaders, GpuBlendAttachment.AlphaBlend);
            if (MotionMath.IsTemporal(modelOutputs)) return;
            // The old pipelines and their temporal program share the completion boundary.
            ResourceRetirement.Free(_motionShaders, retired);
            _motionShaders = null;
        }

        /// <summary>Whether the temporal program is held. For tests.</summary>
        internal bool HoldsMotionShadersForTests => _motionShaders is not null;

        IGpuShaderSet SelectShaders(in GpuOutputDescription outputs) =>
            _shaderVariants.Select(outputs, "effects.trail", "effects.trail-motion", () => _shaders,
                () => _motionShaders ??= _gd.Factory.CreateShaders(Render3DShaderBundle.Get("effects.trail-motion")));

        IGpuPipeline BuildPipeline(IGpuResourceFactory factory, GpuOutputDescription modelOutputs, IGpuShaderSet shaders, GpuBlendAttachment color0)
        {
            var vertexLayout = new GpuVertexLayoutDescription(
                new GpuVertexElement("Position", GpuVertexElementFormat.Float3),
                new GpuVertexElement("Uv", GpuVertexElementFormat.Float3),
                new GpuVertexElement("Color", GpuVertexElementFormat.Float4));

            // Attachment 0 blends (additive or alpha). Normal, depth and, while temporal rendering is active, motion
            // keep their destination, so the edge pass reads the meshes' normal and depth, not the trail's (no outline
            // traced around the strip), and the resolve reads the meshes' motion.
            var blends = ModelTargetBlends.Transparent(color0, modelOutputs);

            return factory.CreateGraphicsPipeline(new GpuPipelineDescription
            {
                BlendFactor = Vector4.Zero,
                BlendAttachments = blends,
                // Read the meshes' depth (interleave/occlude) but don't write it: a translucent trail must not occlude.
                DepthStencil = GpuDepthStencilState.DepthTestLessEqualNoWrite,
                Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, depthClipEnabled: true, scissorTestEnabled: false),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _layout },
                ShaderSet = shaders,
                VertexLayouts = new List<GpuVertexLayoutDescription> { vertexLayout },
                Outputs = modelOutputs,
            });
        }

        /// <summary>Upload this frame's view-projection (clip-Y corrected) once before the draws.</summary>
        public void SetFrameUniforms(IGpuCommandList cl, Matrix4x4 viewProj)
        {
            var frame = _atmosphere.PackFogBlendFrame(GpuClip.Correct(viewProj, _gd.Capabilities));
            cl.UpdateBuffer(_ubo, 0, in frame);
            if (_atmosphere.Enabled)
            {
                frame.FogBlend.X = 1f;
                cl.UpdateBuffer(_additiveUbo, 0, in frame);
            }
        }

        /// <summary>Draw <paramref name="verts"/> (all trails of one blend) into <paramref name="target"/> (the model
        /// FB, no clear) using the <paramref name="blend"/> pipeline. <see cref="SetFrameUniforms"/> must have run this
        /// frame. No-op when empty.</summary>
        public void Draw(IGpuCommandList cl, ReadOnlySpan<TrailVertex> verts, IGpuFramebuffer target, TrailBlend blend)
        {
            if (verts.Length == 0) return;

            EnsureCapacity((uint)verts.Length);
            cl.UpdateBuffer(_vb!, 0, verts);

            cl.SetFramebuffer(target);
            cl.SetPipeline(blend == TrailBlend.Alpha ? _alpha : _additive);
            cl.SetGraphicsResourceSet(0, blend == TrailBlend.Alpha || !_atmosphere.Enabled ? _set : _additiveSet);
            cl.SetVertexBuffer(0, _vb!);
            cl.Draw((uint)verts.Length, 1, 0, 0);
        }

        void EnsureCapacity(uint vertexCount)
        {
            if (_vb != null && _vbCapacity >= vertexCount) return;
            _vb?.Dispose();
            _vbCapacity = Math.Max(vertexCount, _vbCapacity == 0 ? 64u : _vbCapacity * 2);
            _vb = _gd.Factory.CreateBuffer(new GpuBufferDescription(_vbCapacity * TrailVertex.SizeInBytes, GpuBufferUsage.VertexBuffer));
        }

        public void Dispose()
        {
            _additive.Dispose();
            _alpha.Dispose();
            _shaders.Dispose(); _shaderVariants.Dispose();
            _motionShaders?.Dispose();
            _set.Dispose();
            _additiveSet.Dispose();
            _layout.Dispose();
            _ubo.Dispose();
            _additiveUbo.Dispose();
            _vb?.Dispose();
            if (_ownsAtmosphere) _atmosphere.Dispose();
        }
    }
}
