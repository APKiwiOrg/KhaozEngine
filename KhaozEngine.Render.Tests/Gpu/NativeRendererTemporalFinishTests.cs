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
}
