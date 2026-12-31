using System;
using System.Collections.Generic;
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
                "field.caret":{"radius":0,"rest":{"fill":"#00ff00","border":"none"}},
                "test.caret":{"parent":"field.caret","rest":{"fill":"#ff0000"}}
             }}
            """);
        using var surface = new CanvasBatchSurface(device, 288, 124);
        using SpriteFont legacy = surface.Core.LoadDefaultFont(10);
        using var theme = new WindowTheme(surface.Batch, folder.Library, "neutral");
        var narrow = new TextInput(new Rect(4, 4, 68, 27), legacy)
        {
            Text = "iiii",
            TextColor = new(1, 1, 1, 0.5f),
            CaretStyleName = "test.caret",
            CursorColor = new(0, 1, 0, 1)
        };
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
        WidgetPartsPreserveStateAndCallerInk(device);
    }

    private static void WidgetPartsPreserveStateAndCallerInk(IGpuDevice device)
    {
        using var folder = new ThemeCanvasFolder();
        System.IO.File.WriteAllBytes(folder.File("fill.png"),
            KhaozEngine.Imaging.PngWriter.Encode([0, 0, 0, 0, 255, 255, 255, 255], 2, 1));
        folder.Write("""
            "extends":"plain",
            "pictures":{"fill":{"file":"fill.png","density":1}},
            "styles":{
              "toggle":{"radius":0,"pad":2,"rest":{"fill":"#003000","border":"none"}},
              "toggle.knob":{"radius":0,"rest":{"fill":"#ff0000","border":"none"}},
              "slider":{"radius":0,"rest":{"fill":"#000000","border":"none"}},
              "slider.fill":{"radius":0,"rest":{"fill":"#ffff00","border":"none"}},
              "bar":{"radius":0,"pad":0,"rest":{"fill":"#000000","border":"none"}},
              "bar.fill":{"radius":0,"rest":{"picture":"fill","fill":"none","border":"none"}},
              "bar.front":{"min":[2,0],"radius":0,"rest":{"fill":"#ffffff","border":"none"}},
              "field":{"radius":0,"pad":0,"rest":{"fill":"#000000","border":"none"}},
              "field.selection":{"radius":0,"rest":{"fill":"#0000ff","border":"none"}}
            }
            """);
        using var surface = new CanvasBatchSurface(device, 180, 105);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        theme.BeginFrame(surface.Width, surface.Height, milliseconds: 0);
        SpriteFont font = theme.Font("text");
        var toggle = new Toggle(new(4, 5, 50, 20), isOn: true);
        var slider = new Slider(new(4, 30, 84, 16), .5f);
        var progress = new ProgressBar(new(4, 51, 120, 14), .8f) { FillColor = new(0, 1, 0, .5f) };
        var field = new NumberField(new(4, 71, 120, 30), 123.45f);
        var input = new InputManager();
        Vector2 click = new(15, 81);
        var keys = new HashSet<Key>();
        var left = new HashSet<MouseButton> { MouseButton.Left };
        var idle = new HashSet<MouseButton>();
        input.Update(new(keys, keys, keys, idle, idle, click, Vector2.Zero, 0, 180, 105));
        input.Update(new(keys, keys, keys, left, left, click, Vector2.Zero, 0, 180, 105));
        field.Update(input, 0);
        input.Update(new(keys, keys, keys, idle, idle, click, Vector2.Zero, 0, 180, 105, mouseReleased: left));
        field.Update(input, 0);
        Assert.True(field.IsEditing);

        SpriteBatch batch = surface.Batch;
        surface.Record(() =>
        {
            batch.Begin();
            toggle.Draw(batch, surface.White);
            slider.Draw(batch, surface.White);
            progress.Draw(batch, surface.White);
            field.Draw(batch, surface.White, font);
            batch.End();
        });
        byte[] pixels = surface.Read();
        AssertCanvasRgb(surface, pixels, 44, 14, 255, 0, 0);
        AssertCanvasRgb(surface, pixels, 12, 37, 255, 255, 0);
        AssertCanvasRgb(surface, pixels, 18, 58, 0, 0, 0);
        AssertCanvasRgb(surface, pixels, 96, 58, 0, 128, 0);
        AssertCanvasRgb(surface, pixels, 99, 53, 255, 255, 255);

        bool selection = false;
        for (int y = 74; y < 98; y++)
        for (int x = 5; x < 40; x++)
        {
            int at = (y * surface.Width + x) * 4;
            selection |= pixels[at + 2] > 240 && pixels[at] == 0 && pixels[at + 1] == 0;
        }
        Assert.True(selection);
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
