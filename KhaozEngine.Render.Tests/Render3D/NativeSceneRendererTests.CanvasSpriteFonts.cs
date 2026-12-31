using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanCanvasSpriteFontFollowsPassClipAndEditWidth() =>
        CanvasSpriteFontFollowsPassClipAndEditWidth(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasSpriteFontFollowsPassClipAndEditWidth() =>
        CanvasSpriteFontFollowsPassClipAndEditWidth(new CppMetalProvider().CreateHeadless().Device);

    private static void CanvasSpriteFontFollowsPassClipAndEditWidth(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        System.IO.File.WriteAllText(folder.File("theme.json"), """
            {"format":1,"extends":"plain",
             "texts":{"text.label":{"size":24,"spacing":1.5,"thicken":1}},
             "styles":{
                "field":{"text":"text.label","pad":4},
                "field.caret":{"radius":0,"rest":{"fill":"#00ff00","border":"none"}}
             }}
            """);
        using var surface = new CanvasBatchSurface(device, 288, 124);
        using SpriteFont legacy = surface.Core.LoadDefaultFont(10);
        using var theme = new ThemeWindow(surface.Batch, folder.Library, "neutral");
        var narrow = new TextInput(new Rect(4, 4, 68, 27), legacy) { Text = "iiii", TextColor = new(1, 1, 1, 0.5f) };
        var wide = new TextInput(new Rect(4, 34, 68, 27), legacy) { Text = "AVWWWWWW" };
        narrow.Focus();
        wide.Focus();
        SpriteBatch batch = surface.Batch;
        var viewport = new DesignViewport(144, 62);
        viewport.Update(surface.Width, surface.Height);
        theme.BeginFrame(surface.Width, surface.Height, 2, 0, steady: true, new ThemePassScales(2));
        SpriteFont font = theme.Font("text.label");
        Assert.True(font.Measure(narrow.Text).X > legacy.Measure(narrow.Text).X);

        surface.Record(() =>
        {
            batch.Begin(viewport);
            narrow.Draw(batch, surface.White);
            wide.Draw(batch, surface.White);
            batch.SetScissor(new Rect(80, 4, 28, 24));
            batch.DrawStringOutlined(font, "Wide", new(80, 4), Color.White, new Color(1, 0, 0), 1, 1);
            batch.Draw(surface.White, new Rect(106, 10, 14, 4), new Color(0, 0, 1));
            batch.ClearScissor();
            batch.End();
        });

        byte[] pixels = surface.Read();
        float narrowEnd = (narrow.Bounds.X + 4 + font.Measure(narrow.Text).X) * 2;
        int narrowCaret = FirstGreen(pixels, surface.Width, 16, 8, 144, 62);
        Assert.InRange(narrowCaret, (int)MathF.Floor(narrowEnd) - 1, (int)MathF.Ceiling(narrowEnd) + 1);
        float wideRight = (wide.Bounds.Right - 4) * 2;
        int wideCaret = FirstGreen(pixels, surface.Width, 16, 68, 144, 122);
        Assert.InRange(wideCaret, (int)wideRight - 5, (int)wideRight - 2);
        AssertCanvasRgb(surface, pixels, 215, 22, 0, 0, 255);
        AssertCanvasRgb(surface, pixels, 217, 22, 0, 0, 0);
        AssertCanvasRgb(surface, pixels, 150, 94, 0, 0, 0);
        Assert.True(HasRedOutline(pixels, surface.Width));
        WidgetLabelsUseTheMeasuredNativeAdvance(device);
    }

    private static bool HasRedOutline(byte[] image, int stride)
    {
        for (int y = 8; y < 56; y++)
        for (int x = 160; x < 212; x++)
        {
            int i = (y * stride + x) * 4;
            if (image[i] > 128 && image[i + 1] < image[i] / 2) return true;
        }
        return false;
    }

    private static int FirstGreen(byte[] image, int stride, int left, int top, int right, int bottom)
    {
        for (int x = left; x < right; x++)
        for (int y = top; y < bottom; y++)
        {
            int i = (y * stride + x) * 4;
            if (image[i + 1] > 220 && image[i] < 32 && image[i + 2] < 32) return x;
        }
        return -1;
    }
}
