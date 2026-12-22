using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererAmbientOcclusionTests(ITestOutputHelper output)
{
    const int Width = 161, Height = 119;

    [NativeRendererCandidateTheory]
    [InlineData("contact")]
    [InlineData("contact_ortho")]
    [InlineData("lit")]
    [InlineData("blobs")]
    [InlineData("sizes")]
    [InlineData("singular")]
    public void OcclusionMatchesManaged(string sceneName)
    {
        using var gpu = OpenCandidate();
        var shadows = sceneName == "lit"
            ? new ShadowSettings
            {
                Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 3, ShadowNearDistance = 5f,
                ShadowMaxDistance = 24f,
            }
            : null;
        var frames = new List<byte[]>();
        PairedRendererParity.Run(gpu.GpuDevice, "occlusion_" + sceneName, Width, Height, scene =>
        {
            var draw = sceneName switch
            {
                "lit" => Lit(scene),
                "blobs" => NativeRendererDecalTests.Setup(scene, "hdr"),
                "sizes" => Posts(scene),
                _ => Contact(scene, sceneName == "contact_ortho"),
            };
            if (sceneName == "sizes") scene.Post.RenderScale = RenderScale.FixedInternal;
            if (sceneName == "singular") scene.CameraOverride = new FlatDepthCamera(scene.CameraOverride!);
            var ao = scene.Post.AmbientOcclusion;
            return frame =>
            {
                ao.Enabled = frame != 0;
                ao.RadiusMeters = frame == 2 ? .6f : 1.05f;
                ao.Strength = frame == 2 ? .7f : 1f;
                if (sceneName == "sizes")
                    (scene.Post.RenderWidth, scene.Post.RenderHeight) = frame switch
                    {
                        0 or 1 => (97, 63),
                        2 => (65, 42),
                        _ => (64, 41),
                    };
                draw(frame);
            };
        }, output, compareGolden: false, frames: 4, shadows: shadows, compareEveryFrame: true,
            captureComparison: frames.Add,
            compareUploads: (managed, native, trace) =>
            {
                CompareOcclusion(managed, native, trace, draws: sceneName != "singular");
                Assert.Equal(frames.Count == 1 ? AmbientOcclusionStatus.Disabled : AmbientOcclusionStatus.Active,
                    native.EffectiveAmbientOcclusion);
                CompareEnvironmentUploads(managed, native, trace);
                if (sceneName == "blobs") NativeRendererDecalTests.CompareDecalUploads(managed, native, trace);
            });
        // The first two frames differ only in ambient occlusion.
        if (sceneName == "singular") Assert.Equal(frames[0], frames[1]);
        if (sceneName is "contact" or "contact_ortho" or "sizes")
        {
            int darker = Enumerable.Range(0, Width * Height).Count(i => frames[0][i * 4] - frames[1][i * 4] >= 3);
            output.WriteLine($"occlusion_{sceneName} darkened {darker} pixels.");
            Assert.True(darker > 30);
        }
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("vectors")]
    [InlineData("lit")]
    public void MotionFramesCompareTheEffectiveRequest(string view)
    {
        using var gpu = OpenCandidate();
        var resets = new List<TemporalResetReason>();
        var valid = new List<bool>();
        PairedRendererParity.Run(gpu.GpuDevice, "occlusion_motion_" + view, 144, 96, scene =>
        {
            Configure(scene, ortho: false);
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.AmbientColor = new Color(.35f, .35f, .35f, 1f);
            if (view == "vectors") scene.DebugView = SceneDebugView.MotionVectors;
            else scene.ForceTemporalForTests = true;
            var floor = scene.LoadMesh(MeshPrimitives.Tile(8));
            var box = scene.LoadMesh(MeshPrimitives.Box());
            var ao = scene.Post.AmbientOcclusion;
            return frame =>
            {
                ao.Enabled = frame is >= 2 and not 7;
                ao.RadiusMeters = frame switch { 4 or 5 => .7f, 6 or 7 => .5f, _ => 1.05f };
                ao.Strength = frame >= 4 ? .8f : 1f;
                scene.Post.Hdr.Enabled = frame < 5;
                scene.Draw(floor, Matrix4x4.Identity, Color.White);
                scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(-.4f + frame * .11f, .5f, 0))
                    { Motion = MotionKey.From(5) });
                scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(1.3f, .5f, .8f - frame * .07f))
                    { Motion = MotionKey.From(7) });
            };
        }, output, compareGolden: false, frames: 8, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            CompareOcclusion(managed, native, trace);
            Compare(managed, native, trace);
            resets.Add(native.LastTemporalDiagnostics.LastReset);
            valid.Add(native.LastTemporalDiagnostics.HistoryValid);
        });
        CheckValidation(gpu.GpuDevice);

        // Occlusion arrives, holds, changes, and is then requested by LDR frames that cannot serve it.
        Assert.Equal([true, false, true, false, false, true, true], valid.Skip(1));
        Assert.Equal(TemporalResetReason.AmbientOcclusion, resets[2]);
        Assert.Equal(TemporalResetReason.AmbientOcclusion, resets[4]);
        Assert.Equal(TemporalResetReason.DeviceReset, resets[5]);
    }

    [NativeRendererCandidateTheory]
    [InlineData("ldr", AmbientOcclusionStatus.RequiresHdr)]
    [InlineData("msaa", AmbientOcclusionStatus.RequiresSingleSample)]
    [InlineData("zero", AmbientOcclusionStatus.Disabled)]
    [InlineData("attachments", AmbientOcclusionStatus.InsufficientColorAttachments)]
    public void AnUnservedRequestDrawsTheOrdinaryFrame(string request, AmbientOcclusionStatus unserved)
    {
        using var gpu = OpenCandidate();
        int current = 0;
        // The motion pair fills a device with five attachments.
        IGpuDevice device = request == "attachments"
            ? new SingleSampleCandidateDevice(gpu.GpuDevice, colorAttachments: 5) : gpu.GpuDevice;
        PairedRendererParity.Run(device, "occlusion_unserved_" + request, 144, 96, scene =>
        {
            var draw = Contact(scene, ortho: false);
            var post = scene.Post;
            post.AmbientOcclusion.Enabled = true;
            if (request == "msaa") post.Quality.AntiAliasing = AntiAliasing.Msaa(4);
            return frame =>
            {
                current = frame;
                post.Hdr.Enabled = request != "ldr" || Served(frame);
                // A motion frame drops MSAA, so the same request can be served.
                if (request == "msaa") scene.DebugView = Served(frame) ? SceneDebugView.MotionVectors : SceneDebugView.None;
                else scene.ForceTemporalForTests = request != "attachments" || !Served(frame);
                post.AmbientOcclusion.Strength = request != "zero" || Served(frame) ? .9f : 0f;
                post.AmbientOcclusion.RadiusMeters = .6f + frame * .1f;
                draw(frame);
            };
        }, output, compareGolden: false, frames: 5, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            CompareOcclusion(managed, native, trace);
            Compare(managed, native, trace);
            Assert.Equal(Served(current) ? AmbientOcclusionStatus.Active : unserved, native.EffectiveAmbientOcclusion);
        });
        CheckValidation(gpu.GpuDevice);

        static bool Served(int frame) => frame == 2;
    }

    [NativeRendererCandidateTheory]
    [InlineData(32)]
    public void ToggledOcclusionKeepsTheCrossfadeSource(int extent)
    {
        using var gpu = OpenCandidate();
        var frames = new List<byte[]>();
        PairedRendererParity.Run(gpu.GpuDevice, "occlusion_crossfade", extent, extent, scene =>
        {
            var post = scene.Post;
            post.UseSmoothPreset();
            post.Background = BackgroundMode.Solid;
            post.RenderScale = RenderScale.MatchViewport;
            post.Bloom.Enabled = false;
            post.Quality.AntiAliasing = AntiAliasing.Off;
            // The crossfade shows its HDR source without the tonemap.
            post.Hdr.Operator = TonemapOperator.Clamp;
            var dissolve = new CameraDissolve();
            return frame =>
            {
                // On for the capture frame, then off on the frame before the second capture.
                post.AmbientOcclusion.Enabled = frame is 1 or 2;
                post.BackgroundColor = frame switch
                {
                    0 => new Color(.8f, .2f, .4f, 1f),
                    3 => new Color(.2f, .8f, .4f, 1f),
                    _ => new Color(.2f, .4f, .8f, 1f),
                };
                if (frame == 3) scene.ClearScreenTransition();
                if (frame is not (1 or 4)) return;
                scene.ScreenTransition = dissolve;
                dissolve.Begin();
            };
        }, output, compareGolden: false, frames: 5, compareEveryFrame: true, captureComparison: frames.Add,
            compareUploads: (managed, native, trace) =>
            {
                CompareOcclusion(managed, native, trace);
                NativeRendererScreenEffectsTests.CompareUploads(managed, native, trace);
            });
        CheckValidation(gpu.GpuDevice);
        Assert.Equal(frames[0], frames[1]);
        Assert.Equal(frames[0], frames[2]);
        Assert.NotEqual(frames[0], frames[3]);
        Assert.Equal(frames[3], frames[4]);
    }

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("throwing")]
    [InlineData("recorded")]
    public void OnlyARecordedLaterViewMovesTheOcclusionStatus(string outcome)
    {
        using var gpu = OpenCandidate();
        const int width = 96, height = 64, wide = 131;
        var device = gpu.GpuDevice;
        var repeats = new Dictionary<Scene3D, RepeatView>();
        bool repeatCompared = false;
        PairedRendererParity.Run(device, "occlusion_later_" + outcome, width, height, scene =>
        {
            var draw = Contact(scene, ortho: false);
            var ao = scene.Post.AmbientOcclusion;
            ao.Enabled = true;
            return frame =>
            {
                if (frame == 1)
                {
                    Assert.Equal((AmbientOcclusionStatus.Active, Bytes(width)), Observed());
                    bool native = scene.LastFrameRenderer == RendererKind.Native;
                    if (outcome == "recorded") ao.RadiusMeters = .6f;
                    else ao.Enabled = false;
                    if (outcome == "refused") scene.DrawBillboard(Vector3.Zero, 1f, Color.White);
                    if (outcome == "throwing" && native) scene.ScreenTransition = new FailingTransition();
                    scene.PrepareFrame(wide, height);
                    if (outcome == "refused" && native)
                        Refuse(device, scene, wide, height, NativeRendererFeature.DisplayBillboards);
                    if (outcome == "throwing" && native)
                        Assert.Throws<InvalidOperationException>(() => RecordRepeat(device, scene, wide, height));
                    if (outcome == "recorded") repeats[scene] = RecordRepeat(device, scene, wide, height);
                    Assert.Equal((AmbientOcclusionStatus.Active, Bytes(outcome == "recorded" ? wide : width)), Observed());
                    scene.ScreenTransition = null;
                    ao.Enabled = true;
                    scene.Begin();
                }
                draw(frame);
            };

            (AmbientOcclusionStatus, long) Observed() =>
                (scene.EffectiveAmbientOcclusion, scene.AmbientOcclusionTextureBytes);
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true, repeatRender: frame => frame == 1,
            compareUploads: (managed, native, trace) =>
            {
                CompareOcclusion(managed, native, trace);
                repeatCompared |= CompareRepeats(device, "occlusion_later_repeat", repeats, managed, native, wide, height, output);
            });
        Assert.Equal(outcome == "recorded", repeatCompared);
        CheckValidation(device);

        static long Bytes(int width) => OpaqueAmbientOcclusion.PayloadBytes(width, height);
    }

    [NativeRendererCandidateTheory]
    [InlineData(160, 224)]
    public void TwoViewsOccludeIntoOneOpenCommandList(int width, int wide)
    {
        using var gpu = OpenCandidate();
        NativeRendererLaterViewTests.CompareTwoViews(gpu.GpuDevice, "occlusion", width, wide, 112, () => null, scene =>
        {
            var draw = Contact(scene, ortho: false);
            var camera = (FlyCamera3D)scene.CameraOverride!;
            var ao = scene.Post.AmbientOcclusion;
            return (frame =>
            {
                ao.Enabled = true;
                ao.RadiusMeters = 1.05f;
                draw(frame);
            }, frame =>
            {
                ao.RadiusMeters = .5f;
                ao.Enabled = frame == 0;
                camera.Yaw += .15f;
            });
        }, output);
        CheckValidation(gpu.GpuDevice);
    }

    internal static Action<int> Contact(Scene3D scene, bool ortho)
    {
        Configure(scene, ortho);
        scene.Post.AmbientColor = new Color(.35f, .35f, .35f, 1f);
        var ground = scene.LoadMesh(MeshPrimitives.Tile(8));
        var box = scene.LoadMesh(MeshPrimitives.Box());
        return _ =>
        {
            scene.AddLight(new Vector3(-1, 1.3f, -1), new Color(1f, .6f, .2f, 1f), 4f, .6f);
            scene.Draw(ground, Matrix4x4.Identity, Color.White);
            scene.Draw(box, Matrix4x4.CreateTranslation(0, .5f, 0), Color.White);
            scene.Draw(box, Matrix4x4.CreateScale(.6f) * Matrix4x4.CreateTranslation(1.1f, .3f, -.4f), Color.White,
                new Material(new Color(.35f, .15f, .1f, 1), 0, 1));
        };
    }

    static Action<int> Lit(Scene3D scene)
    {
        var draw = NativeRendererWave3Tests.Setup(scene, NativeRendererPostTests.MakeLook());
        scene.Post.Quality.AntiAliasing = AntiAliasing.Fxaa;
        scene.Post.IndirectDiffuse = IndirectDiffuseMode.Directional;
        var pillar = scene.LoadMesh(MeshPrimitives.Box());
        return frame =>
        {
            // The pillar uncovers pixels it lit the frame before, and only a solid background leaves them as they are.
            scene.Post.Background = frame < 2 ? BackgroundMode.Sky : BackgroundMode.Solid;
            draw(frame);
            scene.Draw(pillar, Matrix4x4.CreateScale(1.2f, 14f, 1.2f) * Matrix4x4.CreateTranslation(frame * 1.1f - 3f, 7f, 5f));
        };
    }

    // Occlusion changes from texel to texel along every edge of the image, where a wrong half size would drop one.
    static Action<int> Posts(Scene3D scene)
    {
        Configure(scene, ortho: false);
        scene.Post.AmbientColor = new Color(.35f, .35f, .35f, 1f);
        var ground = scene.LoadMesh(MeshPrimitives.Tile(24));
        var post = scene.LoadMesh(MeshPrimitives.Box());
        return _ =>
        {
            scene.Draw(ground, Matrix4x4.Identity, Color.White);
            for (int x = -14; x <= 14; x++)
            for (int z = -6; z <= 6; z++)
                scene.Draw(post, Matrix4x4.CreateScale(.14f, .4f, .14f) *
                    Matrix4x4.CreateTranslation(x * .45f + z * .08f, .2f, z * .45f), Color.White);
        };
    }

    static void Configure(Scene3D scene, bool ortho)
    {
        WorldLookGoldenTests.Configure(scene);
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        scene.Post.Bloom.Enabled = false;
        if (!ortho) return;
        scene.CameraOverride = null;
        scene.Camera.Frame(new Vector3(0, .4f, 0), new Vector3(4f, 2f, 4f));
    }

    internal static void CompareOcclusion(Scene3D managed, Scene3D native, RecordingGpuCommandList trace, bool draws = true)
    {
        Assert.Equal(managed.EffectiveAmbientOcclusion, native.EffectiveAmbientOcclusion);
        Assert.Equal(managed.AmbientOcclusionTextureBytes, native.AmbientOcclusionTextureBytes);
        Assert.Null(managed.AmbientOcclusionFailure);
        Assert.Null(native.AmbientOcclusionFailure);

        var actual = new byte[native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_AMBIENT_OCCLUSION, [])];
        Assert.Equal(actual.Length, native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_AMBIENT_OCCLUSION, actual));
        Assert.Equal(draws && native.EffectiveAmbientOcclusion == AmbientOcclusionStatus.Active, actual.Length != 0);
        var buffer = managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_AMBIENT_OCCLUSION);
        Assert.Equal(trace.Uploads.Where(upload => buffer is not null && ReferenceEquals(upload.Buffer, buffer))
            .SelectMany(upload => upload.Data!), actual);
    }

    // Every depth is zero, so the projection has no inverse and the scene still rasterizes.
    sealed class FlatDepthCamera(IIsoCamera3D inner) : IIsoCamera3D
    {
        public Matrix4x4 View => inner.View;
        public Matrix4x4 Projection => inner.Projection with { M13 = 0, M23 = 0, M33 = 0, M43 = 0 };
        public Matrix4x4 ViewProjection => View * Projection;
        public Vector3 Eye => inner.Eye;
        public Vector3 Forward => inner.Forward;
        public bool WorldToScreen(Vector3 world, int width, int height, out Vector2 pixel) =>
            inner.WorldToScreen(world, width, height, out pixel);
    }
}
