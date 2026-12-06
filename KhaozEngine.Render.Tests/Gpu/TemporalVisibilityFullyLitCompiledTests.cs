using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class TemporalVisibilityFullyLitCompiledTests
{
    public static IEnumerable<object[]> Programs() => HistoricalTemporalVisibilityPrograms.GraphicsPrograms()
        .Where(p => p.Name.EndsWith("FullyLit", StringComparison.Ordinal)).Select(p => new object[] { p.Name });

    [Theory]
    [MemberData(nameof(Programs))]
    public void CertifiedSourcesOmitTheResourcesTheirCompactLayoutsDoNotBind(string name)
    {
        string source = HistoricalTemporalVisibilityPrograms.GraphicsPrograms().Single(p => p.Name == name).FragmentGlsl;
        Assert.DoesNotContain("KeyShadowVisibility", source, StringComparison.Ordinal);
        Assert.DoesNotContain("uniform VisibilityHistory", source, StringComparison.Ordinal);
        Assert.DoesNotContain("temporalVisibilityReleases(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("temporalVisibilityChange(", source, StringComparison.Ordinal);
        Assert.Contains("bool visibilityReleased = false;", source, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void FrozenDRewritesRestoreTheOrdinaryProgramBeforeReplacingItsDecision(string name)
    {
        ShippedGraphicsProgram certified = HistoricalTemporalVisibilityPrograms.GraphicsPrograms().Single(p => p.Name == name);
        ShippedGraphicsProgram ordinary = HistoricalTemporalVisibilityPrograms.GraphicsPrograms()
            .Single(p => p.Name == name[..^"FullyLit".Length]);
        Assert.Equal(TemporalVisibilityFrozenD.ToD(ordinary.FragmentGlsl),
            TemporalVisibilityFrozenD.ToD(certified.FragmentGlsl));
        Assert.Equal(TemporalVisibilityFrozenD.ToShippedD(ordinary.FragmentGlsl),
            TemporalVisibilityFrozenD.ToShippedD(certified.FragmentGlsl));
    }

    [Theory]
    [InlineData("temporal.resolve")]
    [InlineData("temporal.accumulate")]
    [InlineData("temporal.accumulate-display")]
    [InlineData("temporal.debug")]
    [InlineData("temporal.probe")]
    public void CertifiedModulesHaveNoVisibilityReadsDecisionHelperOrGathers(string id)
    {
        var bundle = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For("KhaozEngine.Render3D"));
        GpuShaderProgram program = bundle.Get(id, "certified");
        foreach (string source in new[] { program.Fragment.Msl, program.Fragment.Hlsl })
        {
            Assert.DoesNotContain("KeyShadowVisibility", source, StringComparison.Ordinal);
            Assert.DoesNotContain("VisibilityHistory", source, StringComparison.Ordinal);
            Assert.DoesNotContain("temporalVisibilityReleases", source, StringComparison.Ordinal);
            Assert.DoesNotContain("temporalVisibilityChange(", source, StringComparison.Ordinal);
            Assert.DoesNotContain("stored00", source, StringComparison.Ordinal);
            Assert.DoesNotContain(".gather", source, StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain(TemporalBundledSpirv.Failure.GatherFootprint,
            TemporalBundledSpirv.Inspect(program, program.Fragment.Spirv.Span));
    }
}
