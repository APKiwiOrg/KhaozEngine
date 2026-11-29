using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed class EffectModelPipelines : IDisposable
{
    readonly IGpuResourceFactory _factory;
    readonly string _ordinaryId;
    readonly string _motionId;
    readonly CompiledModelOutputShaders _variants;
    readonly IGpuShaderSet _ordinary;
    IGpuShaderSet? _motion;
    EffectPipelineSet _active;

    internal EffectModelPipelines(IGpuResourceFactory factory, string ordinaryId, string motionId,
        in GpuOutputDescription outputs, out IGpuShaderSet selected)
    {
        _factory = factory;
        _ordinaryId = ordinaryId;
        _motionId = motionId;
        _variants = new(factory, Render3DShaderBundle.Source);
        _ordinary = Create(ordinaryId);
        try
        {
            selected = _variants.Select(outputs, ordinaryId, motionId, () => _ordinary, () => _motion ??= Create(motionId));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal IGpuPipeline Primary => _active.Primary!;
    internal IGpuPipeline Secondary => _active.Secondary!;
    internal bool HoldsMotionShaders => _motion is not null;

    internal void Initialize(IGpuShaderSet shaders, Action releaseOwner, Func<IGpuShaderSet, IGpuPipeline> primary,
        Func<IGpuShaderSet, IGpuPipeline>? secondary = null)
    {
        try
        {
            _active = EffectPipelineSet.Build(shaders, primary, secondary);
        }
        catch
        {
            releaseOwner();
            throw;
        }
    }

    internal void Rebuild(in GpuOutputDescription outputs, GpuRetireQueue? retired, Func<IGpuShaderSet, IGpuPipeline> primary,
        Func<IGpuShaderSet, IGpuPipeline>? secondary = null)
    {
        IGpuShaderSet? pendingMotion = _motion;
        EffectPipelineSet candidate;
        try
        {
            candidate = _variants.Select(outputs, _ordinaryId, _motionId, () => _ordinary,
                () => pendingMotion ??= Create(_motionId), shaders => EffectPipelineSet.Build(shaders, primary, secondary));
        }
        catch
        {
            if (_motion is null) pendingMotion?.Dispose();
            throw;
        }

        _motion = pendingMotion;
        candidate.Publish(ref _active, retired);
        if (!ShadowVisibilityTargets.HasVisibility(outputs)) _variants.Release(retired);
        if (MotionMath.IsTemporal(outputs)) return;
        ResourceRetirement.Free(_motion, retired);
        _motion = null;
    }

    IGpuShaderSet Create(string id) => _factory.CreateShaders(Render3DShaderBundle.Get(id));

    public void Dispose()
    {
        _active.Release(null);
        _variants.Dispose();
        _motion?.Dispose();
        _ordinary.Dispose();
    }
}
