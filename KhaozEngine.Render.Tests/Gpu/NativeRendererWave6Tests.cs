using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Render3D.TemporalResetReason;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWave6Tests(ITestOutputHelper output)
{
    const int Width = 144, WideWidth = 200, Height = 96;
    const int Occluded = 2, AfterLaterView = 4, Weaker = 5, Cut = 7, Unoccluded = 9, Frames = 11;

    [NativeRendererCandidateTheory]
    [InlineData(TemporalUpscale.Native, "split", false)]
    [InlineData(TemporalUpscale.Native, "fused", true)]
    [InlineData(TemporalUpscale.Quality, "split", true)]
    [InlineData(TemporalUpscale.Performance, "fused", false)]
    [InlineData(TemporalUpscale.Native, "fine", true)]
    [InlineData(TemporalUpscale.Quality, "fine", false)]
    public void OccludedFramesResolveLikeManaged(TemporalUpscale preset, string entry, bool outline)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        string label = $"wave6_{preset}_{entry}{(outline ? "_outline" : "")}";
        var repeats = new Dictionary<Scene3D, RepeatView>();
        bool repeatCompared = false;
        var seen = new List<(bool Valid, TemporalResetReason Reset)>();
        PairedRendererParity.Run(device, label, Width, Height, scene =>
        {
            var draw = Setup(scene, preset, entry, outline);
            return frame =>
            {
                if (frame == AfterLaterView)
                {
                    // Another radius here must reach neither the history key nor the next frame.
                    scene.Post.AmbientOcclusion.RadiusMeters = .6f;
                    scene.PrepareFrame(WideWidth, Height);
                    repeats[scene] = RecordRepeat(device, scene, WideWidth, Height);
                    scene.Begin();
                }
                draw(frame);
            };
        }, output, compareGolden: false, frames: Frames, compareEveryFrame: true,
            repeatRender: frame => frame == AfterLaterView, compareUploads: (managed, native, trace) =>
            {
                int frame = seen.Count;
                repeatCompared |= CompareRepeats(device, label + "_later_view", repeats, managed, native, WideWidth, Height, output);
                NativeRendererAmbientOcclusionTests.CompareOcclusion(managed, native, trace);
                var state = PairedResolveState.Compare(managed, native, trace);
                NativeRendererDecalTests.CompareDecalUploads(managed, native, trace);
                CompareEnvironmentUploads(managed, native, trace);

                bool occluded = frame is >= Occluded and < Unoccluded;
                Assert.Equal(occluded ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled,
                    native.EffectiveAmbientOcclusion);
                Assert.Equal(entry == "split" ? 2u : 1u, state!.Value.entry);
                Assert.Equal(entry == "fine", state.Value.history_detail != 0);
                var temporal = native.LastTemporalDiagnostics;
                seen.Add((temporal.HistoryValid, temporal.LastReset));
                output.WriteLine($"{label} frame {frame} is {native.EffectiveAmbientOcclusion} with " +
                    $"{native.AmbientOcclusionTextureBytes} bytes, history valid {temporal.HistoryValid}, last reset " +
                    $"{temporal.LastReset}, {temporal.InternalWidth}x{temporal.InternalHeight} to " +
                    $"{temporal.DisplayWidth}x{temporal.DisplayHeight}, {native.LastFrameStats.DrawCalls} draws.");
            });
        CheckValidation(device);
        Assert.True(repeatCompared);
        Assert.Equal([(false, FirstFrame), (true, FirstFrame),
            (false, AmbientOcclusion), (true, AmbientOcclusion), (true, AmbientOcclusion),
            (false, AmbientOcclusion), (true, AmbientOcclusion),
            (false, CameraCutRequested), (true, CameraCutRequested),
            (false, AmbientOcclusion), (true, AmbientOcclusion)], seen);
    }

    static Action<int> Setup(Scene3D scene, TemporalUpscale preset, string entry, bool outline)
    {
        NativeRendererResolveTests.Resolving(scene, preset, entry == "fine");
        WorldLookGoldenTests.Configure(scene);
        var post = scene.Post;
        post.Hdr.Enabled = true;
        post.Outline = outline;
        post.AmbientColor = new Color(.9f, .9f, .9f, 1f);
        post.Background = BackgroundMode.Sky;
        post.Quality.Shadows.Mode = ShadowMode.Blob;
        post.Quality.Shadows.BlobOpacity = .5f;
        scene.TemporalResolveEntryForTests = entry == "fused" ? TemporalResolveEntry.Fused : TemporalResolveEntry.Split;
        var camera = (FlyCamera3D)scene.CameraOverride!;
        camera.AspectRatio = (float)Width / Height;
        var ground = scene.LoadMesh(MeshPrimitives.Tile(8));
        var box = scene.LoadMesh(MeshPrimitives.Box());
        return frame =>
        {
            var ao = post.AmbientOcclusion;
            ao.Enabled = frame is >= Occluded and < Unoccluded;
            ao.RadiusMeters = 1.05f;
            ao.Strength = frame < Weaker ? 1f : .6f;
            if (frame == Cut) scene.CameraCut();
            camera.Position = new Vector3(frame * .05f + (frame < Cut ? 0f : .8f), 2.2f, -4f);
            camera.Yaw = frame * .008f;
            scene.EffectTimeSeconds = frame / 30f;

            scene.Draw(ground, Matrix4x4.Identity, Color.White);
            scene.Draw(box, Matrix4x4.CreateScale(.8f) * Matrix4x4.CreateTranslation(1.4f, .4f, .9f), new Color(.5f, .6f, .8f));
            var moving = new Vector3((frame - 4) * .2f, .5f, 0f);
            scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(moving)) { Motion = MotionKey.From(5) });
            scene.AddShadowBlob(new ShadowBlob(moving, 0f, .9f));
            for (int i = 0; i < 4; i++) scene.DrawGroundDecal(NativeRendererDecalTests.Decal(i, frame));
        };
    }
}
