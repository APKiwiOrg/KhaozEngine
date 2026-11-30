using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal record struct EffectPipelineSet(IGpuPipeline? Primary, IGpuPipeline? Secondary)
{
    internal static EffectPipelineSet Build(IGpuShaderSet shaders, Func<IGpuShaderSet, IGpuPipeline> primary,
        Func<IGpuShaderSet, IGpuPipeline>? secondary = null, Action<IDisposable>? releaseOnRollback = null)
    {
        using var construction = new ResourceConstruction(releaseOnRollback: releaseOnRollback);
        var pipelines = Acquire(shaders, construction, primary, secondary);
        construction.Commit();
        return pipelines;
    }

    internal static EffectPipelineSet Acquire(IGpuShaderSet shaders, ResourceConstruction construction,
        Func<IGpuShaderSet, IGpuPipeline> primary, Func<IGpuShaderSet, IGpuPipeline>? secondary)
    {
        var first = construction.Own(primary(shaders));
        var second = secondary is null ? null : construction.Own(secondary(shaders));
        return new EffectPipelineSet(first, second);
    }

    internal void Publish(ref EffectPipelineSet active, GpuRetireQueue? retired,
        ref ResourceRelease release, ref List<IDisposable>? failed)
    {
        EffectPipelineSet outgoing = active;
        active = this;
        release.FreeOrKeep(outgoing.Primary, retired, ref failed);
        release.FreeOrKeep(outgoing.Secondary, retired, ref failed);
    }

    internal void Release(ref ResourceRelease release)
    {
        if (release.TryFree(Primary)) Primary = null;
        if (release.TryFree(Secondary)) Secondary = null;
    }
}
