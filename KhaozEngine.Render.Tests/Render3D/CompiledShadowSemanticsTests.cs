using System;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Render3D;

public sealed class CompiledShadowSemanticsTests
{
    public static TheoryData<string> Cascades => new(VulkanShaderBindingTableTests.ShadowPrograms
        .Where(row => row.Id.StartsWith("shadow.cascade", StringComparison.Ordinal)).Select(row => row.Id));

    [Theory, MemberData(nameof(Cascades))]
    public void CascadeInterpolatesTrueDepthBeforeClampingTheStoredValue(string id)
    {
        var program = Render3DShaderBundle.Get(id);
        AssertTrueCascadeDepth(program.Vertex.Hlsl, program.Fragment.Hlsl);
    }

    [Theory]
    [InlineData("model.rigid", 10)]
    [InlineData("model.rigid-dissolve", 10)]
    [InlineData("shadow.cascade-dissolve", 3)]
    [InlineData("shadow.cascade-cutout", 3)]
    [InlineData("shadow.point-dissolve", 3)]
    public void OrdinaryRigidDissolveUsesTheInstanceComplementPhase(string id, int phaseLocation)
    {
        var program = Render3DShaderBundle.Get(id);
        AssertRigidComplement(program.Vertex.Hlsl, program.Fragment.Hlsl, phaseLocation);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CascadeDepthProbeRejectsClampingAtTheWrongStage(bool vertex)
    {
        var program = Render3DShaderBundle.Get("shadow.cascade");
        string vs = program.Vertex.Hlsl, ps = program.Fragment.Hlsl;
        if (vertex)
            vs = Mutate(vs, @"(?<z>\w+)\s*/\s*(?<w>\w+\.w)", "max(${z}, 0.0f) / ${w}");
        else
            ps = Mutate(ps, @"max\((?<z>\w+),\s*0\.0f\)", "${z}");
        Assert.ThrowsAny<XunitException>(() => AssertTrueCascadeDepth(vs, ps));
    }

    [Theory]
    [InlineData("model.rigid", 10)]
    [InlineData("shadow.cascade-dissolve", 3)]
    public void ComplementProbeRejectsDroppingTheOrdinaryComplementPhase(string id, int phaseLocation)
    {
        var program = Render3DShaderBundle.Get(id);
        string pixelPhase = FloatVarying(program.Fragment.Hlsl, phaseLocation);
        string callPhase = $@"(?<args>if\(!survives(?:Shadow)?Dissolve_\d+\([^;\r\n]*,\s*)\w+\.{pixelPhase}(?=\s*[,\)])";
        string ps = Mutate(program.Fragment.Hlsl, callPhase, "${args}0.0f");
        Assert.ThrowsAny<XunitException>(() => AssertRigidComplement(program.Vertex.Hlsl, ps, phaseLocation));
    }

    static void AssertTrueCascadeDepth(string vs, string ps)
    {
        Assert.Matches(
            @"float4 projectCascadeCaster_\d+\(float4 (?<clip>\w+), out float (?<depth>\w+)\)\s*\{\s*" +
            @"float4 (?<raster>\w+) = \k<clip>;\s*float (?<z>\w+) = \k<clip>\.z;\s*" +
            @"\k<depth> = \k<z> / \k<clip>\.w;\s*\k<raster>\[2L?\] = max\(\k<z>, 0\.0f\);\s*return \k<raster>;",
            vs);
        string vertexDepth = FloatVarying(vs, 0);
        string pixelDepth = FloatVarying(ps, 0);
        Assert.Matches($@"projectCascadeCaster_\d+\([^;]+,\s*\w+\.{vertexDepth}\);", vs);
        Assert.Matches(@"float4 writeCascadeDepth_\d+\(float (?<depth>\w+), float \w+\)\s*\{\s*return float4\(max\(\k<depth>, 0\.0f\),", ps);
        Assert.Matches($@"return writeCascadeDepth_\d+\(\w+\.{pixelDepth},", ps);
    }

    static void AssertRigidComplement(string vs, string ps, int phaseLocation)
    {
        string instancePhase = FloatVarying(vs, 14);
        string vertexPhase = FloatVarying(vs, phaseLocation);
        string pixelPhase = FloatVarying(ps, phaseLocation);
        Assert.Matches($@"\w+\.{vertexPhase} = \w+\.{instancePhase};", vs);
        Assert.Matches(
            @"bool survivesDissolve_\d+\(float (?<mask>\w+), float (?<threshold>\w+), float (?<phase>\w+)\)\s*" +
            @"\{\s*bool (?<keep>\w+);\s*if\(\k<phase> > 0\.5f\)\s*\{\s*\k<keep> = \k<mask> < \k<threshold>;\s*\}\s*" +
            @"else\s*\{\s*\k<keep> = \k<mask> >= \k<threshold>;\s*\}\s*return \k<keep>;",
            ps);
        string choice = phaseLocation == 10 ? "survivesDissolve" : "survivesShadowDissolve";
        string ordinary = phaseLocation == 10 ? "" : ", false";
        Assert.Matches($@"if\(!{choice}_\d+\([^;]*,\s*\w+\.{pixelPhase}{ordinary}\)\)\s*\{{\s*discard;", ps);
        if (phaseLocation != 10)
            Assert.Matches(@"return survivesDissolve_\d+\([^;]+, complement_\d+\);", ps);
    }

    static string FloatVarying(string hlsl, int location)
    {
        const string prefix = @"(?m)^\s*float\s+(\w+)\s*:\s*TEXCOORD";
        var field = Assert.Single(Regex.Matches(hlsl, $@"{prefix}{location}\s*;").Cast<Match>());
        return field.Groups[1].Value;
    }

    static string Mutate(string hlsl, string pattern, string replacement)
    {
        string mutated = new Regex(pattern).Replace(hlsl, replacement, 1);
        Assert.NotEqual(hlsl, mutated);
        return mutated;
    }
}
