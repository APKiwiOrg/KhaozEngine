using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class TemporalVisibilityCostProgramsTests
{
    [Theory]
    [InlineData("resolve")]
    [InlineData("accumulate")]
    [InlineData("accumulate-display")]
    public void TheBarrierFreeBundleRemovesExactlyTwelveCompiledOrs(string role)
    {
        var ordered = Render3DShaderBundle.Get("temporal." + role, "certified");
        var barrierFree = TemporalDetailFixturePrograms.Get("no-barriers-" + role);
        Assert.Equal(ordered.Bindings.ToArray(), barrierFree.Bindings.ToArray());
        Assert.Equal(TemporalLockReleaseSpirv.BarriersPerRelease,
            TemporalLockReleaseSpirv.BitwiseOrs(ordered.Fragment.Spirv.ToArray())
            - TemporalLockReleaseSpirv.BitwiseOrs(barrierFree.Fragment.Spirv.ToArray()));
    }

    [Theory]
    [InlineData("resolve")]
    [InlineData("accumulate")]
    [InlineData("accumulate-display")]
    public void BundledBarrierFreeRolesRejectAReleaseBearingPayload(string role)
    {
        var diagnostic = TemporalDetailFixturePrograms.Get("no-barriers-" + role);
        var ordered = TemporalDxbcCapture.Program("temporal." + role, "certified");
        Assert.Empty(TemporalBundledSpirv.Inspect(diagnostic, diagnostic.Fragment.Spirv.Span));
        Assert.Contains(TemporalBundledSpirv.Failure.LockBarriers,
            TemporalBundledSpirv.Inspect(diagnostic, ordered.Fragment.Spirv.Span));
        Assert.Contains(TemporalActiveDxbc.Failure.BarrierCount,
            TemporalActiveDxbc.Inspect(diagnostic, TemporalDxbcCapture.LoadFragment(ordered.Id, ordered.Variant)));
    }

    /// <summary>The decomposition keeps only the variants the renderer's fragment source hook can express.</summary>
    [Fact]
    public void TheDecompositionRunsOnlyHookRewrites()
    {
        Assert.Equal(["V0 shipped", "V1 check removed", "V3 D", "V6 no check, identity barriers"],
            Array.ConvertAll(TemporalVisibilityCostDecompositionCostPerfGpuTests.Variants, v => v.Label));
        Assert.Null(TemporalVisibilityCostDecompositionCostPerfGpuTests.Variants[0].Programs);
    }
}
