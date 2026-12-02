using System;
using System.Text.RegularExpressions;
using System.Numerics;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;
using Flag = KhaozEngine.Tests.Gpu.TemporalVisibilityEquivalenceProbe.Flag;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Isolates which substitution changes the later arithmetic, independently of raw gather exactness.
/// Every enabled substitution must match D. Metal's withdrawn current-gather candidate is reported without being
/// shipped or changing the strict production equivalence and A/B assertions.</summary>
public sealed class TemporalVisibilityGatherArithmeticGpuTests(ITestOutputHelper output)
{
    [Fact]
    public void CurrentGatherControlChangesOnlyTheMetalCurrentRead()
    {
        var production = TemporalVisibilityProbePrograms.Program("decision");
        var currentGather = TemporalVisibilityProbePrograms.Program("decision", "currentGather");
        Assert.Equal(production.Fragment.Spirv.ToArray(), currentGather.Fragment.Spirv.ToArray());
        Assert.Equal(production.Fragment.Hlsl, currentGather.Fragment.Hlsl);
        Assert.Equal(4, CountGathers(currentGather.Fragment.Msl) - CountGathers(production.Fragment.Msl));
    }

    static int CountGathers(string source)
    {
        Match function = Regex.Match(source, @"(?m)^float4\s+(?<helper>\w+)\([^\n]*\)\s*\{[^}]*\.gather\(");
        Assert.True(function.Success, "The Metal decision needs the base-level gather used by both history reads.");
        return Regex.Matches(source, @"\b" + Regex.Escape(function.Groups["helper"].Value) + @"\(").Count - 1;
    }

    [GpuTheory]
    [InlineData("allLoads", false)]
    [InlineData("currentGatherHistoryLoads", true)]
    [InlineData("currentDepthLoads", false)]
    [InlineData("currentPreviousLoads", false)]
    [InlineData("currentLoads", false)]
    [InlineData("previousLoads", false)]
    [InlineData("depthLoads", false)]
    [InlineData("historyLoads", false)]
    [InlineData("currentGather", true)]
    public void EnabledGatherSubstitutionsMatchFrozenD(string variant, bool withdrawnCurrentGather)
    {
        using var run = new TemporalVisibilityEquivalenceProbe(512, 256, decisionVariant: variant);
        var result = Compare(run, variant);
        if (!withdrawnCurrentGather || TemporalVisibilityGatherPolicy.GatherCurrent(run.Device.Backend))
            Assert.Equal((0L, 0L, 0L), result);
    }

    (long Decisions, long Changes, long Paths) Compare(TemporalVisibilityEquivalenceProbe run, string variant)
    {
        var inputs = new TemporalVisibilityEquivalenceInputs(2560, 1440, 2560UL * 7919 + 1440);
        using var textures = new TemporalVisibilityEquivalenceProbe.Textures(run.Device, inputs);
        var result = run.Run(textures, new Vector2(2560, 1440), new(-0.375f, -0.055555552f),
            new(0.25f, -0.3888889f), 1, expectedDecisionVariant: variant);
        long written = 0, fast = 0, decisions = 0, changes = 0, paths = 0;
        for (int i = 0; i < result.Centre.Length; i++)
        {
            ulong flags = TemporalVisibilityEquivalenceProbe.Combine(result, i);
            if ((flags & (1UL << (int)Flag.Written)) != 0) written++;
            if ((flags & (1UL << (int)Flag.ReportedFast)) != 0) fast++;
            if ((flags & ((1UL << (int)Flag.DecisionMismatch) | (1UL << (int)Flag.ValidityMismatch))) != 0) decisions++;
            if ((flags & (1UL << (int)Flag.ChangeMismatch)) != 0) changes++;
            if ((flags & (1UL << (int)Flag.ReportedPathMismatch)) != 0) paths++;
        }
        output.WriteLine($"{run.Device.Backend}: {variant}: "
            + $"{result.Centre.Length} cases, decisions {decisions}, change bits {changes}, paths {paths}");
        Assert.Equal(result.Centre.LongLength, written);
        Assert.True(fast > 0);
        return (decisions, changes, paths);
    }
}
