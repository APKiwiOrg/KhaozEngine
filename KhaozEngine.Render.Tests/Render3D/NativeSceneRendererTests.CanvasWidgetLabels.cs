using System;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gpu;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    private static void WidgetLabelsUseTheMeasuredNativeAdvance(IGpuDevice device)
    {
        using var folder = new ThemeCanvasFolder();
        System.IO.File.WriteAllText(folder.File("theme.json"), """
            {"format":1,"extends":"plain",
             "texts":{"text.label":{"size":27,"spacing":1.5,"thicken":1}},
             "styles":{"sample":{"text":"text.label","ink":"#ff00ff","rest":{"fill":"none","border":"none"}}}}
            """);
        const string style = "sample";
        const string word = "AVWide";
        const string number = "17.25";
        var ink = new Color(1, 0, 1);
        LocalizedText label = LocalizedText.Raw(word);
        using var surface = new CanvasBatchSurface(device, 360, 440);
        using SpriteFont legacy = surface.Core.LoadDefaultFont(10);
        using var theme = new WindowTheme(surface.Batch, folder.Library, "neutral");
        theme.BeginFrame(surface.Width, surface.Height, 1, 0, steady: true);
        SpriteFont caption = theme.PartFont(style, ThemePass.Default);
        SpriteFont numeric = theme.PartFont(style, ThemePass.Default, equalFigures: true);
        Assert.True(caption.Measure(word).X > legacy.Measure(word).X);

        var button = new Button(Row(0), label, legacy) { StyleName = style };
        var progress = new ProgressBar(Row(1), 0) { StyleName = style, OverlayText = label };
        var tabs = new TabBar([label], legacy, Row(2)) { StyleName = style, StripStyleName = style };
        var flat = new TabBar([label], legacy, Row(3))
            { StyleName = style, StripStyleName = style, DrawMode = TabBarDrawMode.Flat, TabWidth = Row(3).Width, TabHeight = Row(3).Height };
        var input = new TextInput(Row(4), legacy) { StyleName = style, Text = word };
        var area = new TextArea(Row(5), legacy, legacy) { StyleName = style };
        area.SetText(word);
        var field = new NumberField(Row(6), 17.25f) { StyleName = style };
        var dropdown = new Dropdown([new DropdownOption(label, 1)], Row(7)) { StyleName = style, RowStyleName = style, MenuStyleName = style };
        dropdown.Open();
        var immediate = new GuiSurface(surface.White) { LabelStyleName = style };
        var pointer = new Pointer();
        SpriteBatch batch = surface.Batch;
        surface.Record(() =>
        {
            batch.Begin();
            button.Draw(batch, surface.White);
            progress.Draw(batch, surface.White);
            tabs.Draw(batch, surface.White);
            flat.Draw(batch, surface.White);
            input.Draw(batch, surface.White);
            area.Draw(batch, surface.White);
            field.Draw(batch, surface.White, legacy);
            dropdown.Draw(batch, surface.White, legacy);
            dropdown.DrawOverlay(batch, surface.White, legacy, pointer);
            immediate.Begin(batch, pointer);
            immediate.Label(legacy, Row(8) with { Y = 407 }, label, ink, GuiAlign.Left);

            Reference(0, caption, word, Centre(0));
            Reference(1, caption, word, Centre(1));
            Reference(2, caption, word, Centre(2));
            Reference(3, caption, word, Centre(3));
            float inputTop = Row(4).Y + (Row(4).Height - caption.LineHeight) / 2;
            float inputBaseline = MathF.Round(inputTop + ((ThemeFontSource)caption.CanvasSource!).Baseline, MidpointRounding.AwayFromZero);
            Reference(4, caption, word, Row(4).X + 8, inputBaseline - caption.Ascent);
            Reference(5, caption, word, Row(5).X + 8);
            Reference(6, numeric, number, Row(6).X + 6);
            Reference(7, caption, word, Row(7).X + 6);
            Reference(8, caption, word, Row(7).X + 6, Row(7).Bottom);
            Reference(9, caption, word, Row(8).X + 6, 407);
            batch.End();
        });

        byte[] pixels = surface.Read();
        Check(0, "Button");
        Check(1, "ProgressBar");
        Check(2, "TabBar/TabStrip");
        Check(3, "Flat TabBar");
        Check(4, "TextInput");
        Check(5, "TextArea");
        Check(6, "NumberField");
        Check(7, "Dropdown");
        Check(8, "Dropdown option", Row(7).Bottom);
        Check(9, "GuiSurface label", 407);

        static Rect Row(int i) => new(12, 4 + i * 44, 146, 40);
        float Centre(int row) => Row(row).X + (Row(row).Width - caption.Measure(word).X) / 2;

        void Reference(int row, SpriteFont font, string text, float x, float? y = null) =>
            batch.DrawString(font, text, new Vector2(x + 180, y ?? Row(row).Y), ink);

        void Check(int row, string control, float? y = null)
        {
            int start = (int)(y ?? Row(row).Y);
            (int left, int right) actual = InkRange(pixels, surface.Width, 0, 180, start, start + 32);
            (int left, int right) expected = InkRange(pixels, surface.Width, 180, 360, start, start + 32);
            Assert.True(actual.left <= actual.right && expected.left <= expected.right &&
                Math.Abs(actual.left + 180 - expected.left) <= 1 && Math.Abs(actual.right + 180 - expected.right) <= 1,
                $"{control} ink {actual} differs from native measured ink {expected}.");
            if (row == 4)
            {
                int first = InkTop(pixels, surface.Width, 0, 180, start, start + 32);
                int reference = InkTop(pixels, surface.Width, 180, 360, start, start + 32);
                Assert.Equal(reference, first);
            }
        }
    }

    private static int InkTop(byte[] pixels, int stride, int left, int right, int top, int bottom)
    {
        for (int y = top; y < bottom; y++)
        for (int x = left; x < right; x++)
        {
            int at = (y * stride + x) * 4;
            if (pixels[at] >= 128 && pixels[at + 1] <= 48 && pixels[at + 2] >= 128) return y;
        }
        return -1;
    }

    private static (int Left, int Right) InkRange(byte[] pixels, int stride, int from, int to, int top, int bottom)
    {
        int left = to, right = from - 1;
        for (int y = top; y < bottom; y++)
        for (int x = from; x < to; x++)
        {
            int at = (y * stride + x) * 4;
            if (pixels[at] < 128 || pixels[at + 1] > 48 || pixels[at + 2] < 128) continue;
            left = Math.Min(left, x);
            right = Math.Max(right, x);
        }
        return (left, right);
    }
}
