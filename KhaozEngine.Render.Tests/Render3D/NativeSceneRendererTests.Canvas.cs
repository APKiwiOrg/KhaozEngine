using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    const int CanvasWidth = 14;
    const int CanvasHeight = 12;
    const int Samples = 16;

    [NativeTheory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void VulkanCanvasPreservesBoxCoverageAndOrder(float scale)
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        CanvasPreservesBoxCoverageAndOrder(device, scale);
    }

    [MetalCandidateTheory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void MetalCanvasPreservesBoxCoverageAndOrder(float scale)
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        CanvasPreservesBoxCoverageAndOrder(device, scale);
    }

    static void CanvasPreservesBoxCoverageAndOrder(IGpuDevice device, float scale)
    {
        var first = new Vector4(1, 2, 4, 3) * scale;
        var second = new Vector4(3, 1, 3, 4) * scale;
        using var canvas = new NativeCanvas(device);
        var factory = device.Factory;
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(CanvasWidth, CanvasHeight,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var commands = factory.CreateCommandList();
        using var rows = new CanvasRows();

        using (GpuRecording.Open(device, commands, nameof(CanvasPreservesBoxCoverageAndOrder)))
        {
            commands.SetFramebuffer(framebuffer);
            commands.ClearColorTarget(0, new Color(0, 0, 0, 0));
            rows.Box(first, new Vector4(1, 0, 0, 1));
            canvas.Record(commands, framebuffer, rows);
            rows.Clear();
            if (scale == 1)
            {
                rows.Box(new Vector4(0, 0, CanvasWidth, CanvasHeight), new Vector4(0, 0, 1, 1));
                rows.Append((khaoz_canvas_kind)0);
                var refused = Assert.Throws<CanvasException>(() => canvas.Record(commands, framebuffer, rows));
                Assert.Equal(khaoz_canvas_reason.KHAOZ_CANVAS_REASON_KIND, refused.Reason);
                Assert.Equal(1u, refused.Row);
                rows.Clear();
            }
            rows.Box(second, new Vector4(0, 1, 0, 0.5f));
            canvas.Record(commands, framebuffer, rows);
        }
        device.Submit(commands);
        byte[] actual = GpuReadback.ToRgba(device, target, CanvasWidth, CanvasHeight);

        for (int y = 0; y < CanvasHeight; y++)
        for (int x = 0; x < CanvasWidth; x++)
        {
            float red = Coverage(first, x, y);
            float green = Coverage(second, x, y) * 0.5f;
            int start = (y * CanvasWidth + x) * 4;
            Match(red * (1 - green), actual[start], x, y, 0);
            Match(green, actual[start + 1], x, y, 1);
            Match(0, actual[start + 2], x, y, 2);
            Match(green + red * (1 - green), actual[start + 3], x, y, 3);
        }
    }

    static float Coverage(Vector4 bounds, int x, int y)
    {
        int inside = 0;
        for (int sy = 0; sy < Samples; sy++)
        for (int sx = 0; sx < Samples; sx++)
        {
            float u = x + (sx + 0.5f) / Samples;
            float v = y + (sy + 0.5f) / Samples;
            if (u >= bounds.X && u < bounds.X + bounds.Z && v >= bounds.Y && v < bounds.Y + bounds.W)
                inside++;
        }
        return (float)inside / (Samples * Samples);
    }

    static void Match(float expected, byte actual, int x, int y, int channel)
    {
        // The quarter-pixel edges align with the sample grid. Two RGBA8 writes can each round by half a byte.
        float error = MathF.Abs(expected * 255 - actual);
        Assert.True(error <= 1.01f, $"Pixel ({x}, {y}), channel {channel}, expected {expected * 255}, got {actual}.");
    }
}
