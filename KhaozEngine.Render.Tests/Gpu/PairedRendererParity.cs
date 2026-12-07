using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

internal static class PairedRendererParity
{
    internal static void Run(IGpuDevice device, string name, int width, int height, Func<Scene3D, Action<int>> setup,
        ITestOutputHelper output, bool compareGolden = true, int frames = 1, ShadowSettings? shadows = null)
    {
        Render3DSnapshotRunner.Validate(width, height, frames, warmupFrames: 0);
        RendererSelection.RequireManagedForGoldenBake(RendererKind.Native);
        var factory = device.Factory;
        var target = GpuTextureDescription.Texture2D((uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);
        using var managedTexture = factory.CreateTexture(target);
        using var nativeTexture = factory.CreateTexture(target);
        using var managedTarget = factory.CreateFramebuffer(null, managedTexture);
        using var nativeTarget = factory.CreateFramebuffer(null, nativeTexture);
        using var managedScene = new Scene3D(device, managedTarget.Outputs, shadows, renderer: RendererKind.Managed);
        using var nativeScene = new Scene3D(device, nativeTarget.Outputs, shadows, renderer: RendererKind.Native);
        using var commands = factory.CreateCommandList();
        managedScene.EnableManagedFrameDigestCapture();

        try
        {
            var drawManaged = setup(managedScene);
            var drawNative = setup(nativeScene);
            ulong managedDigest = 0, nativeDigest = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                Prepare(managedScene, drawManaged, frame);
                Record(managedScene, managedTarget);

                Prepare(nativeScene, drawNative, frame);
                managedDigest = Assert.IsType<ulong>(managedScene.LastManagedPacketDigest);
                nativeDigest = Assert.IsType<ulong>(nativeScene.LastNativePacketDigest);
                PairedPixelComparison.RequireMatchingPackets(managedDigest, nativeDigest);
                Record(nativeScene, nativeTarget);
            }

            Assert.Equal(RendererKind.Managed, managedScene.LastFrameRenderer);
            Assert.Equal(RendererKind.Native, nativeScene.LastFrameRenderer);
            byte[] managed = GpuReadback.ToRgba(device, managedTexture, width, height);
            byte[] native = GpuReadback.ToRgba(device, nativeTexture, width, height);
            PairedPixelComparison.AssertWithinBar(managedDigest, nativeDigest, managed, native, width, height,
                name, GoldenCompare.GoldenBackendToken(device.Backend), GoldenCompare.EvidenceDir(), output);
            if (compareGolden) GoldenCompare.AssertAgainstFamily(name, native, width, height, device.Backend);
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
            using (GpuRecording.Open(device, commands, nameof(PairedRendererParity)))
                scene.RenderInternal(commands, width, height, framebuffer);
            device.Submit(commands);
        }
    }
}
