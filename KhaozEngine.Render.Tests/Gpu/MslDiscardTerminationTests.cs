using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Emitted MSL ends the fragment at a discard to prevent stale colour attachments on Apple GPUs.</summary>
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

    public static IEnumerable<object[]> FoliageKeys => BundledFragmentDerivativeTests.FoliageKeys()
        .Select(key => new object[] { key.Id, key.Variant });

    [Theory, MemberData(nameof(FoliageKeys))]
    [Trait("Issue", "1411")]
    public void BundledFoliageDiscardsReturnFromTheFragmentEntry(string id, string variant)
    {
        var fragment = Render3DShaderBundle.Get(id, variant).Fragment;
        const string discard = @"\bdiscard_fragment\s*\(\s*\)\s*;";
        int discards = Regex.Matches(fragment.Msl, discard).Count;
        if (id is "foliage.opaque" or "foliage.opaque-motion" or "foliage.prepared-opaque"
            or "foliage.prepared-opaque-motion" or "foliage.cascade" or "foliage.prepared-cascade")
        {
            Assert.Equal(0, discards);
            return;
        }

        Assert.True(discards > 0);
        int entry = fragment.Msl.IndexOf("[[fragment]]", StringComparison.Ordinal);
        Assert.True(entry >= 0);
        int body = fragment.Msl.IndexOf('{', entry);
        Assert.True(body >= 0);
        int end = fragment.Msl.IndexOf("\n}", body, StringComparison.Ordinal);
        Assert.True(end > body);
        Assert.Contains(fragment.EntryPoint + "(", fragment.Msl[entry..body], StringComparison.Ordinal);
        string entryBody = fragment.Msl[body..end];
        Assert.Equal(discards, Regex.Matches(entryBody, discard).Count);

        // Slang returns an existing local or materializes a zero result at the discard site.
        const string zero = @"0\.0f";
        const string field = @"(?:" + zero + @"|float[234]\(\s*" + zero + @"(?:\s*,\s*" + zero + @")*\s*\))";
        const string materializeAndReturn = @"\w+\s+(?<result>\w+)\s*=\s*"
            + @"\{\s*" + field + @"(?:\s*,\s*" + field + @")*\s*\};\s*return\s+\k<result>\s*;";
        const string terminate = discard + @"\s*(?:return\s+[A-Za-z_]\w*\s*;|" + materializeAndReturn + ")";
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
