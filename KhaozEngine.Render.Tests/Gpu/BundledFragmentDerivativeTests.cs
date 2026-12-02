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

    internal static IReadOnlyList<string> FoliageCasterIds { get; } =
    [
        "foliage.cascade",
        "foliage.cascade-cutout",
        "foliage.prepared-cascade",
        "foliage.prepared-cascade-cutout",
        "foliage.prepared-point",
    ];

    internal static IEnumerable<(string Id, string Variant)> FoliageKeys()
    {
        foreach (string material in new[] { "lit", "opaque", "prepared-lit", "prepared-opaque" })
        {
            foreach (string variant in new[] { "", "visibility3", "ambient3", "visibility3-ambient4" })
                yield return ($"foliage.{material}", variant);
            foreach (string variant in new[] { "", "visibility4", "ambient4", "visibility4-ambient5" })
                yield return ($"foliage.{material}-motion", variant);
        }
        foreach (string id in FoliageCasterIds)
            yield return (id, "");
    }

    public static IEnumerable<object[]> FragmentKeys()
    {
        foreach (var (id, variant) in FoliageKeys())
            yield return [id, variant];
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
    public void RosterCoversFoliageGroundOutlineAndWater()
    {
        var actual = Bundle.Programs
            .Where(program => program.Id.StartsWith("foliage.", StringComparison.Ordinal)
                || program.Id.StartsWith("ground.", StringComparison.Ordinal)
                || program.Id.StartsWith("outline.", StringComparison.Ordinal)
                || program.Id.StartsWith("water.", StringComparison.Ordinal))
            .Select(program => (program.Id, program.Variant));
        Assert.Equal(FragmentKeys().Select(row => ((string)row[0], (string)row[1])).Order(), actual.Order());
    }

    [Theory, MemberData(nameof(FragmentKeys))]
    public void FragmentDerivativesRequireUniformExecution(string id, string variant)
    {
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(Render3DShaderBundle.Get(id, variant));
    }
}
