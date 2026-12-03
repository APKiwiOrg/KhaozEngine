using System;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class TemporalVisibilityCompiledFormTests
{
    [Theory]
    [InlineData("case int(0): case int(1): { SKIP break; } default: { TAP break; }", 3, 4)]
    [InlineData("case int(0): case int(1): { TAP break; } default: { TAP break; }", 4)]
    [InlineData("case int(0): TAP case int(1): break; default: TAP", 3, 4)]
    [InlineData("case int(0): TAP break;", 3, 4)]
    [InlineData("case int(0): switch(SELECT) { default: break; } default: TAP", 4)]
    [InlineData("case int(0): TAP default: TAP", 4, 5)]
    [InlineData("default: switch(int((READ).x)) { default: SKIP }", 4)]
    [InlineData("case int(0): while(SELECT) { break; } default: TAP", 4)]
    [InlineData("case int(0): do { switch(SELECT) { default: continue; } return HistoryBlock_0(); } while(SELECT); default: TAP", 4)]
    [InlineData("case int(0): return HistoryBlock_0(); default: TAP", 0, 4)]
    public void ActiveMetalFootprintCountsSwitchEntriesAndFallthrough(string arms, params int[] expectedCounts)
    {
        var program = TemporalVisibilityProbePrograms.Program("decision");
        string changed = ReplaceFirstTap(program.Fragment.Msl, "switch(SELECT) { " + arms + " }");
        var failures = TemporalBundledMetal.Inspect(program, changed);
        var flow = new TemporalMetalReadFlow(changed);
        var history = Assert.Single(flow.Calls(@"PreviousKeyShadowVisibility_\d+"));
        int[] counts = flow.ReadPaths(history).Select(path => path.Gathers).Order().ToArray();
        Assert.Equal(expectedCounts, counts);
        if (expectedCounts is [4]) Assert.Empty(failures);
        else Assert.Equal([TemporalBundledMetal.Failure.HistoryGathers], failures);
    }

    [Theory]
    [InlineData("goto done; done: TAP")]
    [InlineData("named: TAP")]
    [InlineData("discard_fragment(); TAP")]
    [InlineData("if constexpr(true) { TAP }")]
    [InlineData("for(auto lane : SELECT) { TAP }")]
    public void ActiveMetalFootprintRefusesUnmodeledStatements(string statements)
    {
        var program = TemporalVisibilityProbePrograms.Program("decision");
        var failures = TemporalBundledMetal.Inspect(program, ReplaceFirstTap(program.Fragment.Msl, statements));
        Assert.Contains(TemporalBundledMetal.Failure.UnmodeledControlFlow, failures);
    }

    static string ReplaceFirstTap(string source, string statements)
    {
        var first = Regex.Match(source, @"(?m)^[ \t]*float4 (?<tap>gather00_\d+) = (?<call>temporalVisibilityGather_\d+\([^\n]+);");
        Assert.True(first.Success);
        string tap = first.Groups["tap"].Value;
        string call = first.Groups["call"].Value;
        string origin = Regex.Match(call, @"\b(origin_\d+)\b").Groups[1].Value;
        Assert.NotEmpty(origin);
        return source.Replace(first.Value, $"    float4 {tap} = float4(0);\n    " + statements
            .Replace("SELECT", origin + ".x", StringComparison.Ordinal)
            .Replace("READ", call, StringComparison.Ordinal)
            .Replace("TAP", $"{tap} = {call};", StringComparison.Ordinal)
            .Replace("SKIP", $"{tap} = float4(0);", StringComparison.Ordinal), StringComparison.Ordinal);
    }
}
