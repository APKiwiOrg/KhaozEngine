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
        string msl = Regex.Replace(fragment.Msl, @"//[^\r\n]*|/\*[\s\S]*?\*/", " ");
        const string discard = @"\bdiscard_fragment\s*\(\s*\)\s*;";
        int discards = Regex.Matches(msl, discard).Count;
        if (id is "foliage.opaque" or "foliage.opaque-motion" or "foliage.prepared-opaque"
            or "foliage.prepared-opaque-motion" or "foliage.cascade" or "foliage.prepared-cascade")
        {
            Assert.Equal(0, discards);
            return;
        }

        Assert.True(discards > 0);
        int entry = msl.IndexOf("[[fragment]]", StringComparison.Ordinal);
        Assert.True(entry >= 0);
        int body = msl.IndexOf('{', entry);
        Assert.True(body >= 0);
        int end = msl.IndexOf("\n}", body, StringComparison.Ordinal);
        Assert.True(end > body);
        var signature = Regex.Match(msl[entry..body],
            @"\A\[\[fragment\]\]\s+(?<type>\w+)\s+" + Regex.Escape(fragment.EntryPoint) + @"\s*\(");
        Assert.True(signature.Success);
        string entryBody = msl[body..end];
        var sites = Regex.Matches(entryBody, discard);
        Assert.Equal(discards, sites.Count);
        var result = new MslNeutralDiscardReturn(msl, entryBody, signature.Groups["type"].Value);
        Assert.All(sites, site => Assert.True(result.IsNeutralExit(site.Index + site.Length),
            $"Discard at MSL offset {body + site.Index} must return a zero target."));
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
