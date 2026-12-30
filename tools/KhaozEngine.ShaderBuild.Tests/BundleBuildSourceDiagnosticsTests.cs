using System.Collections.ObjectModel;
using System.IO;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class BundleBuildSourceDiagnosticsTests : BundleBuildCase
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
        if (id == "wrong-fragment-stage")
            Assert.Equal("vertexMain", refusal.EntryPoint);
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "metal-only")]
    public void A_combined_sampler_has_no_bundle_resource_kind(bool targetOnly, string variant)
    {
        const string source = VertexEntry + "\n" + """
            #if defined(COMBINED)
            [[vk::binding(0, 0)]] Sampler2D<float4> Combined;
            [shader("fragment")]
            float4 fragmentMain() : SV_Target0 { return Combined.Sample(float2(0.5)); }
            #else
            [shader("fragment")]
            float4 fragmentMain() : SV_Target0 { return float4(1.0); }
            #endif
            """;
        string manifest = targetOnly
            ? WriteGraphicsDiagnosticFixture("combined-sampler", source,
                """, "variants": [{ "name": "metal-only", "fragmentTargetDefines": { "metal": { "COMBINED": "1" } } }]""")
            : WriteGraphicsDiagnosticFixture("combined-sampler", "#define COMBINED 1\n" + source);

        var refusal = Assert.Throws<ShaderBuildException>(() => BuildWithParallelism(manifest, "1"));

        Assert.Equal((ShaderBuildFailure.ResourceKindUnsupported, "combined-sampler", variant, "Combined"),
            (refusal.Failure, refusal.ProgramId, refusal.Variant, refusal.Parameter));
        if (targetOnly)
            Assert.Equal("fragmentMain", refusal.EntryPoint);
    }

    [Theory]
    [InlineData("int2")]
    [InlineData("uint2")]
    public void Non_float_vertex_attributes_are_refused(string type)
    {
        string source = $$"""
            struct VertexInput
            {
                {{type}} position : TEXCOORD0;
            };
            [shader("vertex")]
            float4 vertexMain(VertexInput input, uint instance : SV_InstanceID) : SV_Position
            {
                return float4(float2(input.position), float(instance), 1.0);
            }
            """ + "\n" + FragmentEntry;
        string manifest = WriteGraphicsDiagnosticFixture("vertex-attribute", source);

        var refusal = Assert.Throws<ShaderBuildException>(() => BuildWithParallelism(manifest, "1"));

        Assert.Equal((ShaderBuildFailure.VertexInputFormatUnsupported, "vertex-attribute", "", "vertexMain", "position"),
            (refusal.Failure, refusal.ProgramId, refusal.Variant, refusal.EntryPoint, refusal.Varying));
    }

    [Theory]
    [InlineData("int2", "SV_Target0", ShaderBuildFailure.VertexInputFormatUnsupported)]
    [InlineData("float2", "TEXCOORD0", null)]
    public void Vertex_input_classification_distinguishes_attributes_from_system_values(
        string type, string semantic, ShaderBuildFailure? failure)
    {
        string source = $$"""
            [shader("vertex")]
            float4 vertexMain({{type}} p : {{semantic}}, uint vertex : SV_VertexID, uint instance : SV_InstanceID) : SV_Position
            {
                return float4(float2(p), float(vertex), float(instance));
            }
            """ + "\n" + FragmentEntry;
        string manifest = WriteGraphicsDiagnosticFixture("vertex-semantics", source, """, "variants": [{ "name": "probe" }]""");

        if (failure is null)
        {
            Assert.NotEmpty(BuildWithParallelism(manifest, "1"));
            return;
        }

        var refusal = Assert.Throws<ShaderBuildException>(() => BuildWithParallelism(manifest, "1"));
        Assert.Equal((failure.Value, "vertex-semantics", "probe", "vertexMain", "p"),
            (refusal.Failure, refusal.ProgramId, refusal.Variant, refusal.EntryPoint, refusal.Varying));
        Assert.Equal(SlangTarget.Spirv, refusal.Target);
    }

    public static TheoryData<string, string, SlangTarget?> VertexAttributesElidedBySpirv()
    {
        (string Vertex, string Attribute)[] inputs =
        [
            ("""
                float2 offset(int2 p)
                {
                    __target_switch
                    {
                        case hlsl:
                        case metal:
                            return float2(p);
                        default:
                            return float2(0);
                    }
                }
                [shader("vertex")] float4 vertexMain(float2 p : TEXCOORD0, int2 offsetAttribute : TEXCOORD1) : SV_Position
                {
                    return float4(p + offset(offsetAttribute), 0.0, 1.0);
                }
                """, "offsetAttribute"),
            ("""
                [shader("vertex")] float4 vertexMain(float2 p : TEXCOORD0, int2 ignored : TEXCOORD1) : SV_Position
                {
                    return float4(p, 0.0, 1.0);
                }
                """, "ignored"),
            ("""
                struct VertexInput
                {
                    float2 p : TEXCOORD0;
                    int2 offsetAttribute : TEXCOORD1;
                };
                [shader("vertex")] float4 vertexMain(VertexInput input) : SV_Position
                {
                    return float4(input.p, 0.0, 1.0);
                }
                """, "offsetAttribute"),
        ];

        var cases = new TheoryData<string, string, SlangTarget?>();
        foreach (var (vertex, attribute) in inputs)
        {
            cases.Add(vertex, attribute, null);
            cases.Add(vertex, attribute, SlangTarget.Metal);
            cases.Add(vertex, attribute, SlangTarget.Hlsl);
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(VertexAttributesElidedBySpirv))]
    public void Vertex_attributes_elided_by_SPIRV_are_refused(string vertex, string attribute, SlangTarget? target)
    {
        const string programId = "vertex-target-interface";
        const string variant = "probe";
        const string entryPoint = "vertexMain";
        string source = vertex + "\n" + FragmentEntry;

        ShaderBuildException refusal;
        if (target is { } reflectedTarget)
        {
            string sourceFolder = Path.Combine(_folder, "source");
            Directory.CreateDirectory(sourceFolder);
            File.WriteAllText(Path.Combine(sourceFolder, "source.slang"), source);
            var compiler = new SlangCompiler(PinnedSlangc.Value, sourceFolder, Path.Combine(_folder, "reflection"), TextWriter.Null);
            var compiled = compiler.Compile("source.slang", entryPoint, "vertex", reflectedTarget,
                ReadOnlyDictionary<string, string>.Empty, preciseMath: false);
            refusal = Assert.Throws<ShaderBuildException>(() =>
                VertexInputFormats.RequireReflectedInputs(compiled.Reflection, programId, variant, entryPoint, reflectedTarget));
        }
        else
        {
            string manifest = WriteGraphicsDiagnosticFixture(programId, source,
                """, "variants": [{ "name": "probe" }]""");
            refusal = Assert.Throws<ShaderBuildException>(() => BuildWithParallelism(manifest, "1"));
        }

        Assert.Equal((ShaderBuildFailure.VertexInputFormatUnsupported, programId, variant, entryPoint, attribute),
            (refusal.Failure, refusal.ProgramId, refusal.Variant, refusal.EntryPoint, refusal.Varying));
        Assert.Equal(target ?? SlangTarget.Metal, refusal.Target);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unsigned_vertex_system_value_outputs_build_on_every_target(bool indexedSystemInputs)
    {
        string inputs = indexedSystemInputs ? ", uint vert : SV_VertexID0, uint inst : SV_InstanceID0" : "";
        string otherComponents = indexedSystemInputs ? "float(vert), float(inst)" : "0.0, 1.0";
        string source = $$"""
            [shader("vertex")]
            void vertexMain(float2 p : TEXCOORD0{{inputs}}, out float4 position : SV_Position,
                out uint layer : SV_RenderTargetArrayIndex)
            {
                position = float4(p, {{otherComponents}});
                layer = 1;
            }
            """ + "\n" + FragmentEntry;
        string manifest = WriteGraphicsDiagnosticFixture("vertex-layer", source);

        Assert.NotEmpty(BuildWithParallelism(manifest, "1"));
    }

    string WriteGraphicsDiagnosticFixture(string id, string source, string options = "")
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "source.slang"), source);
        string manifest = Path.Combine(_folder, "programs.json");
        File.WriteAllText(manifest, $$"""
            { "programs": [ { "id": "{{id}}", "source": "source.slang", "vertex": "vertexMain", "fragment": "fragmentMain"{{options}} } ] }
            """);
        return manifest;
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

        Assert.Equal((ShaderBuildFailure.ResourceKindUnsupported, "descriptor-array", "", "Textures"),
            (refusal.Failure, refusal.ProgramId, refusal.Variant, refusal.Parameter));
    }
}
