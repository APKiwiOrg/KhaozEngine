using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererResolveTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererTemporalFinishTests(ITestOutputHelper output)
{
    const int Width = 96, Height = 64;

    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DefaultSettingsWithTemporalAntiAliasingDrawNatively(bool occlusion)
    {
        using var gpu = OpenCandidate();
        PairedRendererParity.Run(gpu.GpuDevice, $"default_temporal_{(occlusion ? "occluded" : "plain")}", Width, Height, scene =>
        {
            scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
            scene.Post.AmbientOcclusion.Enabled = occlusion;
            return Stage(scene);
        }, output, compareGolden: false, frames: 8, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            Resolved(managed, native, trace);
            Assert.Equal(TemporalHistoryDetail.Fine, native.TemporalHistoryDetailInEffect);
            Assert.Equal(occlusion ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled,
                native.EffectiveAmbientOcclusion);
        });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData(TemporalHistoryDetail.Display, TemporalUpscale.Quality)]
    [InlineData(TemporalHistoryDetail.Fine, TemporalUpscale.Native)]
    [InlineData(TemporalHistoryDetail.Fine, TemporalUpscale.Quality)]
    public void CountsReachTheNextPreparationOfTheFrameTheyWereSampledOn(TemporalHistoryDetail detail, TemporalUpscale preset)
    {
        using var gpu = OpenCandidate();
        const int later = 4;
        var published = new Dictionary<Scene3D, List<long>>();
        long sampled = 0;
        PairedRendererParity.Run(gpu.GpuDevice, $"counts_{detail}_{preset}", Width, Height, scene =>
        {
            Resolving(scene, preset, detail == TemporalHistoryDetail.Fine);
            var draw = Stage(scene);
            var frames = published[scene] = [];
            return frame =>
            {
                if (frame == later) return;
                if (frame == 2)
                {
                    scene.RequestTemporalCounts();
                    Drop();
                }
                if (frame == 3)
                {
                    Drop();
                    scene.RequestTemporalCounts();
                }
                draw(frame);
                // Managed samples a request made between a preparation and its draw. Native has captured that view.
                bool native = scene.LastFrameRenderer == RendererKind.Native;
                if (frame == 6 && native) scene.PrepareFrame(Width, Height);
                if (frame == (native ? 6 : 7)) scene.RequestTemporalCounts();
                frames.Add(scene.LastTemporalDiagnostics.CountsFrameIndex);

                void Drop()
                {
                    draw(frame);
                    scene.PrepareFrame(Width, Height);
                    scene.Begin();
                }
            };
        }, output, compareGolden: false, frames: 9, compareEveryFrame: true, repeatRender: frame => frame == later,
            compareUploads: (managed, native, trace) =>
            {
                PairedResolveState.Compare(managed, native, trace);
                var state = native.LastTemporalDiagnostics;
                Assert.Equal(managed.LastTemporalDiagnostics, state);
                int bytes = native.CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_COUNTS, []);
                Assert.Equal(state.FrameIndex < 4 ? 0 : Marshal.SizeOf<khaoz_render_temporal_counts>(), bytes);
                sampled += state.DisoccludedPixels + state.ReactivePixels + state.ClippedPixels;
                output.WriteLine($"Frame {state.FrameIndex} reports frame {state.CountsFrameIndex}: {state.DisoccludedPixels} "
                    + $"disoccluded, {state.ReactivePixels} reactive and {state.ClippedPixels} clipped pixels.");
            });
        // A scene that never drew reports defaults. Frames 3 and 5 are the dropped ones, and the later view of frame 6
        // leaves the harvest to frame 7.
        Assert.All(published.Values, frames => Assert.Equal([0, -1, -1, 4, 4, 6, 6, 6], frames));
        Assert.NotEqual(0, sampled);
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData(TemporalHistoryDetail.Display, TemporalUpscale.Quality, ShadowMode.ShadowMap)]
    [InlineData(TemporalHistoryDetail.Display, TemporalUpscale.Native, ShadowMode.Off)]
    [InlineData(TemporalHistoryDetail.Fine, TemporalUpscale.Quality, ShadowMode.ShadowMap)]
    [InlineData(TemporalHistoryDetail.Fine, TemporalUpscale.Native, ShadowMode.Off)]
    public void ResolveViewsReplaceTheImageOfTheViewThatResolved(TemporalHistoryDetail detail, TemporalUpscale preset,
        ShadowMode shadows)
    {
        using var gpu = OpenCandidate();
        // The seventh view is a later one and the eighth frame does not resolve, so neither shows its selection.
        SceneDebugView[] views =
        [
            SceneDebugView.None, SceneDebugView.None, SceneDebugView.History, SceneDebugView.Disocclusion,
            SceneDebugView.Reactive, SceneDebugView.Shimmer, SceneDebugView.History, SceneDebugView.Reactive,
            SceneDebugView.Shimmer, SceneDebugView.History,
        ];
        const int later = 6, unresolved = 7;
        bool certified = false;
        PairedRendererParity.Run(gpu.GpuDevice, $"resolve_views_{detail}_{preset}", Width, Height, scene =>
        {
            Resolving(scene, preset, detail == TemporalHistoryDetail.Fine);
            var draw = Stage(scene);
            return frame =>
            {
                scene.DebugView = views[frame];
                scene.Post.Quality.Shadows.Mode = shadows;
                scene.Post.Quality.AntiAliasing = frame == unresolved ? AntiAliasing.Off : AntiAliasing.Temporal;
                if (frame != later) draw(frame);
            };
        }, output, compareGolden: false, frames: views.Length, compareEveryFrame: true, repeatRender: frame => frame == later,
            shadows: new ShadowSettings { Mode = shadows, ShadowMapResolution = 256, ShadowCascadeCount = 1 },
            compareUploads: (managed, native, trace) =>
                certified |= PairedResolveState.Compare(managed, native, trace) is { certified: not 0 });
        Assert.Equal(detail == TemporalHistoryDetail.Display && shadows == ShadowMode.Off, certified);
        CheckValidation(gpu.GpuDevice);
    }
}
