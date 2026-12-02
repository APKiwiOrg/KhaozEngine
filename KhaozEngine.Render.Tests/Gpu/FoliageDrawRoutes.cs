using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal sealed class FoliageDrawRoutes
{
    readonly Dictionary<IGpuShaderSet, GpuShaderProgram> _programs = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<IGpuPipeline, GpuShaderProgram> _pipelines = new(ReferenceEqualityComparer.Instance);
    readonly List<(string Id, string Variant)[]> _frames = [];

    internal void RecordShader(GpuShaderProgram program, IGpuShaderSet shaders)
    {
        if (program.Id.StartsWith("foliage.", StringComparison.Ordinal)
            && !BundledFragmentDerivativeTests.FoliageCasterIds.Contains(program.Id))
            _programs[shaders] = program;
    }

    internal void RecordPipeline(GpuPipelineDescription description, IGpuPipeline pipeline)
    {
        if (_programs.TryGetValue(description.ShaderSet, out var program))
            _pipelines[pipeline] = program;
    }

    internal void RecordSubmittedFrame(RecordingGpuCommandList recording, int submittedPatches)
    {
        var routes = new List<(string Id, string Variant)>();
        foreach (var draw in recording.Bindings)
        {
            if (draw.Pipeline is { } pipeline && _pipelines.TryGetValue(pipeline, out var program))
                routes.Add((program.Id, program.Variant));
        }
        Assert.NotEmpty(routes);
        Assert.Equal(submittedPatches, routes.Count);
        _frames.Add(routes.ToArray());
    }

    internal void AssertRestoredBy(FoliageDrawRoutes baseline, bool eligible)
    {
        Assert.NotEmpty(_frames);
        Assert.Equal(_frames.Count, baseline._frames.Count);
        string expected = eligible ? "foliage.opaque" : "foliage.lit";
        for (int frame = 0; frame < _frames.Count; frame++)
        {
            var live = _frames[frame];
            Assert.All(live, draw => Assert.True(draw.Id == expected || draw.Id == expected + "-motion",
                $"Frame {frame} submitted {draw.Id}/{draw.Variant}, expected {expected} or {expected}-motion."));
            var restored = live.Select(draw => (draw.Id.EndsWith("-motion", StringComparison.Ordinal)
                ? "foliage.lit-motion" : "foliage.lit", draw.Variant));
            Assert.Equal(restored.Order(), baseline._frames[frame].Order());
        }
    }
}
