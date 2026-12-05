using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

/// <summary>Counts in a temporal program's compiled SPIR-V: the <c>NoContraction</c> decorations <c>precise</c> leaves,
/// and the lock release's barriers, each an <c>OpBitwiseOr</c> of a value with <c>Sizes.x</c>'s bits shifted right by
/// 31.</summary>
internal static class TemporalLockReleaseSpirv
{
    /// <summary>The barriers one lock release compiles to, one per <c>temporalOrdered</c> call.</summary>
    internal const int BarriersPerRelease = 12;

    /// <summary>The detail history programs that include the release, written out rather than discovered. Its
    /// classifications carry the accumulation's text but keep only validity, so their unused lock compiles away. Its
    /// resolve, debug view and count probe evaluate the lock twice, for the candidate prefix and for the history the
    /// pixel takes, so each compiles two releases.</summary>
    internal static readonly string[] DetailIncluders =
    [
        "TemporalDetailClassify", "TemporalDetailClassifyHalf", "TemporalDetailClassifyStore", "TemporalDetailClassifyStoreHalf",
        "TemporalDetailResolve", "TemporalDetailResolveHalf", "TemporalDetailDebug", "TemporalDetailDebugHalf",
        "TemporalDetailProbe", "TemporalDetailProbeHalf",
    ];

    /// <summary>The lock releases a program compiles: none in the detail classification, two in a detail history
    /// program that evaluates the lock for its candidate prefix, one in every other includer.</summary>
    internal static int Releases(string programName) => !DetailIncluders.Contains(programName) ? 1
        : programName.Contains("Classify", StringComparison.Ordinal) ? 0 : 2;

    const int OpTypeInt = 21, OpConstant = 43, OpDecorate = 71, OpShiftRightLogical = 194, OpBitwiseOr = 197;
    const int NoContraction = 42;

    internal static byte[] Fragment(string glsl) => SpirvFrontEnd.ToSpirv(glsl, GpuShaderStages.Fragment, "lock release count");

    /// <summary>Result IDs with an explicit NoContraction decoration.</summary>
    internal static IEnumerable<uint> NoContractions(IEnumerable<Instruction> instructions)
        => instructions.Where(i => i.Op == OpDecorate && i.Words[2] == NoContraction).Select(i => i.Words[1]);

    /// <summary>Every OpBitwiseOr in a fragment program's module.</summary>
    internal static int BitwiseOrs(byte[] spirv) => Instructions(spirv).Count(i => i.Op == OpBitwiseOr);

    /// <summary>The OpBitwiseOr whose operand is an unsigned 32-bit shift right by the constant 31.</summary>
    internal static int Barriers(byte[] spirv)
    {
        var instructions = Instructions(spirv).ToList();
        var unsigned = instructions.Where(i => i.Op == OpTypeInt && i.Words[2] == 32 && i.Words[3] == 0)
            .Select(i => i.Words[1]).ToHashSet();
        var thirtyOne = instructions.Where(i => i.Op == OpConstant && unsigned.Contains(i.Words[1]) && i.Words[3] == 31)
            .Select(i => i.Words[2]).ToHashSet();
        var shifts = instructions.Where(i => i.Op == OpShiftRightLogical && thirtyOne.Contains(i.Words[4]))
            .Select(i => i.Words[2]).ToHashSet();
        return instructions.Count(i => i.Op == OpBitwiseOr && (shifts.Contains(i.Words[3]) || shifts.Contains(i.Words[4])));
    }

    internal readonly record struct Instruction(int Op, uint[] Words);

    internal static IEnumerable<Instruction> Instructions(byte[] spirv)
    {
        for (int offset = 20; offset < spirv.Length;)
        {
            uint word = BitConverter.ToUInt32(spirv, offset);
            int count = (int)(word >> 16);
            if (count <= 0) throw new InvalidOperationException($"a zero-length SPIR-V instruction at byte {offset}");
            var words = new uint[count];
            for (int k = 0; k < count; k++) words[k] = BitConverter.ToUInt32(spirv, offset + k * 4);
            yield return new Instruction((int)(word & 0xffff), words);
            offset += count * 4;
        }
    }
}

/// <summary>Checks the bundled temporal lock release's arithmetic and its twelve barriers per call.</summary>
public sealed class TemporalLockReleaseCompiledTests
{
    static readonly string[] Includers = new string[]
    {
        "TemporalResolve", "TemporalResolveHalf", "TemporalAccumulate", "TemporalAccumulateHalf",
        "TemporalAccumulateAtDisplaySize", "TemporalAccumulateAtDisplaySizeHalf", "TemporalCountProbe",
        "TemporalCountProbeHalf", "TemporalDebugView", "TemporalDebugViewHalf",
    }.SelectMany(name => new[] { name, name + "FullyLit" }).Concat(TemporalLockReleaseSpirv.DetailIncluders).ToArray();

    static IEnumerable<ShippedGraphicsProgram> Temporal() => HistoricalTemporalVisibilityPrograms.GraphicsPrograms()
        .Where(p => p.Name.Contains("Temporal", StringComparison.Ordinal));

    [Fact]
    public void ExactlyTheCheckedAndFullyLitIncludersCarryTheLockRelease()
    {
        string[] including = HistoricalTemporalVisibilityPrograms.GraphicsPrograms()
            .Where(p => p.FragmentGlsl.Contains(ShaderSources.TemporalLockReleaseGlsl, StringComparison.Ordinal))
            .Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(Includers.Order(StringComparer.Ordinal), including);
        Assert.DoesNotContain("temporalOrdered", ShaderSources.TemporalPrepareFrag, StringComparison.Ordinal);
    }

