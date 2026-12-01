using System;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Emitted MSL ends the fragment at a discard, KhaozEngine #1411. Without it, stale memory reached every
/// colour attachment of discarded pixels on Apple GPUs. InteriorCutGpuTests is the device-backed regression.</summary>
public sealed class MslDiscardTerminationTests
{
    const string Helper = "void cut() { discard_fragment(); }\n";

    [Theory]
    [InlineData("fragment main0_out main0(main0_in in [[stage_in]])\n{\n    main0_out out = {};\n    if (a) { discard_fragment(); }\n    return out;\n}\n",
        "{ discard_fragment(); return out; }")]
    [InlineData("fragment void main0(main0_in in [[stage_in]])\n{\n    if (a) { discard_fragment(); }\n}\n",
        "{ discard_fragment(); return; }")]
    public void EntryPointDiscardReturnsAndHelpersAreLeftAlone(string entry, string terminated)
    {
        string applied = MslDiscardTermination.Apply(Helper + entry);
        Assert.StartsWith(Helper, applied, StringComparison.Ordinal);
        Assert.Contains(terminated, applied, StringComparison.Ordinal);
    }

    [Fact]
    public void SourceWithoutAFragmentEntryIsUnchanged()
    {
        const string vertex = "vertex main0_out main0(main0_in in [[stage_in]])\n{\n    discard_fragment();\n}\n";
        Assert.Equal(vertex, MslDiscardTermination.Apply(vertex));
    }

    [Fact]
    public void PulledPointShadowDiscardsEndTheFragmentEntryPoint()
    {
        const string name = "pulled point shadow";
        var options = new GpuShaderCompileOptions(PreciseMath: true);
        string msl = SpirvCrossCompile.VertexFragmentToMsl(
            SpirvFrontEnd.ToSpirv(ShaderSources.CoveragePointVert, GpuShaderStages.Vertex, name, options),
            SpirvFrontEnd.ToSpirv(ShaderSources.PointShadowRigidFrag, GpuShaderStages.Fragment, name),
            name, options).FragmentSource;
        int entry = msl.IndexOf(" main0(", StringComparison.Ordinal);
        int total = Count(msl, "discard_fragment();");
        Assert.True(entry >= 0);
        Assert.True(total > 0);
        Assert.Equal(0, Count(msl[..entry], "discard_fragment();"));
        Assert.Equal(total, Count(msl, "{ discard_fragment(); return"));
    }

    [Theory]
    [InlineData("foliage.cascade-cutout")]
    [InlineData("foliage.prepared-cascade-cutout")]
    [InlineData("foliage.prepared-point")]
    public void BundledCasterDiscardsReturnFromTheFragmentEntry(string id)
    {
        var fragment = Render3DShaderBundle.Get(id).Fragment;
        const string discard = "discard_fragment();";
        int entry = fragment.Msl.IndexOf("[[fragment]]", StringComparison.Ordinal);
        Assert.True(entry >= 0);
        int body = fragment.Msl.IndexOf('{', entry);
        Assert.True(body >= 0);
        int end = fragment.Msl.IndexOf("\n}", body, StringComparison.Ordinal);
        Assert.True(end > body);
        Assert.Contains(fragment.EntryPoint + "(", fragment.Msl[entry..body], StringComparison.Ordinal);
        string entryBody = fragment.Msl[body..end];
        int discards = Count(fragment.Msl, discard);
        Assert.True(discards > 0);
        Assert.Equal(discards, Count(entryBody, discard));

        // Slang materializes the neutral fragment result as a local before the return.
        const string terminate = @"discard_fragment\(\);\s*\w+\s+(?<result>\w+)\s*=\s*"
            + @"\{\s*float4\(0\.0f,\s*0\.0f,\s*0\.0f,\s*0\.0f\)\s*\};\s*return\s+\k<result>\s*;";
        Assert.Equal(discards, Regex.Matches(entryBody, terminate).Count);
    }

    static int Count(string text, string value)
    {
        int count = 0;
        for (int at = text.IndexOf(value, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
