using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

public sealed class RendererPerfShaderBundleTests
{
    const GpuShaderStages Graphics = GpuShaderStages.Vertex | GpuShaderStages.Fragment;
    const GpuShaderStages Compute = GpuShaderStages.Compute;

    [Fact]
    public void BundleContainsEveryReplayFixtureAndControlWithItsExpectedKind()
    {
        (GpuShaderStages Kind, string Id, string Variant)[] expected =
        [
            (Graphics, "perf.control-depth-read", ""),
            (Graphics, "perf.control-fullscreen", ""),
            (Graphics, "perf.fixture-graphics", ""),
            (Graphics, "perf.fixture-graphics", "uniform"),
            (Graphics, "perf.fixture-graphics", "uniform-alternate"),
            (Graphics, "perf.fixture-graphics", "zero-position"),
            (Compute, "perf.control-chain", ""),
            (Compute, "perf.control-dependent", ""),
            (Compute, "perf.control-fma", ""),
            (Compute, "perf.control-stream", ""),
            (Compute, "perf.fixture-compute", "grid-1"),
            (Compute, "perf.fixture-compute", "grid-4"),
            (Compute, "perf.fixture-compute", "grid-8"),
            (Compute, "perf.fixture-compute", "grid-8x2"),
            (Compute, "perf.fixture-compute", "grid-16x2"),
            (Compute, "perf.fixture-compute", "grid-8x4x2"),
            (Compute, "perf.fixture-compute", "grid-128"),
            (Compute, "perf.fixture-compute-uniform", ""),
            .. Enumerable.Range(0, 9).Select(operation =>
                (Compute, FormattableString.Invariant($"perf.fixture-compute-uniform-operation-{operation}"), "")),
        ];

        GpuShaderBundle bundle = RendererPerfToolPrograms.Bundle;
        var actual = bundle.Programs.Select(program => (Kind: Graphics, program.Id, program.Variant))
            .Concat(bundle.ComputePrograms.Select(program => (Kind: Compute, program.Id, program.Variant)));
        Assert.Equal(Ordered(expected), Ordered(actual));
    }

    static (GpuShaderStages Kind, string Id, string Variant)[] Ordered(
        IEnumerable<(GpuShaderStages Kind, string Id, string Variant)> rows)
        => rows.OrderBy(row => row.Id, StringComparer.Ordinal)
            .ThenBy(row => row.Variant, StringComparer.Ordinal).ToArray();
}
