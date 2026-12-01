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

    internal IGpuDevice UseOn(IGpuDevice device, IEnumerable<TemporalFrozenOraclePrograms.Input> inputs)
    {
        var programs = inputs.ToDictionary(input => input.Source(device.Backend), input => input.Program, StringComparer.Ordinal);
        var selected = programs.Values.ToHashSet();
        string fullscreen = TemporalVisibilityFrozenDClosure.FullscreenVertex;
        return new ShaderOverrideGpuDevice(device, static text => text,
            legacyProgram: (vertex, fragment) => vertex == fullscreen ? programs.GetValueOrDefault(fragment) : null,
            programCreated: (program, shaders) =>
            {
                if (selected.Contains(program)) _shaders.Add(shaders, program);
            },
            pipelineCreated: (description, pipeline) =>
            {
                if (_shaders.TryGetValue(description.ShaderSet, out var program))
                    _pipelines.Add(pipeline, program);
            });
    }

    internal void RequireSubmitted(IEnumerable<RecordingGpuCommandList.Step> steps, GpuBackendKind backend,
        ITestOutputHelper output, bool report, params TemporalFrozenOraclePrograms.Input[] expected)
    {
        var submitted = steps.Where(step => step.Pipeline is not null && _pipelines.ContainsKey(step.Pipeline))
            .Select(step => _pipelines[step.Pipeline!]).ToArray();
        Assert.Equal(expected.Select(input => (input.Id, input.Variant)),
            submitted.Select(program => (program.Id, program.Variant)));
        if (report)
            foreach (var program in submitted)
            {
                var stage = GpuShaderRequestObservation.BundleStage(backend, GpuShaderStages.Fragment, program.Fragment);
                output.WriteLine($"  submitted {program.Id}/{program.Variant} {stage.EntryPoint} {stage.Payload.Sha256}");
            }
    }
}
