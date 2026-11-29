using System;
using System.IO;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

/// <summary>The build step refuses a program Direct3D 11 would link or bind differently, through the pinned slangc.</summary>
public sealed class D3D11LinkageRulesTests : IDisposable
{
    private const string P0 = "float2 p : TEXCOORD0";
    private const string Outputs = "float2 Uv : TEXCOORD0; float2 Extra : TEXCOORD1; float4 Position : SV_Position;";
    private const string FragmentInputs = "float2 uv : TEXCOORD0, float2 extra : TEXCOORD1, float4 pos : SV_Position";
    private const string InOrder = """
        struct Tint { float4 Value; };
        [[vk::binding(0, 1)]] ConstantBuffer<Tint> C;
        [[vk::binding(0, 0)]] Texture2D<float4> A;
        [[vk::binding(1, 0)]] Texture2D<float4> B;
        [[vk::binding(2, 0)]] SamplerState S;
        """;
    private const string TexturesBeforeTheirBindings = """
        struct Tint { float4 Value; };
        [[vk::binding(0, 1)]] ConstantBuffer<Tint> C;
        [[vk::binding(1, 0)]] Texture2D<float4> B;
        [[vk::binding(0, 0)]] Texture2D<float4> A;
        [[vk::binding(2, 0)]] SamplerState S;
        """;

    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "khaozengine-linkage-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void A_program_in_the_direct3d_11_shape_builds_with_a_later_set_declared_first()
    {
        using var stream = new MemoryStream(Build(StructVertex(P0, Outputs), FragmentInputs, InOrder));
        var bundle = GpuShaderBundle.Load(stream, "linkage");

        Assert.Equal(new[] { 0, 1, 0, 0 }, bundle.Get("linkage").Bindings.Select(b => b.HlslRegister));
    }

    [Theory]
    [InlineData("Texture2D<float4>", "RWTexture2D<float4>", "uint2(0, 0)", GpuResourceKind.TextureReadOnly)]
    [InlineData("StructuredBuffer<float4>", "RWStructuredBuffer<float4>", "0", GpuResourceKind.StructuredBufferReadOnly)]
    public void Graphics_admits_read_only_resources_and_refuses_writable_resources(
        string readOnlyType, string writableType, string index, GpuResourceKind kind)
    {
        using var readable = new MemoryStream(BuildSource(Source(readOnlyType, "")));
        var binding = Assert.Single(GpuShaderBundle.Load(readable, "linkage").Get("linkage").Bindings);
        Assert.Equal(kind, binding.Kind);

        string format = kind == GpuResourceKind.TextureReadOnly ? """ [[vk::image_format("rgba32f")]]""" : "";
        var refusal = Assert.Throws<ShaderBuildException>(() => BuildSource(Source(writableType, format)));

        Assert.Equal((ShaderBuildFailure.ManifestInvalid, "linkage", "Storage"),
            (refusal.Failure, refusal.ProgramId, refusal.Parameter));

        string Source(string resourceType, string imageFormat) => $$"""
            [[vk::binding(0, 0)]]{{imageFormat}} {{resourceType}} Storage;
            [shader("vertex")] float4 vertexMain(float2 p : TEXCOORD0) : SV_Position
            { return float4(p, 0.0, 1.0) + Storage[{{index}}]; }
            [shader("fragment")] float fragmentMain() : SV_Depth { return Storage[{{index}}].x; }
            """;
    }

    [Theory]
    [InlineData(false, "Texture")]
    [InlineData(true, "Output")]
    public void Mixed_resource_kinds_share_their_register_file_across_sets(bool swapUavs, string firstParameter)
    {
        BundleBinding[] bindings =
        [
            new("Texture", 0, 0, BundleResourceKind.TextureReadOnly, 0, 0),
            new("Output", 0, 1, BundleResourceKind.StructuredBufferReadWrite, 0, 0),
            new("Input", 1, 0, BundleResourceKind.StructuredBufferReadOnly, 1, 1),
            new("Image", 1, 1, BundleResourceKind.TextureReadWrite, 1, 1),
        ];

        D3D11LinkageRules.RequireRegisters(bindings);
        var first = swapUavs ? 1 : 0;
        bindings[first] = bindings[first] with { HlslRegister = 1 };
        bindings[first + 2] = bindings[first + 2] with { HlslRegister = 0 };

        var refusal = Assert.Throws<ShaderBuildException>(() => D3D11LinkageRules.RequireRegisters(bindings));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal(firstParameter, refusal.Parameter);
    }

