using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

/// <summary>The positive-zero shortcut is exact, including finite overflow, signed zeros and non-finite inputs.
/// The production twin deliberately retains the original ordered arithmetic.</summary>
public sealed class TemporalLockZeroBypassTests
{
    const string HlslReleaseCall = @"\btemporalReleaseLock_\d+\s*\(";

    public static IEnumerable<object[]> ReleasePrograms() => HistoricalTemporalVisibilityPrograms.GraphicsPrograms()
        .Where(p => p.FragmentGlsl.Contains(ShaderSources.TemporalLockReleaseGlsl, StringComparison.Ordinal))
        .Select(p => new object[] { p.Name });

    [Fact]
    public void ReleaseDiscoveryCoversEveryTemporalAccumulationEntry()
    {
        string[] expected =
        [
            "TemporalResolve", "TemporalResolveHalf", "TemporalAccumulate", "TemporalAccumulateHalf",
            "TemporalDebugView", "TemporalDebugViewHalf", "TemporalCountProbe", "TemporalCountProbeHalf",
            "TemporalAccumulateAtDisplaySize", "TemporalAccumulateAtDisplaySizeHalf",
        ];
        Assert.Equal(expected.SelectMany(name => new[] { name, name + "FullyLit" })
                .Concat(TemporalLockReleaseSpirv.DetailIncluders).OrderBy(name => name, StringComparer.Ordinal),
            ReleasePrograms().Select(row => (string)row[0]).OrderBy(name => name, StringComparer.Ordinal));
        foreach (var program in HistoricalTemporalVisibilityPrograms.GraphicsPrograms()
            .Where(p => p.FragmentGlsl.Contains(ShaderSources.TemporalLockReleaseGlsl, StringComparison.Ordinal)))
            Assert.StartsWith("#version 450\n#extension GL_EXT_control_flow_attributes : require\n", program.FragmentGlsl,
                StringComparison.Ordinal);
    }

    [Fact]
    public void TheReleaseCallIsOnlyInTheQualifiedFallback()
    {
        string call = TemporalLockZeroBypass.CallSite;
        Assert.Contains("float releaseEdgeMotion = ownReprojected && useHistory ? 0.0 : edgeMotion;", call,
            StringComparison.Ordinal);
        Assert.Matches(@"if \(floatBitsToUint\(lockValue\) != 0u\s*\|\|", call);
        Assert.Contains("[[dont_flatten]] if (floatBitsToUint(lockValue)", call, StringComparison.Ordinal);
        foreach (string argument in new[] { "motionPixels", "reactive", "releaseEdgeMotion" })
            Assert.Contains($"(floatBitsToUint({argument}) & 0x7f800000u) == 0x7f800000u", call,
                StringComparison.Ordinal);
        Assert.Matches(@"\) \{\s*lockValue = temporalReleaseLock\(lockValue, motionPixels, reactive, releaseEdgeMotion\);\s*\}", call);
        Assert.Single(Regex.Matches(call, @"temporalReleaseLock\("));
        // No assignment on the bypass branch. Its incoming +0 bits survive untouched.
        Assert.Equal(2, Regex.Matches(call, @"\b(?:releaseEdgeMotion|lockValue) = ").Count);
    }

