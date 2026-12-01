using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal sealed class TemporalSubmittedPrograms
{
    readonly Dictionary<IGpuShaderSet, GpuShaderProgram> _shaders = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<IGpuPipeline, (GpuShaderProgram Program, GpuPipelineDescription Pipeline)> _pipelines =
        new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<IGpuResourceSet, GpuResourceSetDescription> _sets = new(ReferenceEqualityComparer.Instance);

    internal IGpuDevice Record(IGpuDevice device) => new ShaderOverrideGpuDevice(device, static source => source,
        programCreated: (program, shaders) =>
        {
            if (program.Id.StartsWith("temporal.", StringComparison.Ordinal)) _shaders.Add(shaders, program);
        },
        pipelineCreated: (description, pipeline) =>
        {
            if (_shaders.TryGetValue(description.ShaderSet, out var program))
                _pipelines.Add(pipeline, (program, description));
        },
        setCreated: (description, set) => _sets.Add(set, description));

    internal GpuResourceSetDescription RequireDraw(TemporalFixture fixture, string id, string variant)
    {
        var step = Assert.Single(fixture.Recorder!.Steps!, step => step.Pipeline is { } handle
            && _pipelines.TryGetValue(handle, out var entry) && entry.Program.Id == id);
        var (program, pipeline) = _pipelines[step.Pipeline!];
        Assert.Equal(variant, program.Variant);
        Assert.NotNull(step.Set0);
        var bound = _sets[step.Set0];
        Assert.Same(pipeline.ResourceLayouts[0], bound.Layout);
        return bound;
    }
}
