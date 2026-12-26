using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererResolveTests(ITestOutputHelper output)
{
    const string ShimmerGolden = "temporal_debug_shimmer";
    const int Width = 144, Height = 96;

    [NativeRendererCandidateTheory]
    [InlineData(TemporalUpscale.Native, "split", 1f)]
    [InlineData(TemporalUpscale.Native, "fused", 1f)]
    [InlineData(TemporalUpscale.Quality, "split", 96f / 144f)]
    [InlineData(TemporalUpscale.Quality, "fused", 96f / 144f)]
    [InlineData(TemporalUpscale.Performance, "split", .5f)]
    [InlineData(TemporalUpscale.Performance, "fused", .5f)]
    [InlineData(TemporalUpscale.Performance, "alternating", .5f)]
    [InlineData(TemporalUpscale.Performance, "capped", 50f / 144f)]
    [InlineData(TemporalUpscale.Native, "fine", 1f)]
    [InlineData(TemporalUpscale.Performance, "fine", .5f)]
    public void EverySizeAndRouteResolvesLikeManaged(TemporalUpscale preset, string route, float ratio)
    {
        using var gpu = OpenCandidate();
        int frame = 0;
        PairedRendererParity.Run(gpu.GpuDevice, $"resolve_{preset}_{route}", Width, Height, scene =>
        {
            Resolving(scene, preset, route == "fine");
            scene.Post.Temporal.MipBiasOffset = -.75f;
            if (route == "capped") (scene.Post.MaxRenderWidth, scene.Post.MaxRenderHeight) = (50, 33);
            var draw = Stage(scene);
            return index =>
            {
                frame = index;
                scene.TemporalResolveEntryForTests = Route(route, index);
                draw(index);
            };
        }, output, compareGolden: false, frames: 5, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            var state = Resolved(managed, native, trace);
            // Fine asks for the split entry here and records its own fused one.
            Assert.Equal((uint)(Route(route, frame) == TemporalResolveEntry.Fused || route == "fine" ? 1 : 2), state.entry);
            Assert.Equal(route == "fine", state.history_detail != 0);
            Assert.Equal(frame > 0, state.history_valid != 0);
            Assert.Equal(frame > 0 && route != "fine", state.certified != 0);
            Assert.Equal(ratio, native.LastTemporalDiagnostics.UpscaleRatio);
            Assert.Equal((Width, Height), (native.LastTemporalDiagnostics.DisplayWidth, native.LastTemporalDiagnostics.DisplayHeight));
        });
        CheckValidation(gpu.GpuDevice);
    }

    static TemporalResolveEntry Route(string route, int frame) =>
        route == "fused" || route == "alternating" && frame % 2 == 1 ? TemporalResolveEntry.Fused : TemporalResolveEntry.Split;

    [NativeRendererCandidateTheory]
    [InlineData("empty")]
    [InlineData("starfield")]
    [InlineData("sky")]
    [InlineData("atmosphere")]
    public void TheOpaqueCopyHoldsTheBackgroundAndNoGroundDecal(string background)
    {
        using var gpu = OpenCandidate();
        PairedRendererParity.Run(gpu.GpuDevice, "resolve_layers_" + background, Width, Height, scene =>
        {
            Resolving(scene, TemporalUpscale.Quality);
            scene.Post.Hdr.Enabled = background != "starfield";
            scene.Post.Background = background switch
            {
                "starfield" => BackgroundMode.Starfield,
                "sky" => BackgroundMode.Sky,
                _ => BackgroundMode.Solid,
            };
            scene.Post.Atmosphere.Enabled = background == "atmosphere";
            scene.Post.Quality.Shadows.Mode = ShadowMode.Blob;
            scene.Post.Quality.Shadows.BlobOpacity = .7f;
            if (background == "atmosphere")
                scene.CameraOverride = new FlyCamera3D
                {
                    AspectRatio = (float)Width / Height, NearPlane = .25f, FarPlane = 60f,
                    Position = new Vector3(.3f, 1.9f, -5.4f), Pitch = -.22f,
                };
            var draw = Stage(scene);
            return frame =>
            {
                if (background == "empty") return;
                draw(frame);
                scene.AddShadowBlob(new ShadowBlob(new Vector3(-.4f, 3f, 1.2f), .05f, .9f, 1.1f, .2f));
                for (int i = 0; i < 6; i++) scene.DrawGroundDecal(NativeRendererDecalTests.Decal(i, frame));
            };
        }, output, compareGolden: false, frames: 4, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            Resolved(managed, native, trace);
            if (background != "empty") NativeRendererDecalTests.CompareDecalUploads(managed, native, trace);
        });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("hdr")]
    [InlineData("ldr")]
    [InlineData("hdr-outline")]
    [InlineData("ldr-outline")]
    public void TheDisplayChainFollowsTheResolve(string chain)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool hdr = chain.StartsWith("hdr", StringComparison.Ordinal), outlined = chain.EndsWith("outline", StringComparison.Ordinal);
        var look = NativeRendererPostTests.MakeLook();
        PairedRendererParity.Run(device, "resolve_chain_" + chain, Width, Height, scene =>
        {
            Resolving(scene, TemporalUpscale.Quality);
            var post = scene.Post;
            post.Temporal.Sharpness = .8f;
            post.Hdr.Enabled = hdr;
            post.Bloom.Enabled = true;
            post.Bloom.Threshold = .5f;
            post.Bloom.Radius = 4;
            if (hdr) (post.ColorGrade.Look, post.ColorGrade.Strength) = (look, .6f);
            else post.Quantize = post.Dither = true;
            var draw = Stage(scene);
            return frame =>
            {
                // The middle frame drops the outline, so the resolve rebinds its inputs both ways.
                post.Outline = outlined && frame != 2;
                draw(frame);
                if (hdr && !outlined)
                    scene.DrawDistortion(new DistortionSprite
                    {
                        Position = new(.3f, 1.2f, 0), Size = 2.4f, Shape = DistortionShape.Heat, ShapeParam = .52f,
                        Strength = 2.5f, Seed = .73f, LifeNorm = .35f, SoftFadeScale = 1.4f,
                    });
            };
        }, output, compareGolden: false, frames: 5, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            Assert.NotEqual(0u, Resolved(managed, native, trace).sharpened);
            NativeRendererPostTests.ComparePostUploads(device, managed, native, trace, fxaa: false);
        });
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("split", TemporalUpscale.Quality)]
    [InlineData("fused", TemporalUpscale.Quality)]
    [InlineData("fine", TemporalUpscale.Quality)]
    [InlineData("fine", TemporalUpscale.Native)]
    public void KeyShadowCertificatesFollowTheStoredVisibility(string route, TemporalUpscale preset)
    {
        using var gpu = OpenCandidate();
        var seen = new List<(bool Lit, bool Certified)>();
        PairedRendererParity.Run(gpu.GpuDevice, $"resolve_shadow_{route}_{preset}", Width, Height, scene =>
        {
            Resolving(scene, preset, route == "fine");
            scene.TemporalResolveEntryForTests = Route(route, 0);
            var draw = Stage(scene);
            return frame =>
            {
                scene.Post.Quality.Shadows.Mode = frame is >= 3 and < 6 ? ShadowMode.Off : ShadowMode.ShadowMap;
                draw(frame * 2);
            };
        }, output, compareGolden: false, frames: 8, compareEveryFrame: true, shadows: new ShadowSettings
        {
            Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 2, ShadowMaxDistance = 40f,
        }, compareUploads: (managed, native, trace) =>
        {
            var state = Resolved(managed, native, trace);
            seen.Add((state.visibility_fully_lit != 0, state.certified != 0));
        });
        (bool, bool) shadowed = (false, false), stored = (true, false), certified = (true, route != "fine");
        Assert.Equal([shadowed, shadowed, shadowed, stored, certified, certified, shadowed, shadowed], seen);
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("recorded")]
    [InlineData("resized")]
    [InlineData("resized fine")]
    [InlineData("camera")]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("throwing")]
    public void ALaterViewLeavesTheResolveAsRecorded(string outcome)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        const int later = 2;
        bool fine = outcome == "resized fine", resized = fine || outcome == "resized";
        bool drawn = resized || outcome is "recorded" or "camera", compared = false;
        (int width, int height) = resized ? (200, 120) : (Width, Height);
        var look = NativeRendererPostTests.MakeLook();
        var repeats = new Dictionary<Scene3D, RepeatView>();
        PairedRendererParity.Run(device, "resolve_later_" + outcome, Width, Height, scene =>
        {
            Resolving(scene, TemporalUpscale.Quality, fine);
            scene.Post.Bloom.Enabled = true;
            scene.Post.Bloom.Threshold = .5f;
            if (outcome == "camera") (scene.Post.ColorGrade.Look, scene.Post.ColorGrade.Strength) = (look, .6f);
            var draw = Stage(scene);
            var other = new IsoCamera3D { Target = new Vector3(1, 0, 1), OrthoSize = 5, Azimuth = 1.2f };
            return frame =>
            {
                if (frame == later)
                {
                    bool native = scene.LastFrameRenderer == RendererKind.Native;
                    if (outcome == "camera") scene.CameraOverride = other;
                    if (outcome == "refused" && native) RefusedNativeView.Request(scene);
                    if (outcome == "throwing" && native) scene.ScreenTransition = new FailingTransition();
                    if (native || drawn || outcome == "dropped") scene.PrepareFrame(width, height);
                    if (drawn) repeats[scene] = RecordRepeat(device, scene, width, height);
                    if (outcome == "refused" && native)
                        RefusedNativeView.Refuse(device, scene, RendererKind.Native, width, height);
                    if (outcome == "throwing" && native)
                        Assert.Throws<InvalidOperationException>(() => RecordRepeat(device, scene, width, height));
                    scene.CameraOverride = null;
                    scene.ScreenTransition = null;
                    scene.Begin();
                }
                draw(frame);
            };
        }, output, compareGolden: false, frames: 6, compareEveryFrame: true, repeatRender: frame => frame == later,
            compareUploads: (managed, native, trace) =>
            {
                Resolved(managed, native, trace);
                compared |= CompareRepeats(device, "resolve_later_repeat_" + outcome, repeats, managed, native, width, height, output);
            });
        Assert.Equal(drawn, compared);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("throwing")]
    public void AFirstViewThatNeverRecordsLeavesTheHistory(string outcome)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        PairedRendererParity.Run(device, "resolve_first_" + outcome, Width, Height, scene =>
        {
            Resolving(scene, TemporalUpscale.Quality);
            var draw = Stage(scene);
            return frame =>
            {
                if (frame == 2)
                {
                    scene.Camera.Target = new Vector3(.6f, 0, .4f);
                    scene.Post.Temporal.Sharpness = 0;
                    draw(frame + 6);
                    if (outcome == "refused" && scene.LastFrameRenderer == RendererKind.Native) RefusedNativeView.Request(scene);
                    if (outcome == "throwing" && scene.LastFrameRenderer == RendererKind.Native)
                    {
                        scene.ScreenTransition = new FailingTransition();
                        Assert.Throws<InvalidOperationException>(() => scene.PrepareFrame(Width, Height));
                        scene.ScreenTransition = null;
                    }
                    else if (scene.LastFrameRenderer == RendererKind.Native)
                    {
                        scene.PrepareFrame(Width, Height);
                        if (outcome == "refused") RefusedNativeView.Refuse(device, scene, RendererKind.Native, Width, Height);
                    }
                    scene.Post.Temporal.Sharpness = .25f;
                    scene.Begin();
                }
                draw(frame);
            };
        }, output, compareGolden: false, frames: 5, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            var state = Resolved(managed, native, trace);
            Assert.Equal(state.frame_index > 1, state.history_valid != 0);
        });
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("resize", TemporalResetReason.Resize)]
    [InlineData("cut", TemporalResetReason.CameraCutRequested)]
    [InlineData("jump", TemporalResetReason.CameraCutDetected)]
    [InlineData("hdr", TemporalResetReason.DeviceReset)]
    [InlineData("rebase", TemporalResetReason.None)]
    public void ResetsReachTheResolveOnTheirOwnFrame(string change, TemporalResetReason reason)
    {
        using var gpu = OpenCandidate();
        const int changed = 3;
        float moved = change switch { "jump" => 512, "rebase" => 128, _ => 0 };
        PairedRendererParity.Run(gpu.GpuDevice, "resolve_reset_" + change, Width, Height, scene =>
        {
            Resolving(scene, TemporalUpscale.Quality);
            var draw = Stage(scene);
            return frame =>
            {
                if (frame == changed)
                {
                    if (change == "resize") (scene.Post.MaxRenderWidth, scene.Post.MaxRenderHeight) = (72, 48);
                    if (change == "cut") scene.CameraCut();
                    if (change == "hdr") scene.Post.Hdr.Enabled = !scene.Post.Hdr.Enabled;
                }
                draw(frame);
                // An origin set inside a frame moves the next one.
                if (frame == changed - 1 && moved != 0) scene.RenderOrigin = new Vector3(moved, 0, 0);
            };
        }, output, compareGolden: false, frames: 6, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            var state = Resolved(managed, native, trace);
            bool resets = state.frame_index == 1 || state.frame_index == changed + 1 && reason != TemporalResetReason.None;
            Assert.Equal(!resets, state.history_valid != 0);
            Assert.Equal(state.frame_index > changed ? moved : 0, native.CurrentFrameView.RenderOrigin.X);
            if (state.frame_index == changed + 1 && resets) Assert.Equal(reason, native.LastTemporalDiagnostics.LastReset);
        });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData(3)]
    public void AGapInTheResolveDropsItsHistoryWhileMotionContinues(int gap)
    {
        using var gpu = OpenCandidate();
        PairedRendererParity.Run(gpu.GpuDevice, "resolve_gap", Width, Height, scene =>
        {
            Resolving(scene, TemporalUpscale.Native);
            var draw = Stage(scene);
            return frame =>
            {
                scene.Post.Quality.AntiAliasing = frame >= 3 && frame < 3 + gap ? AntiAliasing.Off : AntiAliasing.Temporal;
                // Motion stays active across the gap, and the frames after the view show the resolved color.
                scene.DebugView = frame is >= 2 and <= 6 ? SceneDebugView.MotionVectors : SceneDebugView.None;
                draw(frame);
            };
        }, output, compareGolden: false, frames: 9, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            var state = PairedResolveState.Compare(managed, native, trace);
            long frame = native.LastTemporalDiagnostics.FrameIndex - 1;
            Assert.Equal(frame < 3 || frame >= 3 + gap, state is not null);
            if (frame == 3 + gap) Assert.Equal((0u, 0u), (state!.Value.history_valid, state.Value.certified));
        });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("toggled")]
    [InlineData("stopped")]
    [InlineData("stopped-after-later-view")]
    public void ACrossfadeKeepsTheSourceManagedKeeps(string change)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        const int changed = 2;
        bool later = change == "stopped-after-later-view";
        var repeats = new Dictionary<Scene3D, RepeatView>();
        PairedRendererParity.Run(device, "resolve_crossfade_" + change, Width, Height, scene =>
        {
            Resolving(scene, TemporalUpscale.Native);
            scene.Post.Bloom.Enabled = change != "toggled";
            scene.DebugView = SceneDebugView.MotionVectors;
            var draw = Stage(scene);
            var dissolve = new CameraDissolve(0f, 1f);
            return frame =>
            {
                if (frame == changed)
                {
                    if (later)
                    {
                        repeats[scene] = RecordRepeat(device, scene, Width, Height);
                        scene.Begin();
                    }
                    if (change == "toggled") scene.Post.Bloom.Enabled = true;
                    else scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
                    scene.ScreenTransition = dissolve;
                    dissolve.Begin();
                    dissolve.Update(.32f, true);
                }
                draw(frame);
            };
        }, output, compareGolden: false, frames: 4, compareEveryFrame: true, repeatRender: frame => later && frame == changed,
            compareUploads: (managed, native, trace) =>
            {
                PairedResolveState.Compare(managed, native, trace);
                Assert.Equal((Width, Height), (managed.RenderTargetWidth, managed.RenderTargetHeight));
                CompareRepeats(device, "resolve_crossfade_repeat", repeats, managed, native, Width, Height, output);
            });
        Assert.Empty(repeats);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(TemporalUpscalingGoldenTests.Golden)]
    [InlineData(TemporalMipBiasGoldenTests.Golden)]
    [InlineData(ShimmerGolden)]
    public void TemporalGoldensMatchBothRenderers(string golden)
    {
        using var gpu = OpenCandidate();
        PairedRendererParity.Run(gpu.GpuDevice, golden, 320, 180, scene =>
        {
            TemporalFixture.ApplyDefaults(scene);
            var draw = golden switch
            {
                TemporalUpscalingGoldenTests.Golden => TemporalUpscalingGoldenTests.GoldenScene(scene),
                TemporalMipBiasGoldenTests.Golden => TemporalMipBiasGoldenTests.GoldenScene(scene),
                _ => Shimmer(scene),
            };
            return frame =>
            {
                scene.EffectTimeSeconds = frame / 60f;
                draw();
            };
        }, output, frames: golden == ShimmerGolden ? 64 : 48,
            compareUploads: (managed, native, trace) => Resolved(managed, native, trace));
        CheckValidation(gpu.GpuDevice);

        static Action Shimmer(Scene3D scene)
        {
            var fence = new FenceScene(320, 180);
            fence.Stage.Setup(scene, AntiAliasing.Temporal);
            scene.DebugView = SceneDebugView.Shimmer;
            return () => fence.DrawOverWall(scene, 0f);
        }
    }

    internal static khaoz_render_temporal_resolve_diagnostics Resolved(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        var state = PairedResolveState.Compare(managed, native, trace);
        Assert.NotNull(state);
        return state.Value;
    }

    internal static void Resolving(Scene3D scene, TemporalUpscale preset, bool fine = false)
    {
        scene.Post.UseSmoothPreset();
        scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        scene.Post.Temporal.HistoryDetail = fine ? TemporalHistoryDetail.Fine : TemporalHistoryDetail.Display;
        scene.Post.Temporal.Upscale = preset;
        // Stopping the resolve at the Native preset then keeps the internal size.
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Supersample = 1;
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.BackgroundColor = new Color(.08f, .12f, .2f, 1f);
        scene.Post.Bloom.Enabled = false;
        scene.RenderOrigin = Vector3.Zero;
        scene.Camera.Target = Vector3.Zero;
        scene.Camera.OrthoSize = 7;
    }

    internal static Action<int> Stage(Scene3D scene)
    {
        var box = scene.LoadMesh(MeshPrimitives.Box(1.6f));
        var floor = scene.LoadMesh(MeshPrimitives.Tile(10f, .1f));
        return frame =>
        {
            if (scene.CameraOverride is FlyCamera3D fly) fly.Yaw = frame * .01f;
            else scene.Camera.Target = new Vector3(frame * .06f, 0, frame * .02f);
            scene.EffectTimeSeconds = frame / 30f;
            scene.Draw(floor, Matrix4x4.Identity, new Color(.45f, .5f, .42f));
            Box(5, new Vector3(-1.6f + frame * .22f, .9f, .2f), new Color(.85f, .35f, .2f));
            Box(6, new Vector3(1.9f, .8f, -.9f), new Color(.25f, .45f, .9f));

            void Box(ulong key, Vector3 at, Color color) => scene.Draw(new RigidInstanceDraw(box,
                Matrix4x4.CreateRotationY(.4f) * Matrix4x4.CreateTranslation(at)) { Tint = color, Motion = MotionKey.From(key) });
        };
    }
}
