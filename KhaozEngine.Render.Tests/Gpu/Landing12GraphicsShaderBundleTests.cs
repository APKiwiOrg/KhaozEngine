using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class Landing12GraphicsShaderBundleTests
{
    [Fact]
    public void TheGraphicsFixtureBundleContainsEveryDrawAndReferenceVariant()
    {
        const string family = "landing12Graphics.";
        var bundle = GpuShaderBundle.FromAssembly(typeof(Landing12GraphicsShaderBundleTests).Assembly);
        (string Id, string Variant)[] expected =
        [
            ("depth-clip", ""),
            ("device-smoke", ""),
            ("material-mip-bias", "ground-band"),
            ("material-mip-bias", "ground-field"),
            ("material-mip-bias", "ground-field-unbiased"),
            ("material-mip-bias", "model-band"),
            ("material-mip-bias", "model-field"),
            ("material-mip-bias", "model-field-unbiased"),
            ("outline-composite", ""),
            ("outline-rigid-full", ""),
            ("outline-rigid-visible", ""),
            ("outline-silhouette", ""),
            ("outline-silhouette", "visibility3"),
            ("outline-silhouette-motion", ""),
            ("outline-silhouette-motion", "visibility4"),
            ("outline-skinned-full", ""),
            ("outline-skinned-visible", ""),
            ("rigid-motion-storage", ""),
            ("sampler-explicit-lod", ""),
            ("sampler-wrap", ""),
            ("skinning", ""),
            ("skinning", "split-uniforms"),
            ("submission-tint", ""),
            ("vertex-storage", ""),
            ("water-optics-texture-sampler", ""),
        ];
        var found = bundle.Programs.Where(program => program.Id.StartsWith(family, StringComparison.Ordinal))
            .Select(program => (Id: program.Id[family.Length..], program.Variant))
            .OrderBy(program => program.Id, StringComparer.Ordinal)
            .ThenBy(program => program.Variant, StringComparer.Ordinal);

        Assert.Equal(expected, found);
        Assert.DoesNotContain(bundle.ComputePrograms, program => program.Id.StartsWith(family, StringComparison.Ordinal));
    }

    [Fact]
    public void OutlineCompositeReferenceHasItsOwnVertexPayloads()
    {
        var reference = GpuShaderBundle.FromAssembly(typeof(Landing12GraphicsShaderBundleTests).Assembly)
            .Get("landing12Graphics.outline-composite").Vertex;
        var production = Render3DShaderBundle.Get("outline.composite").Vertex;

        Assert.False(reference.Spirv.Span.SequenceEqual(production.Spirv.Span));
        Assert.NotEqual(production.Msl, reference.Msl);
        Assert.NotEqual(production.Hlsl, reference.Hlsl);
    }
}
