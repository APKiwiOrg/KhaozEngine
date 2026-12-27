using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Scenes that mix the features of effects, water and worlds, paired with managed.</summary>
[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererCombinedSceneTests(ITestOutputHelper output)
{
    const int Width = 151, Height = 105, Frames = 4;

    static readonly Vector3 FarOrigin = new(180000f, 32f, -260000f);

    [NativeRendererCandidateTheory]
    [InlineData("ldr")]
    [InlineData("hdr")]
    [InlineData("msaa")]
    [InlineData("temporal")]
    [InlineData("far origin")]
    [InlineData("switching")]
    public void EveryEffectOverWaterInFogMatchesManaged(string route)
    {
        using var gpu = OpenCandidate();
        bool temporal = route is "temporal" or "far origin", switching = route == "switching";
        var origin = route == "far origin" ? FarOrigin : Vector3.Zero;
        // Each frame of the switching route changes how the whole view is sampled.
        (AntiAliasing Aa, int Samples, bool Temporal)[] switched =
            [(AntiAliasing.Off, 1, false), (AntiAliasing.Msaa(4), 4, false), (AntiAliasing.Temporal, 1, true), (AntiAliasing.Off, 1, false)];
        int drawn = 0;
        PairedRendererParity.Run(gpu.GpuDevice, "effects_scene_" + route.Replace(' ', '_'), Width, Height, scene =>
        {
            var stage = NativeRendererDebugEffectsTests.SetUp(scene, origin, water: true);
            var post = scene.Post;
            post.Hdr.Enabled = post.Bloom.Enabled = route != "ldr";
            post.Atmosphere.Enabled = true;
            post.AmbientOcclusion.Enabled = temporal;
            post.Quality.AntiAliasing = temporal ? AntiAliasing.Temporal : route == "msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
            post.Temporal.Upscale = TemporalUpscale.Quality;
            var sprite = scene.LoadTexture([200, 50, 190, 230], 1, 1, TextureMipPolicy.None);
            var atlas = scene.LoadTexture(NativeRendererTextureEffectsTests.SheetPixels(), 128, 128, TextureMipPolicy.AtlasGrid(4, 4));
            var overlay = scene.LoadMesh(NativeRendererOverlayMeshTests.ColoredBox(new(.2f, .65f, .95f, .55f), wide: false));
            return frame =>
            {
                if (switching) (post.Quality.AntiAliasing, post.AmbientOcclusion.Enabled) = (switched[frame].Aa, switched[frame].Temporal);
                stage(frame, true, frame >= 2);
                scene.Camera.Frame(origin + new Vector3(.06f * frame, .5f, 0f), new Vector3(6f, 4f, 5f));
                NativeRendererVertexEffectsTests.DrawVertexEffects(scene, origin);
                NativeRendererParticleTests.DrawShapes(scene, origin, 9);
                scene.DrawParticle(new ParticleSprite
                {
                    Position = origin + new Vector3(.75f, .8f, 1.15f), Size = .48f, Color = new Color(.8f, .85f, 1f, .75f),
                    Flipbook = new ParticleFlipbook(atlas, 4, 4, default, 0f, true), FlipbookFrame = frame * 5.25f,
                });
                scene.DrawBillboard(sprite, origin + new Vector3(-.9f, .7f, .9f), .55f, Color.White);
                scene.DrawOverlayMesh(overlay, Matrix4x4.CreateTranslation(origin + new Vector3(.65f, .5f, 0f)));
                scene.DrawDistortion(new DistortionSprite { Position = origin + new Vector3(.2f, -.1f, 1.6f), Size = .9f, Strength = .4f });
            };
        }, output, compareGolden: false, frames: Frames, compareEveryFrame: true, compareBeforePixels: (managed, native, trace) =>
            {
                NativeRendererDebugEffectsTests.CompareVertices(managed, native, trace);
                NativeRendererVertexEffectsTests.CompareVertices(managed, native, trace);
                NativeRendererTextureEffectsTests.CompareRuns(managed, native, trace);
                NativeRendererParticleTests.CompareParticles(managed, native, trace);
                NativeRendererOverlayMeshTests.CompareSlots(native, trace, 1);
                NativeRendererScreenEffectsTests.CompareUploads(managed, native, trace);
                NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
                if (!switching) return;
                var expected = switched[drawn];
                Assert.Equal((expected.Samples, expected.Temporal), (native.RenderTargetSampleCount, native.TemporalActive));
            }, verifyFrame: scene =>
            {
                if (switching) return;
                Assert.Equal(route == "msaa" ? 4 : 1, scene.RenderTargetSampleCount);
                Assert.Equal(temporal, scene.TemporalActive);
                Assert.Equal(temporal ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled, scene.EffectiveAmbientOcclusion);
            }, captureComparison: _ => drawn++);
        Assert.Equal(Frames, drawn);
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("temporal")]
    [InlineData("msaa")]
    public void TheVillageMatchesManagedAsItsCameraMoves(string route)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var caustics = new PairedWaterCaustics(device, output, "village_" + route) { ShadowedLamps = true };
        var ocean = new PairedOceanMaps(device, output, "village_" + route);
        var shadows = new ShadowSettings
        {
            Mode = ShadowMode.ShadowMap, ShadowMapResolution = 512, ShadowCascadeCount = 2,
            PointShadows = new PointShadowSettings { FaceResolution = 64, MaxShadowedLights = 4, MaxStaticRebuildsPerFrame = 4 },
        };
        var rooms = InteriorCutStage.Field(Vector3.Zero);
        int observed = 0;
        PairedRendererParity.Run(device, "village_" + route, VillageStage.Width, VillageStage.Height, scene => new VillageStage(scene, route, rooms).Draw, output, compareGolden: false, frames: VillageStage.Frames, compareEveryFrame: true, shadows: shadows,
            compareBeforePixels: (managed, native, trace) =>
            {
                int frame = observed++;
                Assert.Equal((1, 1), (managed.WaterCausticDiagnostics.DrawnPlanes, native.WaterCausticDiagnostics.DrawnPlanes));
                if (frame > 0) Assert.Equal((2, 2), (managed.PointShadowedLights, native.PointShadowedLights));
                var plants = PairedFoliage.Compare(managed, native, trace);
                PairedFoliageShadows.Compare(managed, native, trace, output);
                PairedInteriorCut.Compare(device, managed, native, trace, rooms);
                caustics.Compare(managed, native, trace);
                // Managed knows no step at the second frame and counts the dropped view as one, so it lags there by a frame.
                if (frame is not (1 or VillageStage.DroppedFrame + 1)) ocean.Compare(managed, native);
                NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
                NativeRendererVertexEffectsTests.CompareVertices(managed, native, trace);
                NativeRendererTextureEffectsTests.CompareRuns(managed, native, trace);
                NativeRendererParticleTests.CompareParticles(managed, native, trace);
                NativeRendererScreenEffectsTests.CompareUploads(managed, native, trace);
                if (native.TemporalActive)
                {
                    PairedResolveState.Compare(managed, native, trace);
                    PairedSkinMotion.RequireSameBits(managed.ReadMotionTargetForTests(), native.ReadNativeMotionTarget());
                }
                Assert.NotEmpty(plants);
                Assert.Equal((2, 2), (managed.WaterPlaneCount, managed.BoundedWaterCount));
                Assert.True(native.LastShadowPassDiagnostics.Rendered);
                output.WriteLine($"village_{route} frame {frame}: {native.LastFrameStats.DrawCalls} draws, {plants.Length} plant patches, " +
                    $"{native.WaterCausticDiagnostics.DrawnPlanes} caustic planes, {native.PointShadowedLights} shadowed lamps.");
            });
        Assert.Equal(VillageStage.Frames, observed);
        CheckValidation(device);
    }
}
