using System;
using System.IO;
using System.Numerics;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Chat;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [MetalCandidateFact]
    public void MetalCanvasSlotAndTabLookKeepsTextAndGround()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        using var folder = new ThemeCanvasFolder();
        WriteScreenLookTheme(folder);
        using var surface = new CanvasBatchSurface(device, 356, 200);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        theme.BeginFrame(surface.Width, surface.Height, milliseconds: 0);

        var slot = new Rect(10, 10, 52, 80);
        var grid = new SlotGrid(slot, 2, 2)
        {
            Theme = theme, SlotWidth = slot.Width, SlotHeight = slot.Height, StyleName = "probe.cell",
            EmptyStyleName = "probe.cell", GroundStyleName = "probe.ground", AmountStyleName = "probe.amount",
            CountStyleName = "probe.count", CooldownTextStyleName = "probe.seconds", KeyStyleName = "probe.key",
            KeybindLabels = ["K"]
        };
        const string count = "12345";
        grid.SetContent(0, new SlotContent(null, Vector4.One, count: 12345) { CooldownSeconds = 9 });
        const string label = "Material";
        var text = theme.PartFont("probe.tab", ThemePass.Default);
        float tabWidth = text.Measure(label).X + text.Ascent + theme.Factor * 14;
        var tabs = new TabBar([new TabBarItem(Caption(label)) { Icon = "mark" }], text, new(10, 105, tabWidth, 42))
        {
            StyleName = "probe.tab", DrawMode = TabBarDrawMode.Flat
        };
        surface.Record(() =>
        {
            var batch = surface.Batch;
            batch.Begin();
            grid.Draw(batch, surface.White, text);
            tabs.Draw(batch, surface.White);
            CanvasRows rows = batch.OpenCanvas(out _)!;
            Assert.True(RecordedTextSize(rows, label) > 0);
            float countSize = RecordedTextSize(rows, count);
            float naturalSize = theme.Font("probe.count").CanvasSource!.Get().Format.Size;
            Assert.InRange(countSize, 1, naturalSize - 1);
            Assert.True(theme.Font("probe.count").Measure(count).X * countSize / naturalSize <= slot.Width);
            batch.End();
        });

        byte[] pixels = surface.Read();
        AssertOverlayColor(surface, pixels, "Key above the cover", slot, new Color(0, 1, 1));
        AssertOverlayColor(surface, pixels, "Countdown without a sweep", slot, new Color(1, 1, 0));
        AssertOverlayColor(surface, pixels, "Amount patch and digits", slot, new Color(1, 0, 1));
        AssertOverlayColor(surface, pixels, "Digits above the amount patch", slot, Color.White);
        Rect between = new(slot.Right, slot.Y, grid.ContentBounds.Width - 2 * slot.Width, slot.Height);
        AssertOverlayColor(surface, pixels, "Ground between the slots", between, new Color(0, 1, 0));
        Rect tab = tabs.TabRect(0);
        var rightPad = new Rect(tab.Right - 18, tab.Y, 18, tab.Height);
        AssertOverlayColor(surface, pixels, "Tab caption inside the right padding", rightPad, new Color(1, 1, 1));
    }

    [MetalCandidateFact]
    public void MetalCanvasChatAndDropdownLookKeepsWholeRowsAndFocus()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        using var folder = new ThemeCanvasFolder();
        WriteScreenLookTheme(folder);
        using var surface = new CanvasBatchSurface(device, 356, 300);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        theme.BeginFrame(surface.Width, surface.Height, milliseconds: 0);
        var font = theme.Font("text");
        var history = new ChatHistory(8);
        history.Add(new(DateTimeOffset.UnixEpoch, "one", Caption("A"), Caption("First"), "one", ChatEntryKind.Ordinary, true));
        history.Add(new(DateTimeOffset.UnixEpoch, "two", Caption("B"), Caption("Middle"), "two", ChatEntryKind.Ordinary, false));
        history.Add(new(DateTimeOffset.UnixEpoch, "three", null, Caption("Last"), "three", ChatEntryKind.System, false));
        var chat = new ChatBox(history, new(12, 12, 185, 86), font)
        {
            ShowTimestamps = false,
            Theme = new ChatBoxTheme { OrdinaryText = new(1, 0, 0, 1), OwnText = new(0, 1, 1, 1), SystemText = new(0, 1, 0, 1) }
        };
        var dropdown = new Dropdown([new DropdownOption(Caption("One"), 0)], new(35, 126, 100, 26))
            { RowStyleName = "probe.option" };
        dropdown.Open();
        var taller = new ChatBox(history, new(165, 180, 185, 93), font) { ShowTimestamps = false, Theme = chat.Theme };
        var hint = new TextInput(new(220, 12, 90, 30), font) { PlaceholderContent = Caption("A hint that is too long") };

        surface.Record(() =>
        {
            var batch = surface.Batch;
            batch.Begin();
            chat.Draw(batch, surface.White);
            CanvasRows rows = batch.OpenCanvas(out _)!;
            float space = chat.Composer.Bounds.Y - RecordedText(rows, "Last").Top;
            taller.Draw(batch, surface.White);
            hint.Draw(batch, surface.White);
            Assert.Equal(space, taller.Composer.Bounds.Y - RecordedText(rows, "Last").Top);
            string shown = RecordedText(rows, "A hint").Text;
            Assert.EndsWith("...", shown, StringComparison.Ordinal);
            Assert.InRange(font.Measure(shown).X, 1, hint.Bounds.Width);
            dropdown.DrawOverlay(batch, surface.White, font, new Pointer());
            batch.End();
        });

        Assert.Equal(chat.Bounds.Width, chat.Composer.Bounds.Width);
        byte[] pixels = surface.Read();
        Assert.Equal(0, OverlayPixels(surface, pixels, chat.Bounds, 0, 255, 255));
        AssertOverlayColor(surface, pixels, "Whole middle row", chat.Bounds, new Color(1, 0, 0));
        AssertOverlayColor(surface, pixels, "Whole last row", chat.Bounds, new Color(0, 1, 0));
        var row = dropdown.OptionBounds(0);
        int midX = (int)(row.X + row.Width / 2), midY = (int)(row.Y + row.Height / 2);
        AssertCanvasRgb(surface, pixels, (int)row.X - 1, midY, 255, 128, 0);
        AssertCanvasRgb(surface, pixels, midX, (int)row.Y - 1, 255, 128, 0);
        AssertCanvasRgb(surface, pixels, (int)row.Right, midY, 255, 128, 0);
        AssertCanvasRgb(surface, pixels, midX, (int)row.Bottom, 255, 128, 0);
    }

    private static float RecordedTextSize(CanvasRows rows, string value)
    {
        foreach (var text in rows.Tables.Texts)
            if (rows.Tables.Units.Slice((int)text.start, (int)text.unit_count).SequenceEqual(value.AsSpan()))
                return text.style.size;
        return 0;
    }

    private static (string Text, float Top) RecordedText(CanvasRows rows, string start)
    {
        (string, float) found = default;
        foreach (ref readonly khaoz_canvas_row row in rows.Written)
        {
            if (row.kind != (uint)khaoz_canvas_kind.KHAOZ_CANVAS_TEXT) continue;
            var text = rows.Tables.Texts[(int)row.data - 1];
            string value = rows.Tables.Units.Slice((int)text.start, (int)text.unit_count).ToString();
            if (value.StartsWith(start, StringComparison.Ordinal)) found = (value, row.bounds[1]);
        }
        return found;
    }

    private static void WriteScreenLookTheme(ThemeCanvasFolder folder)
    {
        folder.Picture("cover", [90, 0, 0, 255]);
        File.WriteAllText(folder.File("theme.json"), """
            {"format":1,"extends":"plain","icons":{"font":"plain","names":{"mark":"0057"}},
             "pictures":{"cover":{"file":"cover.png","density":1}},
             "texts":{"text":{"font":"plain","size":16,"line":1.25,"color":"#ffffff"},
                      "probe.count":{"size":29},"probe.key":{"size":18,"color":"#00ffff"},
                      "probe.seconds":{"size":20,"color":"#ffff00"},"text.quiet":{"size":16,"line":1.25},
                      "text.label":{"size":16,"line":1.25}},
             "styles":{
               "probe.cell":{"rest":{"cover":"cover"}},
               "probe.ground":{"gap":11,"rest":{"fill":"#00ff00"}},
               "probe.amount":{"pad":[2,0,2,0],"rest":{"fill":"#ff00ff"}},
               "probe.tab":{"text":"text","pad":[18,0,18,0],"gap":4,"ink":"#ffffff"},
               "chat":{"pad":[12,4,12,4],"gap":3,"text":"text","rest":{"fill":"#442244"}},
               "chat.input":{"min":[0,24],"pad":0,"text":"text"},
               "probe.option":{"focus":{"border":{"width":2,"outside":2,"color":"#ff8000"}}}}}
            """);
    }
}
