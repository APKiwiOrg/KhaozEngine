using System;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
{
    [Theory]
    [MemberData(nameof(BundledTemporalVertexKeys))]
    public void BundledTemporalVertexInputUsesOnlyTheSystemVertexId(string id, string variant)
        => Assert.True(TemporalVertexInput(TemporalDxbcCapture.Program(id, variant).Vertex));

    public static TheoryData<string, string> BundledTemporalVertexKeys()
    {
        var keys = new TheoryData<string, string>();
        var production = TemporalSignatures().Select(row => ((string)row[0], (string)row[1]))
            .Where(key => key.Item1.StartsWith("temporal.", StringComparison.Ordinal));
        foreach (var (id, variant) in TemporalDxbcCapture.Roster().Union(production))
            keys.Add(id, variant);
        return keys;
    }

    [Theory]
    [InlineData("TEXCOORD0")]
    [InlineData("SV_VertexID, float2 userUv : TEXCOORD0")]
    public void BundledTemporalVertexInputRejectsUserInputs(string signature)
    {
        var vertex = TemporalDxbcCapture.Program("temporal.resolve", "checked").Vertex;
        string changed = vertex.Hlsl.Replace("SV_VertexID)", signature + ")", StringComparison.Ordinal);
        Assert.NotEqual(vertex.Hlsl, changed);
        var mutant = new GpuShaderStageCode(vertex.EntryPoint, vertex.Spirv, vertex.Msl, changed);
        Assert.True(TemporalVertexInput(vertex));
        Assert.False(TemporalVertexInput(mutant));
    }

    static bool TemporalVertexInput(GpuShaderStageCode vertex)
    {
        string parameters = EntrySignature(vertex).Groups["parameters"].Value;
        return !parameters.Contains(',', StringComparison.Ordinal)
            && HlslFields(parameters, "$").Select(field => (field.Type, field.Semantic))
                .SequenceEqual([("uint", "SV_VERTEXID")]);
    }
}
