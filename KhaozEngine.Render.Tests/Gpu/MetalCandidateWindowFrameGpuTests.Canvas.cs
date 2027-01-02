using System;
using System.Numerics;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class MetalCandidateWindowFrameGpuTests
{
    [MetalWindowFixtureFact]
    public Task CanvasKeepsBothCallsWhenTheFirstWindowWriteSplitsTheList() => Run("canvas-split-rows");

    [MetalWindowFixtureFact]
    public Task CanvasCanMakeTheFirstWindowWriteAcrossSplitFrames() => Run("canvas-split-frames");

    [SupportedOSPlatform("macos")]
    static void VerifyCanvasSplitRows(MetalWindowFrameFixture host)
    {
        using var device = host.Open(split: true, vsync: false);
        using var canvas = new NativeCanvas(device);
        var window = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        var factory = device.Factory;
        using var side = factory.CreateTexture(GpuTextureDescription.Texture2D(4, 4,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var sideTarget = factory.CreateFramebuffer(null, side);
        using var readback = factory.CreateBuffer(new(MetalWindowFrameFixture.ReadbackPitch * window.Height,
            GpuBufferUsage.Staging));
        using var commands = factory.CreateCommandList();
        using var rows = new CanvasRows();

        using (GpuRecording.Open(device, commands, "split canvas rows"))
        {
            commands.SetFramebuffer(sideTarget);
            commands.ClearColorTarget(0, new Color(0, 0, 0, 1));
            nuint prefix = host.RecordingBuffer(device, commands);
            rows.Box(new Vector4(0, 0, window.Width, window.Height), new Vector4(0, 0, 0, 1));
            rows.Box(new Vector4(0, 0, 8, 8), new Vector4(1, 0, 0, 1));
            canvas.Record(commands, window, rows);
            Assert.NotEqual(prefix, host.RecordingBuffer(device, commands));

            device.WaitForIdle();
            rows.Clear();
            rows.Box(new Vector4(8, 0, 8, 8), new Vector4(0, 1, 0, 1));
            rows.Box(new Vector4(16, 0, 8, 8), new Vector4(0, 0, 1, 1));
            canvas.Record(commands, window, rows);
            host.CopyDrawable(device, commands, readback);
        }

        device.Submit(commands);
        device.WaitForIdle();
        byte[] pixels = ReadDrawable(device, window, readback);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels.AsSpan(4 * 2, 4).ToArray());
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, pixels.AsSpan(4 * 10, 4).ToArray());
    }

    [SupportedOSPlatform("macos")]
    static void VerifyCanvasSplitFrames(MetalWindowFrameFixture host)
    {
        using var device = host.Open(split: true, vsync: false);
        using var canvas = new NativeCanvas(device);
        var window = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        var factory = device.Factory;
        using var side = factory.CreateTexture(GpuTextureDescription.Texture2D(4, 4,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var sideTarget = factory.CreateFramebuffer(null, side);
        using var readback = factory.CreateBuffer(new(MetalWindowFrameFixture.ReadbackPitch * window.Height,
            GpuBufferUsage.Staging));
        using var commands = factory.CreateCommandList();
        using var rows = new CanvasRows();
        const int frames = 4;

        IDisposable? unfinished = null;
        try
        {
            for (int frame = 0; frame < frames; frame++)
            {
                rows.Clear();
                Vector4 color = frame % 2 == 0 ? new(1, 0, 0, 1) : new(0, 1, 0, 1);
                rows.Box(new Vector4(0, 0, window.Width, window.Height), color);
                using (GpuRecording.Open(device, commands, "split canvas first write"))
                {
                    commands.SetFramebuffer(sideTarget);
                    commands.ClearColorTarget(0, new Color(0, 0, 0, 1));
                    canvas.Record(commands, window, rows);
                    if (frame == 0)
                        unfinished = host.HoldCommands(device, commands);
                    if (frame == frames - 1)
                        host.CopyDrawable(device, commands, readback);
                }
                device.Submit(commands);
                if (frame == 1)
                    unfinished!.Dispose();
                device.Present();
            }
        }
        finally
        {
            unfinished?.Dispose();
        }

        device.WaitForIdle();
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, ReadDrawable(device, window, readback).AsSpan(0, 4).ToArray());
    }
}
