using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class TargetOutlineRenderer
{
    void BindTargets(RenderResources resources)
    {
        if (_targets?.Generation == resources.Generation) return;
        var f = _gd.Factory;
        using var construction = new ResourceConstruction(releaseOnRollback:
            ConstructionRollback.ReleaseThrough(_targetRetireQueue));
        uint width = (uint)resources.Width;
        uint height = (uint)resources.Height;
        uint samples = (uint)resources.SampleCount;
        uint coverageMips = resources.Mipped ? SplatMaterialConfig.MipLevelCount(resources.Width, resources.Height) : 1u;
        var sampledTarget = GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled;
        var coverageUsage = resources.Mipped ? sampledTarget | GpuTextureUsage.GenerateMipmaps : sampledTarget;
        var fullCoverage = Texture(GpuPixelFormat.R8UNorm, coverageUsage, coverageMips);
        var visibleCoverage = Texture(GpuPixelFormat.R16G16Float, coverageUsage, coverageMips);
        var visibleDepth = Texture(GpuPixelFormat.R32Float, sampledTarget);
        var privateDepth = Texture(GpuPixelFormat.D32FloatS8UInt, GpuTextureUsage.DepthStencil, sampleCount: samples);

        IGpuTexture? msFull = null, msVisible = null, msDepth = null;
        if (resources.Msaa)
        {
            msFull = Texture(fullCoverage.Format, GpuTextureUsage.RenderTarget, sampleCount: samples);
            msVisible = Texture(visibleCoverage.Format, GpuTextureUsage.RenderTarget, sampleCount: samples);
            msDepth = Texture(visibleDepth.Format, GpuTextureUsage.RenderTarget, sampleCount: samples);
        }

        var full = construction.Own(f.CreateFramebuffer(privateDepth, msFull ?? fullCoverage));
        var visible = construction.Own(f.CreateFramebuffer(resources.DepthStencil, msVisible ?? visibleCoverage,
            msDepth ?? visibleDepth));
        var coveragePipelines = BuildCoverageMaskPipelines(f, construction, full, visible);
        var fullPipeline = construction.Own(BuildMaskPipeline(f, _fullShaders, full.Outputs, full: true));
        var visiblePipeline = construction.Own(BuildMaskPipeline(f, _visibleShaders, visible.Outputs, full: false));
        var skinnedFull = construction.Own(BuildSkinnedMaskPipeline(f, _skinnedFullShaders, full.Outputs, full: true));
        var skinnedVisible = construction.Own(BuildSkinnedMaskPipeline(f, _skinnedVisibleShaders, visible.Outputs, full: false));
        var candidate = new MaskTargets(resources.Generation, fullCoverage, visibleCoverage, visibleDepth,
            resources.DepthColorTex, msFull, msVisible, msDepth, full, visible, fullPipeline, visiblePipeline,
            skinnedFull, skinnedVisible, privateDepth);

        if (_targets is not null && _targetRetireQueue is null) _gd.WaitForIdle();
        construction.Commit();
        ReplaceTargets(candidate, coveragePipelines, _targetRetireQueue);

        IGpuTexture Texture(GpuPixelFormat format, GpuTextureUsage usage, uint mips = 1, uint sampleCount = 1) =>
            construction.Own(f.CreateTexture(new GpuTextureDescription(width, height, format, usage, mips, 1, sampleCount)));
    }

    void ReplaceTargets(MaskTargets? candidate, (IGpuPipeline? Full, IGpuPipeline? Visible) coverage,
        GpuRetireQueue? retired)
    {
        var outgoing = _targets;
        var coverageFull = _coverageFullPipeline;
        var coverageVisible = _coverageVisiblePipeline;
        _targets = candidate;
        (_coverageFullPipeline, _coverageVisiblePipeline) = coverage;
        if (outgoing is null) return;

        var release = new ResourceRelease();
        foreach (var set in _compositeSets) release.TryFree(set, retired);
        _compositeSets.Clear();
        release.TryFree(coverageVisible, retired);
        release.TryFree(coverageFull, retired);
        outgoing.Release(retired, ref release);
        release.ThrowIfFailed();
    }

    sealed record MaskTargets(int Generation, IGpuTexture FullCoverage, IGpuTexture VisibleCoverage,
        IGpuTexture VisibleDepth, IGpuTexture BoundSceneDepth, IGpuTexture? MsFullCoverage,
        IGpuTexture? MsVisibleCoverage, IGpuTexture? MsVisibleDepth, IGpuFramebuffer FullFramebuffer,
        IGpuFramebuffer VisibleFramebuffer, IGpuPipeline FullPipeline, IGpuPipeline VisiblePipeline,
        IGpuPipeline SkinnedFullPipeline, IGpuPipeline SkinnedVisiblePipeline, IGpuTexture PrivateDepth)
    {
        internal void Release(GpuRetireQueue? retired, ref ResourceRelease release)
        {
            foreach (IDisposable? resource in (ReadOnlySpan<IDisposable?>)
                [SkinnedVisiblePipeline, SkinnedFullPipeline, VisiblePipeline, FullPipeline,
                    VisibleFramebuffer, FullFramebuffer, MsVisibleDepth, MsVisibleCoverage, MsFullCoverage,
                    PrivateDepth, VisibleDepth, VisibleCoverage, FullCoverage])
                release.TryFree(resource, retired);
        }
    }
}