    [Theory]
    [MemberData(nameof(TemporalLockReleaseCompiledTests.BundledPrograms), MemberType = typeof(TemporalLockReleaseCompiledTests))]
    public void EveryCompiledReleaseKeepsAllTwelveBarriersInsideOneFallbackBranch(string id, string variant, int releases)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        Assert.Equal(releases, TemporalArtifactRoles.Work(program).Releases);
        var failures = TemporalBundledSpirv.Inspect(program, program.Fragment.Spirv.Span);
        Assert.DoesNotContain(TemporalBundledSpirv.Failure.LockBarriers, failures);
        Assert.DoesNotContain(TemporalBundledSpirv.Failure.LockGuard, failures);
    }

    [Theory]
    [MemberData(nameof(TemporalLockReleaseCompiledTests.BundledPrograms), MemberType = typeof(TemporalLockReleaseCompiledTests))]
    public void EveryReleaseEmitsAnHlslBranchAroundAllTwelveBarriers(string id, string variant, int releases)
    {
        string hlsl = Render3DShaderBundle.Get(id, variant).Fragment.Hlsl;
        AssertHlslReleaseBranches(hlsl, releases, hinted: true);
    }

    [Fact]
    public void UnhintedLockControlOmitsTheHlslBranchHint()
    {
        var bundle = GpuShaderBundle.FromAssembly(typeof(TemporalLockZeroBypassTests).Assembly);
        var unhinted = bundle.Get("temporalVisibilityProbe.lock-unhinted");
        var hinted = bundle.Get("temporalVisibilityProbe.lock");
        Assert.Equal(hinted.Bindings.ToArray(), unhinted.Bindings.ToArray());
        AssertHlslReleaseBranches(hinted.Fragment.Hlsl, 1, hinted: true);
        AssertHlslReleaseBranches(unhinted.Fragment.Hlsl, 1, hinted: false);
        Assert.DoesNotContain("[branch]", unhinted.Fragment.Hlsl, StringComparison.Ordinal);
    }

    static void AssertHlslReleaseBranches(string hlsl, int releases, bool hinted)
    {
        // Fine calls the same guarded lock helper from its candidate and history paths.
        int fineCalls = Regex.Matches(hlsl, @"=\s*detailEvaluateLock_\d+\s*\(").Count;
        Assert.Equal(releases == 2 ? releases : 0, fineCalls);
        int guardedCalls = Math.Min(releases, 1);
        var calls = Regex.Matches(hlsl, @"=\s*" + HlslReleaseCall);
        Assert.Equal(guardedCalls, calls.Count);
        var branches = Regex.Matches(hlsl, @"(?<hint>\[branch\]\s+)?\bif\s*\([^{}]*\)\s*\{\s*\w+\s*=\s*" + HlslReleaseCall);
        Assert.Equal(guardedCalls, branches.Count);
        Assert.All(branches, branch => Assert.Equal(hinted, branch.Groups["hint"].Success));
        if (releases == 0) return;

        var release = Assert.Single(Regex.Matches(hlsl, @"\bfloat\s+" + HlslReleaseCall + @"[^{}]*\{(?<body>[^{}]*)\}"));
        Assert.Equal(TemporalLockReleaseSpirv.BarriersPerRelease,
            Regex.Matches(release.Groups["body"].Value, @"\bordered_\d+\s*\(").Count);
        Assert.Matches(@"\bfloat\s+ordered_\d+\([^{}]*\)\s*\{\s*return\s+asfloat\([^{}]*?(?<!\|)\|(?!\|)",
            hlsl);
    }

    [Fact]
    public void BypassAndOriginalTwinAgreeOnEveryExceptionalArgumentCombination()
    {
        float[] values = new uint[]
        {
            0, 0x80000000, 1, 0x80000001, 0x007fffff, 0x807fffff, 0x00800000, 0x80800000,
            0x3effffff, 0x3f000000, 0x3f000001, 0x3f7fffff, 0x3f800000, 0x3f800001,
            0x407fffff, 0x40800000, 0x40800001, 0x7effffff, 0x7f000000, 0x7f000001,
            0x7f7ffffe, 0x7f7fffff, 0xff7fffff, 0x7f800000, 0xff800000,
            0x7f800001, 0xff800001, 0x7fc00000, 0xffc00000, 0x7fffffff, 0xffffffff,
        }.Select(BitConverter.UInt32BitsToSingle).ToArray();
        foreach (float value in values)
            foreach (float motion in values)
                foreach (float reactive in values)
                    foreach (float edge in values)
                        Equal(value, motion, reactive, edge);
    }

    [Fact]
    public void ZeroQualificationCoversEveryExponentAndItsMantissaBoundaries()
    {
        foreach (uint sign in new[] { 0u, 0x80000000u })
            for (uint exponent = 0; exponent < 256; exponent++)
                foreach (uint mantissa in new[] { 0u, 1u, 0x3fffffu, 0x7ffffeu, 0x7fffffu })
                {
                    float argument = BitConverter.UInt32BitsToSingle(sign | exponent << 23 | mantissa);
                    bool finite = exponent != 255;
                    Assert.Equal(finite, TemporalLockZeroBypass.Qualifies(0f, argument, 0.25f, 0.5f));
                    Assert.Equal(finite, TemporalLockZeroBypass.Qualifies(0f, 2f, argument, 0.5f));
                    Assert.Equal(finite, TemporalLockZeroBypass.Qualifies(0f, 2f, 0.25f, argument));
                    Assert.False(TemporalLockZeroBypass.Qualifies(-0f, argument, 0f, 0f));
                    Equal(0f, argument, 0.25f, 0.5f);
                    Equal(0f, 2f, argument, 0.5f);
                    Equal(0f, 2f, 0.25f, argument);
                    Equal(-0f, argument, 0f, 0f);
                }
    }

    static void Equal(float value, float motion, float reactive, float edge)
    {
        float original = TemporalResolveMath.ReleaseLock(value, motion, reactive, edge);
        float bypassed = TemporalLockZeroBypass.Qualifies(value, motion, reactive, edge) ? 0f
            : TemporalLockReleaseProbe.Barrier(value, motion, reactive, edge);
        Assert.Equal(BitConverter.SingleToUInt32Bits(original), BitConverter.SingleToUInt32Bits(bypassed));
    }
}
