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
        [nameof(GoldenSnapshotTests.Golden3D_Bloom)] = Feature.DisplayBillboards,
        [nameof(GoldenSnapshotTests.Golden3D_FilledOverlay)] = Feature.DisplayFills,
        [nameof(GoldenSnapshotTests.Golden3D_HdrEmissiveBloom)] = Feature.Particles,
        [nameof(GoldenSnapshotTests.Golden3D_ParticlesFlipbook)] = Feature.Particles,
        [nameof(GoldenSnapshotTests.Golden3D_ParticlesModern)] = Feature.Particles,
        [nameof(GoldenSnapshotTests.Golden3D_TexturedBillboard_DepthInterleaved)] = Feature.TexturedBillboards,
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
                .Concat(NativeRendererAtmosphereTests.SkySnapshotScenes)
                .Concat(NativeRendererDecalTests.SnapshotScenes)
                .Append(NativeRendererScreenEffectsTests.DistortionFixture)
                .Append(NativeRendererMaterialTests.NormalFixture)
                .Append(NativeRendererWaterTests.SnapshotFixture)
                .Append(NativeRendererSkinTests.GoldenFixture)
                .Append(NativeRendererGroundTests.SplatFixture)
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
    [InlineData(Feature.Texture, "model")]
    [InlineData(Feature.Texture, "bounded water")]
    [InlineData(Feature.Texture, "silhouette")]
    [InlineData(Feature.Texture, "outline")]
    [InlineData(Feature.Texture, "skinned outline")]
    [InlineData(Feature.ProgressiveUpload, "ground")]
    public void AssetGapRefusesItsFirstRecord(NativeRendererFeature feature, string drawnAs)
    {
        MeshHandle mesh = default;
        SkinnedMeshHandle skin = default;
        var tube = SkinnedMeshBuilder.BuildTube(.25f, 1.4f, 8, 4, 2, Axis.Y);
        VerifyRefusal(32, 24, (scene, _) =>
        {
            scene.Post.RenderScale = RenderScale.MatchViewport;
            var box = MeshPrimitives.Box();
            byte[] white = [255, 255, 255, 255];
            switch (feature)
            {
                case Feature.Texture:
                    var atlas = scene.LoadTexture(white, 1, 1, TextureMipPolicy.AtlasGrid(1, 1));
                    mesh = scene.LoadMesh(drawnAs == "bounded water" ? MeshPrimitives.Plane(2, 2) : box, atlas);
                    if (drawnAs == "bounded water")
                        scene.LoadWaterDomain(mesh, WaterSurfaceDomain.Encode([Vector2.Zero, Vector2.UnitX, Vector2.UnitY]));
                    skin = scene.LoadSkinnedMesh(tube, atlas);
                    break;
                case Feature.ProgressiveUpload:
                    mesh = LoadStagedGround(scene, white);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(feature));
            }
        }, (scene, _) =>
        {
            if (drawnAs is "model" or "ground") scene.Draw(mesh, Matrix4x4.Identity);
            else if (drawnAs == "bounded water") scene.DrawWater(new WaterSurfaceMesh(mesh, default, Matrix4x4.Identity, new WaterLook()));
            else if (drawnAs == "silhouette") scene.DrawMeshSilhouette(mesh, Matrix4x4.Identity, Color.White, .1f);
            else if (drawnAs == "outline") scene.DrawMeshOutline(mesh, Matrix4x4.Identity, Color.White, 2f);
            else scene.DrawSkinnedOutline(skin, tube.RestPose, Matrix4x4.Identity, Color.White, 2f);
        }, shadows: null, feature);
    }

    /// <summary>Ground that came through an admitted upload, which native holds nothing of.</summary>
    internal static MeshHandle LoadStagedGround(Scene3D scene, byte[] texel)
    {
        var data = new SceneUploadData(MeshPrimitives.Tile(), null, null, default,
            new SceneGroundMaterialData(1, 1, [new TileGroundLayerImage { AlbedoRgba = texel }]));
        using var upload = scene.PrepareResourceUpload(data, new NativeUploadReservation(scene.MeasureResourceUpload(data)));
        upload.Advance(long.MaxValue);
        scene.CompleteResourceUploads();
        return scene.ResourceMesh(upload.Publish());
    }

    [Trait("NativeRendererGpu", "Required")]
    [Trait("GpuCandidate", "Required")]
    [NativeRendererCandidateTheory]
    [InlineData(LightShadowMode.Dynamic)]
    public void PointShadowsWithLitVisibilityStillRefuse(LightShadowMode mode)
    {
        VerifyRefusal(64, 48, (scene, _) => RefusedNativeView.Request(scene), (scene, _) => scene.AddLight(Vector3.UnitY, Color.White, 3f, 1f, new LightShadow(mode, 0)),
            shadows: null, Feature.LitVisibility);
    }

    [Trait("NativeRendererGpu", "Required")]
    [Trait("GpuCandidate", "Required")]
    [NativeRendererCandidateTheory]
    [InlineData(Feature.LitVisibility)]
    public void ADissolveStillRefusesWithLitVisibility(NativeRendererFeature feature)
    {
        MeshHandle box = default;
        VerifyRefusal(64, 48, (scene, _) =>
        {
            box = scene.LoadMesh(MeshPrimitives.Box());
            RefusedNativeView.Request(scene);
        }, (scene, _) =>
        {
            scene.Draw(new RigidInstanceDraw(box, Matrix4x4.Identity) { Dissolve = .4f, CutInsideInteriors = true });
            scene.DrawMeshSilhouette(box, Matrix4x4.Identity, Color.White, .1f, cutInsideInteriors: true);
            scene.DrawMeshOutlineDissolved(scene.BeginMeshOutline(Color.White, 2f), box, Matrix4x4.Identity, .4f,
                dissolveComplement: false, cutInsideInteriors: true);
        }, shadows: null, feature);
    }

    internal static void VerifyRefusal(int width, int height, Action<Scene3D, IGpuDevice> setup, Action<Scene3D, int> draw,
        ShadowSettings? shadows, NativeRendererFeature feature, Action<Scene3D>? verifyPrepared = null)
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
        verifyPrepared?.Invoke(scene);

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
