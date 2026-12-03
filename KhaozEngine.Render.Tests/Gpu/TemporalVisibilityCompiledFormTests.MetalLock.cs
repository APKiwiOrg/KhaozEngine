using System;
using System.Text.RegularExpressions;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class TemporalVisibilityCompiledFormTests
{
    [Fact]
    public void CertifiedMetalReleaseRejectsHoistingWorkOntoTheLockZeroPath()
    {
        var program = Render3DShaderBundle.Get("temporal.resolve", "certified");
        string source = program.Fragment.Msl;
        var gate = Assert.Single(Regex.Matches(source,
            @"(?m)^(?<indent>[ \t]*)if\((?<guard>\w+)\)\s*\{\s*(?<lock>\w+) = (?<release>temporalReleaseLock_\d+\([^\r\n]+\));\s*\}"));
        string indent = gate.Groups["indent"].Value;
        string changed = source.Replace(gate.Value,
            $"{indent}float eagerlyReleased = {gate.Groups["release"].Value};\n"
            + $"{indent}if({gate.Groups["guard"].Value})\n{indent}{{\n"
            + $"{indent}    {gate.Groups["lock"].Value} = eagerlyReleased;\n{indent}}}", StringComparison.Ordinal);

        Assert.Empty(TemporalBundledMetal.Inspect(program, source));
        Assert.Equal([TemporalBundledMetal.Failure.ReleaseGate], TemporalBundledMetal.Inspect(program, changed));
    }

    [Fact]
    public void CertifiedMetalReleaseRejectsChangingTheRoundedProductOrder()
    {
        var program = Render3DShaderBundle.Get("temporal.resolve", "certified");
        string source = program.Fragment.Msl;
        var barrier = Assert.Single(Regex.Matches(source, @"(?<call>ordered_\d+\((?<input>reactive_\d+), widthSign_\d+\)) \* 2\.0f"));
        string changed = source.Replace(barrier.Value, barrier.Groups["input"].Value + " * 2.0f", StringComparison.Ordinal);

        Assert.Empty(TemporalBundledMetal.Inspect(program, source));
        Assert.Equal([TemporalBundledMetal.Failure.ReleaseArithmetic], TemporalBundledMetal.Inspect(program, changed));
    }
}
