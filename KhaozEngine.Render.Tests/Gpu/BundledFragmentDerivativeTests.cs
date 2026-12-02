using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class BundledFragmentDerivativeTests
{
    static readonly GpuShaderBundle Bundle = GpuShaderBundle.FromAssembly(typeof(Scene3D).Assembly);

    public static IEnumerable<object[]> GroundKeys()
    {
        foreach (string material in new[] { "splat", "tile", "relief", "relief-hex" })
        {
            foreach (string variant in new[] { "", "visibility3", "ambient3", "visibility3-ambient4" })
                yield return [$"ground.{material}", variant];
            foreach (string variant in new[] { "", "visibility4", "ambient4", "visibility4-ambient5" })
                yield return [$"ground.{material}-motion", variant];
        }
    }

    public static IEnumerable<object[]> FragmentKeys()
    {
        foreach (var key in GroundKeys())
            yield return key;
        yield return ["outline.silhouette", ""];
        yield return ["outline.silhouette", "visibility3"];
        yield return ["outline.silhouette-motion", ""];
        yield return ["outline.silhouette-motion", "visibility4"];
        yield return ["outline.rigid-full", ""];
        yield return ["outline.rigid-visible", ""];
        yield return ["outline.skinned-full", ""];
        yield return ["outline.skinned-visible", ""];
        yield return ["outline.composite", ""];
        foreach (string id in new[] { "temporal.resolve", "temporal.accumulate", "temporal.accumulate-display",
            "temporal.debug", "temporal.probe" })
        {
            yield return [id, "checked"];
            yield return [id, "certified"];
        }
        yield return ["temporal.prepare", ""];
        yield return ["temporal.depth-store", ""];
        yield return ["temporal.depth-visibility-store", ""];
        yield return ["temporal.detail-classify", ""];
        yield return ["temporal.detail-classify-store", ""];
        yield return ["temporal.detail-resolve", ""];
        yield return ["temporal.detail-update", ""];
        yield return ["temporal.detail-debug", ""];
        yield return ["temporal.detail-probe", ""];
        yield return ["temporal.sharpen", ""];
        yield return ["water.bounded", ""];
        yield return ["water.caustic-field", ""];
        yield return ["water.caustic-sheet", ""];
        yield return ["water.caustic-subtract", ""];
        yield return ["water.clipmap", ""];
        yield return ["water.clipmap-triangle", ""];
        yield return ["water.surface", ""];
        yield return ["water.triangle", ""];
    }

    [Fact]
    public void RosterCoversGroundOutlineTemporalAndWater()
    {
        var actual = Bundle.Programs
            .Where(program => program.Id.StartsWith("ground.", StringComparison.Ordinal)
                || program.Id.StartsWith("outline.", StringComparison.Ordinal)
                || program.Id.StartsWith("temporal.", StringComparison.Ordinal)
                || program.Id.StartsWith("water.", StringComparison.Ordinal))
            .Select(program => (program.Id, program.Variant));
        Assert.Equal(FragmentKeys().Select(row => ((string)row[0], (string)row[1])).Order(), actual.Order());
    }

    [Theory, MemberData(nameof(FragmentKeys))]
    public void FragmentDerivativesRequireUniformExecution(string id, string variant)
    {
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(Render3DShaderBundle.Get(id, variant));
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
}
