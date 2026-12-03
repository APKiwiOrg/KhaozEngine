using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

public sealed class RendererPerfShaderIdentityTests
{
    [Theory]
    [InlineData(nameof(ShaderSources.ModelMotionVert))]
    [InlineData(nameof(ShaderSources.SkinnedModelMotionVert))]
    [InlineData(nameof(ShaderSources.ModelCpuSkinnedMotionVert))]
    [InlineData(nameof(ShaderSources.ModelMotionFrag))]
    [InlineData(nameof(ShaderSources.SkinnedModelMotionFrag))]
    public void Generated_source_only_change_changes_shader_digest(string field)
    {
        string name = typeof(ShaderSources).FullName + "." + field;
        string source = (string)typeof(ShaderSources).GetField(field)!.GetValue(null)!;
        SortedDictionary<string, string> sources = RendererPerfExecutable.ShaderSourcesByName();
        Assert.True(sources.ContainsKey(name), "Generated GPU source is absent: " + name);
        Assert.Equal(source, sources[name]);
        Assert.Equal(Hash(source), RendererPerfExecutable.ShaderHashes[name]);
        Assert.Equal(RendererPerfExecutable.ShaderSha256, Digest(sources));
        sources[name] = source + "\n// generated-source-only revision\n";
        Assert.NotEqual(RendererPerfExecutable.ShaderSha256, Digest(sources));
        Assert.Equal(Digest(sources), Digest(sources.Reverse()));
    }

    [Theory]
    [InlineData("ocean.row", "ocean.row/256")]
    [InlineData("ocean.column", "ocean.column/256")]
    public void Hashed_render3d_bundle_contains_the_wide_ocean_program(string id, string oldKey)
    {
        string key = RendererPerfExecutable.Render3DBundleKey;
        byte[] bytes = RendererPerfExecutable.ShaderBundlesByName()[key];
        Assert.Equal(RendererPerfRecipe.Hash(bytes), RendererPerfExecutable.ShaderHashes[key]);
        using var stream = new MemoryStream(bytes);
        var program = GpuShaderBundle.Load(stream, key).GetCompute(id, "n256");
        Assert.Equal((128u, 1u, 1u), (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ));
        Assert.DoesNotContain(oldKey, RendererPerfExecutable.ShaderHashes.Keys);
    }

    [Theory]
    [InlineData("water.surface", "surfaceVertex")]
    [InlineData("water.clipmap", "clipmapVertex")]
    [InlineData("water.triangle", "surfaceVertex")]
    [InlineData("water.clipmap-triangle", "clipmapVertex")]
    [InlineData("water.bounded", "boundedVertex")]
    public void Hashed_render3d_bundle_contains_water_geometry(string id, string entry)
    {
        string key = RendererPerfExecutable.Render3DBundleKey;
        byte[] bytes = RendererPerfExecutable.ShaderBundlesByName()[key];
        Assert.Equal(RendererPerfRecipe.Hash(bytes), RendererPerfExecutable.ShaderHashes[key]);
        using var stream = new MemoryStream(bytes);
        Assert.Equal(entry, GpuShaderBundle.Load(stream, key).Get(id).Vertex.EntryPoint);
    }

    [Theory]
    [InlineData("temporal.resolve", "checked")]
    [InlineData("temporal.accumulate-display", "certified")]
    [InlineData("temporal.detail-resolve", "")]
    public void Hashed_render3d_bundle_contains_temporal_program(string id, string variant)
    {
        string key = RendererPerfExecutable.Render3DBundleKey;
        byte[] bytes = RendererPerfExecutable.ShaderBundlesByName()[key];
        Assert.Equal(RendererPerfRecipe.Hash(bytes), RendererPerfExecutable.ShaderHashes[key]);
        using var stream = new MemoryStream(bytes);
        var program = GpuShaderBundle.Load(stream, key).Get(id, variant);
        Assert.Equal((id, variant), (program.Id, program.Variant));
        Assert.DoesNotContain(RendererPerfExecutable.ShaderHashes.Keys, name =>
            name.StartsWith(typeof(ShaderSources).FullName + ".Temporal", StringComparison.Ordinal));
    }

    static string Hash(string source) => RendererPerfRecipe.Hash(Encoding.UTF8.GetBytes(source));
    static string Digest(IEnumerable<KeyValuePair<string, string>> sources)
        => RendererPerfRecipe.Digest(new SortedDictionary<string, string>(sources.ToDictionary(p => p.Key, p => Hash(p.Value)), StringComparer.Ordinal));
}
