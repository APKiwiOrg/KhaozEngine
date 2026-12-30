using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using Xunit;
using Xunit.Abstractions;
using Feature = KhaozEngine.Render3D.NativeRendererFeature;

namespace KhaozEngine.Tests.Render3D;

public sealed class NativeFrameCensusTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(Feature.Sky, nameof(GoldenSnapshotTests.Golden3D_SkyWorldSun))]
    [InlineData(Feature.Ldr, nameof(GoldenSnapshotTests.Golden3D_HdrOff_MatchesLegacyChain))]
    [InlineData(Feature.Bloom, nameof(GoldenSnapshotTests.Golden3D_Bloom))]
    [InlineData(Feature.Msaa, nameof(GoldenSnapshotTests.Golden3D_HdrMsaa))]
    [InlineData(Feature.KeyShadowMap, nameof(GoldenSnapshotTests.Golden3D_ShadowMap))]
    [InlineData(Feature.BlobShadows, nameof(GoldenSnapshotTests.Golden3D_ShadowBlob))]
    [InlineData(Feature.GroundDecals, nameof(GoldenSnapshotTests.Golden3D_GroundDecals))]
    [InlineData(Feature.Water, nameof(GoldenSnapshotTests.Golden3D_Water))]
    [InlineData(Feature.Particles, nameof(GoldenSnapshotTests.Golden3D_ParticlesModern))]
    [InlineData(Feature.Distortion, nameof(GoldenSnapshotTests.Golden3D_Distortion))]
    [InlineData(Feature.DisplayBillboards, nameof(GoldenSnapshotTests.Golden3D_AlphaOverlap))]
    [InlineData(Feature.TexturedBillboards, nameof(GoldenSnapshotTests.Golden3D_TexturedBillboard_DepthInterleaved))]
    [InlineData(Feature.Beams, nameof(GoldenSnapshotTests.Golden3D_Beam_DepthInterleaved))]
    [InlineData(Feature.Skinning, nameof(GoldenSnapshotTests.Golden3D_SkinnedNormalRoughness))]
    [InlineData(Feature.Splat, nameof(GoldenSnapshotTests.Golden3D_SplatShadow))]
    [InlineData(Feature.MaterialMaps, nameof(GoldenSnapshotTests.Golden3D_NormalRoughness))]
    public void GoldenQueueContributesItsFeature(NativeRendererFeature feature, string name)
    {
        void Verify(int width, int height, Action<Scene3D> setup, Action<Scene3D, int> draw, ShadowSettings? shadows)
        {
            using var device = new FakeGpuDevice(maxMsaaSampleCount: 4);
            using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
                (uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
            using var target = device.Factory.CreateFramebuffer(null, texture);
            using var scene = new Scene3D(device, target.Outputs, shadows, renderer: RendererKind.Managed);
            scene.EnableManagedFrameDigestCapture();
            setup(scene);
            scene.Begin();
            draw(scene, 0);
            scene.LatchFrameView(width, height);
            AssertRequired(scene, feature);
            throw new NativeGoldenCapture.Verified();
        }

        var fixture = new GoldenSnapshotTests(output) { VerifyFirstRecord = Verify };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(fixture, name, false));
    }

    [Theory]
    [InlineData(Feature.Atmosphere)]
    [InlineData(Feature.ColorGrade)]
    [InlineData(Feature.Quantization)]
    [InlineData(Feature.Dither)]
    [InlineData(Feature.Fxaa)]
    [InlineData(Feature.Temporal)]
    [InlineData(Feature.AmbientOcclusion)]
    [InlineData(Feature.Supersampling)]
    [InlineData(Feature.PointLights)]
    [InlineData(Feature.PointShadows)]
    [InlineData(Feature.DisplayBillboards)]
    [InlineData(Feature.Beams)]
    [InlineData(Feature.Trails)]
    [InlineData(Feature.DepthLines)]
    [InlineData(Feature.Transition)]
    [InlineData(Feature.InteriorCut)]
    [InlineData(Feature.DebugView)]
    [InlineData(Feature.TileGround)]
    [InlineData(Feature.Terrain)]
    [InlineData(Feature.Dissolve)]
    [InlineData(Feature.DirectionalIndirect)]
    [InlineData(Feature.MipDownsample)]
    [InlineData(Feature.LitVisibility)]
    public void SceneInputsContributeRequiredFeature(NativeRendererFeature feature)
    {
        using var device = new FakeGpuDevice();
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            480, 320, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, requestLitVisibility: feature == Feature.LitVisibility,
            renderer: RendererKind.Managed);
        scene.EnableManagedFrameDigestCapture();
        scene.Begin();
        Submit(scene, feature);
        scene.LatchFrameView(480, 320);
        AssertRequired(scene, feature);
        if (feature == Feature.TileGround) Assert.False(RequiresFeature(scene, Feature.Terrain));
    }

    [Fact]
    public void BoundedWaterContributesBeforeRecording()
    {
        using var rig = new MotionTestScene();
        Scene3D scene = rig.Scene;
        scene.EnableManagedFrameDigestCapture();
        byte[] domain = WaterSurfaceDomain.Encode([Vector2.Zero, Vector2.UnitX, Vector2.UnitY]);
        MeshHandle mesh = scene.LoadWaterMesh(MeshPrimitives.Plane(2, 2), domain);
        scene.Begin();
        scene.DrawWater(new WaterSurfaceMesh(mesh, default, Matrix4x4.Identity, new WaterLook()));

        scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);

        AssertRequired(scene, Feature.Water);
    }

    [Fact]
    public void QueuedCoverageContributesBeforeManagedPreparation()
    {
        using var fixture = new CoveragePublicationFixture();
        fixture.Scene.EnableManagedFrameDigestCapture();
        fixture.Begin();
        fixture.Queue();
        fixture.Scene.LatchFrameView(128, 96);
        AssertRequired(fixture.Scene, Feature.Coverage);
    }

    [Theory]
    [InlineData(Feature.OverlayMeshes)]
    [InlineData(Feature.Silhouettes)]
    [InlineData(Feature.TargetOutlines)]
    [InlineData(Feature.Foliage)]
    public void RigidEffectsRequireALiveSubmissionAfterSlotReuse(NativeRendererFeature feature)
    {
        Assert.Equal((false, true), (Capture(hasLiveEffect: false), Capture(hasLiveEffect: true)));

        bool Capture(bool hasLiveEffect)
        {
            using var rig = new MotionTestScene();
            Scene3D scene = rig.Scene;
            scene.EnableManagedFrameDigestCapture();
            MeshHandle mesh = scene.LoadMesh(MeshPrimitives.Box());
            scene.Begin();
            using var staleBatch = QueueEffect(scene, mesh, feature);
            scene.UnloadMesh(mesh);
            MeshHandle replacement = scene.LoadMesh(MeshPrimitives.Box());
            Assert.Equal(mesh.Index, replacement.Index);
            Assert.NotEqual(mesh.Generation, replacement.Generation);
            scene.Draw(replacement, Matrix4x4.Identity);
            using var liveBatch = hasLiveEffect ? QueueEffect(scene, replacement, feature) : null;

            scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);
            return RequiresFeature(scene, feature);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachLiveMeshOfTheQueueContributesItsFeaturesInEveryFrame(bool live)
    {
        using var rig = new MotionTestScene();
        Scene3D scene = rig.Scene;
        scene.EnableManagedFrameDigestCapture();
        MeshHandle ground = scene.LoadMesh(GroundLayerImages.FlatTileMesh(),
            scene.LoadSplatMaterial(1, 1, GroundLayerImages.FlatSplatLayers(1)));
        MeshHandle stale = scene.LoadMesh(MeshPrimitives.Box());
        scene.UnloadMesh(stale);
        MeshHandle replacement = scene.LoadMesh(MeshPrimitives.Box());
        Assert.Equal(stale.Index, replacement.Index);
        for (int frame = 0; frame < 2; frame++)
        {
            scene.Begin();
            scene.Draw(new RigidInstanceDraw(stale, Matrix4x4.Identity) { Dissolve = .4f });
            scene.Draw(new RigidInstanceDraw(replacement, Matrix4x4.Identity) { Dissolve = live ? .4f : 0f });
            if (live) scene.Draw(ground, Matrix4x4.Identity);

            scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);

            Assert.Equal((live, live), (RequiresFeature(scene, Feature.Dissolve), RequiresFeature(scene, Feature.Terrain)));
        }
    }

    [Fact]
    public void SkinnedOutlinesRequireALiveSubmissionAfterSlotReuse()
    {
        Assert.Equal((false, true), (Capture(hasLiveOutline: false), Capture(hasLiveOutline: true)));

        static bool Capture(bool hasLiveOutline)
        {
            using var rig = new MotionTestScene();
            Scene3D scene = rig.Scene;
            scene.EnableManagedFrameDigestCapture();
            SkinnedMeshHandle mesh = rig.LoadTube(out var tube);
            MeshHandle rigid = scene.LoadMesh(MeshPrimitives.Box());
            scene.Begin();
            var group = scene.BeginMeshOutline(Color.White, 2);
            scene.DrawSkinnedOutline(group, mesh, tube.RestPose, Matrix4x4.Identity);
            scene.UnloadSkinnedMesh(mesh);
            SkinnedMeshHandle replacement = scene.LoadSkinnedMesh(tube);
            Assert.Equal(mesh.Index, replacement.Index);
            Assert.NotEqual(mesh.Generation, replacement.Generation);
            scene.Draw(rigid, Matrix4x4.Identity);
            if (hasLiveOutline)
                scene.DrawSkinnedOutline(group, replacement, tube.RestPose, Matrix4x4.Identity);

            scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);
            return RequiresFeature(scene, Feature.TargetOutlines);
        }
    }

    [Fact]
    public void CoverageRequiresALiveHostAmongQueuedActors()
    {
        Assert.Equal((false, true), (Capture(hasLiveActor: false), Capture(hasLiveActor: true)));

        static bool Capture(bool hasLiveActor)
        {
            using var fixture = new CoverageMultiActorFixture();
            Scene3D scene = fixture.Scene;
            scene.EnableManagedFrameDigestCapture();
            fixture.Begin();
            fixture.Queue(fixture.First, outlines: false);
            foreach (var mesh in fixture.First.Meshes)
                scene.UnloadSkinnedMesh(mesh);
            if (hasLiveActor)
                fixture.Queue(fixture.Second, outlines: false);

            scene.LatchFrameView(128, 96);
            return RequiresFeature(scene, Feature.Coverage);
        }
    }

    [Fact]
    public void CoverageSkipsReleasedEquipmentAfterSlotReuse()
    {
        using var fixture = new CoveragePublicationFixture();
        Scene3D scene = fixture.Scene;
        scene.EnableManagedFrameDigestCapture();
        fixture.Begin();
        fixture.Queue();
        MeshHandle equipment = fixture.Binding.PreparedEquipmentDraws.Span[0].Rigid.Mesh;
        fixture.Host.Cache.Dispose();
        MeshHandle replacement = scene.LoadMesh(MeshPrimitives.Box());
        Assert.Equal(equipment.Index, replacement.Index);
        Assert.NotEqual(equipment.Generation, replacement.Generation);
        scene.Draw(replacement, Matrix4x4.Identity);

        scene.LatchFrameView(128, 96);
        Assert.False(RequiresFeature(scene, Feature.Coverage));
    }

    private static FoliageBatch? QueueEffect(Scene3D scene, MeshHandle mesh, NativeRendererFeature feature)
    {
        switch (feature)
        {
            case Feature.OverlayMeshes:
                scene.DrawOverlayMesh(mesh, Matrix4x4.Identity);
                break;
            case Feature.Silhouettes:
                scene.DrawMeshSilhouette(mesh, Matrix4x4.Identity, Color.White, .1f);
                break;
            case Feature.TargetOutlines:
                scene.DrawMeshOutline(mesh, Matrix4x4.Identity, Color.White, 2);
                break;
            case Feature.Foliage:
                var batch = scene.CreateFoliageBatch(
                    [new FoliageInstance(mesh, Matrix4x4.Identity, .1f, CastsShadows: true)]);
                Assert.True(scene.DrawFoliage(batch, Vector3.Zero, new FoliageRenderSettings()) > 0);
                return batch;
            default:
                throw new ArgumentOutOfRangeException(nameof(feature), feature, null);
        }
        return null;
    }

    private static void Submit(Scene3D scene, NativeRendererFeature feature)
    {
        switch (feature)
        {
            case Feature.Atmosphere:
                scene.Post.Atmosphere.Enabled = true;
                break;
            case Feature.ColorGrade:
                scene.Post.ColorGrade.Look = new ColorGradeLut(new Vector3[ColorGradeLut.SampleCount]);
                break;
            case Feature.Quantization:
            case Feature.Dither:
                scene.Post.Quantize = true;
                scene.Post.Dither = feature == Feature.Dither;
                break;
            case Feature.Fxaa:
                scene.Post.Quality.AntiAliasing = AntiAliasing.Fxaa;
                break;
            case Feature.Temporal:
                scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
                break;
            case Feature.AmbientOcclusion:
                scene.Post.AmbientOcclusion.Enabled = true;
                break;
            case Feature.Supersampling:
                scene.Post.Quality.AntiAliasing = AntiAliasing.Ssaa(2f);
                break;
            case Feature.PointLights:
                scene.AddLight(Vector3.Zero, Color.White, 3, 1);
                break;
            case Feature.PointShadows:
                scene.Post.Quality.Shadows.PointShadows.Enabled = true;
                scene.AddLight(Vector3.Zero, Color.White, 3, 1, LightShadow.Dynamic);
                break;
            case Feature.DisplayBillboards:
                scene.DrawBillboard(Vector3.Zero, .3f, Color.White, BillboardBlend.Additive);
                break;
            case Feature.Beams:
                scene.DrawBeam(Vector3.Zero, Vector3.UnitX, .3f, Color.White);
                break;
            case Feature.Trails:
                scene.DrawTrail([new(Vector3.Zero, .25f, 1), new(Vector3.UnitX, .25f, 1)], TrailStyle.Default);
                break;
            case Feature.DepthLines:
                scene.DebugWireSphere(Vector3.Zero, 1, Color.White);
                break;
            case Feature.Transition:
                var blink = new HardBlink();
                blink.Begin();
                scene.ScreenTransition = blink;
                break;
            case Feature.InteriorCut:
                scene.InteriorCut = InteriorHeightFieldBuilder.Build([new InteriorVolume
                {
                    Outline = [new(0, 0), new(2, 0), new(2, 2), new(0, 2)], FloorY = -1, CeilingY = 4,
                }], new InteriorWindow(Vector2.Zero, .25f, 16), InteriorEncoding.For(-1, 4));
                break;
            case Feature.DebugView:
                scene.DebugView = SceneDebugView.MotionVectors;
                break;
            case Feature.Terrain:
                var splat = scene.LoadSplatMaterial(1, 1, GroundLayerImages.FlatSplatLayers(1));
                scene.Draw(scene.LoadMesh(GroundLayerImages.FlatTileMesh(), splat), Matrix4x4.Identity);
                break;
            case Feature.TileGround:
                var material = scene.LoadTileGroundMaterial(1, 1, GroundLayerImages.FlatGroundLayers(1));
                scene.Draw(scene.LoadMesh(GroundLayerImages.FlatTileMesh(), material), Matrix4x4.Identity);
                break;
            case Feature.Dissolve:
                scene.Draw(new RigidInstanceDraw(scene.LoadMesh(MeshPrimitives.Box()), Matrix4x4.Identity)
                {
                    Dissolve = .4f,
                });
                break;
            case Feature.DirectionalIndirect:
                scene.Post.IndirectDiffuse = IndirectDiffuseMode.Directional;
                break;
            case Feature.MipDownsample:
                scene.Post.MipFilterFixedInternalDownscale = true;
                break;
            case Feature.LitVisibility:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(feature), feature, null);
        }
    }

    private static void AssertRequired(Scene3D scene, NativeRendererFeature feature) =>
        Assert.True(RequiresFeature(scene, feature), $"Required feature {feature} is missing.");

    internal static bool RequiresFeature(Scene3D scene, NativeRendererFeature feature)
    {
        var packet = scene.LastManagedFramePacket;
        var block = NativeFrameSettingsTests.Block(packet, khaoz_render_block_kind.KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES);
        ulong bits = MemoryMarshal.Read<khaoz_render_required_features>(packet[(int)block.offset..]).bits;
        return (bits & (1UL << ((int)feature - 1))) != 0;
    }
}
