using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

internal static class PairedRendererParity
{
    internal static PairedPixelComparison Run(IGpuDevice device, string name, int width, int height, Func<Scene3D, Action<int>> setup,
        ITestOutputHelper output, bool compareGolden = true, int frames = 1, ShadowSettings? shadows = null,
        RendererKind comparisonRenderer = RendererKind.Native, Action<Scene3D, uint>? verifyNativeDraws = null,
        Action<byte[]>? captureComparison = null, bool compareCascadeUploads = false)
    {
        Render3DSnapshotRunner.Validate(width, height, frames, warmupFrames: 0);
        RendererSelection.RequireManagedForGoldenBake(comparisonRenderer);
        var factory = device.Factory;
        var target = GpuTextureDescription.Texture2D((uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);
        using var managedTexture = factory.CreateTexture(target);
        using var comparisonTexture = factory.CreateTexture(target);
        using var managedTarget = factory.CreateFramebuffer(null, managedTexture);
        using var comparisonTarget = factory.CreateFramebuffer(null, comparisonTexture);
        using var managedScene = new Scene3D(device, managedTarget.Outputs, shadows, renderer: RendererKind.Managed);
        using var comparisonScene = new Scene3D(device, comparisonTarget.Outputs, shadows, renderer: comparisonRenderer);
        using var commands = factory.CreateCommandList();
        using var managedRecording = compareCascadeUploads
            ? new RecordingGpuCommandList(factory.CreateCommandList()) { CapturePayloads = true }
            : null;
        managedScene.EnableManagedFrameDigestCapture();
        if (comparisonRenderer == RendererKind.Managed)
            comparisonScene.EnableManagedFrameDigestCapture();

        try
        {
            var drawManaged = setup(managedScene);
            var drawComparison = setup(comparisonScene);
            ulong managedDigest = 0, comparisonDigest = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                Prepare(managedScene, drawManaged, frame);
                Record(managedScene, managedTarget);

                Prepare(comparisonScene, drawComparison, frame);
                managedDigest = Assert.IsType<ulong>(managedScene.LastManagedPacketDigest);
                if (comparisonRenderer == RendererKind.Native)
                {
                    comparisonDigest = Assert.IsType<ulong>(comparisonScene.LastNativePacketDigest);
                    PairedPixelComparison.RequireMatchingPackets(managedDigest, comparisonDigest);
                }
                Record(comparisonScene, comparisonTarget);
                if (comparisonRenderer == RendererKind.Native)
                {
                    VerifyFrameStatistics(managedScene, comparisonScene);
                    var shadow = comparisonScene.LastShadowPassDiagnostics;
                    if (shadow.Active)
                        output.WriteLine($"{name} frame {frame} used {shadow.CascadeCount} cascades, " +
                            $"rendered {shadow.Rendered}, skipped {shadow.Skipped}, " +
                            $"{comparisonScene.ShadowCasterCandidateCount} caster candidates, " +
                            $"{shadow.TotalRigidSpanCount} rigid spans and {shadow.RigidDrawCalls} caster draws.");
                }
                if (managedRecording is not null)
                    PairedCascadeUploads.Compare(managedScene, comparisonScene, managedRecording);
                if (comparisonRenderer == RendererKind.Managed)
                {
                    comparisonDigest = Assert.IsType<ulong>(comparisonScene.LastManagedPacketDigest);
                    PairedPixelComparison.RequireMatchingPackets(managedDigest, comparisonDigest);
                }
            }

            Assert.Equal(RendererKind.Managed, managedScene.LastFrameRenderer);
            Assert.Equal(comparisonRenderer, comparisonScene.LastFrameRenderer);
            byte[] managed = GpuReadback.ToRgba(device, managedTexture, width, height);
            byte[] comparison = GpuReadback.ToRgba(device, comparisonTexture, width, height);
            var result = PairedPixelComparison.AssertWithinBar(managedDigest, comparisonDigest, managed, comparison,
                width, height, name, GoldenCompare.GoldenBackendToken(device.Backend), GoldenCompare.EvidenceDir(), output,
                comparisonRenderer == RendererKind.Native ? "native" : "control");
            if (compareGolden) GoldenCompare.AssertAgainstFamily(name, comparison, width, height, device.Backend);
            captureComparison?.Invoke(comparison);
            return result;
        }
        finally
        {
            device.WaitForIdle();
        }

        void Prepare(Scene3D scene, Action<int> draw, int frame)
        {
            scene.Begin();
            draw(frame);
            scene.PrepareFrame(width, height);
        }

        void Record(Scene3D scene, IGpuFramebuffer framebuffer)
        {
            if (managedRecording is not null && ReferenceEquals(scene, managedScene))
            {
                managedRecording.Clear();
                using (GpuRecording.Open(device, managedRecording.Inner, nameof(PairedRendererParity)))
                    scene.RenderInternal(managedRecording, width, height, framebuffer);
                device.Submit(managedRecording.Inner);
                return;
            }
            uint? nativeDraws = null;
            using (GpuRecording.Open(device, commands, nameof(PairedRendererParity)))
            {
                if (verifyNativeDraws is not null && ReferenceEquals(scene, comparisonScene))
                {
                    if (!scene.TryRecordNativeFrame(commands, width, height, framebuffer, out var result))
                        throw result.ToException();
                    nativeDraws = result.RecordResults.recorded_draw_count;
                }
                else
                    scene.RenderInternal(commands, width, height, framebuffer);
            }
            device.Submit(commands);
            if (nativeDraws is { } count)
                verifyNativeDraws!(scene, count);
        }
    }

