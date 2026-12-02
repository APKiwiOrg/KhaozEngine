using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal sealed class TemporalSubmittedPrograms
{
    readonly Dictionary<IGpuShaderSet, GpuShaderProgram> _shaders = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<IGpuPipeline, (GpuShaderProgram Program, GpuPipelineDescription Pipeline)> _pipelines =
        new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<IGpuResourceSet, GpuResourceSetDescription> _sets = new(ReferenceEqualityComparer.Instance);

    internal IGpuDevice Record(IGpuDevice device, bool recordSets = true) => new ShaderOverrideGpuDevice(device, static source => source,
        programCreated: (program, shaders) =>
        {
            if (program.Id.StartsWith("temporal.", StringComparison.Ordinal)
                || program.Id.StartsWith("temporalFrozen.", StringComparison.Ordinal)
                || program.Id.StartsWith("temporalDetailFixture.", StringComparison.Ordinal))
                _shaders.Add(shaders, program);
        },
        pipelineCreated: (description, pipeline) =>
        {
            if (_shaders.TryGetValue(description.ShaderSet, out var program))
                _pipelines.Add(pipeline, (program, description));
        },
        setCreated: recordSets ? (description, set) => _sets.Add(set, description) : null);

    internal void RequireEntry(IReadOnlyList<RecordingGpuCommandList.Step> steps, TemporalResolveEntry entry,
        bool upscales, GpuBackendKind backend, bool frozen, bool certified)
    {
        string family = frozen ? "temporalFrozen" : "temporal";
        string variant = frozen ? (backend == GpuBackendKind.MetalNative ? "d-prime-half" : "d-prime-full")
            : certified ? "certified" : "checked";
        (string Id, string Variant)[] expected = entry == TemporalResolveEntry.Fused
            ? [($"{family}.resolve", variant), ($"{family}.depth-store", "")]
            : [($"{family}.prepare", ""), ($"{family}.{(upscales ? "accumulate" : "accumulate-display")}", variant)];
        var actual = steps.Where(step => step.Pipeline is { } pipeline && _pipelines.ContainsKey(pipeline))
            .Select(step => _pipelines[step.Pipeline!].Program)
            .Where(program => program.Id is "temporal.resolve" or "temporal.depth-store" or "temporal.prepare"
                or "temporal.accumulate" or "temporal.accumulate-display"
                or "temporalFrozen.resolve" or "temporalFrozen.depth-store" or "temporalFrozen.prepare"
                or "temporalFrozen.accumulate" or "temporalFrozen.accumulate-display")
            .Select(program => (program.Id, program.Variant));
        Assert.Equal(expected, actual);
    }

    internal void RequirePasses(IEnumerable<RecordingGpuCommandList.Step> steps,
        IEnumerable<(string Id, string Variant)> expected)
    {
        var actual = steps.Where(step => step.Pipeline is not null).Select(step =>
            _pipelines.TryGetValue(step.Pipeline!, out var compiled)
                ? (compiled.Program.Id, compiled.Program.Variant) : (string.Empty, string.Empty));
        Assert.Equal(expected, actual);
    }

    internal GpuResourceSetDescription RequireDraw(TemporalFixture fixture, string id, string variant,
        IGpuFramebuffer? target = null)
    {
        var step = Assert.Single(fixture.Recorder!.Steps!, step => step.Pipeline is { } handle
            && (target is not null ? ReferenceEquals(step.Framebuffer, target)
                : _pipelines.TryGetValue(handle, out var entry) && entry.Program.Id == id));
        Assert.True(_pipelines.TryGetValue(step.Pipeline!, out var compiled), $"The draw must submit {id}/{variant}.");
        var (program, pipeline) = compiled;
        Assert.Equal((id, variant), (program.Id, program.Variant));
        Assert.NotNull(step.Set0);
        var bound = _sets[step.Set0];
        Assert.Same(pipeline.ResourceLayouts[0], bound.Layout);
        return bound;
    }
}
