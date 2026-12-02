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
        Func<IGpuShaderSet> ordinary, Func<IGpuShaderSet> motion, Func<IGpuShaderSet, TResult> build,
        ResourceRollback? releaseOnRollback = null)
    {
        var output = ModelShaderOutputs.From(outputs);
        if (output.Variant.Length == 0)
            return build(output.Motion ? motion() : ordinary());

        var id = output.Motion ? motionId : ordinaryId;
        var key = (id, output.Variant);
        if (_sets.TryGetValue(key, out var existing))
            return build(existing.Shaders);

        using var construction = new ResourceConstruction(releaseOnRollback: releaseOnRollback);
        var shaders = construction.Own(factory.CreateShaders(source.Get(id, output.Variant)));
        TResult candidate = build(shaders);
        _sets.Add(key, (shaders, output.AmbientSlot >= 0));
        construction.Commit();
        return candidate;
    }

    internal void EnsureCompilationReady()
    {
        foreach (var (shaders, _) in _sets.Values)
            shaders.EnsureCompilationReady();
    }

    internal Action<List<IDisposable>> CaptureRollback()
    {
        var retained = new HashSet<(string Id, string Variant)>(_sets.Keys);
        return detached =>
        {
            foreach (var (key, (shaders, _)) in _sets)
            {
                if (retained.Contains(key)) continue;
                _sets.Remove(key);
                detached.Add(shaders);
            }
        };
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
        var release = new ResourceRelease();
        Release(retired, ref release);
        release.ThrowIfFailed();
    }

    internal void Release(GpuRetireQueue? retired, ref ResourceRelease release)
        => release.FreeEntries(_sets, static entry => entry.Shaders, retired);

    public void Dispose() => Release(null);
}
