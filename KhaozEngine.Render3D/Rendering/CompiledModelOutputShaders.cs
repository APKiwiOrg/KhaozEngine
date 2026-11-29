using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed class CompiledModelOutputShaders(IGpuResourceFactory factory, IGpuShaderProgramSource source) : IDisposable
{
    readonly Dictionary<(string Id, string Variant), (IGpuShaderSet Shaders, bool Ambient)> _sets = new();

    internal IGpuShaderSet Select(in GpuOutputDescription outputs, string ordinaryId, string motionId,
        Func<IGpuShaderSet> ordinary, Func<IGpuShaderSet> motion)
        => Select(outputs, ordinaryId, motionId, ordinary, motion, static shaders => shaders);

    internal TResult Select<TResult>(in GpuOutputDescription outputs, string ordinaryId, string motionId,
        Func<IGpuShaderSet> ordinary, Func<IGpuShaderSet> motion, Func<IGpuShaderSet, TResult> build)
    {
        var output = ModelShaderOutputs.From(outputs);
        if (output.Variant.Length == 0)
            return build(output.Motion ? motion() : ordinary());

        var id = output.Motion ? motionId : ordinaryId;
        var key = (id, output.Variant);
        if (_sets.TryGetValue(key, out var existing))
            return build(existing.Shaders);

        var shaders = factory.CreateShaders(source.Get(id, output.Variant));
        TResult candidate;
        try
        {
            candidate = build(shaders);
        }
        catch
        {
            shaders.Dispose();
            throw;
        }
        _sets.Add(key, (shaders, output.AmbientSlot >= 0));
        return candidate;
    }

    internal void EnsureCompilationReady()
    {
        foreach (var (shaders, _) in _sets.Values)
            shaders.EnsureCompilationReady();
    }

    internal void ReleaseAmbientVariants(GpuRetireQueue retired)
    {
        List<(string Id, string Variant)>? removed = null;
        foreach (var (key, (shaders, ambient)) in _sets)
        {
            if (!ambient) continue;
            retired.Retire(shaders);
            (removed ??= []).Add(key);
        }

        if (removed is not null)
            foreach (var key in removed) _sets.Remove(key);
    }

    internal void Release(GpuRetireQueue? retired)
    {
        foreach (var (shaders, _) in _sets.Values)
            ResourceRetirement.Free(shaders, retired);
        _sets.Clear();
    }

    public void Dispose() => Release(null);
}
