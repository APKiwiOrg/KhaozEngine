using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal readonly record struct EffectPipelineSet(IGpuPipeline? Primary, IGpuPipeline? Secondary)
{
    internal static EffectPipelineSet Build(IGpuShaderSet shaders, Func<IGpuShaderSet, IGpuPipeline> primary,
        Func<IGpuShaderSet, IGpuPipeline>? secondary = null)
    {
        using var construction = new ResourceConstruction();
        var first = construction.Own(primary(shaders));
        var second = secondary is null ? null : construction.Own(secondary(shaders));
        construction.Commit();
        return new EffectPipelineSet(first, second);
    }

    internal void Publish(ref EffectPipelineSet active, GpuRetireQueue? retired)
    {
        EffectPipelineSet outgoing = active;
        active = this;
        outgoing.Release(retired);
    }

    internal void Release(GpuRetireQueue? retired)
    {
        ResourceRetirement.Free(Primary, retired);
        ResourceRetirement.Free(Secondary, retired);
    }
}
