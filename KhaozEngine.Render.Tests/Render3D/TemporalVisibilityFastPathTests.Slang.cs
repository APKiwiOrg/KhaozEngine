using System;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;
using static KhaozEngine.Tests.Render3D.TemporalVisibilitySlangSource;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class TemporalVisibilityFastPathTests
{
    const string Cell = @"row([0-3])\.([xyzw])";

    static string LegacyDecision => Compact(ShaderSources.TemporalVisibilityReleasesGlsl);

    [Theory]
    [InlineData("current", "Current", 3)]
    [InlineData("previous", "History", 4)]
    [InlineData("stored", "History", 4)]
    public void SlangFixedReadsMatchLegacyFootprints(string legacyName, string block, int side)
    {
        string generated = Generated;
        Assert.DoesNotMatch(@"\b(?:for|while)\(|\bdo\{|\[", generated);
        string gather = Function(generated, block + "Blockgather" + block);
        string load = Function(generated, block + "Blockload" + block);
        string legacy = LegacyDecision;
        string legacyLoads = Compact(HistoricalTemporalVisibilityGenerator.Generate(false, false, false));

        var expectedGathers = Captures(legacy,
            $@"vec4{legacyName}Gather(\d\d)=textureGather\(sampler2D\(\w+,LinearClamp\),vec2\(\w+\+ivec2\((\d),(\d)\)\)/{legacyName}Size,0\);");
        var actualGathers = Captures(gather,
            @"float4gather(\d\d)=temporalVisibilityGather\(texture,sampler,origin\+int2\((\d),(\d)\),size\);");
        Assert.Equal(4, expectedGathers.Length);
        Assert.Equal(expectedGathers.Select(row => (row[0], row[1], row[2])),
            actualGathers.Select(row => (row[0], row[1], row[2])));

        var expectedComponents = Captures(legacy, $@"float{legacyName}(\d+)=\w+Gather(\d\d)\.([xyzw]);");
        var actualComponents = Captures(gather, $@"block\.{Cell}=gather(\d\d)\.([xyzw]);");
        Assert.Equal(side * side, expectedComponents.Length);
        Assert.Equal(expectedComponents.Select(row => (row[0], row[1], row[2])),
            actualComponents.Select(row => (LegacyCell(row[0], row[1], side), row[2], row[3])));

        var expectedLoads = Captures(legacyLoads, $@"float{legacyName}(\d+)=texelFetch\(sampler2D\(\w+,LinearClamp\),([^;]+),0\)\.r;");
        var actualLoads = Captures(load, $@"block\.{Cell}=texture\.Load\(int3\(([^;]+),0\)\)\.r;");
        Assert.Equal(side * side, expectedLoads.Length);
        Assert.Equal(expectedLoads.Select(row => (row[0], row[1].Replace("ivec2", "int2").Replace("block+", "origin+"))),
            actualLoads.Select(row => (LegacyCell(row[0], row[1], side), LegacyAxes(row[2], "at"))));
        Assert.Equal(expectedGathers.Length, Regex.Matches(gather, @"\btemporalVisibilityGather\(").Count);
        Assert.Equal(expectedLoads.Length, Regex.Matches(load, @"\.Load\(").Count);
    }

    [Fact]
    public void SlangAccumulatesAcceptedSamplesInLegacyOrder()
    {
        string legacy = LegacyDecision;
        string generated = Generated;
        var bits = Captures(legacy, @"boolaccepted(\d)=\(currentMask&(\d+)u\)!=0u;")
            .ToDictionary(row => row[0], row => row[1]);
        var oldCurrent = Captures(legacy, @"if\(accepted(\d)\)\{currentSum\+=current(\d);currentCount\+=1\.0;\}");
        string current = Function(generated, "CurrentAccumulationsumCurrent");
        var newCurrent = Captures(current, $@"if\(\(mask&(\d+)u\)!=0u\)addCurrent\(current,block\.{Cell}\);");
        Assert.Equal(9, oldCurrent.Length);
        Assert.Equal(oldCurrent.Select(row => (bits[row[0]], row[1])),
            newCurrent.Select(row => (row[0], LegacyCell(row[1], row[2], 3))));
        Assert.Equal(oldCurrent.Length, Regex.Matches(current, @"\baddCurrent\(").Count);
        Assert.Equal("current.sum+=value;current.count+=1.0;", Function(Module, "voidaddCurrent"));

        var oldGroups = Captures(legacy, @"if\(accepted(\d)\)\{(if\(held[^;]+;.*?\}\})");
        string history = Function(generated, "HistoryAccumulationsumHistory");
        var newGroups = Captures(history, @"if\(\(mask&(\d+)u\)!=0u\)\{([^{}]+)\}");
        Assert.Equal(9, oldGroups.Length);
        Assert.Equal(oldGroups.Select(row => bits[row[0]]), newGroups.Select(row => row[0]));
        for (int group = 0; group < oldGroups.Length; group++)
        {
            var oldTerms = Captures(oldGroups[group][1],
                @"if\(held(\d\d)\)\{previousSum=fma\(previous(\d\d),([\w.]+)\*([\w.]+),previousSum\);previousWeight=fma\(\3,\4,previousWeight\);");
            var newTerms = Captures(newGroups[group][1],
                $@"if\(held\.{Cell}\)addHistory\(history,previous\.{Cell},([\w.]+),([\w.]+)\);");
            Assert.Equal(4, oldTerms.Length);
            Assert.Equal(oldTerms.Select(row => (row[0], row[1], row[2], row[3])),
                newTerms.Select(row => (LegacyCell(row[0], row[1], 4), LegacyCell(row[2], row[3], 4),
                    LegacyWeight(row[4], 'x'), LegacyWeight(row[5], 'y'))));
        }
        Assert.Equal(36, Regex.Matches(history, @"\baddHistory\(").Count);

        string module = Module;
        const string parameterName = @"([A-Za-z_]\w*)";
        string[] parameters = Assert.Single(Captures(module,
            $@"\bvoidaddHistory\(inoutHistoryAccumulation{parameterName},float{parameterName},float{parameterName},float{parameterName}\)"));
        string steps = Regex.Replace(Function(module, "voidaddHistory"), @"(?<!\.)\b[A-Za-z_]\w*\b", match =>
        {
            int position = Array.IndexOf(parameters, match.Value);
            return position < 0 ? match.Value : $"${position}";
        });
        Assert.Equal("$0.sum=mad($1,$2*$3,$0.sum);$0.weight=mad($2,$3,$0.weight);", steps);
    }

    [Fact]
    public void SlangDepthQualificationMatchesLegacyFiniteAndMaskRules()
    {
        string math = Module;
        string legacyFinite = Function(Compact(TemporalVisibilityFrozenD.VisibilityGlsl), "booltemporalVisibilityFiniteDepth");
        Assert.Equal(legacyFinite.Replace("floatBitsToUint", "asuint", StringComparison.Ordinal),
            Function(math, "booltemporalVisibilityFiniteDepth"));

        string legacyMask = Compact(ShaderSources.TemporalVisibilityMaskGlsl);
        Assert.Equal(Expression(legacyMask, "constuintVisibilityCentreFinite="),
            Expression(math, "constuintVisibilityCentreFinite="));
        string legacyCentre = Function(legacyMask, "uinttemporalVisibilityCurrentMask")
            .Replace("(floatBitsToUint(centreDepth)&0x7f800000u)!=0x7f800000u",
                "temporalVisibilityFiniteDepth(centreDepth)", StringComparison.Ordinal);
        Assert.Equal(legacyCentre, Function(math, "uinttemporalVisibilityCurrentMask"));
        string legacyCurrent = Function(legacyMask, "uinttemporalVisibilityCurrentBit")
            .Replace("booldepthFinite=(floatBitsToUint(depth)&0x7f800000u)!=0x7f800000u;", "", StringComparison.Ordinal)
            .Replace("depthFinite", "temporalVisibilityFiniteDepth(depth)", StringComparison.Ordinal)
            .Replace("currentTolerance", "tolerance", StringComparison.Ordinal)
            .Replace("uint(n)", "index", StringComparison.Ordinal);
        Assert.Equal(legacyCurrent, Function(math, "uinttemporalVisibilityCurrentBit"));

        string legacy = LegacyDecision;
        string held = Function(Generated, "HeldBlockheldHistory");
        var legacySlots = Captures(legacy,
            @"boolheld(\d\d)=temporalVisibilityFiniteDepth\(stored(\d\d)\)&&abs\(stored\2-expectedDepth\)<=previousTolerance;");
        var slangSlots = Captures(held, $@"held\.{Cell}=holdsDepth\(stored\.{Cell},expectedDepth,tolerance\);");
        Assert.Equal(16, legacySlots.Length);
        Assert.Equal(legacySlots.Select(row => (row[0], row[1])),
            slangSlots.Select(row => (LegacyCell(row[0], row[1], 4), LegacyCell(row[2], row[3], 4))));
        Assert.Equal(legacySlots.Length, Regex.Matches(held, @"\bstored\.").Count);
        string legacyHeld = Expression(legacy, "boolheld00=").Replace("stored00", "stored", StringComparison.Ordinal)
            .Replace("expectedDepth", "expected", StringComparison.Ordinal)
            .Replace("previousTolerance", "tolerance", StringComparison.Ordinal);
        Assert.Equal(legacyHeld, Expression(Function(math, "boolholdsDepth"), "return"));
    }

    static string LegacyCell(string row, string component, int side)
    {
        int x = "xyzw".IndexOf(component, StringComparison.Ordinal);
        int y = row[0] - '0';
        return side == 3 ? (3 * y + x).ToString() : $"{x}{y}";
    }

    static string LegacyAxes(string source, string prefix) => source
        .Replace("first", prefix + "0", StringComparison.Ordinal)
        .Replace("middle", prefix + "1", StringComparison.Ordinal)
        .Replace("last", prefix + "2", StringComparison.Ordinal);

    static string LegacyWeight(string source, char axis) => source.Contains("Near", StringComparison.Ordinal)
        ? (axis == 'x' ? "columnNear" : "rowNear") + LegacyAxes(source.Replace($"Near.{axis}", ""), "")
        : LegacyAxes(source, "fraction");
}
