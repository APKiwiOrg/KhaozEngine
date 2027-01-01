using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanCanvasInterleavesSpriteRunsAndLayers() =>
        CanvasInterleavesSpriteRunsAndLayers(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasInterleavesSpriteRunsAndLayers() =>
        CanvasInterleavesSpriteRunsAndLayers(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasBatchKeepsItsWarmStorage() =>
        CanvasBatchKeepsItsWarmStorage(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasBatchKeepsItsWarmStorage() =>
        CanvasBatchKeepsItsWarmStorage(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasMatchesTheTransformedSpritePass() =>
        CanvasMatchesTheTransformedSpritePass(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasMatchesTheTransformedSpritePass() =>
        CanvasMatchesTheTransformedSpritePass(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasKeepsInlineScissorPixels() =>
        CanvasKeepsInlineScissorPixels(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasKeepsInlineScissorPixels() =>
        CanvasKeepsInlineScissorPixels(new CppMetalProvider().CreateHeadless().Device);

    private static void CanvasKeepsInlineScissorPixels(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device);
        byte[] separated = Draw(separate: true);
        Assert.Equal(separated, Draw(separate: false));
        AssertCanvasRgb(surface, separated, 17, 10, 0, 0, 255);
        AssertCanvasRgb(surface, separated, 23, 10, 0, 255, 0);
        AssertCanvasRgb(surface, separated, 32, 10, 255, 0, 0);
        surface.Record(() =>
        {
            SpriteBatch batch = surface.Batch;
            batch.Begin();
            batch.SetScissor(new(1, 1, 40, 20));
            batch.OpenCanvas(out _)!.Box(new(0, 0, 48, 32), new(1, 0, 0, 1));
            for (int depth = 1; depth < 40; depth++)
            {
                batch.SetScissor(new(8, 8, 20, 12));
                CanvasRows rows = batch.OpenCanvas(out _)!;
                rows.BeginTransform(Matrix3x2.CreateTranslation(1, 1));
                rows.Box(new(0, 0, 40, 22), new(0, 1, 0, 1));
                rows.EndTransform();
            }
            batch.RestoreScissorDepth(0);
            batch.End();
        });
        byte[] nested = surface.Read();
        AssertCanvasRgb(surface, nested, 2, 2, 255, 0, 0);
        AssertCanvasRgb(surface, nested, 10, 10, 0, 255, 0);
        AssertCanvasRgb(surface, nested, 0, 0, 0, 0, 0);

        byte[] Draw(bool separate)
        {
            SpriteBatch batch = surface.Batch;
            surface.Record(() =>
            {
                batch.Begin();
                Vector4 full = new(0, 0, surface.Width, surface.Height);
                batch.OpenCanvas(out _)!.Box(full, new(1, 0, 0, 1));
                if (separate) batch.Flush();
                batch.SetScissor(new(4, 4, 24, 20));
                batch.OpenCanvas(out _)!.Box(full, new(0, 1, 0, 1));
                if (separate) batch.Flush();
                batch.SetScissor(new(8, 8, 12, 12));
                CanvasRows rows = batch.OpenCanvas(out _)!;
                rows.Box(full, Vector4.One);
                if (separate) batch.Flush();
                batch.RestoreScissorDepth(1);
                if (!separate)
                    Assert.Contains(rows.Written.ToArray(), row => row.kind == (uint)khaoz_canvas_kind.KHAOZ_CANVAS_CLIP_END);
                batch.SetScissor(new(8, 8, 12, 12));
                batch.Draw(surface.White, new Rect(16, 8, 12, 8), new Color(0, 0, 1));
                batch.RestoreScissorDepth(1);
                batch.OpenCanvas(out _)!.Box(new(4, 20, 24, 4), new(1, 1, 0, 1));
                batch.ClearScissor();
                batch.End();
            });
            return surface.Read();
        }
    }

    private static void CanvasInterleavesSpriteRunsAndLayers(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device);
        SpriteBatch batch = surface.Batch;
        surface.Record(() =>
        {
            batch.Begin(SamplerMode.Point);
            batch.Draw(surface.White, new Rect(0, 0, 34, 28), new Color(1, 0, 0));
            CanvasRows rows = batch.OpenCanvas(out _)!;
            Vector4 layer = new(4, 4, 34, 23);
            rows.BeginLayer(layer, 0.5f);
            rows.Box(layer, new Vector4(0, 1, 0, 1));
            rows.EndLayer();
            batch.Draw(surface.White, new Rect(6, 8, 10, 12), new Color(0, 0, 1));
            CanvasRows next = batch.OpenCanvas(out _)!;
            next.Box(new Vector4(10, 10, 4, 4), new Vector4(1, 1, 0, 1));
            batch.OpenCanvas(out _)!.Box(new Vector4(12, 12, 4, 4), new Vector4(0, 1, 1, 1));
            batch.SetScissor(new Rect(20, 9, 10, 8));
            batch.OpenCanvas(out _)!.Box(new Vector4(16, 8, 20, 12), Vector4.One);
            batch.Draw(surface.White, new Rect(22, 12, 15, 8), new Color(0, 0, 1));
            batch.End();
        });
        byte[] pixels = surface.Read();
        AssertCanvasRgb(surface, pixels, 2, 2, 255, 0, 0);
        AssertCanvasRgb(surface, pixels, 4, 5, 128, 128, 0);
        AssertCanvasRgb(surface, pixels, 7, 9, 0, 0, 255);
        AssertCanvasRgb(surface, pixels, 11, 11, 255, 255, 0);
        AssertCanvasRgb(surface, pixels, 13, 13, 0, 255, 255);
        AssertCanvasRgb(surface, pixels, 20, 11, 255, 255, 255);
        AssertCanvasRgb(surface, pixels, 23, 13, 0, 0, 255);
        AssertCanvasRgb(surface, pixels, 31, 13, 128, 128, 0);
        AssertCanvasRgb(surface, pixels, 21, 18, 128, 128, 0);
    }

    private static void CanvasMatchesTheTransformedSpritePass(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device);
        SpriteBatch batch = surface.Batch;
        var transform = Matrix4x4.CreateScale(1.5f, 2, 1) * Matrix4x4.CreateRotationZ(MathF.PI / 2) *
            Matrix4x4.CreateTranslation(30, 8, 0);
        Rect bounds = new(2, 3, 8, 5);
        surface.Record(() =>
        {
            batch.Begin(transform, SamplerMode.Point);
            batch.Draw(surface.White, bounds, Color.White);
            batch.End();
        });
        byte[] sprite = surface.Read();
        surface.Record(() =>
        {
            batch.Begin(transform, SamplerMode.Point);
            batch.OpenCanvas(out _)!.Box(new Vector4(bounds.X, bounds.Y, bounds.Width, bounds.Height), Vector4.One);
            batch.End();
        });
        byte[] canvas = surface.Read();
        AssertCanvasRgb(surface, sprite, 18, 14, 255, 255, 255);
        Assert.Equal(sprite, canvas);

        using var font = new NativeFont(DefaultFont.Bytes);
        Matrix3x2 turn = new(0, 1, -1, 0, 30, 8);
        byte[] upright = DrawText(Matrix4x4.Identity);
        byte[] turned = DrawText(new Matrix4x4(turn));
        byte[] fading = DrawText(Matrix4x4.Identity, turn);
        int brightest = 0;
        for (int y = 0; y < 24; y++)
        for (int x = 0; x < 20; x++)
        {
            int value = upright[(y * surface.Width + x) * 4];
            brightest = Math.Max(brightest, value);
            AssertCanvasRgb(surface, turned, 29 - y, 8 + x, value, value, value);
            int half = (value + 1) / 2;
            AssertCanvasRgb(surface, fading, 29 - y, 8 + x, half, half, half);
        }
        Assert.True(brightest > 128);

        byte[] DrawText(Matrix4x4 transform, Matrix3x2? fadingTurn = null)
        {
            surface.Record(() =>
            {
                batch.Begin(transform, SamplerMode.Point);
                CanvasRows rows = batch.OpenCanvas(out _)!;
                if (fadingTurn is { } motion)
                    rows.BeginLayer(new Vector4(0, 0, 20, 24), 0.5f, motion, atRest: true);
                rows.Text(font, "Hi", new Vector2(2, 3), new khaoz_text_style { size = 12 }, Vector4.One);
                if (fadingTurn.HasValue) rows.EndLayer();
                batch.End();
            });
            return surface.Read();
        }
    }

    private static void CanvasBatchKeepsItsWarmStorage(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device);
        var batch = surface.Batch;
        using var sibling = NativeCanvasLease.Borrow(device, surface.Framebuffer.Outputs);
        using (var another = NativeCanvasLease.Borrow(device, surface.Framebuffer.Outputs))
            Assert.Same(sibling.Canvas, another.Canvas);
        for (int index = 0; index < batch.VertexBufferRingDepth * 2; index++)
        {
            surface.Record(Draw);
            device.WaitForIdle();
        }
        surface.Record(() => AllocationMeasurement.NoPerCallAllocation("warm mixed SpriteBatch pass", Draw));

        void Draw()
        {
            batch.Begin(SamplerMode.Point);
            for (int index = 0; index < 3; index++)
            {
                batch.Draw(surface.White, new Rect(1, 1, 8, 8), Color.White);
                CanvasRows rows = batch.OpenCanvas(out _)!;
                for (int box = 0; box < 40; box++)
                    rows.Box(new Vector4(2, 2, 8, 8), Vector4.One);
            }
            batch.End();
        }
    }

    private static void AssertCanvasRgb(CanvasBatchSurface surface, byte[] pixels, int x, int y, int red, int green, int blue)
    {
        int index = (y * surface.Width + x) * 4;
        Assert.InRange((int)pixels[index], red - 1, red + 1);
        Assert.InRange((int)pixels[index + 1], green - 1, green + 1);
        Assert.InRange((int)pixels[index + 2], blue - 1, blue + 1);
    }
}
