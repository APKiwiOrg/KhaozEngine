using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.MapDoc;
using Xunit;
using Xunit.Abstractions;
using Feature = KhaozEngine.Render3D.NativeRendererFeature;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class NativeRendererRosterTests(ITestOutputHelper output)
{
    static readonly Dictionary<string, NativeRendererFeature> SceneFeatures = new()
    {
        [nameof(GoldenSnapshotTests.Golden3D_AlphaOverlap)] = Feature.DisplayBillboards,
        [nameof(GoldenSnapshotTests.Golden3D_Beam_DepthInterleaved)] = Feature.Beams,
        [nameof(GoldenSnapshotTests.Golden3D_Bloom)] = Feature.Bloom,
        [nameof(GoldenSnapshotTests.Golden3D_Distortion)] = Feature.Distortion,
        [nameof(GoldenSnapshotTests.Golden3D_FilledOverlay)] = Feature.DisplayFills,
        [nameof(GoldenSnapshotTests.Golden3D_GroundDecals)] = Feature.GroundDecals,
        [nameof(GoldenSnapshotTests.Golden3D_HdrEmissiveBloom)] = Feature.Bloom,
        [nameof(GoldenSnapshotTests.Golden3D_NormalRoughness)] = Feature.MaterialMaps,
        [nameof(GoldenSnapshotTests.Golden3D_ParticlesFlipbook)] = Feature.Particles,
        [nameof(GoldenSnapshotTests.Golden3D_ParticlesModern)] = Feature.Particles,
        [nameof(GoldenSnapshotTests.Golden3D_ShadowBlob)] = Feature.BlobShadows,
        [nameof(GoldenSnapshotTests.Golden3D_SkinnedNormalRoughness)] = Feature.Skinning,
        [nameof(GoldenSnapshotTests.Golden3D_Sky)] = Feature.Sky,
        [nameof(GoldenSnapshotTests.Golden3D_SkyWorldSun)] = Feature.Sky,
        [nameof(GoldenSnapshotTests.Golden3D_SplatShadow)] = Feature.Splat,
        [nameof(GoldenSnapshotTests.Golden3D_TelegraphGroundVoid)] = Feature.GroundDecals,
        [nameof(GoldenSnapshotTests.Golden3D_TelegraphModern)] = Feature.GroundDecals,
        [nameof(GoldenSnapshotTests.Golden3D_TexturedBillboard_DepthInterleaved)] = Feature.TexturedBillboards,
        [nameof(GoldenSnapshotTests.Golden3D_Water)] = Feature.Sky,
    };

    public static IEnumerable<object[]> UnportedScenes => SceneFeatures.Keys.Select(name => new object[] { name });

    [Fact]
    public void EveryGoldenSnapshot3DSceneHasANativeRow()
    {
        var golden3d = typeof(GoldenSnapshotTests).GetMethods()
            .Where(method => method.IsDefined(typeof(GpuFactAttribute), inherit: false)
                && !method.Name.StartsWith("Golden2D_", StringComparison.Ordinal))
            .Select(method => method.Name);
        Assert.Equal(golden3d.Order(StringComparer.Ordinal),
            SceneFeatures.Keys.Concat(NativeRendererFirstFrameTests.P1Scenes)
                .Concat(NativeRendererOutputTests.GoldenScenes)
                .Append(NativeDirectionalShadowTests.ShadowMapFixture).Order(StringComparer.Ordinal));
    }

    [Trait("NativeRendererGpu", "Required")]
    [Trait("GpuCandidate", "Required")]
    [NativeRendererCandidateTheory]
    [MemberData(nameof(UnportedScenes))]
    public void UnportedSceneRefusesItsFirstRecord(string name)
    {
        var scene = new GoldenSnapshotTests(output)
        {
            VerifyFirstRecord = (width, height, setup, draw, shadows) =>
            {
                VerifyRefusal(width, height, (fixture, _) => setup(fixture), draw, shadows, SceneFeatures[name]);
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(scene, name, alternate: false));
    }

    [Trait("NativeRendererGpu", "Required")]
    [Trait("GpuCandidate", "Required")]
    [NativeRendererCandidateTheory]
    [InlineData(Feature.Texture)]
    [InlineData(Feature.Prop)]
    [InlineData(Feature.ProgressiveUpload)]
    public void AssetGapRefusesItsFirstRecord(NativeRendererFeature feature)
    {
        MeshHandle mesh = default;
        VerifyRefusal(32, 24, (scene, device) =>
        {
            scene.Post.RenderScale = RenderScale.MatchViewport;
            var box = MeshPrimitives.Box();
            byte[] white = [255, 255, 255, 255];
            switch (feature)
            {
                case Feature.Texture:
                    mesh = scene.LoadMesh(box, scene.LoadTexture(white, 1, 1, TextureMipPolicy.AtlasGrid(1, 1)));
                    break;
                case Feature.Prop:
                    var maps = new GltfMaterialMaps(new DecodedImage(white, 1, 1), null, null);
                    mesh = Assert.Single(scene.LoadPropMeshes([new(box, maps)]));
                    break;
                case Feature.ProgressiveUpload:
                    var data = new SceneUploadData(box, null, null, default);
                    using (var upload = scene.PrepareResourceUpload(data, new NativeUploadReservation(scene.MeasureResourceUpload(data))))
                    {
                        upload.Advance(long.MaxValue);
                        device.WaitForIdle();
                        mesh = scene.ResourceMesh(upload.Publish());
                    }
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(feature));
            }
        }, (scene, _) => scene.Draw(mesh, Matrix4x4.Identity), shadows: null, feature);
    }

    [Trait("NativeRendererGpu", "Required")]
    [Trait("GpuCandidate", "Required")]
    [NativeRendererCandidateTheory]
    [InlineData(TemporalUpscale.Performance)]
    public void TemporalAaRefusesItsFirstRecord(TemporalUpscale preset)
    {
        VerifyRefusal(64, 48, (scene, _) =>
        {
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.RenderScale = RenderScale.Temporal;
            scene.Post.Temporal.Upscale = preset;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        }, (_, _) => { }, shadows: null, Feature.Temporal);
    }

    [Trait("NativeRendererGpu", "Required")]
    [Trait("GpuCandidate", "Required")]
    [NativeRendererCandidateTheory]
    [InlineData(Feature.Bloom)]
    [InlineData(Feature.Fxaa)]
    public void AnUnportedFilterStillRefusesOnASupportedOutputRoute(NativeRendererFeature filter)
    {
        VerifyRefusal(64, 48, (scene, _) =>
        {
            if (filter == Feature.Bloom)
            {
                scene.Post.Hdr.Enabled = false;
                scene.Post.Bloom.Enabled = true;
            }
            else
            {
                scene.Post.Quality.AntiAliasing = AntiAliasing.Msaa(4, postFxaa: true);
            }
        }, (_, _) => { }, shadows: null, filter);
    }

    [Trait("NativeRendererGpu", "Required")]
    [Trait("GpuCandidate", "Required")]
    [NativeRendererCandidateTheory]
    [InlineData(LightShadowMode.Dynamic)]
    public void PointShadowRequestsStillRefuseAfterPointLightAdmission(LightShadowMode mode)
    {
        VerifyRefusal(64, 48, (scene, _) => scene.Post.Quality.Shadows.PointShadows.Enabled = true,
            (scene, _) => scene.AddLight(Vector3.UnitY, Color.White, 3f, 1f, new LightShadow(mode, 0)),
            shadows: null, Feature.PointShadows);
    }

    static void VerifyRefusal(int width, int height, Action<Scene3D, IGpuDevice> setup, Action<Scene3D, int> draw,
        ShadowSettings? shadows, NativeRendererFeature feature)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, shadows, renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        setup(scene, device);
        scene.Begin();
        draw(scene, 0);
        scene.PrepareFrame(width, height);

        using (GpuRecording.Open(device, commands, nameof(VerifyRefusal)))
        {
            Assert.False(scene.TryRecordNativeFrame(commands, width, height, target, out var failure));
            Assert.Equal(0u, failure.RecordResults.recorded_pass_count);
            Assert.Equal(0u, failure.RecordResults.recorded_draw_count);
            var refusal = failure.ToException();
            Assert.Equal(NativeRendererRefusal.FeatureUnported, refusal.Reason);
            Assert.Equal(feature, refusal.Feature);
            Assert.Equal(device.Backend, refusal.Backend);
        }
    }

}
