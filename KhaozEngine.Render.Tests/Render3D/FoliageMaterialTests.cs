using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class FoliageMaterialTests
{
    [Theory]
    [InlineData(false, 0f, 0f, true)]
    [InlineData(true, 0f, 0f, false)]
    [InlineData(false, .5f, 0f, false)]
    [InlineData(false, 0f, 1f, false)]
    public void OnlyDefaultOpaqueUntangentedMeshesQualify(bool maps, float cutoff, float tangent, bool expected)
    {
        ModelVertex[] vertices = [new(Vector3.Zero, Vector3.UnitY, Vector4.One),
            new(Vector3.UnitX, Vector3.UnitY, Vector4.One, Vector2.Zero, new Vector4(tangent, 0, 0, 0))];
        Assert.Equal(expected, FoliageMaterial.IsOpaque(maps, cutoff, vertices));
    }

    [Fact]
    public void RefusedReducedReceiverKeepsTheOldSetUntilRetryPublishesItsReplacement()
    {
        using var rig = new FoliagePipelinePreparationTests.ColourRig(ModelTargets.Base);
        using var atlas = rig.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            16, 16, GpuPixelFormat.R32Float, GpuTextureUsage.Sampled));
        var original = rig.Draw(opaque: true);
        var oldSet = Assert.IsType<FakeResourceSet>(original.Sets[0].Set);
        rig.Model.BindPointShadowAtlas(atlas, [], static _ => { });
        var refusal = new InvalidOperationException();
        rig.Factory.ResourceSetCreationFailure = set => ReferenceEquals(set.Layout, oldSet.Layout) ? refusal : null;

        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => rig.Draw(opaque: true)));
        rig.Retired.BeginFrame();
        Assert.False(oldSet.Disposed);
        Assert.Same(atlas, Assert.IsType<FakeResourceSet>(rig.Draw(opaque: false).Sets[0].Set).Bound("PointShadowMap"));

        rig.Factory.ResourceSetCreationFailure = null;
        var replacement = rig.Draw(opaque: true);
        var newSet = Assert.IsType<FakeResourceSet>(replacement.Sets[0].Set);
        Assert.Same(original.Pipeline, replacement.Pipeline);
        Assert.NotSame(oldSet, newSet);
        Assert.Same(atlas, newSet.Bound("PointShadowMap"));
        rig.Retired.BeginFrame();
        Assert.True(oldSet.Disposed);
        Assert.False(newSet.Disposed);
    }
}
