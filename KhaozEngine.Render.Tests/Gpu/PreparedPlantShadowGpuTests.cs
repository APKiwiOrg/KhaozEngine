using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class PreparedPlantShadowGpuTests
{
    [GpuTheory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2328")]
    public void SolidPreparedPlantCastsAfterACutoutInTheSameCascade(bool rigidInteriorCut)
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        using var host = new NativeUploadTestScene(gpu.GpuDevice, keepNativeUploads: true);
        var scene = host.Scene;
        scene.Camera.Frame(PreparedPlantGpuScene.AnchorPosition, new Vector3(8));
        scene.Post.LightDirection = -Vector3.UnitY;
        scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
        scene.Post.Quality.Shadows.ShadowNearDistance = scene.Camera.Distance + 6f;
        scene.RequestShadowMapLayout(256, 1);
        var pixels = Enumerable.Range(0, 16)
            .SelectMany(i => new byte[] { 80, 160, 60, (byte)(i % 3 == 0 ? 0 : 255) }).ToArray();
        var masked = scene.LoadMesh(MeshPrimitives.Box(.5f),
            new GltfMaterialMaps(new DecodedImage(pixels, 4, 4), null, null, .5f));
        var solid = scene.LoadMesh(MeshPrimitives.Box(.75f));
        var cutout = rigidInteriorCut ? default : PreparedPlantGpuScene.Publish(host, masked);
        var plant = PreparedPlantGpuScene.Publish(host, solid, new Vector3(3f, 0f, 0f));
        if (rigidInteriorCut)
            scene.InteriorCut = InteriorCutShadowGpuTests.Stage.Field;

        void BeginWithCutout()
        {
            scene.Begin();
            scene.EffectTimeSeconds = 0f;
            if (rigidInteriorCut)
            {
                var caster = PreparedPlantGpuScene.AnchorPosition + new Vector3(-1f, .5f, 0f);
                scene.Draw(new RigidInstanceDraw(masked, Matrix4x4.CreateTranslation(caster))
                {
                    CutInsideInteriors = true,
                    ShadowOnly = true,
                });
            }
            else
                PreparedPlantGpuScene.Draw(scene, cutout, shadows: true);
        }

        BeginWithCutout();
        host.Render();
        var fit = SkinnedFixturePreview.ReadCascadeFit(scene);
        var cutoutDepth = SkinnedFixturePreview.ReadShadowMap(scene);
        Assert.Contains(cutoutDepth, depth => depth < 1f);

        BeginWithCutout();
        PreparedPlantGpuScene.Draw(scene, plant, shadows: true);
        using var commands = host.Device.Factory.CreateCommandList();
        if (gpu.GpuDevice is VulkanGpuDevice && commands is VulkanCommandList { GraphicsBinds.AssertsBoundSetLayouts: true })
        {
            // The managed Vulkan flush binds the leftover set under the empty layout and its validation refuses it.
            Assert.Throws<InvalidOperationException>(() => host.Render(commands, commands));
            return;
        }
        host.Render(commands, commands);

        Assert.Equal(rigidInteriorCut ? 1 : 0, scene.LastShadowPassDiagnostics.RigidDrawCalls);
        Assert.Equal(rigidInteriorCut ? 1 : 2, scene.FoliageShadowDrawCalls);
        Assert.Equal(fit, SkinnedFixturePreview.ReadCascadeFit(scene));
        var mixedDepth = SkinnedFixturePreview.ReadShadowMap(scene);
        Assert.Contains(cutoutDepth.Zip(mixedDepth), depth => depth.First == 1f && depth.Second < 1f);
    }
}

internal static class PreparedPlantGpuScene
{
    static readonly RenderAnchor Anchor = new(3, 0, -2);

    internal static Vector3 AnchorPosition => new(Anchor.X, Anchor.Y, Anchor.Z);

    internal static SceneResourceHandle Publish(NativeUploadTestScene host, MeshHandle mesh, Vector3 offset = default) =>
        NativeResourceUploadGpuTests.Publish(host.Scene, host.Device, new(null, null,
            new SceneFoliageSource(Anchor, new[] { Matrix4x4.CreateTranslation(offset) }, new[] { .1f }, new[] { 0 },
                [new("plant", [mesh], FoliageMotionProfile.Blade, true)], SceneFoliageTransformSpace.AnchorLocal), default));

    internal static void Draw(Scene3D scene, SceneResourceHandle plant, bool shadows) =>
        Assert.Equal(1, scene.DrawPreparedFoliage(plant, Vector3.Zero, new FoliageRenderSettings(), Anchor, shadows: shadows));
}
