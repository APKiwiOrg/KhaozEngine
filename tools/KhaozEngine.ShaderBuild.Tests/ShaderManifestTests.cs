using System;
using System.IO;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class ShaderManifestTests : IDisposable
{
    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "khaozengine-shader-manifest-tests", Guid.NewGuid().ToString("N"));

    public ShaderManifestTests()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "sprite.slang"), "");
        File.WriteAllText(Path.Combine(_folder, "sprite.hlsl"), "");
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Reads_programs_and_gives_an_omitted_variant_list_one_unnamed_variant()
    {
        var manifest = ShaderManifest.Load(Write("""
            { "programs": [
              { "id": "sprite", "source": "sprite.slang", "vertex": "vertexMain", "fragment": "fragmentMain" },
              { "id": "masked", "source": "sprite.slang", "vertex": "vertexMain", "fragment": "fragmentMain",
                "vertexPreciseMath": true,
                "variants": [ { "name": "soft", "defines": { "SOFT": "1" } } ] }
            ] }
            """));

        var sprite = manifest.Programs[0];
        Assert.Equal(("sprite", "sprite.slang"), (sprite.Id, sprite.Source));
        Assert.Equal(new ManifestGraphicsStages("vertexMain", "fragmentMain", false), sprite.Stages);
        var unnamed = Assert.Single(sprite.Variants);
        Assert.Equal("", unnamed.Name);
        Assert.Empty(unnamed.Defines);

        var masked = manifest.Programs[1];
        Assert.True(Assert.IsType<ManifestGraphicsStages>(masked.Stages).VertexPreciseMath);
        var soft = Assert.Single(masked.Variants);
        Assert.Equal("soft", soft.Name);
        Assert.Equal("1", soft.Defines["SOFT"]);
    }

    [Theory]
    [InlineData(""" "vertex": "v", "fragment": "f" """, "graphics")]
    [InlineData(""" "compute": "computeMain" """, "compute")]
    [InlineData(""" "vertex": "v" """, null)]
    [InlineData(""" "fragment": "f" """, null)]
    [InlineData(""" "variants": [{ "name": "" }] """, null)]
    [InlineData(""" "vertex": "v", "fragment": "f", "compute": "computeMain" """, null)]
    [InlineData(""" "compute": "computeMain", "fragment": null """, null)]
    [InlineData(""" "vertex": "-o", "fragment": "f" """, null)]
    [InlineData(""" "compute": "bad-entry" """, null)]
    [InlineData(""" "compute": "computeMain\n" """, null)]
    [InlineData(""" "compute": 1 """, null)]
    [InlineData(""" "compute": "computeMain", "vertexPreciseMath": false """, null)]
    [InlineData(""" "compute": "computeMain", "computePreciseMath": false """, null)]
    [InlineData(""" "vertex": "v", "fragment": "f", "computePreciseMath": false """, null)]
    [InlineData(""" "vertex": "v", "fragment": "f", "vertexPreciseMath": "true" """, null)]
    public void Only_a_complete_graphics_pair_or_a_compute_entry_is_valid(string fields, string? kind)
    {
        var path = Write($$"""{"programs": [{"id": "kernel", "source": "sprite.slang", {{fields}}}]}""");

        if (kind is null)
        {
            var refusal = Assert.Throws<ShaderBuildException>(() => ShaderManifest.Load(path));
            Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
            Assert.Equal("kernel", refusal.ProgramId);
            return;
        }

        var program = Assert.Single(ShaderManifest.Load(path).Programs);
        if (kind == "graphics")
            Assert.Equal(new ManifestGraphicsStages("v", "f", false), program.Stages);
        else
            Assert.Equal(new ManifestComputeStage("computeMain"), program.Stages);
    }

    [Theory]
    [InlineData("""{ "programs": [ { "id": "sprite", "source": "../sprite.slang", "vertex": "vertexMain", "fragment": "fragmentMain" } ] }""")]
    [InlineData("""{ "programs": [ { "id": "sprite", "source": "sprite.hlsl", "vertex": "vertexMain", "fragment": "fragmentMain" } ] }""")]
    [InlineData("""{ "programs": [ { "id": "sprite", "source": "missing.slang", "vertex": "vertexMain", "fragment": "fragmentMain" } ] }""")]
    [InlineData("""{ "programs": [ { "id": "sprite", "source": "sprite.slang", "vertex": "vertexMain", "fragment": "fragmentMain", "variants": [ { "name": "a", "defines": {} }, { "name": "a", "defines": {} } ] } ] }""")]
    [InlineData("""{ "programs": [ { "id": "sprite", "source": "sprite.slang", "vertex": "vertexMain", "fragment": "fragmentMain", "variants": [ { "name": "a", "defines": { "SOFT": 1 } } ] } ] }""")]
    [InlineData("""{ "programs": [ { "id": "sprite", "source": "sprite.slang", "vertex": "vertexMain", "fragment": "fragmentMain", "variants": [ { "name": "a", "defines": { "-o": "x" } } ] } ] }""")]
    [InlineData("""{ "programs": [ { "id": "sprite", "source": "sprite.slang", "vertex": "vertexMain", "fragment": "fragmentMain" }, { "id": "sprite", "source": "sprite.slang", "vertex": "vertexMain", "fragment": "fragmentMain" } ] }""")]
    [InlineData("""{ "programs": [ """)]
    public void Refuses_an_invalid_manifest(string json)
    {
        var refusal = Assert.Throws<ShaderBuildException>(() => ShaderManifest.Load(Write(json)));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
    }

    private string Write(string json)
    {
        var path = Path.Combine(_folder, "programs.json");
        File.WriteAllText(path, json);
        return path;
    }
}
