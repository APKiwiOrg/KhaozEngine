using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererLaterViewTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("recorded")]
    public void FollowCameraAnswersOnlyTheViewsThatAreDrawn(string outcome)
    {
        using var gpu = OpenCandidate();
        const int extent = 32;
        var device = gpu.GpuDevice;
        var repeats = new Dictionary<Scene3D, RepeatView>();
        var booms = new Dictionary<Scene3D, float>();
        bool repeatCompared = false;
        PairedRendererParity.Run(device, "later_view_follow_" + outcome, extent, extent, scene =>
        {
            scene.Post.RenderScale = RenderScale.FixedInternal;
            scene.Post.RenderWidth = scene.Post.RenderHeight = extent;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.Hdr.Enabled = false;
            scene.Post.Bloom.Enabled = false;
            scene.Post.Background = BackgroundMode.Solid;
            var camera = new FollowCamera3D
            {
                Distance = 10, HeightOffset = 0, OcclusionSkin = 0, AspectRatio = 1, BoomProbe = new WallBeyondFive(),
                BoomRecoveryRate = 2,
            };
            scene.CameraOverride = camera;
            return frame =>
            {
                if (frame == 1)
                {
                    var obstructed = new Vector3(10, 0, 0);
                    if (outcome == "dropped") camera.Target = obstructed;
                    scene.PrepareFrame(extent, extent);
                    if (outcome == "recorded")
                    {
                        camera.Target = obstructed;
                        repeats[scene] = RecordRepeat(device, scene, extent, extent);
                    }
                    camera.Target = Vector3.Zero;
                    camera.AdvanceBoom(1f / 60f);
                    scene.Begin();
                    booms[scene] = Vector3.Distance(camera.Eye, camera.Pivot);
                }
                scene.DebugLine(new Vector3(-1, 0, 0), new Vector3(1, 0, 0), Color.White);
            };
        }, output, compareGolden: false, frames: 2, compareEveryFrame: true, repeatRender: frame => frame == 1,
            compareUploads: (managed, native, _) => repeatCompared |= CompareRepeats(device,
                "later_view_follow_repeat", repeats, managed, native, extent, extent, output));
        Assert.Equal(outcome == "recorded", repeatCompared);
        Assert.Equal(2, booms.Count);
        float boom = Assert.Single(booms.Values.Distinct());
        Assert.Equal(outcome == "recorded", boom < 5f);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("prepare")]
    [InlineData("record")]
    public void AThrowingOriginSetterFixesNothingForTheFirstView(string phase)
    {
        using var gpu = OpenCandidate();
        const int width = 64, height = 64;
        var device = gpu.GpuDevice;
        var origin = new Vector3(128, 0, 0);
        PairedRendererParity.Run(device, "later_view_origin_setter_" + phase, width, height, scene =>
        {
            scene.Post.UseSmoothPreset();
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.Temporal.CutDistanceMetres = 1000;
            scene.RenderOrigin = origin;
            scene.Camera.Target = origin;
            scene.Camera.OrthoSize = 8;
            scene.DebugView = SceneDebugView.MotionVectors;
            var mesh = scene.LoadMesh(MeshPrimitives.Box());
            var camera = new FaultingOriginCamera();
            camera.Inner.Target = origin;
            camera.Inner.OrthoSize = 8;
            return frame =>
            {
                Draw(frame);
                if (frame != 1) return;
                scene.CameraOverride = camera;
                if (phase == "prepare")
                {
                    scene.CameraCut();
                    if (scene.LastFrameRenderer != RendererKind.Native) return;
                    camera.FailWhenSetTo = Vector3.Zero;
                    Assert.Throws<InvalidOperationException>(() => scene.PrepareFrame(width * 2, height));
                    Assert.Equal(1f, scene.Camera.AspectRatio);
                    return;
                }
                camera.Inner.Target = origin + Vector3.UnitX;
                scene.PrepareFrame(width, height);
                camera.FailWhenSetTo = origin;
                Assert.Throws<InvalidOperationException>(() => RecordRepeat(device, scene, width, height));
                scene.Begin();
                camera.Inner.Target = origin + 2 * Vector3.UnitX;
                Draw(frame + .5f);
            };

            void Draw(float x) => scene.Draw(new RigidInstanceDraw(mesh, Matrix4x4.CreateTranslation(origin + new Vector3(x, 0, 0)))
                { Motion = MotionKey.From(5) });
        }, output, compareGolden: false, frames: 4, compareEveryFrame: true,
            compareUploads: (managed, native, trace) =>
            {
                Compare(managed, native, trace);
                if (phase != "prepare") return;
                var state = native.LastTemporalDiagnostics;
                Assert.Equal(state.FrameIndex >= 3, state.HistoryValid);
                if (state.FrameIndex == 2) Assert.Equal(TemporalResetReason.CameraCutRequested, state.LastReset);
            });
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("lit")]
    [InlineData("motion")]
    [InlineData("resolve")]
    public void TwoViewsRecordIntoOneOpenCommandList(string sceneName)
    {
        using var gpu = OpenCandidate();
        const int width = 160, height = 112;
        bool lit = sceneName == "lit";
        int wide = sceneName == "motion" ? width : 224;
        CompareTwoViews(gpu.GpuDevice, sceneName, width, wide, height, () => lit
            ? new ShadowSettings
            {
                Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 3, ShadowNearDistance = 8f,
                ShadowMaxDistance = 42f,
            }
            : null, scene => sceneName switch { "lit" => Lit(scene), "motion" => Motion(scene), _ => Resolve(scene) }, output);
        CheckValidation(gpu.GpuDevice);

        (Action<int> First, Action<int> Second) Lit(Scene3D scene)
        {
            var look = NativeRendererPostTests.MakeLook();
            var other = NativeGradeFaultTests.SolidLook(new Vector3(.2f, .7f, .9f));
            var draw = NativeRendererWave3Tests.Setup(scene, look);
            var camera = (FlyCamera3D)scene.CameraOverride!;
            var box = scene.LoadMesh(MeshPrimitives.Box(.8f));
            return (frame =>
            {
                scene.Post.ColorGrade.Look = look;
                camera.AspectRatio = (float)width / height;
                draw(frame);
            }, frame =>
            {
                scene.Post.ColorGrade.Look = other;
                camera.AspectRatio = (float)wide / height;
                camera.Position += new Vector3(1.5f, .4f, 1f);
                camera.Yaw -= .3f;
                scene.Draw(box, Matrix4x4.CreateTranslation(-.5f, 1.6f + frame, 1f), new Color(.9f, .2f, .3f));
                scene.DrawDistortion(new DistortionSprite
                {
                    Position = new(.1f, 1.2f, -.2f), Size = 2.4f, Shape = DistortionShape.Heat, ShapeParam = .52f,
                    Strength = 2.5f, Seed = .73f, LifeNorm = .35f, Rotation = .74f, SoftFadeScale = 1.4f,
                });
            });
        }

        static (Action<int> First, Action<int> Second) Resolve(Scene3D scene)
        {
            NativeRendererResolveTests.Resolving(scene, TemporalUpscale.Quality);
            scene.Post.Bloom.Enabled = true;
            var draw = NativeRendererResolveTests.Stage(scene);
            return (frame => draw(frame), frame =>
            {
                scene.Camera.Azimuth += .3f;
                draw(frame + 3);
            });
        }

        (Action<int> First, Action<int> Second) Motion(Scene3D scene)
        {
            scene.Post.UseSmoothPreset();
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.Bloom.Enabled = false;
            scene.Camera.OrthoSize = 8;
            scene.DebugView = SceneDebugView.MotionVectors;
            var box = scene.LoadMesh(MeshPrimitives.Box(1.6f));
            var dissolve = new CameraDissolve(0f, 1f);
            return (frame =>
            {
                scene.ScreenTransition = null;
                scene.Camera.Target = new Vector3(frame * .5f, 0, 0);
                Draw(5, -1.5f + frame);
            }, frame =>
            {
                scene.Camera.Target = new Vector3(frame * .5f, 0, 1.5f);
                Draw(7, 1f - frame);
                if (frame == 0) return;
                scene.ScreenTransition = dissolve;
                dissolve.Begin();
                dissolve.Update(.32f, true);
            });

            void Draw(ulong key, float x) => scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(x, 1, 0))
                { Motion = MotionKey.From(key) });
        }
    }

    internal static void CompareTwoViews(IGpuDevice device, string name, int width, int wide, int height,
        Func<ShadowSettings?> shadows, Func<Scene3D, (Action<int> First, Action<int> Second)> setup, ITestOutputHelper output)
    {
        const int frames = 2;
        var managed = Render(RendererKind.Managed);
        var native = Render(RendererKind.Native);
        Assert.Equal(frames * 2, managed.Count);
        for (int view = 0; view < managed.Count; view++)
            PairedPixelComparison.AssertWithinBar(managed[view].Digest, native[view].Digest, managed[view].Pixels,
                native[view].Pixels, view % 2 == 0 ? width : wide, height, $"one_list_{name}_frame_{view / 2}_view_{view % 2}",
                GoldenCompare.GoldenBackendToken(device.Backend), GoldenCompare.EvidenceDir(), output);

        List<RepeatView> Render(RendererKind kind)
        {
            using var firstTexture = Texture(width);
            using var secondTexture = Texture(wide);
            using var firstTarget = device.Factory.CreateFramebuffer(null, firstTexture);
            using var secondTarget = device.Factory.CreateFramebuffer(null, secondTexture);
            using var commands = device.Factory.CreateCommandList();
            using var scene = new Scene3D(device, firstTarget.Outputs, shadows(), renderer: kind);
            if (kind == RendererKind.Managed) scene.EnableManagedFrameDigestCapture();
            var (first, second) = setup(scene);
            var views = new List<RepeatView>();
            try
            {
                for (int frame = 0; frame < frames; frame++)
                {
                    scene.Begin();
                    first(frame);
                    scene.PrepareFrame(width, height);
                    ulong firstDigest, secondDigest;
                    using (GpuRecording.Open(device, commands, nameof(CompareTwoViews)))
                    {
                        scene.RenderInternal(commands, width, height, firstTarget);
                        firstDigest = PacketDigest(scene);
                        scene.PrepareFrame(wide, height);
                        second(frame);
                        scene.RenderInternal(commands, wide, height, secondTarget);
                        secondDigest = PacketDigest(scene);
                    }
                    device.Submit(commands);
                    views.Add(new(firstDigest, GpuReadback.ToRgba(device, firstTexture, width, height)));
                    views.Add(new(secondDigest, GpuReadback.ToRgba(device, secondTexture, wide, height)));
                }
            }
            finally
            {
                device.WaitForIdle();
            }
            return views;
        }

        IGpuTexture Texture(int viewWidth) => device.Factory.CreateTexture(GpuTextureDescription.Texture2D((uint)viewWidth,
            (uint)height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
    }

    [NativeRendererCandidateTheory]
    [InlineData(32, 48)]
    public void ALaterDrawNeedsTheNotedViewport(int noted, int other)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var notedTexture = Texture(noted);
        using var otherTexture = Texture(other);
        using var notedTarget = device.Factory.CreateFramebuffer(null, notedTexture);
        using var otherTarget = device.Factory.CreateFramebuffer(null, otherTexture);
        using var commands = device.Factory.CreateCommandList();
        using var scene = new Scene3D(device, notedTarget.Outputs, renderer: RendererKind.Native);
        scene.Begin();
        scene.PrepareFrame(noted, noted);
        Assert.True(Record(noted, notedTarget));

        Assert.Equal(NativeRendererRefusal.FrameNotPrepared, Refusal(other, otherTarget));
        Assert.Equal(1f, scene.Camera.AspectRatio);
        Assert.True(Record(noted, notedTarget));

        scene.PrepareFrame(other, noted);
        Assert.Equal(NativeRendererRefusal.FrameNotPrepared, Refusal(noted, notedTarget));
        Assert.True(Record(other, otherTarget));
        device.WaitForIdle();
        CheckValidation(device);

        IGpuTexture Texture(int width) => device.Factory.CreateTexture(GpuTextureDescription.Texture2D((uint)width,
            (uint)noted, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));

        bool Record(int width, IGpuFramebuffer target)
        {
            bool recorded;
            using (GpuRecording.Open(device, commands, nameof(ALaterDrawNeedsTheNotedViewport)))
                recorded = scene.TryRecordNativeFrame(commands, width, noted, target, out _);
            device.Submit(commands);
            return recorded;
        }

        NativeRendererRefusal Refusal(int width, IGpuFramebuffer target) => Assert.Throws<NativeRendererException>(
            () => scene.TryRecordNativeFrame(commands, width, noted, target, out _)).Reason;
    }

    sealed class WallBeyondFive : ICameraBoomProbe
    {
        public float Reach(Vector3 origin, Vector3 direction, float length, float radius) =>
            origin.X > 5 ? MathF.Min(2, length) : length;
    }

    sealed class FaultingOriginCamera : IIsoCamera3D, IRenderOriginAware
    {
        internal IsoCamera3D Inner { get; } = new() { AspectRatio = 1 };
        internal Vector3? FailWhenSetTo { get; set; }

        public Vector3 RenderOrigin
        {
            get => Inner.RenderOrigin;
            set
            {
                bool fails = FailWhenSetTo == value && Inner.RenderOrigin != value;
                Inner.RenderOrigin = value;
                if (!fails) return;
                FailWhenSetTo = null;
                throw new InvalidOperationException();
            }
        }

        public Matrix4x4 View => Inner.View;
        public Matrix4x4 Projection => Inner.Projection;
        public Matrix4x4 ViewProjection => Inner.ViewProjection;
        public Matrix4x4 AbsoluteViewProjection => Inner.AbsoluteViewProjection;
        public Vector3 Eye => Inner.Eye;
        public Vector3 Forward => Inner.Forward;
        public bool WorldToScreen(Vector3 world, int width, int height, out Vector2 pixel) =>
            Inner.WorldToScreen(world, width, height, out pixel);
    }
}
