using System.IO;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed partial class BundleBuildTests
{
    const string VertexEntry = """
        [shader("vertex")]
        float4 vertexMain() : SV_Position { return float4(0.0); }
        """;

    const string FragmentEntry = """
        [shader("fragment")]
        float4 fragmentMain() : SV_Target0 { return float4(1.0); }
        """;

    [Theory]
    [InlineData("empty-graphics", "", "\"vertex\": \"vertexMain\", \"fragment\": \"fragmentMain\"")]
    [InlineData("empty-compute", "", "\"compute\": \"computeMain\"")]
    [InlineData("malformed-graphics", "not slang at all", "\"vertex\": \"vertexMain\", \"fragment\": \"fragmentMain\"")]
    [InlineData("vertex-type-error",
        "[shader(\"vertex\")] float4 vertexMain() : SV_Position { return undefinedValue; }\n" + FragmentEntry,
        "\"vertex\": \"vertexMain\", \"fragment\": \"fragmentMain\"")]
    [InlineData("compute-type-error",
        "[shader(\"compute\")] [numthreads(1, 1, 1)] void computeMain() { undefinedFunction(); }",
        "\"compute\": \"computeMain\"")]
    [InlineData("wrong-fragment-stage", VertexEntry + "\n" + FragmentEntry,
        "\"vertex\": \"vertexMain\", \"fragment\": \"vertexMain\"")]
    public void Invalid_source_or_stage_is_rejected_before_a_bundle_can_be_emitted(string id, string source, string stages)
    {
        string folder = Path.Combine(_folder, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "broken.slang"), source);
        string manifest = Path.Combine(folder, "programs.json");
        File.WriteAllText(manifest, $$"""
            { "programs": [ { "id": "{{id}}", "source": "broken.slang", {{stages}} } ] }
            """);

        var refusal = Assert.Throws<ShaderBuildException>(() => BuildWithParallelism(manifest, "1"));

        Assert.Equal((ShaderBuildFailure.CompileFailed, id, ""), (refusal.Failure, refusal.ProgramId, refusal.Variant));
    }

    [Fact]
    public void A_descriptor_array_is_refused_at_the_reflection_boundary()
    {
        string folder = Path.Combine(_folder, "descriptor-array");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "array.slang"), VertexEntry + "\n" + """
            [[vk::binding(0, 0)]] Texture2D<float4> Textures[3];
            [[vk::binding(3, 0)]] SamplerState Samp;
            [shader("fragment")]
            float4 fragmentMain() : SV_Target0
            {
                return Textures[1].Sample(Samp, float2(0.5)) + Textures[0].Sample(Samp, float2(0.5));
            }
            """);
        string manifest = Path.Combine(folder, "programs.json");
        File.WriteAllText(manifest, """
            { "programs": [ { "id": "descriptor-array", "source": "array.slang", "vertex": "vertexMain", "fragment": "fragmentMain" } ] }
            """);

        var refusal = Assert.Throws<ShaderBuildException>(() => BuildWithParallelism(manifest, "1"));

        Assert.Equal((ShaderBuildFailure.ManifestInvalid, "descriptor-array", "", "Textures"),
            (refusal.Failure, refusal.ProgramId, refusal.Variant, refusal.Parameter));
    }
}
