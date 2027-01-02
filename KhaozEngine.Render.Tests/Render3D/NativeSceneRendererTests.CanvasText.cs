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
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;
using static KhaozEngine.Native.Interop.khaoz_text_flags;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeTheory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void VulkanCanvasLettersMatchTheirOutlines(float scale)
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        CanvasLettersMatchTheirOutlines(device, scale);
    }

    [MetalCandidateTheory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void MetalCanvasLettersMatchTheirOutlines(float scale)
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        CanvasLettersMatchTheirOutlines(device, scale);
    }

    static void CanvasLettersMatchTheirOutlines(IGpuDevice device, float scale)
    {
        const int width = 360;
        const int height = 460;
        var move = new Vector2(0.3f, 0.4f);
        var white = Vector4.One;
        var tint = new Vector4(0.2f, 0.7f, 1, 0.8f);
        // The letters of the second call find room on a page that the first call already draws from.
        using var first = new CanvasRows();
        using var second = new CanvasRows();
        var rows = first;
        using var font = new NativeFont(DefaultFont.Bytes);
        var reference = new CanvasTextReference(new FontOutlines(DefaultFont.Bytes), width, height);

        Vector2 zoom = new(1.3f * scale, scale);
        rows.BeginTransform(Matrix3x2.CreateScale(zoom) * Matrix3x2.CreateTranslation(move));
        Line("AVgäß Töne 1.5", new Vector2(4, 3.3f), 12, white);
        rows.EndTransform();

        rows = second;
        zoom = new(scale);
        rows.BeginTransform(Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(move));
        Line("Qüjx%&@ 4826 {fil}", new Vector2(4.4f, 19), 14, tint);
        Line("Sö", new Vector2(120, 18), 64, white);
        Line("eaB8 Töne", new Vector2(4.4f, 118), 14, white, thicken: 0.45f);
        Line("8o", new Vector2(80, 116), 48, tint, thicken: 0.8f);
        var edge = new CanvasTextOutline(2, new Vector4(0.6f, 0.1f, 0, 1));
        Line("0oO", new Vector2(4.4f, 174), 24, white, outline: edge);
        Line("oO.", new Vector2(60, 174), 24, tint, thicken: 0.45f, outline: edge,
            shadow: new(new Vector2(1, 2), 3, new Vector4(0, 0.4f, 0.9f, 0.7f)));
        Line("Glow", new Vector2(118, 178), 16, white, shadow: new(Vector2.Zero, 5, new Vector4(1, 0.8f, 0.2f, 1)));

        var pane = new Vector4(6.2f, 42.3f, 60, 24);
        rows.BeginClip(pane, new Vector4(9));
        Line("Wogen", new Vector2(4, 40), 22, white, clip: p => InPane(p, 9));
        rows.EndClip();
        pane = new Vector4(6.2f, 72.3f, 50.5f, 11.4f);
        rows.BeginClip(pane);
        Line("Hamburg", new Vector2(4, 70), 16, tint, clip: p => InPane(p, 0));
        rows.EndClip();

        pane = new Vector4(3.3f, 92.6f, 100, 24);
        rows.BeginLayer(pane, 0.6f);
        Line("Ebene grau", new Vector2(4, 94), 16, white, opacity: 0.6f);
        rows.EndLayer();
        Line("plus", new Vector2(9, 95), 14, tint, additive: true);
        rows.EndTransform();

        byte[] actual = RenderCanvasText(device, width, height, first, second);
        // One row of the 16 by 16 samples is 16 levels, and a flat edge falls between two rows. The reference rounds the
        // corners of thicker letters, which takes up to 11 more.
        int thicker = (int)(116 * scale);
        AssertClose(0, thicker, 16);
        AssertClose(thicker, height, 27);

        void AssertClose(int top, int bottom, float allowed)
        {
            float worst = 0;
            string found = "";
            for (int index = top * width; index < bottom * width; index++)
            for (int channel = 0; channel < 4; channel++)
            {
                float expected = Math.Min(1, reference.Pixels[index][channel]) * 255;
                float difference = MathF.Abs(expected - actual[index * 4 + channel]);
                if (difference <= worst) continue;
                worst = difference;
                found = $"({index % width}, {index / width}) channel {channel}, expected {expected}, got {actual[index * 4 + channel]}";
            }
            Assert.True(worst <= allowed, $"Difference {worst} at {found}.");
        }

        void Line(string text, Vector2 place, float size, Vector4 color, float opacity = 1, bool additive = false,
            Func<Vector2, bool>? clip = null, float thicken = 0, CanvasTextOutline outline = default,
            CanvasTextShadow shadow = default)
        {
            var style = new khaoz_text_style { size = size, thicken = thicken, flags = (uint)KHAOZ_TEXT_NO_KERNING };
            rows.Text(font, text, place, style, color, outline, shadow, additive ? (uint)KHAOZ_CANVAS_ADDITIVE : 0);
            Expect(place + shadow.Offset, shadow.Color, outline.Width, shadow.Soft);
            Expect(place, outline.Color, outline.Width, 0);
            Expect(place, color, 0, 0);

            void Expect(Vector2 at, Vector4 ink, float width, float soft)
            {
                if (ink.W != 0)
                    reference.Text(text, at, size, ink, zoom, move, opacity, additive, clip, thicken, width, soft);
            }
        }

        bool InPane(Vector2 device, float radius)
        {
            Vector2 p = (device - move) / scale - new Vector2(pane.X, pane.Y);
            var extent = new Vector2(pane.Z, pane.W);
            if (p.X < 0 || p.Y < 0 || p.X >= extent.X || p.Y >= extent.Y) return false;
            Vector2 corner = Vector2.Max(Vector2.Abs(p - extent / 2) - extent / 2 + new Vector2(radius), Vector2.Zero);
            return radius == 0 || corner.Length() <= radius;
        }
    }

    static byte[] RenderCanvasText(IGpuDevice device, int width, int height, params ReadOnlySpan<CanvasRows> calls)
    {
        var factory = device.Factory;
        using var canvas = new NativeCanvas(device);
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D((uint)width, (uint)height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var commands = factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(RenderCanvasText)))
        {
            commands.SetFramebuffer(framebuffer);
            commands.ClearColorTarget(0, new Color(0, 0, 0, 0));
            foreach (CanvasRows rows in calls)
                canvas.Record(commands, framebuffer, rows);
        }
        device.Submit(commands);
        return GpuReadback.ToRgba(device, target, width, height);
    }
}
