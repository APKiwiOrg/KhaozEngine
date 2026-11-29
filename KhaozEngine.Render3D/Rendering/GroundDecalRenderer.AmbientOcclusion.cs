using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class GroundDecalRenderer
{
    IGpuShaderSet? _ambientBlobShaders;
    IGpuPipeline? _ambientBlobPipeline;

    internal void EnsureAmbientBlobPipeline(in GpuOutputDescription outputs)
    {
        if (_ambientBlobPipeline is not null) return;
        using var construction = new ResourceConstruction();
        var factory = _gd.Factory;
        var shaders = construction.Own(factory.CreateShaders(Render3DShaderBundle.Get("decal.ground", "ambient-blob")));
        // AO subtracts the surviving indirect light, so match the colour blend while preserving ambient coverage.
        GpuBlendAttachment attenuate = new(true, GpuBlendFactor.Zero, GpuBlendFactor.InverseSourceAlpha,
            GpuBlendFunction.Add, GpuBlendFactor.Zero, GpuBlendFactor.One, GpuBlendFunction.Add);
        var pipeline = construction.Own(Pipe(factory, outputs, GpuBlendAttachment.AlphaBlend, GpuComparison.Greater, shaders, attenuate));
        pipeline.EnsureDeviceReady();
        _ambientBlobShaders = shaders;
        _ambientBlobPipeline = pipeline;
        construction.Commit();
    }

    internal void ReleaseAmbientBlobPipeline()
    {
        if (_ambientBlobPipeline is null) return;
        _retired.Retire(_ambientBlobPipeline, _ambientBlobShaders, null);
        _ambientBlobShaders = null;
        _ambientBlobPipeline = null;
    }
}
