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
        Action<Scene3D>? verifyFrame = null, Action<byte[]>? captureComparison = null, bool compareCascadeUploads = false,
        Action<Scene3D, Scene3D, RecordingGpuCommandList>? compareUploads = null, bool compareEveryFrame = false,
        Func<int, bool>? repeatRender = null, Action<Scene3D, Scene3D, RecordingGpuCommandList>? compareBeforePixels = null,
        GpuPixelFormat format = GpuPixelFormat.R8G8B8A8UNorm)
    {
        Render3DSnapshotRunner.Validate(width, height, frames, warmupFrames: 0);
        RendererSelection.RequireManagedForGoldenBake(comparisonRenderer);
        var factory = device.Factory;
        var target = GpuTextureDescription.Texture2D((uint)width, (uint)height, format,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);
        using var managedTexture = factory.CreateTexture(target);
        using var comparisonTexture = factory.CreateTexture(target);
        using var managedTarget = factory.CreateFramebuffer(null, managedTexture);
        using var comparisonTarget = factory.CreateFramebuffer(null, comparisonTexture);
        using var managedScene = new Scene3D(device, managedTarget.Outputs, shadows, renderer: RendererKind.Managed);
        using var comparisonScene = new Scene3D(device, comparisonTarget.Outputs, shadows, renderer: comparisonRenderer, keepNativeUploads: true);
        using var commands = factory.CreateCommandList();
        using var managedRecording = compareCascadeUploads || compareUploads is not null || compareBeforePixels is not null
            ? new RecordingGpuCommandList(factory.CreateCommandList()) { CapturePayloads = true, CaptureBindings = true }
            : null;
        managedScene.EnableManagedFrameDigestCapture();
        if (comparisonRenderer == RendererKind.Managed)
            comparisonScene.EnableManagedFrameDigestCapture();

        try
        {
            var drawManaged = setup(managedScene);
            var drawComparison = setup(comparisonScene);
            ulong managedDigest = 0, comparisonDigest = 0;
            PairedPixelComparison result = default;
            for (int frame = 0; frame < frames; frame++)
            {
                Prepare(managedScene, drawManaged, frame);
                Record(managedScene, managedTarget);

                Prepare(comparisonScene, drawComparison, frame);
                managedDigest = Assert.IsType<ulong>(managedScene.LastManagedPacketDigest);
                bool native = comparisonRenderer == RendererKind.Native;
                // A native view after the frame's first captures its packet when drawn, as a managed one does.
                bool digestAtDraw = !native || repeatRender?.Invoke(frame) == true;
                if (!digestAtDraw)
                {
                    comparisonDigest = Assert.IsType<ulong>(comparisonScene.LastNativePacketDigest);
                    PairedPixelComparison.RequireMatchingPackets(managedDigest, comparisonDigest);
                }
                Record(comparisonScene, comparisonTarget);
                if (digestAtDraw)
                {
                    comparisonDigest = Assert.IsType<ulong>(native
                        ? comparisonScene.LastNativePacketDigest : comparisonScene.LastManagedPacketDigest);
                    PairedPixelComparison.RequireMatchingPackets(managedDigest, comparisonDigest);
                }
                if (managedRecording is not null)
                    compareBeforePixels?.Invoke(managedScene, comparisonScene, managedRecording);
                if (compareEveryFrame)
                    result = ComparePixels($"{name}_frame_{frame}", managedDigest, comparisonDigest);
                if (compareCascadeUploads && managedRecording is not null)
                    PairedCascadeUploads.Compare(managedScene, comparisonScene, managedRecording);
                if (managedRecording is not null)
                    compareUploads?.Invoke(managedScene, comparisonScene, managedRecording);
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
            }

            return compareEveryFrame ? result : ComparePixels(name, managedDigest, comparisonDigest);
        }
        finally
        {
            device.WaitForIdle();
        }

        PairedPixelComparison ComparePixels(string label, ulong managedDigest, ulong comparisonDigest)
        {
            byte[] managed = WindowPixels.ReadTarget(device, managedTexture);
            byte[] comparison = WindowPixels.ReadTarget(device, comparisonTexture);
            var result = PairedPixelComparison.AssertWithinBar(managedDigest, comparisonDigest, managed, comparison,
                width, height, label, GoldenCompare.GoldenBackendToken(device.Backend), GoldenCompare.EvidenceDir(), output,
                comparisonRenderer == RendererKind.Native ? "native" : "control");
            if (compareGolden) GoldenCompare.AssertAgainstFamily(name, comparison, width, height, device.Backend);
            captureComparison?.Invoke(comparison);
            return result;
        }

        void Prepare(Scene3D scene, Action<int> draw, int frame)
        {
            if (repeatRender?.Invoke(frame) != true) scene.Begin();
            draw(frame);
            scene.PrepareFrame(width, height);
        }

        void Record(Scene3D scene, IGpuFramebuffer framebuffer)
        {
            bool isManagedControl = ReferenceEquals(scene, managedScene);
            var trace = isManagedControl ? managedRecording : null;
            trace?.Clear();
            var commandList = trace?.Inner ?? commands;
            IGpuCommandList recording = trace is not null ? trace : commandList;
            uint? nativeDraws = null;
            using (GpuRecording.Open(device, commandList, nameof(PairedRendererParity)))
            {
                if (verifyNativeDraws is not null && !isManagedControl)
                {
                    if (!scene.TryRecordNativeFrame(recording, width, height, framebuffer, out var result))
                        throw result.ToException();
                    nativeDraws = result.RecordResults.recorded_draw_count;
                }
                else
                    scene.RenderInternal(recording, width, height, framebuffer);
            }
            Assert.Equal(isManagedControl ? RendererKind.Managed : comparisonRenderer, scene.LastFrameRenderer);
            verifyFrame?.Invoke(scene);
            device.Submit(commandList);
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
        Assert.Equal((managed.FoliageShadowDrawCalls, managed.FoliagePointShadowDrawCalls),
            (native.FoliageShadowDrawCalls, native.FoliagePointShadowDrawCalls));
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
        Assert.Equal(managed.ResolvedPointShadows, native.ResolvedPointShadows);
        Assert.Equal(PointShadowWork(managed.LastShadowPassDiagnostics), PointShadowWork(native.LastShadowPassDiagnostics));
        Assert.Equal(managed.PointLightClusters, native.PointLightClusters);
        Assert.Equal(managed.WaterVolumeClusters, native.WaterVolumeClusters);
        Assert.Equal(managed.WaterColumnLightDiagnostics, native.WaterColumnLightDiagnostics);
        Assert.Equal(managed.WaterCausticDiagnostics, native.WaterCausticDiagnostics);
        // Managed waits where it has no ocean rows of the frame before. Native never does.
        Assert.Equal(new WaterFrameStats(0, 0d, managed.LastWaterStats.ClipmapRebuilds), native.LastWaterStats);
        Assert.Equal(LiveOptics(managed.WaterOpticsStats), LiveOptics(native.WaterOpticsStats));
    }

    // A retired field is counted down once its fence is polled, which one scene can meet a frame before the other.
    static WaterOpticsStats LiveOptics(in WaterOpticsStats stats) =>
        stats with { RetiredTextureBytes = 0, RetiredRetainedCpuBytes = 0 };

    static (bool Active, bool Rendered, bool Skipped, int Cascades, int RigidSpans, int RigidDraws, int SkinnedDraws,
        int PointFaceDraws, int PointSlots) ShadowWorkload(in ShadowPassDiagnostics stats) =>
        (stats.Active, stats.Rendered, stats.Skipped, stats.CascadeCount, stats.TotalRigidSpanCount,
            stats.RigidDrawCalls, stats.SkinnedDrawCalls, stats.PointFaceDrawCalls, stats.PointSlotsInUse);

    static (bool HadPrevious, bool ResolutionChanged, bool LightMatrixChanged, bool CasterDataChanged, int SkinnedCasters,
        bool AnySkinned, bool SkinnedCleared) ShadowDecision(in ShadowPassDiagnostics stats) =>
        (stats.HadPrevious, stats.ResolutionChanged, stats.LightMatrixChanged, stats.CasterDataChanged,
            stats.SkinnedCasterCount, stats.AnySkinnedCaster, stats.SkinnedCastersCleared);

    static (int Static, int Dynamic, int Demand, int Transient, int MovingDraws, int Fallback, int Transition,
        (int Dynamic, int Transient, int Fallback) SkinnedDraws) PointShadowWork(in ShadowPassDiagnostics stats) =>
        (stats.PointStaticRebuilds, stats.PointDynamicRenders, stats.PointTransientDemand,
            stats.PointTransientRowsRendered, stats.PointStaticTransientRigidDrawCalls,
            stats.PointRigidFallbackRowsRendered, stats.PointRigidTransitionRowsRendered,
            (stats.PointDynamicSkinnedDrawCalls, stats.PointStaticTransientSkinnedDrawCalls,
                stats.PointStaticFallbackSkinnedDrawCalls));
}
