using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal readonly record struct EffectPipelineSet(IGpuPipeline? Primary, IGpuPipeline? Secondary)
{
    internal static EffectPipelineSet Build(IGpuShaderSet shaders, Func<IGpuShaderSet, IGpuPipeline> primary,
        Func<IGpuShaderSet, IGpuPipeline>? secondary = null)
    {
        IGpuPipeline first = primary(shaders);
        try
        {
            return new EffectPipelineSet(first, secondary?.Invoke(shaders));
        }
        catch
        {
            ResourceConstruction.TryRelease(first.Dispose);
            throw;
        }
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
