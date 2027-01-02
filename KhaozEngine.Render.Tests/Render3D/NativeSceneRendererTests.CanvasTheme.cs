using System;
using System.IO;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Imaging;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanCanvasPaintsPremultipliedPictureMixes() => CanvasPaintsPremultipliedPictureMixes(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasPaintsPremultipliedPictureMixes() => CanvasPaintsPremultipliedPictureMixes(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanThemeDrawsLightInsideAFadingWindow() => ThemeDrawsLightInsideAFadingWindow(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalThemeDrawsLightInsideAFadingWindow() => ThemeDrawsLightInsideAFadingWindow(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanThemeDrawsTheLayersInOrder() => ThemeDrawsTheLayersInOrder(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalThemeDrawsTheLayersInOrder() => ThemeDrawsTheLayersInOrder(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanThemeReloadKeepsItsLastGoodImage() => ThemeReloadKeepsItsLastGoodImage(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalThemeReloadKeepsItsLastGoodImage() => ThemeReloadKeepsItsLastGoodImage(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanThemeFramesRetainTheirEndsAndRepeatPeriod() => ThemeFramesRetainTheirEndsAndRepeatPeriod(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalThemeFramesRetainTheirEndsAndRepeatPeriod() => ThemeFramesRetainTheirEndsAndRepeatPeriod(new CppMetalProvider().CreateHeadless().Device);

    private static void CanvasPaintsPremultipliedPictureMixes(IGpuDevice device)
    {
        using var owned = device;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(2, 1,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        device.UpdateTexture(texture, [128, 0, 0, 128, 0, 0, 64, 64], 0, 0, 2, 1);
        using var rows = new CanvasRows();
        uint image = rows.Tables.Picture(texture, linear: false);
        Vector4 red = new(0, 0, 0.5f, 1), blue = new(0.5f, 0, 0.5f, 1);
        float[] shares = [0, 0.25f, 0.5f, 1];
        for (int i = 0; i < shares.Length; i++)
        {
            var paint = new CanvasPicturePaint(0, 0, rows.Tables.PictureMix(blue, shares[i]), Premultiplied: true);
            rows.Picture(new(i * 3, 0, 2, 2), red, Vector4.One, image, paint);
            rows.Frame(new(i * 3, 3, 2, 2), red, Vector4.One, image, default, default, default, 0, paint);
        }
        rows.Picture(new(12, 6, 2, 2), red, Vector4.One, image, new CanvasPicturePaint(0.25f, 0, Premultiplied: true));
        rows.Picture(new(0, 6, 2, 2), red, Vector4.One, image, new CanvasPicturePaint(1, 0, Premultiplied: true));
        rows.Picture(new(3, 6, 2, 2), red, new(0.5f, 1, 1, 1), image, new CanvasPicturePaint(0, 0.5f, Premultiplied: true));
        rows.Picture(new(6, 6, 2, 2), red, Vector4.One, image, new CanvasPicturePaint(0, -0.5f, Premultiplied: true));
        rows.Picture(new(9, 6, 2, 2), red, new Vector4(1, 1, 1, 0.5f), image, new CanvasPicturePaint(0, 0, Premultiplied: true));
        rows.Picture(new(0, 9, 2, 2), red, Vector4.One, image, new CanvasPicturePaint(0, 1, Premultiplied: true));
        rows.Picture(new(3, 9, 2, 2), blue, Vector4.One, image, new CanvasPicturePaint(1, 0, Premultiplied: true));
        rows.Picture(new(6, 9, 2, 2), red, Vector4.One, image, new CanvasPicturePaint(1, 0));
        rows.Picture(new(9, 9, 2, 2), red, Vector4.One, image, new CanvasPicturePaint(0, 1, Premultiplied: true),
            flags: CanvasRows.Additive);

        byte[] pixels = ReadThemeRows(device, rows);
        for (int i = 0; i < shares.Length; i++)
        {
            float redShare = 128 * (1 - shares[i]), blueShare = 64 * shares[i];
            var expected = new Vector4(redShare, 0, blueShare, redShare + blueShare);
            ThemePixel(pixels, i * 3, 0, expected);
            ThemePixel(pixels, i * 3, 3, expected);
        }
        ThemePixel(pixels, 12, 6, new(102.8032f, 6.8032f, 6.8032f, 128));
        ThemePixel(pixels, 0, 6, new(27.2128f, 27.2128f, 27.2128f, 128));
        ThemePixel(pixels, 3, 6, new(96, 0, 0, 128));
        ThemePixel(pixels, 6, 6, new(64, 0, 0, 128));
        ThemePixel(pixels, 9, 6, new(64, 0, 0, 64));
        ThemePixel(pixels, 0, 9, new(128, 0, 0, 128));
        ThemePixel(pixels, 3, 9, new(4.6208f, 4.6208f, 4.6208f, 64));
        ThemePixel(pixels, 6, 9, new(13.66f, 13.66f, 13.66f, 128));
        ThemePixel(pixels, 9, 9, new(128, 0, 0, 0));
    }

    private static void ThemeDrawsLightInsideAFadingWindow(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        folder.Picture("red", [255, 0, 0, 255]);
        folder.Write("""
            "pictures": {"red":{"file":"red.png","density":1}},
            "styles":{"box":{},"glow":{"rest":{"light":"red"}}}
            """);
        using var theme = new ThemeAssets(device, folder.Prepare());

        using var rows = new CanvasRows();
        var draw = new ThemeDrawing(rows);
        draw.BeginFrame(theme, 0, steady: false);
        StyleNumber glow = theme.Styles.Style("glow");
        rows.BeginLayer(new(0, 0, 16, 16), 0.5f);
        draw.BeginWindow(new(2, 2, 9, 9));
        rows.Box(new(0, 0, 16, 16), new(0, 0, 0, 1));
        draw.BeginScroll(new(4, 4, 8, 5));
        draw.BeginScroll(new(5, 3, 7, 6));
        draw.EndBox(draw.BeginBox(new(3, 3, 10, 10), glow, ThemeBlend.At(StyleState.Rest), focus: false, window: false, opacity: 1));
        draw.EndScroll();
        draw.EndScroll();
        rows.Box(new(5, 5, 2, 2), new(0, 0, 1, 1));
        draw.EndBox(draw.BeginBox(new(11, 12, 3, 2), glow, ThemeBlend.At(StyleState.Rest), focus: false, window: true, opacity: 1));
        draw.EndWindow();
        rows.EndLayer();

        byte[] pixels = ReadThemeRows(device, rows);
        ThemePixel(pixels, 5, 5, new(128, 0, 128, 128));
        ThemePixel(pixels, 4, 5, new(0, 0, 0, 128));
        ThemePixel(pixels, 5, 3, new(0, 0, 0, 128));
        ThemePixel(pixels, 11, 5, new(0, 0, 0, 128));
        ThemePixel(pixels, 12, 12, new(128, 0, 0, 128));
    }

    private static void ThemeDrawsTheLayersInOrder(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        folder.Picture("red", [255, 0, 0, 128]);
        folder.Picture("green", [0, 255, 0, 128]);
        folder.Write("""
            "pictures":{"red":{"file":"red.png","density":1},"green":{"file":"green.png","density":1}},
            "styles":{"box":{"rest":{
              "shadow":{"color":"#00ff0080","spread":2},"fill":"#0000ff80",
              "picture":["red","green","red","green"],"inner":{"color":"#ff000080","spread":2},
              "border":{"color":"#0000ff80","width":1,"sides":["left"]},"cover":"green"
            },"focus":{"border":{"width":1,"color":"#ff000080","sides":["left"]}}}}
            """);
        using var theme = new ThemeAssets(device, folder.Prepare());
        using var rows = new CanvasRows();
        var draw = new ThemeDrawing(rows);
        draw.BeginFrame(theme, 0, steady: false);
        ThemeBox box = draw.BeginBox(new(5, 5, 8, 8), theme.Styles.Style("box"), ThemeBlend.At(StyleState.Rest),
            focus: true, window: false, opacity: 1);
        rows.Box(new(5, 5, 8, 8), new(0, 0, 1, 128f / 255));
        draw.EndBox(box);

        byte[] pixels = ReadThemeRows(device, rows);
        Vector4 red = new(1, 0, 0, 1), green = new(0, 1, 0, 1), blue = new(0, 0, 1, 1);
        float alpha = 128f / 255;
        Vector4 composite = default;
        foreach (Vector4 color in (Vector4[])[blue, red, green, red, green, blue, red, blue, green, red])
            composite = color * alpha + composite * (1 - alpha);
        ThemePixel(pixels, 5, 7, composite * 255, tolerance: 3);
        ThemePixel(pixels, 4, 7, green * 128);
    }

    private static void ThemeReloadKeepsItsLastGoodImage(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        const string red = """
            "pictures": {"swatch":{"file":"swatch.png","density":1}},
            "styles":{"box":{"rest":{"picture":"swatch"}}}
            """;
        const string green = """
            "pictures": {"swatch":{"file":"swatch.png","density":1}},
            "styles":{"box":{"rest":{"fill":"#ff0000","picture":"swatch"}}}
            """;
        folder.Picture("swatch", [255, 0, 0, 255]);
        folder.Write(red);
        using var theme = new ThemeAssets(device, folder.Prepare());
        StyleNumber style = theme.Styles.Style("box");
        using var rows = new CanvasRows();
        var draw = new ThemeDrawing(rows);
        ThemePixel(Frame(), 1, 1, new(255, 0, 0, 255));

        File.WriteAllText(folder.File("theme.json"), "{");
        TaskWait(theme.CheckForChanges(folder.Library));
        Assert.Equal(ThemeRefusal.JsonForm, Assert.Throws<ThemeRefusedException>(() => theme.ApplyReady()).Reason);
        ThemePixel(Frame(), 1, 1, new(255, 0, 0, 255));

        folder.Write(green);
        folder.Picture("swatch", [0, 255, 0, 128]);
        TaskWait(theme.CheckForChanges(folder.Library));
        ThemePixel(Frame(), 1, 1, new(255, 0, 0, 255));
        Assert.True(theme.ApplyReady());
        ThemePixel(Frame(), 1, 1, new(127, 128, 0, 255));

        byte[] Frame()
        {
            rows.Clear();
            draw.BeginFrame(theme, 0, steady: false);
            draw.EndBox(draw.BeginBox(new(0, 0, 8, 8), style, ThemeBlend.At(StyleState.Rest), focus: false, window: false, opacity: 1));
            return ReadThemeRows(device, rows);
        }
    }

    private static void TaskWait(System.Threading.Tasks.Task? task)
    {
        Assert.NotNull(task);
        System.Threading.Tasks.Task.WaitAny(task);
    }

    private static void ThemeFramesRetainTheirEndsAndRepeatPeriod(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        File.WriteAllBytes(folder.File("rail.png"), PngWriter.Encode(
            [255, 0, 0, 255, 255, 0, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255,
             0, 255, 255, 255, 0, 255, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255], 8, 1));
        folder.Write("""
            "pictures":{"rail":{"file":"rail.png","parts":3,"cut":[1,0,1,0],"middle":"repeat"}},
            "styles":{"box":{"rest":{"picture":"rail"}}}
            """);
        float[] scales = [0.8f, 1, 1.25f, 1.33f, 1.5f, 2];
        int[] widths = [340, 900, 1700];
        const int imageWidth = 3404;
        foreach (float scale in scales)
        {
            using var theme = new ThemeAssets(device, folder.Prepare(scale));
            using var rows = new CanvasRows();
            var draw = new ThemeDrawing(rows);
            draw.BeginFrame(theme, 0, steady: false);
            StyleNumber style = theme.Styles.Style("box");
            for (int row = 0; row < widths.Length; row++)
                draw.EndBox(draw.BeginBox(new(0, 2 + row * 4, widths[row], 2), style, ThemeBlend.At(StyleState.Rest),
                    focus: false, window: false, opacity: 1));

            byte[] pixels = ReadThemeRows(device, rows, imageWidth, 32);
            int cap = (int)MathF.Floor(scale + 0.5f), period = (int)MathF.Floor(2 * scale + 0.5f);
            for (int row = 0; row < widths.Length; row++)
            {
                int y = (int)MathF.Floor((2 + row * 4) * scale + 0.5f), width = (int)MathF.Floor(widths[row] * scale + 0.5f);
                ThemePixel(pixels, cap - 1, y, new(255, 0, 0, 255), stride: imageWidth);
                ThemePixel(pixels, width - cap, y, new(0, 0, 255, 255), stride: imageWidth);
                ThemePixel(pixels, width, y, Vector4.Zero, stride: imageWidth);
                for (int x = 0; x < 2 * period; x++)
                {
                    float blueShare = Math.Clamp(x % period + 1 - period / 2f, 0, 1);
                    ThemePixel(pixels, cap + x, y, new(0, 255, blueShare * 255, 255), stride: imageWidth);
                }
            }
        }

        folder.Write("""
            "pictures":{"rail":{"file":"rail.png","density":1,"parts":3,"cut":[2,0,2,0]}},
            "styles":{"box":{"rest":{"picture":"rail"}}}
            """);
        using var stretched = new ThemeAssets(device, folder.Prepare());
        using var stretchedRows = new CanvasRows();
        var drawing = new ThemeDrawing(stretchedRows);
        drawing.BeginFrame(stretched, 0, steady: false);
        drawing.EndBox(drawing.BeginBox(new(0, 0, 16, 1), stretched.Styles.Style("box"), ThemeBlend.At(StyleState.Rest),
            focus: false, window: false, opacity: 1));
        byte[] read = ReadThemeRows(device, stretchedRows);
        ThemePixel(read, 1, 0, new(255, 0, 0, 255));
        ThemePixel(read, 2, 0, new(0, 255, 0, 255));
        ThemePixel(read, 7, 0, new(0, 255, 85, 255));
        ThemePixel(read, 13, 0, new(0, 255, 255, 255));
        ThemePixel(read, 14, 0, new(0, 0, 255, 255));

        File.WriteAllBytes(folder.File("post.png"), PngWriter.Encode(
            [255, 0, 0, 255, 255, 0, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255,
             0, 255, 255, 255, 0, 255, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255], 1, 8));
        folder.Write("""
            "pictures":{"post":{"file":"post.png","density":1,"parts":3,"cut":[0,2,0,2]}},
            "styles":{"box":{"rest":{"picture":"post"}}}
            """);
        using var post = new ThemeAssets(device, folder.Prepare());
        stretchedRows.Clear();
        drawing.BeginFrame(post, 0, steady: false);
        drawing.EndBox(drawing.BeginBox(new(0, 0, 1, 16), post.Styles.Style("box"), ThemeBlend.At(StyleState.Rest),
            focus: false, window: false, opacity: 1));
        byte[] upright = ReadThemeRows(device, stretchedRows);
        ThemePixel(upright, 0, 1, new(255, 0, 0, 255));
        ThemePixel(upright, 0, 2, new(0, 255, 0, 255));
        ThemePixel(upright, 0, 13, new(0, 255, 255, 255));
        ThemePixel(upright, 0, 14, new(0, 0, 255, 255));
    }

    private static byte[] ReadThemeRows(IGpuDevice device, CanvasRows rows, int width = 16, int height = 16)
    {
        var factory = device.Factory;
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D((uint)width, (uint)height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var commands = factory.CreateCommandList();
        using var canvas = new NativeCanvas(device);
        using (GpuRecording.Open(device, commands, nameof(ReadThemeRows)))
        {
            commands.SetFramebuffer(framebuffer);
            commands.ClearColorTarget(0, new Color(0, 0, 0, 0));
            canvas.Record(commands, framebuffer, rows);
        }
        device.Submit(commands);
        return GpuReadback.ToRgba(device, target, width, height);
    }

    private static void ThemePixel(byte[] pixels, int x, int y, Vector4 expected, float tolerance = 1, int stride = 16)
    {
        int at = (y * stride + x) * 4;
        var actual = new Vector4(pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]);
        Vector4 delta = Vector4.Abs(actual - expected);
        Assert.True(Math.Max(Math.Max(delta.X, delta.Y), Math.Max(delta.Z, delta.W)) <= tolerance,
            $"Pixel ({x}, {y}) was {actual}, expected {expected}");
    }

    private sealed class ThemeCanvasFolder : IDisposable
    {
        private const string Name = "neutral";
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("khaoz-canvas-theme-");
        internal ThemeLibrary Library { get; } = new();

        internal ThemeCanvasFolder() => Library.Register(Name, _folder.FullName);

        internal string File(string name) => Path.Combine(_folder.FullName, name);

        internal void Picture(string name, byte[] rgba) =>
            System.IO.File.WriteAllBytes(File(name + ".png"), PngWriter.Encode(rgba, 1, 1));

        internal void Write(string contents, string fonts = """{"plain":{"file":"font.ttf"}}""")
        {
            System.IO.File.WriteAllBytes(File("font.ttf"), KhaozEngine.Render2D.DefaultFont.Bytes);
            System.IO.File.WriteAllText(File("theme.json"), $$$"""
                {"format":1,"fonts":{{{fonts}}},
                "texts":{"text":{"font":"plain","size":16,"line":1,"color":"#ffffff"}},
                {{{contents}}}
                }
                """);
        }

        internal PreparedTheme Prepare(float factor = 1) => PreparedTheme.Read(Library, Name, factor, notices: false, [], null);

        public void Dispose() => _folder.Delete(recursive: true);
    }
}
