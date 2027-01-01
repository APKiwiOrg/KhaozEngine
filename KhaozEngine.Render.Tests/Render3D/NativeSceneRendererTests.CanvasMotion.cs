using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanCanvasMovesTheWholeWindow() =>
        CanvasMovesTheWholeWindow(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasMovesTheWholeWindow() =>
        CanvasMovesTheWholeWindow(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasClosingWindowsDrawWithoutCoveringInput() =>
        CanvasClosingWindowsDrawWithoutCoveringInput(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasClosingWindowsDrawWithoutCoveringInput() =>
        CanvasClosingWindowsDrawWithoutCoveringInput(new CppMetalProvider().CreateHeadless().Device);

    private static void CanvasClosingWindowsDrawWithoutCoveringInput(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device, 80, 54);
        using var folder = new ThemeCanvasFolder();
        folder.Write(""" "styles":{"box":{},"window":{"steps":{"come":200,"from":[0,8],"go":100}}} """);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        var windows = new WindowStack();
        var pointer = new Pointer();
        var front = new MovingWindow(new(9, 9, 20, 20), surface.White);
        var other = new MovingWindow(new(43, 9, 20, 20), surface.White) { IsOpen = true };
        windows.Add(other);
        windows.Add(front);
        front.IsOpen = true;
        byte[] initial = Draw(0);
        AssertCanvasRgb(surface, initial, 13, 15, 0, 0, 0);
        AssertCanvasRgb(surface, initial, 48, 15, 255, 255, 255);
        Assert.True(windows.Covers(new(13, 15)));
        byte[] entering = Draw(100);
        AssertCanvasRgb(surface, entering, 13, 15, 128, 128, 128);
        front.Close();
        Assert.Equal(entering, Draw(100));
        Assert.False(windows.Covers(new(13, 15)));
        windows.Remove(front);
        Assert.Equal(initial, Draw(120));
        var unseen = new MovingWindow(front.Bounds, surface.White) { IsOpen = true };
        windows.Add(unseen);
        unseen.Close();
        Assert.Equal(initial, Draw(130));
        var closedByOther = new MovingWindow(front.Bounds, surface.White, false) { IsOpen = true };
        windows.Add(closedByOther);
        other.BeforeDraw = closedByOther.Close;
        Assert.Equal(initial, Draw(140));

        byte[] Draw(double clock)
        {
            theme.BeginFrame(surface.Width, surface.Height, clock);
            surface.Record(() =>
            {
                surface.Batch.Begin();
                windows.Draw(surface.Batch, pointer);
                surface.Batch.End();
            });
            return surface.Read();
        }
    }

    private sealed class MovingWindow(Rect bounds, Texture2D white, bool drawsWhileClosing = true) : IStackWindow
    {
        public Rect Bounds => bounds;
        public bool IsOpen { get; set; }
        public bool DrawsWhileClosing => drawsWhileClosing;
        internal Action? BeforeDraw { get; set; }
        public void Close() => IsOpen = false;
        public void Update(in WindowUpdate update) { }
        public void Draw(SpriteBatch batch, Pointer pointer)
        {
            BeforeDraw?.Invoke();
            batch.Draw(white, Bounds, Color.White);
        }
    }

    private static void CanvasMovesTheWholeWindow(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device, 80, 54);
        using var font = new NativeFont(DefaultFont.Bytes);
        Color ground = new(32 / 255f, 64 / 255f, 128 / 255f);
        Rect bounds = new(8, 9, 42, 30);
        byte[] finished = Draw(default, null, unsupported: false);
        byte[] half = Draw(ground, .5f, unsupported: false);
        byte[] resting = Draw(ground, 1f, unsupported: false);
        Assert.Equal(Draw(ground, null, unsupported: false), resting);
        Assert.Equal(Draw(ground, null, unsupported: false, transformed: true), Draw(ground, 1, unsupported: false, transformed: true));
        Assert.Equal(Draw(ground, null, unsupported: true), Draw(ground, .5f, unsupported: true));
        for (int pixel = 0; pixel < finished.Length; pixel += 4)
        {
            Assert.InRange(Math.Abs(half[pixel] - Blended(32, pixel, 0)), 0, 1);
            Assert.InRange(Math.Abs(half[pixel + 1] - Blended(64, pixel, 1)), 0, 1);
            Assert.InRange(Math.Abs(half[pixel + 2] - Blended(128, pixel, 2)), 0, 1);
        }

        using var pattern = surface.Core.CreateTexture([255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255], 2, 2);
        foreach (SamplerMode sampler in new[] { SamplerMode.Point, SamplerMode.Linear })
        {
            CheckSprite(sampler, pattern, new(3, 5, 14, 12), new(0, 0, 1, 1), Color.White, supported: true);
            // An exact half lets each driver pick the texel and the edge pixel.
            CheckSprite(sampler, pattern, new(3.4f, 5.6f, 14, 12), new(0, 0, 1, 1), Color.White, supported: true);
            CheckSprite(sampler, surface.White, new(3.25f, 5.7f, 14.5f, 12.1f), new(0, 0, 1, 1), Color.White, supported: true);
            CheckSprite(sampler, pattern, new(3, 5, 14, 12), new(-.5f, -.25f, 1.25f, 1.5f), Color.White, supported: false);
            CheckSprite(sampler, surface.White, new(3, 5, 14, 12), new(0, 0, 1, 1), new Color(2, 1, 1, .5f), supported: false);
        }

        void CheckSprite(SamplerMode sampler, Texture2D texture, Rect rect, Vector4 uv, Color tint, bool supported)
        {
            byte[] Rest(float? strength)
            {
                SpriteBatch batch = surface.Batch;
                surface.Record(() =>
                {
                    batch.Begin(sampler);
                    if (strength.HasValue) Assert.True(batch.BeginMotion(bounds, default, strength.Value));
                    batch.Draw(texture, rect, uv, tint);
                    if (strength.HasValue) Assert.Equal(supported, batch.EndMotion());
                    batch.End();
                });
                return surface.Read();
            }

            byte[] normal = Rest(null);
            byte[] moved = Rest(.5f);
            if (!supported) { Assert.Equal(normal, moved); return; }
            for (int y = 0; y < surface.Height; y++)
            for (int x = 0; x < surface.Width; x++)
            {
                float u = (x + .5f - rect.X) / rect.Width, v = (y + .5f - rect.Y) / rect.Height;
                if (sampler == SamplerMode.Linear && texture == pattern && u is >= 0 and < 1 && v is >= 0 and < 1 &&
                    (u is < .25f or > .75f || v is < .25f or > .75f)) continue;
                int pixel = (y * surface.Width + x) * 4;
                for (int channel = 0; channel < 3; channel++)
                    Assert.InRange(Math.Abs(moved[pixel + channel] - MathF.Round(normal[pixel + channel] * .5f)), 0, 1);
            }
        }

        int Blended(int backdrop, int pixel, int channel) =>
            (int)MathF.Round(finished[pixel + channel] * .5f + backdrop * (1 - finished[pixel + 3] / 510f));

        byte[] Draw(Color backdrop, float? strength, bool unsupported, bool transformed = false)
        {
            var batch = surface.Batch;
            surface.Record(() =>
            {
                surface.Commands.ClearColorTarget(0, backdrop);
                batch.Begin(SamplerMode.Point);
                if (strength is { } value) Assert.True(batch.BeginMotion(bounds, default, value));
                CanvasRows rows = batch.OpenCanvas(out _)!;
                rows.Box(new(8, 9, 36, 23), new(1, 0, 0, 1));
                rows.Box(new(13, 16, 42, 17), new(0, 1, 0, 1));
                rows.Text(font, "Window", new(16, 20), new khaoz_text_style { size = 12 }, Vector4.One);
                rows.Text(font, "MMM", new(12, 10), new khaoz_text_style { size = 8, spacing = 16 }, Vector4.One);
                if (transformed)
                {
                    rows.BeginTransform(Matrix3x2.CreateTranslation(64, 46));
                    rows.Box(new(0, 0, 7, 6), new(1, 1, 0, 1));
                    rows.EndTransform();
                }
                if (unsupported) batch.Draw(surface.White, new Vector2(24, 10), new Vector2(13, 9),
                    new Vector2(.5f), .3f, new(0, 0, 1, 1), Color.White);
                else batch.Draw(surface.White, new Rect(27, 22, 6, 12), new Color(0, 0, 1));
                if (strength.HasValue) Assert.Equal(!unsupported, batch.EndMotion());
                batch.End();
            });
            return surface.Read();
        }
    }
}
