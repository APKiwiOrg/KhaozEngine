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

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanCanvasPiecesMatchExact() => CanvasPiecesMatchExact(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasPiecesMatchExact() => CanvasPiecesMatchExact(new CppMetalProvider().CreateHeadless().Device);

    private static void CanvasPiecesMatchExact(IGpuDevice device)
    {
        using var owned = device;
        using var font = new NativeFont(DefaultFont.Bytes);
        using var picture = CanvasPiecePicture(device, 16, 16);
        using var repeat = CanvasPiecePicture(device, 32, 8);
        using var bgra = CanvasPiecePicture(device, 16, 16, GpuPixelFormat.B8G8R8A8UNorm);
        const int pitch = 72, across = 16, down = 13, strip = 10;
        using var target = new CanvasBatchSurface(device, 3840, down * pitch + strip * 5);
        using var canvas = new NativeCanvas(device);
        var random = new Random(7341);
        using var rows = new CanvasRows();
        uint point = rows.Tables.Picture(picture, false), linear = rows.Tables.Picture(picture, true);
        uint longTile = rows.Tables.Picture(repeat, false);
        uint bgraPoint = rows.Tables.Picture(bgra, false);
        float[] scales = [0.5f, 1.1f, 1.25f, 1.333f, 1.5f, 1.75f, 2f, 3f];
        for (int scene = 0; scene < across * down; scene++)
        {
            int col = scene % across, line = scene / across;
            float scale = line == 0 ? 1 : scales[scene % scales.Length];
            float shift = line == 0 ? 0 : random.Next(1, 6) / 8f;
            rows.BeginTransform(Matrix3x2.CreateScale(scale) *
                Matrix3x2.CreateTranslation(col * pitch + 3 + shift, line * pitch + 3 + shift));
            bool layer = line > 0 && scene % 17 == 0;
            if (layer)
            {
                var motion = line % 2 == 0
                    ? new Matrix3x2(-1, 0, 0, 1, 64 / scale, 0)
                    : Matrix3x2.CreateRotation(.11f, new(24 / scale));
                rows.BeginLayer(new(0, 0, 64 / scale, 64 / scale), .84f, motion, atRest: true);
            }
            CanvasPieceScene(rows, font, col, scale, line % 2 == 0 ? point : bgraPoint, linear);
            if (layer) rows.EndLayer();
            rows.EndTransform();
        }

        foreach (var (index, scale, period) in new[]
        {
            (0, 1.333f, 24f), (1, 1.1f, 29.095f), (2, 1f, 32.01f), (3, 1f, 32f), (4, 4f / 3, 24f),
        })
        {
            rows.BeginTransform(Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(0, pitch * down + index * strip));
            rows.Frame(new(0, 0, target.Width / scale, 8 / scale), new(0, 0, 1, 1), Vector4.One, longTile,
                default, default, new(period, 0), CanvasRows.RepeatFrame | CanvasRows.Snap,
                new CanvasPicturePaint(0, 0, 0, true));
            rows.EndTransform();
        }

        byte[] exact = Draw(true), pieces = Draw(false);
        int visible = 0;
        for (int i = 0; i < exact.Length; ++i)
        {
            int delta = Math.Abs(pieces[i] - exact[i]);
            int x = i / 4 % target.Width, y = i / 4 / target.Width;
            bool wholeCopy = y < pitch && x / pitch is 0 or 1 or 2 ||
                y >= pitch * down + 3 * strip;
            if (delta > (wholeCopy ? 0 : 1))
                Assert.Fail($"Canvas pixel ({x}, {y}) channel {i % 4}: exact {exact[i]}, pieces {pieces[i]}.");
            if (i % 4 == 3 && exact[i] > 0) ++visible;
        }
        Assert.True(visible > 0, "The comparison includes visible paint.");

        byte[] Draw(bool exactRendering)
        {
            target.Record(() =>
            {
                target.Commands.ClearColorTarget(0, Color.FromBytes(0, 0, 0, 0));
                canvas.Record(target.Commands, target.Framebuffer, rows, exact: exactRendering);
            });
            return target.Read();
        }
    }

    private static IGpuTexture CanvasPiecePicture(IGpuDevice device, int width, int height,
        GpuPixelFormat format = GpuPixelFormat.R8G8B8A8UNorm)
    {
        var picture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D((uint)width, (uint)height,
            format, GpuTextureUsage.Sampled));
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; ++y)
        for (int x = 0; x < width; ++x)
        {
            int offset = 4 * (y * width + x);
            pixels[offset] = (byte)(x % 2 == 0 ? 120 : 16);
            pixels[offset + 1] = (byte)(y % 3 * 38);
            pixels[offset + 2] = (byte)((x + y) % 5 * 23);
            pixels[offset + 3] = (byte)(128 + x % 4 * 24);
        }
        device.UpdateTexture(picture, pixels, 0, 0, (uint)width, (uint)height);
        return picture;
    }

    private static void CanvasPieceScene(CanvasRows rows, NativeFont font, int kind, float scale, uint point, uint linear)
    {
        var whole = new Vector4(0, 0, 1, 1);
        var ink = new Vector4(.8f, .18f, .49f, .56f);
        var stroke = new Vector4(.14f, .72f, .83f, .81f);
        var prepared = new CanvasPicturePaint(0, 0, 0, true);
        var bounds = new Vector4(4, 4, 56, 56) / scale;
        var fullTile = new Vector4(4, 4, 16, 16) / scale;
        switch (kind)
        {
            case 0:
                rows.Picture(fullTile, whole, Vector4.One, point, prepared, flags: CanvasRows.Snap);
                break;
            case 1:
                rows.BeginClip(new Vector4(5, 4, 13, 16) / scale, flags: CanvasRows.Snap);
                rows.Picture(fullTile, whole, stroke, point, flags: CanvasRows.Snap);
                rows.EndClip();
                break;
            case 2:
                rows.Frame(new Vector4(4, 4, 57, 55) / scale, new(0, 0, .125f, .1875f), Vector4.One, point,
                    default, default, new Vector2(2, 3) / scale, CanvasRows.RepeatFrame | CanvasRows.Snap, prepared);
                break;
            case 3:
                rows.Frame(bounds, whole, ink, linear, new(.125f, .0625f, .25f, .1875f),
                    new Vector4(4, 8, 19, 13) / scale, new Vector2(7, 9) / scale, CanvasRows.RepeatFrame, prepared);
                break;
            case 4:
                uint mix = rows.Tables.PictureMix(new(.5f, .5f, .5f, .5f), .73f);
                rows.Picture(bounds, new(0, 0, .5f, .5f), Vector4.One, linear, new CanvasPicturePaint(.1f, .13f, mix, true));
                break;
            case 5:
                rows.BeginClip(new Vector4(2, 3, 58, 56) / scale, new Vector4(17, 9, 15, 13) / scale);
                rows.BeginClip(new Vector4(4, 5, 49, 48) / scale, new Vector4(3, 8, 10, 7) / scale);
                rows.Box(bounds, ink);
                rows.EndClip();
                rows.EndClip();
                break;
            case 6:
                rows.Box(bounds + new Vector4(.29f, .11f, -.2f, -.32f) / scale, ink);
                break;
            case 7:
                rows.Box(bounds, ink, new Vector4(8) / scale, 4 / scale, stroke);
                break;
            case 8:
                uint stopped = rows.Tables.Gradient(new Vector4(15, 0, 16, 0) / scale,
                    [new(.2f, stroke), new(.8f, ink)], false);
                rows.Box(bounds, Vector4.One, new Vector4(9) / scale, fill: stopped);
                break;
            case 9:
                rows.Box(bounds, ink, new Vector4(11) / scale, flags: CanvasRows.Additive);
                break;
            case 10:
                rows.Shadow(new Vector4(14, 16, 32, 28) / scale, new Vector4(6) / scale, ink,
                    new Vector2(.3f, 2.3f) / scale, .8f / scale, 3 / scale, CanvasRows.KnockoutShadow);
                break;
            case 11:
                rows.Shadow(bounds, new Vector4(7) / scale, stroke, new Vector2(2, 1) / scale, 0, 2 / scale,
                    CanvasRows.InsetShadow);
                break;
            case 12:
                rows.Arc(new Vector2(30) / scale, new(9 / scale, 24 / scale, .4f, 4.8f), ink);
                break;
            case 13:
                rows.Triangle(new(new Vector2(8, 7) / scale, Vector2.Zero, ink),
                    new(new Vector2(58, 14) / scale, Vector2.UnitX, stroke),
                    new(new Vector2(17, 53) / scale, Vector2.UnitY, ink), linear);
                break;
            case 14:
                rows.BoxMix(bounds, new Vector4(5) / scale, ink, stroke, 0, 0, .6f);
                break;
            case 15:
                rows.Text(font, "Hgq", new Vector2(6, 9) / scale, new khaoz_text_style { size = 18 / scale }, ink,
                    new CanvasTextOutline(1 / scale, stroke), new CanvasTextShadow(new Vector2(1) / scale, 1 / scale, stroke));
                break;
        }
    }
}
