using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class BundledFragmentDerivativeTests
{
    static readonly Lazy<GpuShaderBundle> TestBundle = new(() =>
        GpuShaderBundle.FromAssembly(typeof(BundledFragmentDerivativeTests).Assembly));

    static readonly HashSet<string> CheckedFamilies = BundledRender3DFragmentKeys.All()
        .Where(key => key.Discards).Select(key => Family(key.Id)).Concat(["ground", "temporal"]).ToHashSet(StringComparer.Ordinal);

    public static IEnumerable<object[]> GroundKeys()
        => BundledRender3DFragmentKeys.GroundKeys().Select(key => new object[] { key.Id, key.Variant });

    internal static IReadOnlyList<string> FoliageCasterIds => BundledRender3DFragmentKeys.FoliageCasterIds;

    internal static IEnumerable<(string Id, string Variant)> FoliageKeys() => BundledRender3DFragmentKeys.FoliageKeys();

    public static IEnumerable<object[]> FragmentKeys()
        => BundledRender3DFragmentKeys.All().Where(key => ChecksDerivatives(key.Id))
            .Select(key => new object[] { key.Id, key.Variant });

    [Fact]
    public void RosterCoversGroundTemporalAndEveryFragmentFamilyThatDiscards()
    {
        var bundle = (GpuShaderBundle)Render3DShaderBundle.Source;
        var actual = bundle.Programs.Where(program => ChecksDerivatives(program.Id))
            .Select(program => (program.Id, program.Variant));
        Assert.Equal(FragmentKeys().Select(row => ((string)row[0], (string)row[1])).Order(), actual.Order());
    }

    [Theory, MemberData(nameof(FragmentKeys))]
    [InlineData("landing12Graphics.outline-composite", "")]
    [InlineData("landing12Graphics.outline-rigid-full", "")]
    [InlineData("landing12Graphics.outline-rigid-visible", "")]
    [InlineData("landing12Graphics.outline-skinned-full", "")]
    [InlineData("landing12Graphics.outline-skinned-visible", "")]
    public void FragmentDerivativesRequireUniformExecution(string id, string variant)
    {
        var program = id.StartsWith("landing12Graphics.", StringComparison.Ordinal)
            ? TestBundle.Value.Get(id, variant) : Render3DShaderBundle.Get(id, variant);
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(program);
    }

    [Theory]
    [InlineData("decision", "")]
    [InlineData("decision", "previousLoads")]
    [InlineData("decision", "depthLoads")]
    [InlineData("decision", "historyLoads")]
    [InlineData("decision", "currentGather")]
    [InlineData("decision", "allLoads")]
    [InlineData("decision", "currentGatherHistoryLoads")]
    [InlineData("decision", "currentDepthLoads")]
    [InlineData("decision", "currentPreviousLoads")]
    [InlineData("decision", "currentLoads")]
    [InlineData("gather", "")]
    [InlineData("math", "")]
    [InlineData("case", "")]
    [InlineData("classifier", "")]
    [InlineData("unruled", "")]
    [InlineData("decisionSlow", "")]
    [InlineData("mask", "")]
    [InlineData("lock", "")]
    [InlineData("release", "")]
    public void TemporalFixtureDerivativesRequireUniformExecution(string role, string variant)
    {
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(TemporalVisibilityProbePrograms.Program(role, variant));
    }

    public static IEnumerable<object[]> FineFixtureKeys()
    {
        yield return ["transport", ""];
        yield return ["classify-export", ""];
        yield return ["children", ""];
        yield return ["result", ""];
        yield return ["motion-display", "checked"];
        yield return ["motion-display", "certified"];
        yield return ["motion-fine", ""];
        foreach (string role in new[] { "paths-resolve", "paths-accumulate", "paths-accumulate-display" })
        {
            yield return [role, "reasons"];
            yield return [role, "decision"];
            yield return [role, "footprint"];
        }
        foreach (string role in new[] { "no-barriers-resolve", "no-barriers-accumulate", "no-barriers-accumulate-display" })
            yield return [role, ""];
        foreach (string role in new[] { "shimmer-resolve", "shimmer-accumulate", "shimmer-accumulate-display", "shimmer-debug" })
            yield return [role, ""];
        yield return ["resolve", "nearest"];
        yield return ["resolve", "markers"];
        yield return ["update", "copy-up"];
        foreach (string pass in new[] { "classify", "classify-store", "resolve", "transport", "motion-fine", "debug", "probe" })
            foreach (string gate in new[] { "narrower", "wider", "original", "marks-only" })
                yield return [pass, gate];
    }

    [Fact]
    public void FineFixtureRosterCoversAllCompiledVariants()
    {
        var actual = TemporalDetailFixturePrograms.Bundle.Programs
            .Where(program => program.Id.StartsWith(TemporalDetailFixturePrograms.Prefix, StringComparison.Ordinal))
            .Select(program => (program.Id, program.Variant));
        Assert.Equal(FineFixtureKeys().Select(row => (TemporalDetailFixturePrograms.Prefix + (string)row[0], (string)row[1])).Order(),
            actual.Order());
    }

    [Theory, MemberData(nameof(FineFixtureKeys))]
    public void FineFixtureDerivativesRequireUniformExecution(string pass, string variant)
    {
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(TemporalDetailFixturePrograms.Get(pass, variant));
    }

    static bool ChecksDerivatives(string id) => CheckedFamilies.Contains(Family(id));

    static string Family(string id) => id.Split('.', 2)[0];
}