    [Fact]
    public void BundledBarrierRosterCoversEveryShippedTemporalProgram()
    {
        var bundle = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For("KhaozEngine.Render3D"));
        var shipped = bundle.Programs.Where(program => program.Id.StartsWith("temporal.", StringComparison.Ordinal))
            .Select(program => (program.Id, program.Variant)).Order();
        var expected = ((IEnumerable<object[]>)BundledPrograms).Select(row => ((string)row[0], (string)row[1])).Order();
        Assert.Equal(expected, shipped);
    }

    [Fact]
    public void NoShippedTemporalGlslIsPrecise()
    {
        Assert.True(Temporal().Count() >= Includers.Length + 1);
        foreach (ShippedGraphicsProgram program in Temporal())
        {
            Assert.DoesNotMatch(@"\bprecise\b", program.VertexGlsl);
            Assert.True(!Regex.IsMatch(program.FragmentGlsl, @"\bprecise\b"), $"{program.Name} still writes precise");
        }
    }

    public static TheoryData<string, string, int> BundledPrograms
    {
        get
        {
            var rows = new TheoryData<string, string, int>();
            foreach (string id in new[] { "resolve", "accumulate", "accumulate-display", "debug", "probe" })
            {
                rows.Add("temporal." + id, "checked", 1);
                rows.Add("temporal." + id, "certified", 1);
            }
            foreach (string id in new[] { "detail-resolve", "detail-debug", "detail-probe" })
                rows.Add("temporal." + id, "", 2);
            foreach (string id in new[] { "prepare", "depth-store", "depth-visibility-store", "sharpen",
                "detail-classify", "detail-classify-store", "detail-update" })
                rows.Add("temporal." + id, "", 0);
            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(BundledPrograms))]
    public void BundledTemporalSpirvRestrictsContractionOnlyInTheLanczosDenominator(string id, string variant, int releases)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        Assert.Empty(TemporalLockReleaseSpirv.NoContractions(TemporalLockReleaseSpirv.Instructions(program.Vertex.Spirv.ToArray())));
        var fragment = TemporalLockReleaseSpirv.Instructions(program.Fragment.Spirv.ToArray()).ToArray();
        const int opConstant = 43, opFMul = 133, opFDiv = 136;
        uint piBits = BitConverter.SingleToUInt32Bits(MathF.PI);
        var pi = fragment.Where(i => i.Op == opConstant && i.Words.Length == 4 && i.Words[3] == piBits)
            .Select(i => i.Words[2]).ToHashSet();
        var angles = fragment.Where(i => i.Op == opFMul && (pi.Contains(i.Words[3]) || pi.Contains(i.Words[4])))
            .Select(i => i.Words[2]).ToHashSet();
        var divisors = fragment.Where(i => i.Op == opFDiv).Select(i => i.Words[4]).ToHashSet();
        var angleSquares = fragment.Where(i => i.Op == opFMul && i.Words[3] == i.Words[4]
            && angles.Contains(i.Words[3]) && divisors.Contains(i.Words[2])).ToArray();
        int expectedSquares = releases == 0 ? 0 : 4;
        uint[] decorations = TemporalLockReleaseSpirv.NoContractions(fragment).Order().ToArray();
        Assert.Equal(expectedSquares * 2, decorations.Length);
        Assert.Equal(expectedSquares, angleSquares.Length);
        Assert.Equal(expectedSquares, angleSquares.Select(i => i.Words[3]).Distinct().Count());
        Assert.Equal(angleSquares.SelectMany(i => new[] { i.Words[2], i.Words[3] }).Distinct().Order(),
            decorations);
    }

    [Theory]
    [MemberData(nameof(BundledPrograms))]
    public void BundledTemporalTargetsKeepTheReleaseBarriersAndDefaultPrecision(string id, string variant, int releases)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        foreach (var stage in new[] { program.Vertex, program.Fragment })
        {
            Assert.DoesNotMatch(@"\bprecise\b", stage.Hlsl);
            Assert.DoesNotMatch(@"\bspvF[A-Z]\w*", stage.Msl);
        }
        Assert.Equal(TemporalLockReleaseSpirv.BarriersPerRelease * releases,
            TemporalLockReleaseSpirv.Barriers(program.Fragment.Spirv.ToArray()));
    }

    [Fact]
    public void HistoricalShippedDKeepsItsContractionControls()
    {
        string shippedD = TemporalVisibilityFrozenD.ToShippedD(ShaderSources.TemporalAccumulateFrag);
        byte[] fragment = TemporalLockReleaseSpirv.Fragment(shippedD);
        Assert.NotEmpty(TemporalLockReleaseSpirv.NoContractions(TemporalLockReleaseSpirv.Instructions(fragment)));
        Assert.Matches(@"\bprecise\b", SpirvCrossCompile.GlslPairToHlsl(ShaderSources.FullscreenVert, shippedD,
            "shipped D").FragmentSource);
        Assert.Matches(@"\bspvF[A-Z]\w*", SpirvCrossCompile.VertexFragmentToMsl(
            SpirvFrontEnd.ToSpirv(ShaderSources.FullscreenVert, GpuShaderStages.Vertex, "shipped D"),
            fragment, "shipped D").FragmentSource);
    }

    [Fact]
    public void TheBarrierFreeBundleCompilesNoBarrier()
        => Assert.Equal(0, TemporalLockReleaseSpirv.Barriers(
            TemporalDetailFixturePrograms.Get("no-barriers-accumulate").Fragment.Spirv.ToArray()));
}
