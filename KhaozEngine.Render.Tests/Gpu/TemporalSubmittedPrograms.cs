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
        shaderCreated: (program, shaders) =>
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
        var draws = steps.Where(step => step.Pipeline is { } pipeline && _pipelines.TryGetValue(pipeline, out var compiled)
            && compiled.Program.Id is "temporal.resolve" or "temporal.depth-store" or "temporal.prepare"
                or "temporal.accumulate" or "temporal.accumulate-display"
                or "temporalFrozen.resolve" or "temporalFrozen.depth-store" or "temporalFrozen.prepare"
                or "temporalFrozen.accumulate" or "temporalFrozen.accumulate-display");
        if (frozen)
        {
            RequireProgramPasses(draws, backend, TemporalTestResolve.FrozenEntryPrograms(backend, entry, upscales,
                TemporalVisibilityFrozenDClosure.Lock.Ordered));
            return;
        }

        string variant = certified ? "certified" : "checked";
        (string Id, string Variant)[] roles = entry == TemporalResolveEntry.Fused
            ? [("temporal.resolve", variant), ("temporal.depth-store", "")]
            : [("temporal.prepare", ""), (upscales ? "temporal.accumulate" : "temporal.accumulate-display", variant)];
        RequireProgramPasses(draws, backend, roles.Select(role => Render3DShaderBundle.Get(role.Id, role.Variant)).ToArray());
    }

    internal void RequireProgramPasses(IEnumerable<RecordingGpuCommandList.Step> steps, GpuBackendKind backend,
        IReadOnlyList<GpuShaderProgram> expected)
    {
        var draws = steps.Where(step => step.Pipeline is not null).ToArray();
        RequirePasses(draws, expected.Select(program => (program.Id, program.Variant)));
        for (int i = 0; i < expected.Count; i++)
            TemporalDecisionDrawIdentity.Bundled(backend, expected[i]).RequireStages(backend, draws[i].Pipeline!);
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
        IGpuFramebuffer? target = null) => RequireDraw(fixture, id, variant, target, expected: null);

    internal void RequireFrozenDraw(TemporalFixture fixture, GpuShaderProgram expected) =>
        RequireDraw(fixture, expected.Id, expected.Variant, target: null, expected);

    GpuResourceSetDescription RequireDraw(TemporalFixture fixture, string id, string variant, IGpuFramebuffer? target,
        GpuShaderProgram? expected)
    {
        var step = Assert.Single(fixture.Recorder!.Steps!, step => step.Pipeline is { } handle
            && (target is not null ? ReferenceEquals(step.Framebuffer, target)
                : _pipelines.TryGetValue(handle, out var entry) && entry.Program.Id == id));
        Assert.True(_pipelines.TryGetValue(step.Pipeline!, out var compiled), $"The draw must submit {id}/{variant}.");
        var (program, pipeline) = compiled;
        Assert.Equal((id, variant), (program.Id, program.Variant));
        if (expected is not null)
            TemporalDecisionDrawIdentity.Bundled(fixture.Device.Backend, expected)
                .RequireStages(fixture.Device.Backend, step.Pipeline!);
        Assert.NotNull(step.Set0);
        var bound = _sets[step.Set0];
        Assert.Same(pipeline.ResourceLayouts[0], bound.Layout);
        return bound;
    }
}
