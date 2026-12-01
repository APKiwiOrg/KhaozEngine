using System;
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

    static int Count(string text, string value)
    {
        int count = 0;
        for (int at = text.IndexOf(value, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
