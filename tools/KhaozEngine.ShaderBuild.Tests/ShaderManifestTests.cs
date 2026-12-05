using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed partial class ShaderManifestTests : IDisposable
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
    [InlineData("")]
    [InlineData("soft_1")]
    [InlineData("visibility4-ambient5")]
    public void Reads_named_and_default_variants(string variant)
    {
        var program = Assert.Single(ShaderManifest.Load(Write($$"""
            { "programs": [{ "id": "model", "source": "sprite.slang", "vertex": "v", "fragment": "f",
              "variants": [{ "name": {{JsonSerializer.Serialize(variant)}} }] }] }
            """)).Programs);

        Assert.Equal(variant, Assert.Single(program.Variants).Name);
    }

    [Theory]
    [InlineData("visibility4--ambient5")]
    [InlineData("visibility4-ambient5\n")]
    public void Refuses_a_variant_with_an_invalid_separator_or_trailing_newline(string variant)
    {
        var path = Write($$"""
            { "programs": [{ "id": "model", "source": "sprite.slang", "vertex": "v", "fragment": "f",
              "variants": [{ "name": {{JsonSerializer.Serialize(variant)}} }] }] }
            """);

        var refusal = Assert.Throws<ShaderBuildException>(() => ShaderManifest.Load(path));
        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("model", refusal.ProgramId);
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
    [InlineData(""" "compute": "computeMain", "computePreciseMath": false """, "compute")]
    [InlineData(""" "compute": "computeMain", "computePreciseMath": true """, "precise compute")]
    [InlineData(""" "compute": "computeMain", "computePreciseMath": "true" """, null)]
    [InlineData(""" "compute": "computeMain", "computePreciseMath": null """, null)]
    [InlineData(""" "compute": "computeMain", "computePreciseMath": true, "computePreciseMath": false """, null)]
    [InlineData(""" "vertex": "v", "fragment": "f", "computePreciseMath": false """, null)]
    [InlineData(""" "vertex": "v", "fragment": "f", "vertexPreciseMath": "true" """, null)]
    [InlineData(""" "vertex": "v", "fragment": "f", "vertexPreciseMath": true, "vertexPreciseMath": false """, null)]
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
            Assert.Equal(new ManifestComputeStage("computeMain", kind == "precise compute"), program.Stages);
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

    [Fact]
    public void An_included_manifest_contributes_its_programs_with_root_relative_sources()
    {
        var manifest = ShaderManifest.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "families", "programs.json"));

        var programs = manifest.Programs.OrderBy(program => program.Id, StringComparer.Ordinal)
            .Select(program => (program.Id, program.Source));
        Assert.Equal(
            new[]
            {
                ("a.one", "a/one.slang"),
                ("a.resource-base1", "a/resourceBase1.slang"),
                ("a.resource-base7", "a/resourceBase7.slang"),
            },
            programs);
    }

    [Theory]
    [InlineData("""{ "include": ["a/programs.json"], "programs": [{ "id": "a.one", "source": "sprite.slang", "vertex": "vertexMain", "fragment": "fragmentMain" }] }""", "a.one", "a.one")]
    [InlineData("""{ "include": ["a/programs.json", "a/programs.json"] }""", "a/programs.json", null)]
    public void A_duplicate_id_or_include_is_refused_naming_it(string root, string named, string? programId)
    {
        WriteFamily("""{ "programs": [{ "id": "a.one", "source": "one.slang", "vertex": "vertexMain", "fragment": "fragmentMain" }] }""");

        var refusal = Assert.Throws<ShaderBuildException>(() => ShaderManifest.Load(Write(root)));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal(named, refusal.Parameter);
        Assert.Equal(programId, refusal.ProgramId);
    }

    [Fact]
    public void An_id_outside_its_family_prefix_is_refused()
    {
        WriteFamily("""{ "programs": [{ "id": "b.one", "source": "one.slang", "vertex": "vertexMain", "fragment": "fragmentMain" }] }""");

        var refusal = Assert.Throws<ShaderBuildException>(() => ShaderManifest.Load(Write("""{ "include": ["a/programs.json"] }""")));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("b.one", refusal.Parameter);
        Assert.Equal("b.one", refusal.ProgramId);
    }

    [Fact]
    public void The_cli_diagnostic_names_the_invalid_family_manifest()
    {
        WriteFamily("""{ "programs": false }""");
        var root = Write("""{ "include": ["a/programs.json"] }""");
        var child = Path.Combine(_folder, "a", "programs.json");
        using var error = new StringWriter();

        var exit = Program.Run(
            [
                "--manifest", root,
                "--out", Path.Combine(_folder, "bundle.json"),
                "--pins", Path.Combine(AppContext.BaseDirectory, "slangc.pins.json"),
                "--slangc", BundleBuildTests.PinnedSlangc.Value,
            ],
            TextWriter.Null,
            error);

        Assert.Equal(2, exit);
        Assert.Contains(child.Replace('\\', '/'), error.ToString().Replace('\\', '/'), StringComparison.Ordinal);
    }

    [Fact]
    public void An_included_manifest_that_includes_again_is_refused()
    {
        WriteFamily("""{ "include": ["b/programs.json"], "programs": [] }""");
        var nested = Path.Combine(_folder, "a", "b");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "programs.json"), """{ "programs": [] }""");

        var refusal = Assert.Throws<ShaderBuildException>(() => ShaderManifest.Load(Write("""{ "include": ["a/programs.json"] }""")));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("b/programs.json", refusal.Parameter);
    }

    [Theory]
    [InlineData("a\\programs.json")]
    [InlineData("a/b/programs.json")]
    [InlineData("../programs.json")]
    [InlineData("a.extra/programs.json")]
    [InlineData("a/other.json")]
    public void An_include_outside_the_family_manifest_layout_is_refused(string include)
    {
        var folder = Path.Combine(_folder, "root");
        Directory.CreateDirectory(folder);
        var part = Path.Combine(folder, include);
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        File.WriteAllText(part, """{ "programs": [] }""");
        var root = Path.Combine(folder, "programs.json");
        File.WriteAllText(root, JsonSerializer.Serialize(new { include = new[] { include } }));

        var refusal = Assert.Throws<ShaderBuildException>(() => ShaderManifest.Load(root));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal(include, refusal.Parameter);
    }

    private void WriteFamily(string json)
    {
        var family = Path.Combine(_folder, "a");
        Directory.CreateDirectory(family);
        File.WriteAllText(Path.Combine(family, "one.slang"), "");
        File.WriteAllText(Path.Combine(family, "programs.json"), json);
    }

    private string Write(string json)
    {
        var path = Path.Combine(_folder, "programs.json");
        File.WriteAllText(path, json);
        return path;
    }
}
