using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

internal static class PairedRendererParity
{
    internal static PairedPixelComparison Run(IGpuDevice device, string name, int width, int height, Func<Scene3D, Action<int>> setup,
        ITestOutputHelper output, bool compareGolden = true, int frames = 1, ShadowSettings? shadows = null,
        RendererKind comparisonRenderer = RendererKind.Native, Action<Scene3D, uint>? verifyNativeDraws = null)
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
}