    public static TheoryData<string, string, string, string?, string?, string?> Refusals => new()
    {
        { StructVertex("float2 p", Outputs), FragmentInputs, InOrder, "vertexMain", "p", null },
        { StructVertex("float2 p : POSITION", Outputs), FragmentInputs, InOrder, "vertexMain", "p", null },
        { StructVertex(P0, "float2 Uv : TEXCOORD1; float2 Extra : TEXCOORD1; float4 Position : SV_Position;"), FragmentInputs, InOrder, "vertexMain", "Uv", null },
        { StructVertex(P0, Outputs), "float2 uv : TEXCOORD2, float2 extra : TEXCOORD1, float4 pos : SV_Position", InOrder, "fragmentMain", "uv", null },
        { StructVertex(P0, "float4 Position : SV_Position; float2 Uv : TEXCOORD0; float2 Extra : TEXCOORD1;"), FragmentInputs, InOrder, "vertexMain", "Uv", null },
        {
            """
            [shader("vertex")] void vertexMain(float2 p : TEXCOORD0, out float2 Uv : TEXCOORD0, out float2 Extra : TEXCOORD1, out float4 Position : SV_Position)
            { Uv = p; Extra = p; Position = float4(p, 0.0, 1.0); }
            """,
            FragmentInputs, InOrder, "vertexMain", "Position", null
        },
        {
            """
            struct VertexOutput { float2 Uv : TEXCOORD0; float2 Extra : TEXCOORD1; };
            [shader("vertex")] VertexOutput vertexMain(float2 p : TEXCOORD0, out float4 Position : SV_Position)
            { VertexOutput o; o.Uv = p; o.Extra = p; Position = float4(p, 0.0, 1.0); return o; }
            """,
            FragmentInputs, InOrder, "vertexMain", "Position", null
        },
        {
            """
            struct VertexOutput { float2 Extra : TEXCOORD1; float4 Position : SV_Position; };
            [shader("vertex")] VertexOutput vertexMain(float2 p : TEXCOORD0, out float2 Uv : TEXCOORD0)
            { VertexOutput o; Uv = p; o.Extra = p; o.Position = float4(p, 0.0, 1.0); return o; }
            """,
            FragmentInputs, InOrder, "vertexMain", "Uv", null
        },
        {
            StructVertex(P0, "[[vk::location(1)]] float2 Uv : TEXCOORD1; [[vk::location(0)]] float2 Extra : TEXCOORD0; float4 Position : SV_Position;"),
            FragmentInputs, InOrder, "vertexMain", "Extra", null
        },
        {
            StructVertex(P0, Outputs),
            "[[vk::location(1)]] float2 extra : TEXCOORD1, [[vk::location(0)]] float2 uv : TEXCOORD0, float4 pos : SV_Position",
            InOrder, "fragmentMain", "uv", null
        },
        { StructVertex(P0, Outputs), "float4 pos : SV_Position, float2 uv : TEXCOORD0, float2 extra : TEXCOORD1", InOrder, "fragmentMain", "uv", null },
        { StructVertex(P0, Outputs), FragmentInputs, TexturesBeforeTheirBindings, null, null, "A" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_program_direct3d_11_would_link_or_bind_differently_is_refused_naming_it(
        string vertex, string fragmentInput, string resources, string? entryPoint, string? varying, string? parameter)
    {
        var refusal = Assert.Throws<ShaderBuildException>(() => Build(vertex, fragmentInput, resources));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal(
            ("linkage", entryPoint, varying, parameter),
            (refusal.ProgramId, refusal.EntryPoint, refusal.Varying, refusal.Parameter));
    }

    private static string StructVertex(string input, string outputs) => $$"""
        struct VertexOutput { {{outputs}} };
        [shader("vertex")] VertexOutput vertexMain({{input}})
        { VertexOutput o; o.Uv = p; o.Extra = p; o.Position = float4(p, 0.0, 1.0); return o; }
        """;

    private byte[] Build(string vertex, string fragmentInput, string resources)
        => BuildSource($$"""
            {{resources}}
            {{vertex}}
            [shader("fragment")] float4 fragmentMain({{fragmentInput}}) : SV_Target0 { return A.Sample(S, uv) + B.Sample(S, extra) + C.Value; }
            """);

    private byte[] BuildSource(string source)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "linkage.slang"), source);
        var manifest = Path.Combine(_folder, "programs.json");
        File.WriteAllText(
            manifest,
            """{ "programs": [ { "id": "linkage", "source": "linkage.slang", "vertex": "vertexMain", "fragment": "fragmentMain" } ] }""");
        return ShaderBundleBuilder.Build(
            manifest, BundleBuildTests.PinnedSlangc.Value, "2026.23", Environment.GetEnvironmentVariable, TextWriter.Null);
    }
}
