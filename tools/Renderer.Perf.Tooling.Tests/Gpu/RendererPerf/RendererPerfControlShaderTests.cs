using System;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

[Collection("NativeDeviceLifecycle")]
public sealed partial class RendererPerfControlShaderTests
{
    [Fact]
    public void Chain_retains_its_workgroup()
    {
        var chain = GpuShaderBundle.FromAssembly(typeof(RendererPerfControlShaderTests).Assembly)
            .GetCompute("perf.control-chain");
        Assert.Equal((1u, 1u, 1u), (chain.ThreadGroupSizeX, chain.ThreadGroupSizeY, chain.ThreadGroupSizeZ));
    }

    [Fact]
    public void Corpus_retains_all_control_work_for_spirv_hlsl_and_msl()
    {
        var corpus = RendererPerfControlShaders.Corpus;
        Assert.Equal(new[]
        {
            ("chain.comp", 1u, 0, 0, 0, 1),
            ("stream.comp", 256u, 0, 0, 0, 1),
            ("fma.comp", 64u, 128, 0, 0, 8),
            ("dependent.comp", 64u, 0, 64, 64, 1),
            ("fullscreen", 0u, 0, 0, 0, 4),
            ("depth-read", 0u, 0, 0, 0, 1)
        }, corpus.Select(row => (row.Name, row.LocalX, row.FmaInstructions, row.Divides, row.Roots, row.Stores)));
        Assert.All(corpus, row =>
        {
            Assert.Equal(64, row.SourceSha256.Length);
            Assert.Equal(64, row.SpirvSha256.Length);
            Assert.Equal(64, row.HlslSha256.Length);
            Assert.Equal(64, row.MslSha256.Length);
        });
        Assert.Equal(0, RendererPerfControlShaders.Count(RendererPerfToolPrograms.Compute("grid-1").Compute.Spirv.Span, 62));
        var bundle = RendererPerfExecutable.ShaderBundlesByName()[RendererPerfExecutable.ToolBundleKey];
        Assert.Equal(RendererPerfRecipe.Hash(bundle), RendererPerfExecutable.ShaderHashes[RendererPerfExecutable.ToolBundleKey]);
    }

    [Fact]
    public void Depth_read_uses_an_explicit_texel_fetch()
    {
        const uint OpImageFetch = 95;
        var fragment = RendererPerfControlShaders.Graphics("depth-read").Fragment;
        Assert.Equal(1, RendererPerfControlShaders.Count(fragment.Spirv.Span, OpImageFetch));
    }
}
