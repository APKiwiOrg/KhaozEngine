using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering
{
    internal sealed partial class WaterRenderer
    {
        readonly IGpuResourceLayout _layout;
        readonly WaterProgram _defaultProgram;
        WaterProgram? _clipProgram, _triangleProgram, _clipTriangleProgram;
        GpuOutputDescription _outputs;
        GpuOutputDescription? _pendingOutputs;

        sealed class WaterProgram(IGpuShaderSet shaders, IGpuPipeline pipeline) : IDisposable
        {
            internal readonly IGpuShaderSet Shaders = shaders;
            internal IGpuPipeline Pipeline = pipeline;
            public void Dispose() => ResourceRelease.DisposeAll(Pipeline, Shaders);
        }

        static IGpuResourceLayout CreateWaterLayout(IGpuResourceFactory f)
        {
            return f.CreateResourceLayout(new GpuResourceLayoutDescription(AppendColumnShadowLayout(AppendOpticsLayout(AtmosphereBindings.AppendLayout(
                new GpuResourceLayoutElement("BathyTex", GpuResourceKind.TextureReadOnly, GpuShaderStages.Vertex | GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("BathySamp", GpuResourceKind.Sampler, GpuShaderStages.Vertex | GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("OceanMap", GpuResourceKind.TextureReadOnly, GpuShaderStages.Vertex | GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("OceanSamp", GpuResourceKind.Sampler, GpuShaderStages.Vertex | GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("DepthTex", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("Water", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex | GpuShaderStages.Fragment, dynamic: true))))));
        }

        WaterProgram CreateWaterProgram(GpuOutputDescription outputs, bool clipmap, bool triangle)
        {
            var factory = _gd.Factory;
            using var construction = new ResourceConstruction();
            var shaders = construction.Own(triangle
                ? factory.CreateShadersFromSpirv(clipmap ? ShaderSources.WaterClipmapVert : ShaderSources.WaterVert,
                    ShaderSources.WaterTriangleFrag)
                : factory.CreateShaders(Render3DShaderBundle.Get(clipmap ? "water.clipmap" : "water.surface")));
            var pipeline = construction.Own(Pipe(factory, outputs, shaders, clipmap));
            construction.Commit();
            return new WaterProgram(shaders, pipeline);
        }

        void PrepareWaterProgram(PlaneRoute route, bool triangle)
        {
            bool clipmap = route == PlaneRoute.Clipmap;
            if (triangle)
            {
                if (clipmap) _clipTriangleProgram ??= CreateWaterProgram(_outputs, true, true);
                else _triangleProgram ??= CreateWaterProgram(_outputs, false, true);
            }
            else if (clipmap) _clipProgram ??= CreateWaterProgram(_outputs, true, false);
        }

        // Triangle programs exist only after a bound preparation. Unbound routes are created before drawing,
        // at preparation or lazily by the legacy late binding in Draw.
        IGpuPipeline PreparedWaterPipeline(PlaneRoute route, bool triangle, int planeCount)
        {
            WaterProgram? program = triangle
                ? route == PlaneRoute.Clipmap ? _clipTriangleProgram : _triangleProgram
                : route == PlaneRoute.Clipmap ? _clipProgram : _defaultProgram;
            return program?.Pipeline ?? throw ChangedOpticsInputs(planeCount);
        }

        /// <summary>Replace all live water pipelines after the new ones are device-ready.</summary>
        public void SetOutputs(GpuOutputDescription colorOutput)
        {
            _pendingOutputs = colorOutput;
            _opticsPrepared = false;
            WaterProgram?[] programs = [_defaultProgram, _clipProgram, _triangleProgram, _clipTriangleProgram];
            IGpuPipeline?[] replacements = new IGpuPipeline?[4];
            using var construction = new ResourceConstruction();
            for (int i = 0; i < programs.Length; i++)
                if (programs[i] is { } program)
                    replacements[i] = construction.Own(Pipe(_gd.Factory, colorOutput, program.Shaders, i is 1 or 3));
            construction.Commit();
            for (int i = 0; i < programs.Length; i++)
                if (programs[i] is { } program)
                {
                    _retired.Retire(program.Pipeline);
                    program.Pipeline = replacements[i]!;
                }
            _outputs = colorOutput;
            ResetBoundedOutputs();
            _pendingOutputs = null;
        }

        void RetryWaterOutputReplacement()
        {
            if (_pendingOutputs is { } outputs) SetOutputs(outputs);
        }

        void DisposeWaterPrograms(ref ResourceRelease release) =>
            release.FreeEach(_clipTriangleProgram, _triangleProgram, _clipProgram, _defaultProgram, _layout);

        IGpuPipeline Pipe(IGpuResourceFactory f, GpuOutputDescription outputs, IGpuShaderSet shaders, bool clipmap)
        {
            // Position only for the camera-focused grid; the clipmap adds the coarse-neighbour offset, the morphed
            // band-limit spacing and the morph weight (WaterClipmapVertex), which is why it cannot share this
            // pipeline.
            var vertexLayout = clipmap
                ? new GpuVertexLayoutDescription(
                    new GpuVertexElement("Position", GpuVertexElementFormat.Float3),
                    new GpuVertexElement("Coarse", GpuVertexElementFormat.Float2),
                    new GpuVertexElement("Cell", GpuVertexElementFormat.Float1),
                    new GpuVertexElement("Morph", GpuVertexElementFormat.Float1))
                : new GpuVertexLayoutDescription(
                    new GpuVertexElement("Position", GpuVertexElementFormat.Float3));
            return f.CreateGraphicsPipeline(new GpuPipelineDescription
            {
                BlendFactor = Vector4.Zero,
                BlendAttachments = new[] { GpuBlendAttachment.AlphaBlend },
                // Depth test ON (Less) so terrain/props above the surface occlude the water; depth WRITE off so the
                // resolved normal/linear-depth MRT the outline pass reads stays exactly what the opaque geometry
                // wrote (see the WaterVert in-source note for the full reasoning).
                DepthStencil = new GpuDepthStencilState(depthTestEnabled: true, depthWriteEnabled: false, GpuComparison.Less),
                Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, depthClipEnabled: true, scissorTestEnabled: false),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _layout },
                ShaderSet = shaders,
                VertexLayouts = new List<GpuVertexLayoutDescription> { vertexLayout },
                Outputs = outputs,
            });
        }

    }
}
