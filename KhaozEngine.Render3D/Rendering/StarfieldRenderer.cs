using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering
{
    /// <summary>Draws procedural stars at the cleared far depth.</summary>
    internal sealed class StarfieldRenderer : IDisposable
    {
        /// <summary>32-byte host layout for the <c>sky.starfield</c> constant buffer.</summary>
        public struct StarfieldUbo
        {
            public Vector4 BgColor;   // rgb = the scene clear colour the stars sit on
            public Vector4 Res;       // xy = 1/renderWidth, 1/renderHeight
        }

        /// <summary>Byte size of <see cref="StarfieldUbo"/> / the GPU uniform buffer. 2 * 16 (vec4) = 32.</summary>
        internal const uint UboBytes = 32;

        readonly IGpuDevice _gd;
        readonly IGpuShaderSet _shaders;
        readonly IGpuResourceLayout _layout;
        readonly IGpuBuffer _ubo;
        internal IGpuBuffer UniformBuffer => _ubo;
        readonly IGpuResourceSet _set;
        IGpuPipeline _pipe;   // rebuilt by SetOutputs when the MRT sample count (MSAA) changes

        public StarfieldRenderer(IGpuDevice gd, GpuOutputDescription colorOutput)
        {
            _gd = gd;
            var f = gd.Factory;
            _shaders = f.CreateShaders(Render3DShaderBundle.Get("sky.starfield"));
            _layout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("Starfield", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment)));
            _ubo = f.CreateBuffer(new GpuBufferDescription(UboBytes, GpuBufferUsage.UniformBuffer));
            _set = f.CreateResourceSet(new GpuResourceSetDescription(_layout, _ubo));
            _pipe = Pipe(f, colorOutput);
        }

        /// <summary>Rebuilds the pipeline for the new framebuffer outputs while retaining its shaders and resources.</summary>
        public void SetOutputs(GpuOutputDescription colorOutput, GpuRetireQueue? retired = null)
        {
            ResourceRetirement.Free(_pipe, retired);
            _pipe = Pipe(_gd.Factory, colorOutput);
        }

        IGpuPipeline Pipe(IGpuResourceFactory f, GpuOutputDescription outputs) =>
            f.CreateGraphicsPipeline(new GpuPipelineDescription
            {
                BlendFactor = Vector4.Zero,
                BlendAttachments = new[] { GpuBlendAttachment.OverrideBlend },
                // Depth equals 1 only where the opaque pass left the clear value.
                DepthStencil = new GpuDepthStencilState(depthTestEnabled: true, depthWriteEnabled: false, GpuComparison.Equal),
                Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, depthClipEnabled: false, scissorTestEnabled: false),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _layout },
                ShaderSet = _shaders,
                VertexLayouts = new List<GpuVertexLayoutDescription>(),
                Outputs = outputs,
            });

        /// <summary>Packs the clear colour and inverse size for top-left fragment coordinates.</summary>
        public static StarfieldUbo PackUbo(Color bgColor, int renderWidth, int renderHeight)
        {
            float invW = renderWidth > 0 ? 1f / renderWidth : 0f;
            float invH = renderHeight > 0 ? 1f / renderHeight : 0f;
            Vector4 bg = bgColor;
            return new StarfieldUbo
            {
                BgColor = new Vector4(bg.X, bg.Y, bg.Z, 0f),
                Res = new Vector4(invW, invH, 0f, 0f),
            };
        }

        /// <summary>Draw the starfield into ColorDepthFB (lit colour + read-only scene depth). Caller guarantees the
        /// model pass is complete (depth written) and the framebuffer is free to rebind.</summary>
        public void Draw(IGpuCommandList cl, RenderResources res, Color bgColor)
        {
            var u = PackUbo(bgColor, res.Width, res.Height);
            cl.UpdateBuffer(_ubo, 0, in u);
            cl.SetFramebuffer(res.ColorDepthFB);
            cl.SetPipeline(_pipe);
            cl.SetGraphicsResourceSet(0, _set);
            cl.Draw(3);
        }

        public void Dispose()
        {
            _set.Dispose();
            _pipe.Dispose();
            _layout.Dispose();
            _shaders.Dispose();
            _ubo.Dispose();
        }
    }
}
