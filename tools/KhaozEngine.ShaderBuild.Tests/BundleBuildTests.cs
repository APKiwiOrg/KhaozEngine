using System;
using System.IO;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class BundleBuildTests : IDisposable
{
    private static readonly Lazy<string> PinnedSlangc = new(() => SlangcResolver.Resolve(
        SlangcPins.Load(Path.Combine(AppContext.BaseDirectory, "slangc.pins.json")),
        Environment.GetEnvironmentVariable(SlangcResolver.OverrideVariable),
        SlangcResolver.DefaultCacheRoot()));

    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "khaozengine-bundle-build-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Builds_the_sprite_fixture_into_a_bundle_the_runtime_reader_accepts()
    {
        var (exit, error, bundleBytes) = Build(CopyFixture("lf", crlf: false));

        Assert.True(exit == 0, error);
        using var stream = new MemoryStream(bundleBytes);
        var bundle = GpuShaderBundle.Load(stream, "sprite-test");
        var sprite = bundle.Get("sprite");
        Assert.Equal("2026.23", bundle.SlangVersion);
        Assert.Equal(
            new[]
            {
                new GpuShaderBinding("Tex", 0, 0, GpuResourceKind.TextureReadOnly, 0, 0),
                new GpuShaderBinding("Samp", 0, 1, GpuResourceKind.Sampler, 0, 0),
                new GpuShaderBinding("Vp", 1, 0, GpuResourceKind.UniformBuffer, 0, 0),
            },
            sprite.Bindings);
        foreach (var (stage, entryPoint) in new[] { (sprite.Vertex, "vertexMain"), (sprite.Fragment, "fragmentMain") })
        {
            Assert.Equal(entryPoint, stage.EntryPoint);
            Assert.False(stage.Spirv.IsEmpty);
            Assert.Contains(entryPoint + "(", stage.Msl);
            Assert.Contains(entryPoint + "(", stage.Hlsl);
        }

        var precise = bundle.Get("sprite-precise");
        Assert.False(sprite.VertexPreciseMath);
        Assert.True(precise.VertexPreciseMath);
        Assert.False(precise.Vertex.Spirv.Span.SequenceEqual(sprite.Vertex.Spirv.Span));
        Assert.True(precise.Fragment.Spirv.Span.SequenceEqual(sprite.Fragment.Spirv.Span));
        Assert.Equal((sprite.Fragment.Msl, sprite.Fragment.Hlsl), (precise.Fragment.Msl, precise.Fragment.Hlsl));
    }

    [Fact]
    public void A_crlf_checkout_builds_the_same_bundle_bytes()
    {
        var lf = Build(CopyFixture("lf", crlf: false));
        var crlf = Build(CopyFixture("crlf", crlf: true));

        Assert.True(lf.Exit == 0 && crlf.Exit == 0, lf.Error + crlf.Error);
        Assert.Equal(lf.Bundle, crlf.Bundle);
    }

    [Fact]
    public void A_compile_error_exits_1_with_the_file_and_line()
    {
        var source = Path.Combine(_folder, "broken", "broken.slang");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllText(
            source,
            "[shader(\"vertex\")] float4 vertexMain() : SV_Position { return float4(0.0); }\n"
            + "[shader(\"fragment\")] float4 fragmentMain() : SV_Target0 { return undefinedThing; }\n");
        File.WriteAllText(
            Path.Combine(_folder, "broken", "programs.json"),
            """{ "programs": [ { "id": "broken", "source": "broken.slang", "vertex": "vertexMain", "fragment": "fragmentMain" } ] }""");

        var (exit, error, _) = Build(Path.Combine(_folder, "broken"));

        Assert.Equal(1, exit);
        Assert.Contains(source + "(2,", error);
    }

    [Fact]
    public void A_program_in_the_direct3d_11_shape_builds_with_a_later_set_declared_first()
    {
        using var stream = new MemoryStream(BuildLinkage(P0, Uv0, Uv0In, LaterSetBeforeTexturesInOrder));
        var bundle = GpuShaderBundle.Load(stream, "linkage");

        Assert.Equal(new[] { 0, 1, 0, 0 }, bundle.Get("linkage").Bindings.Select(b => b.HlslRegister));
    }

    [Theory]
    [InlineData("float2 p", Uv0, Uv0In, LaterSetBeforeTexturesInOrder, "vertexMain", "p", null)]
    [InlineData("float2 p : POSITION", Uv0, Uv0In, LaterSetBeforeTexturesInOrder, "vertexMain", "p", null)]
    [InlineData(P0, "float2 Uv : TEXCOORD1; float4 Position : SV_Position;", Uv0In, LaterSetBeforeTexturesInOrder, "vertexMain", "Uv", null)]
    [InlineData(P0, Uv0, "float2 uv : TEXCOORD2", LaterSetBeforeTexturesInOrder, "fragmentMain", "uv", null)]
    [InlineData(P0, "float4 Position : SV_Position; float2 Uv : TEXCOORD0;", Uv0In, LaterSetBeforeTexturesInOrder, "vertexMain", "Uv", null)]
    [InlineData(P0, Uv0, Uv0In, TexturesBeforeTheirBindings, null, null, "A")]
    public void A_program_direct3d_11_would_link_or_bind_differently_is_refused_naming_it(
        string vertexInput, string vertexOutput, string fragmentInput, string resources,
        string? entryPoint, string? varying, string? parameter)
    {
        var refusal = Assert.Throws<ShaderBuildException>(() => BuildLinkage(vertexInput, vertexOutput, fragmentInput, resources));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal(
            ("linkage", entryPoint, varying, parameter),
            (refusal.ProgramId, refusal.EntryPoint, refusal.Varying, refusal.Parameter));
    }

    private const string P0 = "float2 p : TEXCOORD0";
    private const string Uv0 = "float2 Uv : TEXCOORD0; float4 Position : SV_Position;";
    private const string Uv0In = "float2 uv : TEXCOORD0";
    private const string LaterSetBeforeTexturesInOrder = """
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

    private byte[] BuildLinkage(string vertexInput, string vertexOutput, string fragmentInput, string resources)
    {
        var folder = Path.Combine(_folder, "linkage");
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, "linkage.slang"),
            $$"""
            {{resources}}
            struct VertexOutput { {{vertexOutput}} };
            [shader("vertex")] VertexOutput vertexMain({{vertexInput}}) { VertexOutput o; o.Uv = p; o.Position = float4(p, 0.0, 1.0); return o; }
            [shader("fragment")] float4 fragmentMain({{fragmentInput}}) : SV_Target0 { return A.Sample(S, uv) + B.Sample(S, uv) + C.Value; }
            """);
        var manifest = Path.Combine(folder, "programs.json");
        File.WriteAllText(
            manifest,
            """{ "programs": [ { "id": "linkage", "source": "linkage.slang", "vertex": "vertexMain", "fragment": "fragmentMain" } ] }""");
        return ShaderBundleBuilder.Build(manifest, PinnedSlangc.Value, "2026.23", Environment.GetEnvironmentVariable, TextWriter.Null);
    }

    private string CopyFixture(string name, bool crlf)
    {
        var folder = Path.Combine(_folder, name);
        Directory.CreateDirectory(folder);
        foreach (var file in new[] { "sprite.slang", "line-endings.slang", "programs.json" })
        {
            var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)).Replace("\r\n", "\n");
            File.WriteAllText(Path.Combine(folder, file), crlf ? text.Replace("\n", "\r\n") : text);
        }
        return folder;
    }

    private (int Exit, string Error, byte[] Bundle) Build(string manifestFolder)
    {
        var output = Path.Combine(manifestFolder, "out", "bundle.json");
        var error = new StringWriter();
        var exit = Program.Run(
            [
                "--manifest", Path.Combine(manifestFolder, "programs.json"),
                "--out", output,
                "--pins", Path.Combine(AppContext.BaseDirectory, "slangc.pins.json"),
                "--slangc", PinnedSlangc.Value,
            ],
            TextWriter.Null,
            error);
        return (exit, error.ToString(), File.Exists(output) ? File.ReadAllBytes(output) : []);
    }
}
