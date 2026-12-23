using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererDecalTests(ITestOutputHelper output)
{
    internal static readonly string[] SnapshotScenes =
        [nameof(GoldenSnapshotTests.Golden3D_GroundDecals), nameof(GoldenSnapshotTests.Golden3D_ShadowBlob),
         nameof(GoldenSnapshotTests.Golden3D_TelegraphModern), nameof(GoldenSnapshotTests.Golden3D_TelegraphGroundVoid)];

    [NativeRendererCandidateTheory]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_GroundDecals), "telegraph_ground")]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_ShadowBlob), "scene3d_shadow_blob")]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_TelegraphModern), "telegraph_modern")]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_TelegraphGroundVoid), "telegraph_ground_void")]
    public void DecalSnapshotMatchesManagedAndGolden(string fixture, string label)
    {
        using var gpu = OpenCandidate();
        var snapshots = new GoldenSnapshotTests(output)
        {
            VerifyCapture = (width, height, setup, draw, frames, shadows) =>
            {
                PairedRendererParity.Run(gpu.GpuDevice, label, width, height, scene =>
                {
                    setup(scene);
                    return frame => draw(scene, frame);
                }, output, frames: frames, shadows: shadows, compareEveryFrame: true, compareUploads: CompareDecalUploads);
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(snapshots, fixture, alternate: false));
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData(3.125f)]
    public void DistantSparklingDecalKeepsItsPhaseWhenTheRenderOriginMoves(float shift)
    {
        const int width = FarFromOriginGoldenTests.W, height = FarFromOriginGoldenTests.H;
        using var gpu = OpenCandidate();
        float[] near = Capture("far_sparkling_decal", FarFromOriginGoldenTests.Far);
        float[] moved = Capture("far_sparkling_decal_shifted", FarFromOriginGoldenTests.Far + new Vector3(shift, 0f, 0f));
        Assert.True(FarFromOriginGoldenTests.WorstCellDelta(near, moved) <= .01f);
        CheckValidation(gpu.GpuDevice);

        float[] Capture(string name, Vector3 origin)
        {
            byte[] pixels = [];
            PairedRendererParity.Run(gpu.GpuDevice, name, width, height, scene =>
            {
                var floor = FarFromOriginGoldenTests.SetupSparklingDecal(scene, origin);
                return _ => FarFromOriginGoldenTests.DrawSparklingDecal(scene, floor);
            }, output, compareGolden: false, frames: 2, compareEveryFrame: true, compareUploads: CompareDecalUploads,
                captureComparison: native => pixels = native);
            return GoldenCompare.Downsample(pixels, width, height);
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData("hdr")]
    [InlineData("ldr")]
    [InlineData("msaa")]
    [InlineData("msaa_ldr")]
    [InlineData("fog")]
    [InlineData("msaa_fog")]
    [InlineData("motion")]
    public void BlobsAndDecalsFollowTheirQueuesOnEveryRoute(string route)
    {
        using var gpu = OpenCandidate();
        bool msaa = route.StartsWith("msaa", StringComparison.Ordinal), motion = route == "motion";
        PairedRendererParity.Run(gpu.GpuDevice, "decals_" + route, 176, 120, scene => Setup(scene, route), output,
            compareGolden: false, frames: 5, compareEveryFrame: true,
            verifyFrame: scene => Assert.Equal(msaa ? 4 : 1, scene.RenderTargetSampleCount),
            compareUploads: (managed, native, trace) =>
            {
                CompareDecalUploads(managed, native, trace);
                if (motion)
                    Assert.Equal(native.LastTemporalDiagnostics.FrameIndex < 5,
                        native.LastTemporalDiagnostics.JitterPixels != Vector2.Zero);
            });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("msaa_fog")]
    [InlineData("ldr")]
    public void ALaterViewDrawsItsOwnDecalsAtAnotherSize(string route)
    {
        using var gpu = OpenCandidate();
        NativeRendererLaterViewTests.CompareTwoViews(gpu.GpuDevice, "decals_" + route, 160, 224, 112, () => null, scene =>
        {
            var draw = Setup(scene, route);
            return (frame => draw(frame), frame =>
            {
                scene.EffectTimeSeconds += .4f;
                scene.DecalQuality = GroundDecalQuality.Reduced;
                if (scene.CameraOverride is FlyCamera3D fly) fly.Yaw += .2f;
                else scene.Camera.Azimuth += .3f;
                scene.AddShadowBlob(new ShadowBlob(new Vector3(-1.4f, 0, 1.2f), 0f, .8f, .9f, .1f * frame));
                for (int i = 0; i < 9; i++) scene.DrawGroundDecal(Decal(20 + i, frame));
            });
        }, output);
        CheckValidation(gpu.GpuDevice);
    }

    internal static Action<int> Setup(Scene3D scene, string route)
    {
        var post = scene.Post;
        post.UseSmoothPreset();
        post.RenderScale = RenderScale.MatchViewport;
        bool fog = route.EndsWith("fog", StringComparison.Ordinal);
        post.Hdr.Enabled = !route.EndsWith("ldr", StringComparison.Ordinal);
        post.Background = route switch
        {
            "msaa" => BackgroundMode.Starfield,
            "ldr" or "msaa_ldr" => BackgroundMode.Sky,
            _ => BackgroundMode.Solid,
        };
        post.Outline = route is "msaa" or "ldr";
        post.Bloom.Enabled = route is "hdr" or "msaa_ldr";
        post.Quality.AntiAliasing = route.StartsWith("msaa", StringComparison.Ordinal) ? AntiAliasing.Msaa(4)
            : route == "ldr" ? AntiAliasing.Fxaa : AntiAliasing.Off;
        post.Atmosphere.Enabled = fog;
        post.Atmosphere.HazeDensityPerKm = .75f;
        post.Atmosphere.AerialDistanceScale = 400f;
        var shadows = post.Quality.Shadows;
        shadows.Mode = ShadowMode.Blob;
        shadows.BlobOpacity = .7f;
        shadows.BlobFadeHeight = 3f;
        shadows.BlobGroundMaxStep = .35f;
        scene.RenderOrigin = new Vector3(-8f, 1f, 5f);
        scene.Camera.Azimuth = .55f;
        scene.Camera.Frame(new Vector3(.2f, 0, .1f), new Vector3(7f, 3f, 7f));
        if (fog)
            scene.CameraOverride = new FlyCamera3D
            {
                AspectRatio = 1.45f, NearPlane = .25f, FarPlane = 60f, Position = new Vector3(.3f, 1.9f, -3.4f), Pitch = -.42f,
            };
        var floor = scene.LoadMesh(MeshPrimitives.Tile(6f, .1f));
        var box = scene.LoadMesh(MeshPrimitives.Box(.9f));
        return frame =>
        {
            if (route == "motion") scene.DebugView = frame < 4 ? SceneDebugView.MotionVectors : SceneDebugView.None;
            scene.Camera.Azimuth += .04f;
            scene.EffectTimeSeconds = .37f + frame * 1.31f;
            scene.DecalQuality = frame == 1 ? GroundDecalQuality.Reduced : GroundDecalQuality.Full;
            scene.Draw(floor, Matrix4x4.Identity, new Color(.42f, .45f, .4f));
            scene.Draw(box, Matrix4x4.CreateTranslation(1.1f, .45f + frame * .2f, -.6f), new Color(.7f, .3f, .2f));
            int blobs = frame switch { 1 => 5, 3 => 0, _ => 2 };
            for (int i = 0; i < blobs; i++)
                scene.AddShadowBlob(new ShadowBlob(new Vector3(1.1f - i * .9f, 7f, -.6f + i * .7f), i * .02f, .6f + i * .1f,
                    1.2f - i * .3f, i == 0 ? frame * .4f : i * 1.1f));
            int decals = frame switch { 0 => 3, 1 => 20, 2 => 0, _ => 7 };
            for (int i = 0; i < decals; i++) scene.DrawGroundDecal(Decal(i, frame));
        };
    }

    internal static GroundDecal Decal(int index, int frame)
    {
        var shape = (DecalShape)(index % 5);
        float turn = index * 2.4f, reach = .5f + index % 4 * .75f;
        return new GroundDecal
        {
            Shape = shape,
            Center = new Vector3(MathF.Cos(turn) * reach, .02f, MathF.Sin(turn) * reach),
            Rotation = .35f * index + .2f * frame,
            Size = shape switch
            {
                DecalShape.Ring => new(.45f, 1.1f, 0, 0),
                DecalShape.Beam => new(.7f, .28f, 0, 0),
                DecalShape.Cone => new(1.5f, .6f, 0, 0),
                DecalShape.Arc => new(1f, .17f, .4f, 2.6f),
                _ => new(.95f, 0, 0, 0),
            },
            FillColor = new Color(.9f - index % 3 * .3f, .2f + index % 4 * .2f, .15f + index % 5 * .17f, .62f),
            OutlineColor = new Color(1f, .83f, .37f + index % 2 * .5f, .87f),
            EdgeThickness = .05f + index % 3 * .02f,
            FillFraction = index % 4 == 3 ? .64f : 1f,
            FlashAdd = index % 6 == 5 ? .18f : 0f,
            Blend = index % 7 is 2 or 3 ? DecalBlend.Additive : DecalBlend.Alpha,
            YTolerance = .28f,
            MaxStep = .33f,
            FeatherWidth = index % 3 * .04f,
            Pattern = (DecalFillPattern)(index % 4),
            PatternSpeed = .43f,
            PatternScale = 1.7f,
            PatternParam = .31f,
            AccentColor = new Color(1f, .47f, .12f, .92f),
            RimGlow = index % 3 == 1 ? 1.6f : 0f,
            SweepGlow = index % 4 == 1 ? .8f : 0f,
            Sparkle = index % 5 == 2 ? .7f : 0f,
            Runner = index % 6 == 4 ? .9f : 0f,
            InteriorDim = index % 2 * .35f,
            BaseFill = index % 3 * .15f,
            EdgeErosion = index % 5 * .3f,
            VoidFallback = index % 3 != 1,
            VoidDim = index % 4 * .4f,
        };
    }

    internal static void CompareDecalUploads(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        var frameBuffer = managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_DECAL_FRAME);
        var passes = new Queue<int>(Enumerable.Range(0, trace.Uploads.Count)
            .Where(index => ReferenceEquals(trace.Uploads[index].Buffer, frameBuffer)));
        byte[] slots = Image(KHAOZ_RENDER_IMAGE_DECAL_FRAME);
        Compare(KHAOZ_RENDER_IMAGE_BLOB_DECAL_INSTANCES, GroundDecalRenderer.FramePass.BlobShadow);
        Compare(KHAOZ_RENDER_IMAGE_GROUND_DECAL_INSTANCES, GroundDecalRenderer.FramePass.Main);
        Assert.Empty(passes);

        // The managed pass uploads its frame slots and then its instance stream.
        void Compare(khaoz_render_image_kind kind, GroundDecalRenderer.FramePass pass)
        {
            byte[] instances = Image(kind);
            if (instances.Length == 0) return;
            int upload = passes.Dequeue();
            var slot = (int)GroundDecalRenderer.FrameSlotOffset(pass)..(int)(GroundDecalRenderer.FrameSlotOffset(pass)
                + GroundDecalRenderer.FramePayloadBytes);
            Assert.Equal(trace.Uploads[upload].Data![slot], slots[slot]);
            Assert.Equal(trace.Uploads[upload + 1].Data, instances);
        }

        byte[] Image(khaoz_render_image_kind kind)
        {
            var bytes = new byte[native.CopyNativePackedImage(kind, [])];
            Assert.Equal(bytes.Length, native.CopyNativePackedImage(kind, bytes));
            return bytes;
        }
    }
}