    static void VerifyFrameStatistics(Scene3D managed, Scene3D native)
    {
        Assert.Equal(managed.DrawnInstances, native.DrawnInstances);
        Assert.Equal(managed.CulledInstances, native.CulledInstances);
        Assert.Equal(managed.ShadowOnlyInstances, native.ShadowOnlyInstances);
        Assert.Equal(managed.DrawnSkinnedInstances, native.DrawnSkinnedInstances);
        Assert.Equal(managed.CulledSkinnedInstances, native.CulledSkinnedInstances);
        Assert.Equal(managed.LastFrameStats, native.LastFrameStats);
        Assert.Equal(managed.LastFoliageStats, native.LastFoliageStats);
        Assert.Equal(managed.ShadowPassSkippedLastFrame, native.ShadowPassSkippedLastFrame);
        Assert.Equal(ShadowWorkload(managed.LastShadowPassDiagnostics), ShadowWorkload(native.LastShadowPassDiagnostics));
        Assert.Equal(ShadowDecision(managed.LastShadowPassDiagnostics), ShadowDecision(native.LastShadowPassDiagnostics));
        for (int cascade = 0; cascade < managed.LastShadowPassDiagnostics.CascadeCount; cascade++)
        {
            Assert.Equal(managed.LastShadowPassDiagnostics.RigidSpanCount(cascade),
                native.LastShadowPassDiagnostics.RigidSpanCount(cascade));
            Assert.Equal(managed.ShadowCascadeCasterCount(cascade), native.ShadowCascadeCasterCount(cascade));
        }
        Assert.Equal(managed.ShadowCasterCandidateCount, native.ShadowCasterCandidateCount);
        Assert.Equal(managed.PointShadowedLights, native.PointShadowedLights);
        Assert.Equal(managed.PointLightClusters, native.PointLightClusters);
        Assert.Equal(managed.WaterVolumeClusters, native.WaterVolumeClusters);
        Assert.Equal(managed.LastWaterStats, native.LastWaterStats);
    }

    static (bool Active, bool Rendered, bool Skipped, int Cascades, int RigidSpans, int Draws, int PointFaceDraws,
        int PointSlots) ShadowWorkload(in ShadowPassDiagnostics stats) =>
        (stats.Active, stats.Rendered, stats.Skipped, stats.CascadeCount, stats.TotalRigidSpanCount,
            stats.TotalDrawCalls, stats.PointFaceDrawCalls, stats.PointSlotsInUse);

    static (bool HadPrevious, bool ResolutionChanged, bool LightMatrixChanged, bool CasterDataChanged)
        ShadowDecision(in ShadowPassDiagnostics stats) =>
        (stats.HadPrevious, stats.ResolutionChanged, stats.LightMatrixChanged, stats.CasterDataChanged);
}
