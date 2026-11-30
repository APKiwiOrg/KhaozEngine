using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed class EffectModelPipelines : IDisposable
{
    readonly IGpuResourceFactory _factory;
    readonly string _ordinaryId;
    readonly string _motionId;
    readonly CompiledModelOutputShaders _variants;
    IGpuShaderSet? _ordinary;
    IGpuShaderSet? _motion;
    EffectPipelineSet _active;
    List<IDisposable>? _failedRetirements;

    internal EffectModelPipelines(IGpuResourceFactory factory, string ordinaryId, string motionId,
        in GpuOutputDescription outputs, out IGpuShaderSet selected, Action<IDisposable>? releaseOnRollback = null)
    {
        _factory = factory;
        _ordinaryId = ordinaryId;
        _motionId = motionId;
        using var construction = new ResourceConstruction(releaseOnRollback: releaseOnRollback);
        _variants = construction.Own(new CompiledModelOutputShaders(factory, Render3DShaderBundle.Source));
        var ordinary = _ordinary = construction.Own(Create(ordinaryId));
        selected = _variants.Select(outputs, ordinaryId, motionId, () => ordinary,
            () => _motion ??= construction.Own(Create(motionId)), static shaders => shaders, releaseOnRollback);
        construction.Commit();
    }

    internal IGpuPipeline Primary => _active.Primary!;
    internal IGpuPipeline Secondary => _active.Secondary!;
    internal bool HoldsMotionShaders => _motion is not null;

    internal void Initialize(IGpuShaderSet shaders, Func<IGpuShaderSet, IGpuPipeline> primary,
        Func<IGpuShaderSet, IGpuPipeline>? secondary = null, Action<IDisposable>? releaseOnRollback = null)
        => _active = EffectPipelineSet.Build(shaders, primary, secondary, releaseOnRollback);

    internal void Rebuild(in GpuOutputDescription outputs, GpuRetireQueue? retired, Func<IGpuShaderSet, IGpuPipeline> primary,
        Func<IGpuShaderSet, IGpuPipeline>? secondary = null)
    {
        var rollback = ConstructionRollback.ReleaseThrough(retired);
        using var construction = new ResourceConstruction(releaseOnRollback: rollback);
        IGpuShaderSet? pendingMotion = _motion;
        var candidate = _variants.Select(outputs, _ordinaryId, _motionId, () => _ordinary!,
            () => pendingMotion ??= construction.Own(Create(_motionId)),
            shaders => EffectPipelineSet.Build(shaders, primary, secondary, rollback), rollback);
        construction.Commit();
        _motion = pendingMotion;
        var release = new ResourceRelease();
        candidate.Publish(ref _active, retired, ref release, ref _failedRetirements);
        if (!ShadowVisibilityTargets.HasVisibility(outputs)) _variants.Release(retired, ref release);
        if (!MotionMath.IsTemporal(outputs)) release.Free(ref _motion, retired);
        release.ThrowIfFailed();
    }

    IGpuShaderSet Create(string id) => _factory.CreateShaders(Render3DShaderBundle.Get(id));

    public void Dispose()
    {
        var release = new ResourceRelease();
        _active.Release(ref release);
        release.Retry(_failedRetirements);
        _variants.Release(null, ref release);
        release.Free(ref _motion);
        release.Free(ref _ordinary);
        release.ThrowIfFailed();
    }
}
