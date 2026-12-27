using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeRendererCharacterTests
{
    const int Width = 160, Height = 112, Frames = 26;
    const int AfterRefused = 6, FirstBlob = 9, LastBlob = 11, AfterDropped = 13, Shrunk = 17, Grown = 22;

    // A view is refused before one frame and another dropped before a later one, and the image changes its size twice.
    [NativeRendererCandidateTheory]
    [InlineData("resolved", false)]
    [InlineData("resolved", true)]
    [InlineData("msaa", false)]
    public void ACharacterSceneMatchesManagedOnEveryFrame(string image, bool cpuSkinning)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool resolves = image == "resolved";
        int refused = 0, observed = 0, moved = 0;
        var histories = new List<int>();
        PairedRendererParity.Run(device, $"characters_{image}_{(cpuSkinning ? "cpu" : "gpu")}", Width, Height, scene =>
        {
            var stage = new CharacterStage(scene, resolves);
            scene.UseGpuSkinning = !cpuSkinning;
            var post = scene.Post;
            var full = (post.MaxRenderWidth, post.MaxRenderHeight);
            return frame =>
            {
                if (frame is AfterRefused or AfterDropped)
                {
                    var renderer = scene.LastFrameRenderer;
                    if (frame == AfterRefused) RefusedNativeView.Request(scene);
                    stage.Draw(frame + CharacterStage.Crowded);
                    scene.PrepareFrame(Width, Height);
                    if (frame == AfterRefused)
                    {
                        RefusedNativeView.Refuse(device, scene, renderer, Width, Height);
                        if (renderer == RendererKind.Native) refused++;
                    }
                    scene.Begin();
                }
                post.Quality.Shadows.Mode = frame is >= FirstBlob and <= LastBlob ? ShadowMode.Blob : ShadowMode.ShadowMap;
                (post.MaxRenderWidth, post.MaxRenderHeight) = frame is >= Shrunk and < Grown ? (80, 56) : full;
                stage.Draw(frame);
            };
        }, output, compareGolden: false, frames: Frames, compareEveryFrame: true, shadows: new ShadowSettings
        {
            Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256,
            PointShadows = new PointShadowSettings { FaceResolution = 64, MaxShadowedLights = 2, MaxDynamicLightsPerFrame = 1 },
        }, compareBeforePixels: (managed, native, trace) =>
        {
            int frame = observed++;
            Assert.Equal(resolves, PairedResolveState.Compare(managed, native, trace) is not null);
            moved += PairedSkinMotion.Compare(managed, native, trace, output);
            PairedSkinShadows.Compare(managed, native, trace, output);
            PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas: frame > 0);
            NativeRendererDecalTests.CompareDecalUploads(managed, native, trace);
            NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
            Assert.Equal(1, PairedHighlights.CompareHulls(managed, native, trace));
            Assert.Equal((frame < CharacterStage.Faded ? 4 : 3, 2), PairedHighlights.CompareOutlines(device, managed, native, trace));
            PairedOutlinePoses.Compare(managed, native, trace);

            var (submitted, shadowOnly) = CharacterStage.SkinsOf(frame);
            Assert.Equal(submitted - shadowOnly, native.DrawnSkinnedInstances);
            var work = native.LastShadowPassDiagnostics;
            Assert.Equal(frame is < FirstBlob or > LastBlob, work.Active);
            if (work.Active) PairedCascadeUploads.Compare(managed, native, trace);
            Assert.Equal(work.Active ? submitted : 0, work.SkinnedDrawCalls / System.Math.Max(1, work.CascadeCount));
            Assert.Equal(frame > 0 ? 2 : 0, native.PointShadowedLights);
            Assert.True(native.WaterColumnLightDiagnostics.CopyRan);
            Assert.Equal(resolves ? 1 : 4, native.RenderTargetSampleCount);
            if (native.LastTemporalDiagnostics.HistoryValid) histories.Add(frame);
        });
        Assert.Equal(Frames, observed);
        Assert.Equal(1, refused);
        Assert.Equal(resolves ? Enumerable.Range(0, Frames).Except([0, Shrunk, Grown]) : [], histories);
        Assert.Equal(resolves, moved > 0);
        CheckValidation(device);
    }
}
