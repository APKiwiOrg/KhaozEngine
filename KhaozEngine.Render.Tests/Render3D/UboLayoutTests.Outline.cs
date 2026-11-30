using System;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public partial class UboLayoutTests
{
    [Theory, MemberData(nameof(OutlineShaderBundleTests.Keys), MemberType = typeof(OutlineShaderBundleTests))]
    public void BundledOutlineMatchesPackedUniforms(string id, string variant)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        var vertex = new LitModelPackingTests.SpirvPacking(program.Vertex.Spirv.Span);
        var fragment = new LitModelPackingTests.SpirvPacking(program.Fragment.Spirv.Span);
        if (program.Id == "outline.composite")
        {
            fragment.AssertBlock(0, 6, 0, 16, 32);
            return;
        }

        bool linearSkinning = program.Id.StartsWith("outline.skinned-", StringComparison.Ordinal);
        uint[] drawOffsets = linearSkinning ? [0, 64, 128, 144] : [0, 64, 128, 144, 160, 176];
        foreach (var stage in new[] { vertex, fragment })
        {
            var draw = stage.AssertBlock(0, 0, drawOffsets);
            stage.AssertMatrix(draw[0], 0);
            stage.AssertMatrix(draw[0], 1);
        }
        if (linearSkinning)
        {
            var palette = vertex.AssertBlock(2, 0, 0);
            vertex.AssertArray(palette, 0, SkinningMath.MaxBonesPerDraw,
                TargetOutlineSkinningStore.PaletteSlotBytes / SkinningMath.MaxBonesPerDraw, matrix: true);
        }
    }
}
