using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererMotionTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData("rigid")]
    [InlineData("camera")]
    [InlineData("cut")]
    [InlineData("rebase")]
    [InlineData("resize")]
    [InlineData("repeat")]
    [InlineData("toggle")]
    public void MotionMatchesTheFirstViewAndSubmittedKeys(string sceneName)
    {
        using var gpu = OpenCandidate();
        const int width = 144, height = 96;
        int current = 0;
        bool Repeat(int index) => sceneName == "repeat" && index == 2;
        PairedRendererParity.Run(gpu.GpuDevice, "motion_" + sceneName, width, height, scene =>
        {
            scene.Post.UseSmoothPreset();
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.RenderScale = RenderScale.FixedInternal;
            scene.Post.RenderWidth = width;
            scene.Post.RenderHeight = height;
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.Bloom.Enabled = false;
            scene.RenderOrigin = Vector3.Zero;
            scene.Camera.Target = Vector3.Zero;
            scene.Camera.OrthoSize = 8;
            scene.DebugView = SceneDebugView.MotionVectors;
            var box = scene.LoadMesh(MeshPrimitives.Box(1.6f));
            var floor = scene.LoadMesh(MeshPrimitives.Tile(10f, .1f));
            return frame =>
            {
                current = frame;
                if (sceneName == "rebase")
                    scene.RenderOrigin = frame switch
                    {
                        0 => new Vector3(128, 0, -128),
                        1 => new Vector3(128, 1, -128),
                        _ => new Vector3(384, 1, -128),
                    };
                if (sceneName == "cut")
                {
                    if (frame is 1 or 3) scene.CameraCut();
                    scene.Post.Temporal.CutDistanceMetres = 1000;
                    scene.Camera.Azimuth += frame is 1 or 2 ? 2.5f : 0;
                    if (frame == 3) scene.Post.Hdr.Enabled = !scene.Post.Hdr.Enabled;
                }
                if (sceneName == "camera")
                {
                    scene.Post.Temporal.CutDistanceMetres = 1f;
                    scene.Camera.Target = new Vector3(frame == 3 ? 3.5f : frame * .5f, 0, 0);
                }
                if (sceneName == "resize" && frame >= 2) scene.Post.RenderWidth = 120;
                if (sceneName == "toggle")
                {
                    scene.DebugView = frame == 2 ? SceneDebugView.None : SceneDebugView.MotionVectors;
                    if (frame == 1) scene.Post.Quality.AntiAliasing = AntiAliasing.Msaa(4);
                }
                if (Repeat(frame))
                {
                    scene.DebugView = SceneDebugView.None;
                    scene.Post.RenderHeight = 80;
                    scene.Camera.Target = new Vector3(.25f, 0, 0);
                    scene.CameraCut();
                    return;
                }
                if (sceneName == "repeat") scene.DebugView = SceneDebugView.MotionVectors;
                if (sceneName == "rigid" && frame == 3)
                {
                    scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(1, 1, .3f)) { Motion = MotionKey.From(5) });
                    scene.Begin();
                }
                if (sceneName == "rigid" && frame == 1)
                {
                    scene.DebugView = SceneDebugView.None;
                    scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(-2, 1, -1)) { Motion = MotionKey.From(8) });
                    scene.DebugView = SceneDebugView.MotionVectors;
                }
                var moving = Matrix4x4.CreateTranslation(-1.5f + .4f * frame, 1, 0);
                scene.Draw(new RigidInstanceDraw(box, moving) { Motion = MotionKey.From(5) });
                scene.Draw(floor, Matrix4x4.Identity);
                scene.DrawAnchored(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(-126.25f, 1, frame * .15f))
                    { Motion = MotionKey.From(7) }, new RenderAnchor(128, 0, 0));
                if (sceneName == "rigid" && frame == 2)
                    scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(0, 1, -1)) { Motion = MotionKey.From(8) });
                if (sceneName == "rigid")
                    scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(-2, 1, frame * .2f + 2))
                        { Motion = MotionKey.From(5) });
            };
        }, output, compareGolden: false, frames: 5, compareEveryFrame: true, repeatRender: Repeat,
            captureComparison: pixels =>
            {
                if (sceneName == "rigid" && current == 1)
                    Assert.Contains(Enumerable.Range(0, width * height), i =>
                        pixels[i * 4] + pixels[i * 4 + 1] + pixels[i * 4 + 2] > 30);
            },
            compareUploads: Compare);
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("active")]
    [InlineData("disabled")]
    [InlineData("refused")]
    [InlineData("late")]
    public void PreviousMotionFollowsSubmissionAcrossASkippedView(string middle)
    {
        using var gpu = OpenCandidate();
        const int width = 96, height = 64;
        var device = gpu.GpuDevice;
        Run(prepare: false);
        Run(prepare: true);
        CheckValidation(device);

        void Run(bool prepare)
        {
            PairedRendererParity.Run(device, $"motion_skip_{middle}_{prepare}", width, height, scene =>
            {
                scene.Post.UseSmoothPreset();
                scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
                scene.Post.RenderScale = RenderScale.MatchViewport;
                scene.Post.Background = BackgroundMode.Solid;
                scene.Camera.Target = Vector3.Zero;
                scene.Camera.OrthoSize = 8;
                scene.DebugView = SceneDebugView.MotionVectors;
                var mesh = scene.LoadMesh(MeshPrimitives.Box());
                return frame =>
                {
                    if (frame == 1)
                    {
                        Draw(5, 1);
                        if (middle is "disabled" or "refused")
                        {
                            scene.DebugView = SceneDebugView.None;
                            Draw(7, -1);
                        }
                        if (prepare)
                        {
                            if (middle == "refused" && scene.LastFrameRenderer == RendererKind.Native)
                                RefusedNativeView.Request(scene);
                            scene.PrepareFrame(width, height);
                            if (middle == "refused" && scene.LastFrameRenderer == RendererKind.Native)
                                RefusedNativeView.Refuse(device, scene, RendererKind.Native, width, height);
                        }
                        if (middle == "late")
                        {
                            scene.DebugView = SceneDebugView.None;
                            Draw(7, -1);
                        }
                        scene.DebugView = SceneDebugView.MotionVectors;
                        scene.Begin();
                    }
                    Draw(5, frame * 2);
                    if (middle != "active") Draw(7, -2);
                };

                void Draw(ulong key, float x) =>
                    scene.Draw(new RigidInstanceDraw(mesh, Matrix4x4.CreateTranslation(x, 0, 0)) { Motion = MotionKey.From(key) });
            }, output, compareGolden: false, frames: 2, compareEveryFrame: true,
                compareUploads: (managed, native, trace) =>
                {
                    Compare(managed, native, trace);
                    Assert.True(managed.HasManagedRenderResourcesForTests);
                    Assert.False(native.HasManagedRenderResourcesForTests);
                    if (native.LastTemporalDiagnostics.FrameIndex != 3) return;
                    Assert.True(native.LastTemporalDiagnostics.HistoryValid);
                    Span<byte> table = stackalloc byte[64];
                    Assert.Equal(table.Length, native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_MOTION_TRANSFORMS, table));
                    Assert.Equal(1f, MemoryMarshal.Read<Matrix4x4>(table).M41);
                });
        }

    }

    internal static void Refuse(IGpuDevice device, Scene3D scene, int width, int height, NativeRendererFeature feature)
    {
        var refusal = Refusal(device, scene, width, height);
        Assert.Equal(NativeRendererRefusal.FeatureUnported, refusal.Reason);
        Assert.Equal(feature, refusal.Feature);
    }

    /// <summary>The refusal of a prepared native frame, which must have recorded nothing.</summary>
    internal static NativeRendererException Refusal(IGpuDevice device, Scene3D scene, int width, int height)
    {
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(Refusal)))
        {
            Assert.False(scene.TryRecordNativeFrame(commands, width, height, target, out var failure));
            Assert.Equal(default, failure.RecordResults);
            return failure.ToException();
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData("hdr-off")]
    [InlineData("replaced")]
    [InlineData("restored")]
    [InlineData("refused")]
    public void DroppedSecondViewLeavesTheRecordedGradeLook(string dropped)
    {
        using var gpu = OpenCandidate();
        const int width = 96, height = 64;
        var device = gpu.GpuDevice;
        bool motion = dropped == "hdr-off";
        PairedRendererParity.Run(device, "motion_dropped_grade_" + dropped, width, height, scene =>
        {
            scene.Post.UseSmoothPreset();
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.Bloom.Enabled = false;
            scene.Post.Hdr.Enabled = true;
            scene.Camera.Target = Vector3.Zero;
            scene.Camera.OrthoSize = 8;
            if (motion) scene.DebugView = SceneDebugView.MotionVectors;
            var recorded = NativeGradeFaultTests.SolidLook(new Vector3(.9f, .1f, .1f));
            var other = NativeGradeFaultTests.SolidLook(new Vector3(.1f, .8f, .2f));
            var next = NativeGradeFaultTests.SolidLook(new Vector3(.1f, .2f, .9f));
            scene.Post.ColorGrade.Look = recorded;
            scene.Post.ColorGrade.Strength = 1f;
            var mesh = scene.LoadMesh(MeshPrimitives.Box());
            return frame =>
            {
                if (frame == 1)
                {
                    Draw(1);
                    if (dropped == "hdr-off") scene.Post.Hdr.Enabled = false;
                    else scene.Post.ColorGrade.Look = other;
                    if (dropped == "refused" && scene.LastFrameRenderer == RendererKind.Native) RefusedNativeView.Request(scene);
                    scene.PrepareFrame(width, height);
                    if (dropped == "refused" && scene.LastFrameRenderer == RendererKind.Native)
                        RefusedNativeView.Refuse(device, scene, RendererKind.Native, width, height);
                    scene.Post.Hdr.Enabled = true;
                    scene.Post.ColorGrade.Look = dropped == "replaced" ? next : recorded;
                    scene.Begin();
                }
                Draw(frame * 2);
            };

            void Draw(float x) =>
                scene.Draw(new RigidInstanceDraw(mesh, Matrix4x4.CreateTranslation(x, 0, 0)) { Motion = MotionKey.From(5) });
        }, output, compareGolden: false, frames: 2, compareEveryFrame: true, repeatRender: frame => frame == 1,
            compareUploads: (managed, native, trace) =>
            {
                Assert.Null(native.ColorGradeFailure);
                NativeRendererPostTests.ComparePostUploads(device, managed, native, trace, fxaa: false);
                if (!motion) return;
                Compare(managed, native, trace);
                if (native.LastTemporalDiagnostics.FrameIndex != 2) return;
                Span<byte> table = stackalloc byte[64];
                Assert.Equal(table.Length, native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_MOTION_TRANSFORMS, table));
                Assert.Equal(1f, MemoryMarshal.Read<Matrix4x4>(table).M41);
            });
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("failed preparation")]
    [InlineData("handed back")]
    public void ACutCountsForTheFirstViewThatCarriesIt(string request)
    {
        const int width = 96, height = 64;
        using var gpu = OpenCandidate();
        bool handedBack = request == "handed back";
        PairedRendererParity.Run(gpu.GpuDevice, "motion_cut_" + request.Replace(' ', '_'), width, height, scene =>
        {
            if (handedBack) scene.RenderOrigin = new Vector3(4, 0, 0);
            scene.Post.UseSmoothPreset();
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Post.Background = BackgroundMode.Solid;
            scene.Camera.Target = Vector3.Zero;
            scene.Camera.OrthoSize = 8;
            scene.DebugView = SceneDebugView.MotionVectors;
            var mesh = scene.LoadMesh(MeshPrimitives.Box());
            return frame =>
            {
                scene.Draw(new RigidInstanceDraw(mesh, Matrix4x4.CreateTranslation(frame, 0, 0)) { Motion = MotionKey.From(5) });
                bool native = scene.LastFrameRenderer == RendererKind.Native;
                if (handedBack)
                {
                    // The camera asks for the cut after native wrote the packet, so the next frame carries it.
                    if (frame == 2 && !native) scene.CameraCut();
                    var camera = frame == 1 ? new HandedBackCamera(scene.Camera) : null;
                    if (camera is not null && native)
                        camera.HandedBack = () =>
                        {
                            camera.HandedBack = null;
                            scene.CameraCut();
                        };
                    scene.CameraOverride = camera;
                    return;
                }
                if (frame != 1) return;
                scene.CameraCut();
                if (!native) return;
                scene.ScreenTransition = new FailingTransition();
                Assert.Throws<InvalidOperationException>(() => scene.PrepareFrame(width, height));
                scene.ScreenTransition = null;
            };
        }, output, compareGolden: false, frames: 4, compareEveryFrame: true,
            compareUploads: (managed, native, trace) =>
            {
                Compare(managed, native, trace);
                var state = native.LastTemporalDiagnostics;
                int cut = handedBack ? 3 : 2;
                Assert.Equal(state.FrameIndex > 1 && state.FrameIndex != cut, state.HistoryValid);
                if (state.FrameIndex == cut) Assert.Equal(TemporalResetReason.CameraCutRequested, state.LastReset);
            });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("throwing")]
    [InlineData("throwing-first")]
    [InlineData("recorded")]
    public void LaterViewPublishesCameraAspectOnlyWhenRecorded(string outcome)
    {
        using var gpu = OpenCandidate();
        const int width = 32, height = 32, wide = 64;
        var device = gpu.GpuDevice;
        var probes = new Dictionary<Scene3D, (float Aspect, Vector3 Pick, float Ortho)>();
        var repeats = new Dictionary<Scene3D, RepeatView>();
        bool firstThrow = outcome == "throwing-first", repeatCompared = false;
        PairedRendererParity.Run(device, "motion_later_aspect_" + outcome, width, height, scene =>
        {
            scene.Post.RenderScale = RenderScale.FixedInternal;
            scene.Post.RenderWidth = width;
            scene.Post.RenderHeight = height;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.Hdr.Enabled = false;
            scene.Post.Bloom.Enabled = false;
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.BackgroundColor = new Color(.1f, .1f, .15f, 1f);
            scene.Camera.Target = Vector3.Zero;
            scene.Camera.OrthoSize = 6f;
            return frame =>
            {
                if (frame == 1)
                {
                    var viewBefore = scene.CurrentFrameView;
                    if (firstThrow)
                    {
                        if (scene.LastFrameRenderer == RendererKind.Native)
                        {
                            scene.ScreenTransition = new FailingTransition();
                            Assert.Throws<InvalidOperationException>(() => scene.PrepareFrame(wide, height));
                            scene.ScreenTransition = null;
                        }
                        Assert.Equal(1f, scene.Camera.AspectRatio);
                        Assert.Equal(viewBefore, scene.CurrentFrameView);
                    }
                    else
                    {
                        if (outcome == "refused" && scene.LastFrameRenderer == RendererKind.Native) RefusedNativeView.Request(scene);
                        if (outcome == "throwing")
                        {
                            if (scene.LastFrameRenderer == RendererKind.Native)
                            {
                                scene.ScreenTransition = new FailingTransition();
                                scene.PrepareFrame(wide, height);
                                Assert.Throws<InvalidOperationException>(() => RecordRepeat(device, scene, wide, height));
                                scene.ScreenTransition = null;
                            }
                        }
                        else
                        {
                            scene.PrepareFrame(wide, height);
                            if (outcome == "refused" && scene.LastFrameRenderer == RendererKind.Native)
                                RefusedNativeView.Refuse(device, scene, RendererKind.Native, wide, height);
                        }
                        Assert.Equal(1f, scene.Camera.AspectRatio);
                        Assert.Equal(viewBefore, scene.CurrentFrameView);
                        if (outcome == "recorded")
                        {
                            scene.Camera.Target = new Vector3(1, 0, 0);
                            scene.DebugLine(new Vector3(0, 0, -4), new Vector3(0, 0, 4), Color.White);
                            repeats[scene] = RecordRepeat(device, scene, wide, height);
                            Assert.Equal(2f, scene.Camera.AspectRatio);
                            Assert.NotEqual(viewBefore.ViewProjection, scene.CurrentFrameView.ViewProjection);
                        }
                        scene.Begin();
                    }
                    float aspect = scene.Camera.AspectRatio;
                    Vector3 pick = scene.Camera.ScreenToGround(new Vector2(24, 16), width, height);
                    scene.Camera.Frame(Vector3.Zero, new Vector3(12, 1, 1));
                    probes[scene] = (aspect, pick, scene.Camera.OrthoSize);
                }
                scene.DebugLine(new Vector3(-4, 0, 0), new Vector3(4, 0, 0), Color.White);
            };
        }, output, compareGolden: false, frames: 2, compareEveryFrame: true,
            repeatRender: frame => frame == 1 && !firstThrow,
            compareUploads: (managed, native, _) =>
            {
                if (probes.TryGetValue(managed, out var expected) && probes.TryGetValue(native, out var actual))
                    Assert.Equal(expected, actual);
                repeatCompared |= CompareRepeats(device, "motion_later_aspect_repeat", repeats, managed, native, wide, height, output);
            });
        Assert.Equal(2, probes.Count);
        Assert.Equal(outcome == "recorded", repeatCompared);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("throwing")]
    [InlineData("dropped-first")]
    [InlineData("recorded")]
    public void LaterViewPublishesCameraOriginOnlyWhenRecorded(string outcome)
    {
        using var gpu = OpenCandidate();
        const int width = 64, height = 64;
        var device = gpu.GpuDevice;
        var origin = new Vector3(128, 0, 0);
        var repeats = new Dictionary<Scene3D, RepeatView>();
        bool firstDrop = outcome == "dropped-first", repeatCompared = false;
        PairedRendererParity.Run(device, "motion_later_origin_" + outcome, width, height, scene =>
        {
            scene.Post.RenderScale = RenderScale.FixedInternal;
            scene.Post.RenderWidth = width;
            scene.Post.RenderHeight = height;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.Hdr.Enabled = false;
            scene.Post.Bloom.Enabled = false;
            scene.Post.Background = BackgroundMode.Solid;
            scene.RenderOrigin = origin;
            scene.Camera.Target = origin;
            scene.Camera.OrthoSize = 6f;
            var box = scene.LoadMesh(MeshPrimitives.Box(2f));
            var alternate = new IsoCamera3D { Target = origin, OrthoSize = 6f };
            var wrapper = new NonAwareCamera(scene.Camera);
            return frame =>
            {
                if (frame == 1)
                {
                    scene.CameraOverride = alternate;
                    if (outcome == "refused" && scene.LastFrameRenderer == RendererKind.Native) RefusedNativeView.Request(scene);
                    if (outcome == "throwing")
                    {
                        if (scene.LastFrameRenderer == RendererKind.Native)
                        {
                            scene.ScreenTransition = new FailingTransition();
                            scene.PrepareFrame(width, height / 2);
                            Assert.Throws<InvalidOperationException>(() => RecordRepeat(device, scene, width, height / 2));
                            scene.ScreenTransition = null;
                        }
                    }
                    else
                    {
                        scene.PrepareFrame(width, height / 2);
                        if (outcome == "refused" && scene.LastFrameRenderer == RendererKind.Native)
                            RefusedNativeView.Refuse(device, scene, RendererKind.Native, width, height / 2);
                    }
                    Assert.Equal(Vector3.Zero, alternate.RenderOrigin);
                    if (outcome == "recorded")
                    {
                        scene.Draw(box, Matrix4x4.CreateTranslation(origin + new Vector3(2, 0, 1)));
                        repeats[scene] = RecordRepeat(device, scene, width, height / 2);
                        Assert.Equal(origin, alternate.RenderOrigin);
                        scene.CameraOverride = null;
                        scene.Begin();
                        Assert.Equal(Vector3.Zero, alternate.RenderOrigin);
                        Assert.Equal(origin, scene.Camera.RenderOrigin);
                    }
                    else
                    {
                        scene.CameraOverride = wrapper;
                        scene.Begin();
                        Assert.Equal(Vector3.Zero, scene.Camera.RenderOrigin);
                    }
                }
                scene.Draw(box, Matrix4x4.CreateTranslation(origin));
            };
        }, output, compareGolden: false, frames: 2, compareEveryFrame: true,
            repeatRender: frame => frame == 1 && !firstDrop,
            compareUploads: (managed, native, _) => repeatCompared |= CompareRepeats(device,
                "motion_later_origin_repeat", repeats, managed, native, width, height / 2, output));
        Assert.Equal(outcome == "recorded", repeatCompared);
        CheckValidation(device);
    }

    internal readonly record struct RepeatView(ulong Digest, byte[] Pixels);

    internal static RepeatView RecordRepeat(IGpuDevice device, Scene3D scene, int width, int height)
    {
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(RecordRepeat)))
            scene.RenderInternal(commands, width, height, target);
        device.Submit(commands);
        device.WaitForIdle();
        return new(PacketDigest(scene), GpuReadback.ToRgba(device, texture, width, height));
    }

    internal static ulong PacketDigest(Scene3D scene) =>
        Assert.IsType<ulong>(scene.LastNativePacketDigest ?? scene.LastManagedPacketDigest);

    internal static bool CompareRepeats(IGpuDevice device, string name, Dictionary<Scene3D, RepeatView> repeats,
        Scene3D managed, Scene3D native, int width, int height, ITestOutputHelper output)
    {
        if (!repeats.Remove(managed, out var expected) || !repeats.Remove(native, out var actual)) return false;
        PairedPixelComparison.AssertWithinBar(expected.Digest, actual.Digest, expected.Pixels, actual.Pixels, width, height,
            name, GoldenCompare.GoldenBackendToken(device.Backend), GoldenCompare.EvidenceDir(), output);
        return true;
    }

    sealed class NonAwareCamera(IIsoCamera3D inner) : IIsoCamera3D
    {
        public Matrix4x4 View => inner.View;
        public Matrix4x4 Projection => inner.Projection;
        public Matrix4x4 ViewProjection => inner.ViewProjection;
        public Vector3 Eye => inner.Eye;
        public Vector3 Forward => inner.Forward;
        public bool WorldToScreen(Vector3 world, int width, int height, out Vector2 pixel) =>
            inner.WorldToScreen(world, width, height, out pixel);
    }

    internal sealed class FailingTransition : IScreenTransition
    {
        public TransitionPhase Phase => TransitionPhase.Idle;
        public bool IsActive => false;
        public float Cover => 0;
        public ScreenTransitionStyle Style => throw new InvalidOperationException();
        public Color Color => default;
        public void Begin() { }
        public void Update(float dt, bool destinationReady) { }
        public event Action? Swapped { add { } remove { } }
        public event Action? Completed { add { } remove { } }
    }

    internal static void CompareState(Scene3D managed, Scene3D native)
    {
        Assert.Equal(managed.LastTemporalDiagnostics, native.LastTemporalDiagnostics);
        khaoz_render_temporal_diagnostics state = default;
        var data = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref state, 1));
        Assert.Equal(data.Length, native.CopyNativeRecordedDiagnostics(
            (uint)khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL, data));
        Assert.Equal(managed.TemporalActive, state.active != 0);
        Assert.Equal(managed.ResolvedVisibilityTarget is not null, state.lit_visibility != 0);
        Assert.Equal(managed.TemporalHistory.TargetsAllocated, state.allocated != 0);
        Assert.Equal(managed.TemporalHistory.ReadIndex, (int)state.read_index);
        Assert.Equal(managed.TemporalHistory.WriteIndex, (int)state.write_index);
        Assert.Equal(managed.TemporalHistory.ResolveFrameIndex, state.resolve_index);
        Assert.Equal(managed.TemporalHistory.TargetGeneration, (int)state.generation);
        Assert.Equal(managed.MotionVectorsViewBuiltForTests, state.debug_mode == (uint)SceneDebugView.MotionVectors);
        Assert.Equal(managed.CurrentFrameView.JitteredViewProjection, native.CurrentFrameView.JitteredViewProjection);
        Assert.Equal(managed.CurrentFrameView.ViewProjection, native.CurrentFrameView.ViewProjection);
        Assert.Equal(managed.FrameImageForTests[..64].ToArray(), ModelMatrix(native));
        Assert.Equal(managed.TemporalHistoryDetailInEffect, native.TemporalHistoryDetailInEffect);
        Assert.Equal(managed.TemporalHistoryDetailFallback, native.TemporalHistoryDetailFallback);

        static byte[] ModelMatrix(Scene3D scene)
        {
            var image = new byte[scene.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_MODEL_FRAME, [])];
            Assert.Equal(image.Length, scene.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_MODEL_FRAME, image));
            return image[..64];
        }
    }

    internal static void Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        CompareState(managed, native);
        CompareUpload(KHAOZ_RENDER_IMAGE_MOTION_FRAME, managed.MotionResourcesForTests?.FrameBuffer);
        CompareUpload(KHAOZ_RENDER_IMAGE_MOTION_SLOTS, managed.MotionResourcesForTests?.SlotBuffer);
        CompareUpload(KHAOZ_RENDER_IMAGE_MOTION_TRANSFORMS, managed.MotionResourcesForTests?.PreviousTransforms);

        void CompareUpload(khaoz_render_image_kind kind, object? buffer)
        {
            int size = native.CopyNativePackedImage(kind, []);
            if (size == 0)
            {
                Assert.DoesNotContain(trace.Uploads, item => ReferenceEquals(item.Buffer, buffer));
                return;
            }
            var expected = Assert.Single(trace.Uploads, item => ReferenceEquals(item.Buffer, buffer)).Data;
            var bytes = new byte[size];
            Assert.Equal(size, native.CopyNativePackedImage(kind, bytes));
            Assert.Equal(expected, bytes);
        }
    }
}
