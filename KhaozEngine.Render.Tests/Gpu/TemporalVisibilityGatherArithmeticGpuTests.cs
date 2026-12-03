using System;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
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
    [Theory]
    [InlineData("currentGather", "")]
    [InlineData("currentGatherHistoryLoads", "historyLoads")]
    public void CurrentGatherControlsChangeOnlyTheMetalCurrentRead(string variant, string loadVariant)
    {
        var currentLoads = TemporalVisibilityProbePrograms.Program("decision", loadVariant);
        var currentGather = TemporalVisibilityProbePrograms.Program("decision", variant);
        Assert.Equal(currentLoads.Fragment.Spirv.ToArray(), currentGather.Fragment.Spirv.ToArray());
        Assert.Equal(currentLoads.Fragment.Hlsl, currentGather.Fragment.Hlsl);
        string metal = currentGather.Fragment.Msl;
        Assert.Equal(4, CountCurrentGathers(metal));
        Assert.Equal(0, CountCurrentGathers(currentLoads.Fragment.Msl));
        Assert.Equal(4, CountGatherSites(metal) - CountGatherSites(currentLoads.Fragment.Msl));
    }

    static string? GatherHelper(string source)
    {
        Match function = Regex.Match(source, @"(?m)^float4\s+(?<helper>\w+)\(texture2d<[^>]+>\s+(?<texture>\w+),"
            + @"[^\n]*\)\s*\{[^}]*\(\k<texture>\)\.gather\(");
        return function.Success ? function.Groups["helper"].Value : null;
    }

    static int CountGatherSites(string source) => GatherHelper(source) is { } helper
        ? Regex.Matches(source, @"\b" + Regex.Escape(helper) + @"\(").Count - 1 : 0;

    static int CountCurrentGathers(string source)
    {
        if (GatherHelper(source) is not { } gather) return 0;
        var currentReaders = Regex.Matches(source,
                @"\b(?<reader>\w+)\(\s*\(&\w+\)->KeyShadowVisibility(?:_\d+)?\s*,")
            .Select(call => call.Groups["reader"].Value).Distinct(StringComparer.Ordinal);

        int sites = 0;
        foreach (string reader in currentReaders)
        {
            Match definition = Regex.Match(source, @"(?m)^\w+\s+" + Regex.Escape(reader)
                + @"\(texture2d<[^>]+>\s+(?<texture>\w+),[^\n]*\)\s*\{(?<body>[^}]*)\}");
            if (!definition.Success) continue;
            string texture = Regex.Escape(definition.Groups["texture"].Value);
            sites += Regex.Matches(definition.Groups["body"].Value,
                @"\b" + Regex.Escape(gather) + @"\(\s*" + texture + @"\s*,").Count;
        }
        return sites;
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
