using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

internal sealed class TemporalFrozenOracleDraws
{
    readonly Dictionary<IGpuShaderSet, GpuShaderProgram> _shaders = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<IGpuPipeline, GpuShaderProgram> _pipelines = new(ReferenceEqualityComparer.Instance);

    internal IGpuDevice UseOn(IGpuDevice device, IEnumerable<TemporalFrozenOraclePrograms.Input> inputs, bool original = false)
    {
        var programs = inputs.ToDictionary(input => input.Program, input => input.Source(device.Backend));
        string fullscreen = TemporalVisibilityFrozenDClosure.FullscreenVertex;
        return new ShaderOverrideGpuDevice(device, static text => text,
            originalStages: program => original && programs.TryGetValue(program, out string? source) ? (fullscreen, source) : null,
            programCreated: (program, shaders) =>
            {
                if (program.Id.StartsWith("temporal.", StringComparison.Ordinal)
                    || program.Id.StartsWith("temporalFrozen.", StringComparison.Ordinal))
                    _shaders.Add(shaders, program);
            },
            pipelineCreated: (description, pipeline) =>
            {
                if (_shaders.TryGetValue(description.ShaderSet, out var program))
                    _pipelines.Add(pipeline, program);
            });
    }

    internal void RequireSubmitted(IEnumerable<RecordingGpuCommandList.Step> steps, GpuBackendKind backend,
        ITestOutputHelper output, bool report, bool original, params TemporalFrozenOraclePrograms.Input[] expected)
    {
        var submitted = steps.Where(step => step.Pipeline is not null && _pipelines.ContainsKey(step.Pipeline))
            .Select(step => (Pipeline: step.Pipeline!, Program: _pipelines[step.Pipeline!])).ToArray();
        Assert.Equal(expected.Select(input => (input.Id, input.Variant)),
            submitted.Select(draw => (draw.Program.Id, draw.Program.Variant)));
        for (int i = 0; i < submitted.Length; i++)
        {
            var (pipeline, program) = submitted[i];
            var identity = original
                ? TemporalDecisionDrawIdentity.Legacy(backend, TemporalVisibilityFrozenDClosure.FullscreenVertex, expected[i].Source(backend))
                : TemporalDecisionDrawIdentity.Bundled(backend, expected[i].Program);
            identity.RequireStages(backend, pipeline);
            if (report && !original)
            {
                var stage = GpuShaderRequestObservation.BundleStage(backend, GpuShaderStages.Fragment, program.Fragment);
                output.WriteLine($"  submitted {program.Id}/{program.Variant} {stage.EntryPoint} {stage.Payload.Sha256}");
            }
        }
    }
}
