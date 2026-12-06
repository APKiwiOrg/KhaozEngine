using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Draws the bundled visibility-mask probe into a single-float target.</summary>
internal sealed class TemporalVisibilityMaskProbe : IDisposable
{
    readonly IGpuDevice _gd;
    readonly List<IDisposable> _owned = [];
    readonly IGpuResourceLayout _layout;
    readonly IGpuPipeline _pipeline;
    readonly IGpuFramebuffer _framebuffer;
    readonly IGpuBuffer _uniforms;
    readonly IGpuTexture _depth, _motion, _mask;
    readonly int _width, _height;

    /// <summary>A probe over <paramref name="width"/> by <paramref name="height"/> internal texels on
    /// <paramref name="gd"/>.</summary>
    internal TemporalVisibilityMaskProbe(IGpuDevice gd, int width, int height)
    {
        _gd = gd;
        _width = width;
        _height = height;
        IGpuResourceFactory f = gd.Factory;
        _depth = Own(f.CreateTexture(GpuTextureDescription.Texture2D((uint)width, (uint)height, GpuPixelFormat.R32Float,
            GpuTextureUsage.Sampled)));
        _motion = Own(f.CreateTexture(GpuTextureDescription.Texture2D((uint)width, (uint)height,
            GpuPixelFormat.R16G16Float, GpuTextureUsage.Sampled)));
        _mask = Own(f.CreateTexture(GpuTextureDescription.Texture2D((uint)width, (uint)height, GpuPixelFormat.R32Float,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled)));
        _framebuffer = Own(f.CreateFramebuffer(null, _mask));
        _uniforms = Own(f.CreateBuffer(new GpuBufferDescription(32, GpuBufferUsage.UniformBuffer)));
        _layout = Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("SceneDepth", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("MotionTex", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("LinearClamp", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("Probe", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment))));
        IGpuShaderSet shaders = Own(f.CreateShaders(TemporalVisibilityProbePrograms.Program("mask")));
        _pipeline = Own(f.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = [_layout],
            ShaderSet = shaders,
            VertexLayouts = [],
            Outputs = _framebuffer.Outputs,
        }));
    }

    T Own<T>(T resource) where T : IDisposable { _owned.Add(resource); return resource; }

    /// <summary>The inline mask of every texel for this NDC depth, motion and depth parameters, rows top to
    /// bottom.</summary>
    internal float[] Run(float[] ndc, float[] motion, System.Numerics.Vector4 currentDepth)
    {
        TemporalTextureIo.Upload(_gd, _depth, ndc);
        TemporalTextureIo.Upload(_gd, _motion, motion);
        _gd.UpdateBuffer(_uniforms, 0, new[] { currentDepth.X, currentDepth.Y, currentDepth.Z, currentDepth.W,
            _width, _height, 0f, 0f });
        using IGpuResourceSet set = _gd.Factory.CreateResourceSet(new GpuResourceSetDescription(_layout, _depth, _motion,
            _gd.LinearSampler, _uniforms));
        using (IGpuCommandList commands = _gd.Factory.CreateCommandList())
        {
            using (GpuRecording.Open(_gd, commands, nameof(TemporalVisibilityMaskProbe)))
            {
                commands.SetFramebuffer(_framebuffer);
                commands.SetPipeline(_pipeline);
                commands.SetGraphicsResourceSet(0, set);
                commands.Draw(3);
            }
            _gd.Submit(commands);
            _gd.WaitForIdle();
        }
        return TemporalTextureIo.Read(_gd, _mask);
    }

    public void Dispose()
    {
        _gd.WaitForIdle();
        for (int i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
    }
}
