using System;
using System.Numerics;
using System.Collections.Generic;
using KhaozEngine.Diagnostics;
using KhaozEngine.Windowing;
using System.Text.Json.Nodes;
using KhaozEngine.App;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Gui;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gui;

[Trait("Category", "Native")]
public sealed class ThemeLayoutRepairTests
{
    [Fact]
    public void An_attached_theme_affects_layout_only_after_frame_preparation()
    {
        using var file = new ThemeFixture();
        file.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{"list.row":{"min":[32,50],"gap":7}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, file.Library, ThemeFixture.Main);
        var scroll = new ScrollablePanel(new(0, 0, 100, 200)) { Theme = theme, ItemCount = 12 };
        Assert.Equal(40, scroll.ItemBounds(0).Height);
        Assert.Null(WidgetPaint.FindTheme(null, surface.Batch));
        theme.BeginFrame(1920, 1080, milliseconds: 0);
        Assert.Equal(50, scroll.ItemBounds(0).Height);
        Assert.Equal(50, scroll.ItemBounds(1).Y - scroll.ItemBounds(0).Y);
        Assert.True(scroll.ItemBounds(0).Right < scroll.ContentBounds.Right);
    }

    [Fact]
    public void A_recording_must_end_before_disposing_the_theme()
    {
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, new ThemeLibrary(), ThemeLibrary.Plain);
        theme.BeginFrame(100, 80, milliseconds: 0);
        using (GpuRecording.Open(surface.Batch.Device, surface.CommandList, nameof(A_recording_must_end_before_disposing_the_theme)))
            Assert.Throws<InvalidOperationException>(theme.Dispose);
        Assert.Same(theme, WidgetPaint.FindTheme(null, surface.Batch));
    }

    [Fact]
    public void A_grid_uses_container_spacing_and_explicit_sizes_win()
    {
        using var file = new ThemeFixture();
        file.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{"slot":{"min":[25,30],"gap":18},"slots":{"gap":3}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, file.Library, ThemeFixture.Main);
        var grid = new SlotGrid(new(0, 0, 200, 100), 2, 2) { Theme = theme };
        theme.BeginFrame(1920, 1080, milliseconds: 0);
        Assert.Equal(new Vector2(53, 30), grid.ContentSize);

        grid.Spacing = 4;
        grid.SlotWidth = 48;
        Assert.Equal(new Vector2(100, 30), grid.ContentSize);
    }

    [Fact]
    public void A_menu_contains_row_padding_and_gaps_inside_all_four_outer_insets()
    {
        using var file = new ThemeFixture();
        file.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{"menu":{"pad":[4,7,11,13],"gap":6},"menu.row":{"text":"text.label","pad":[5,3,9,4],"min":[0,33]}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, file.Library, ThemeFixture.Main);
        theme.BeginFrame(1920, 1080, milliseconds: 0);
        var font = theme.Font("text.label");
        var menu = new ContextMenu(font, font) { Viewport = new(400, 300) };
        var content = LocalizedText.Raw("Entry");
        menu.Open(default, [ContextMenuEntry.Of(content), ContextMenuEntry.Of(content)], new Vector2(30, 30));
        Rect first = menu.EntryBounds(0), second = menu.EntryBounds(1);
        Assert.Equal(4, first.X - menu.Bounds.X);
        Assert.Equal(11, menu.Bounds.Right - first.Right);
        Assert.Equal(13, menu.Bounds.Bottom - second.Bottom);
        Assert.Equal(6, second.Y - first.Bottom);
        Assert.Equal(33, first.Height);
        Assert.Equal(Math.Max(font.Measure("Entry").X, 0) + 29, menu.Bounds.Width, 3);
    }

    [Fact]
    public void Pointer_state_survives_one_prepare_and_expires_after_the_next()
    {
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, new ThemeLibrary(), ThemeLibrary.Plain);
        theme.BeginFrame(200, 120, milliseconds: 0);
        var sample = WidgetFrameState.From(theme);
        Assert.True(sample.Current(theme));
        theme.BeginFrame(200, 120, milliseconds: 1);
        Assert.True(sample.Current(theme));
        theme.BeginFrame(200, 120, milliseconds: 2);
        Assert.False(sample.Current(theme));
    }

    [Fact]
    public void Deferred_device_clip_cancels_the_pass_transform()
    {
        var transform = Matrix3x2.CreateRotation(.6f) * Matrix3x2.CreateTranslation(8, 5);
        Assert.True(ThemeWindowLights.TryMapDeviceScissor(transform, out var inverse));
        var point = new Vector2(32, 54);
        var roundTrip = Vector2.Transform(Vector2.Transform(point, inverse), transform);
        Assert.InRange(Vector2.Distance(point, roundTrip), 0, .001f);
        Assert.False(ThemeWindowLights.TryMapDeviceScissor(Matrix3x2.Identity, out _));
    }

    [Fact]
    public void Unpaired_theme_scopes_warn_once_across_frames()
    {
        using var surface = new TreeViewDrawRig();
        using var warnings = new Warnings();
        using var log = new LogManager(new LoggerOptions { Sinks = { warnings }, Synchronous = true });
        using var theme = new WindowTheme(surface.Batch, new ThemeLibrary(), ThemeLibrary.Plain, log.GetLogger("Theme"));
        for (int i = 0; i < 3; i++)
        {
            theme.BeginFrame(200, 120, milliseconds: i);
            theme.ReportScope();
        }
        Assert.Single(warnings.Entries);
    }

    [Fact]
    public void Frame_and_sheet_use_the_theme_insets_before_drawing()
    {
        using var file = new ThemeFixture();
        file.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{
                "window":{"pad":[3,9,8,12]},"sheet":{"pad":[4,6,10,16]},
                "window.title":{"min":[0,42]},"window.close":{"min":[31,31]}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, file.Library, ThemeFixture.Main);
        theme.BeginFrame(1920, 1080, milliseconds: 0);
        Rect window = new(12, 20, 240, 140);
        PanelFrameMetrics? frame = theme.Frame();
        Assert.Equal(new Rect(15, 29, 229, 119), PanelFrame.Inner(window, frame));

        Rect close = PanelFrame.CloseRect(window, 0, frame);
        Assert.Equal(31, close.Width);
        foreach (var pixel in new[] { new Vector2(close.X, close.Y), new Vector2(close.Right - 1, close.Bottom - 1) })
        {
            var pointer = new Pointer();
            pointer.Update(Tap(pixel));
            Assert.True(pointer.IsTapIn(close));
        }

        var sheet = new DraggableBottomSheet([BottomSheetDetent.Fixed("open", 100)], "open") { Theme = theme };
        var input = new InputManager();
        input.Update(InputState.Empty);
        sheet.Update(input, new(0, 0, 200, 170), default, 180, 0);
        Assert.Equal(new Rect(4, 76, 186, 32), sheet.HandleBounds);
        Assert.Equal(new Rect(4, 108, 186, 46), sheet.ContentBounds);
    }

    [Fact]
    public void Tooltip_dismissal_uses_the_authored_right_padding()
    {
        using var file = new ThemeFixture();
        file.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{"tooltip":{"pad":[4,5,34,7]}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, file.Library, ThemeFixture.Main);
        theme.BeginFrame(1920, 1080, milliseconds: 0);
        var font = theme.Font("text");
        var tip = new Tooltip(font, font)
        {
            AnchorMode = TooltipAnchorMode.Offset, Viewport = new(320, 220), Dismiss = TooltipDismiss.TapOutside,
        };
        tip.Show(default, [TooltipLine.Of(LocalizedText.Raw("A"), Vector4.One)], new(30, 90));
        var pointer = new Pointer();
        tip.Update(pointer);
        pointer.Update(Tap(new(50, 62)));
        tip.Update(pointer);
        Assert.True(tip.IsVisible);
    }

    [Fact]
    public void Replacing_dialog_rows_invalidates_wrapped_height_at_the_same_width()
    {
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, new ThemeLibrary(), ThemeLibrary.Plain);
        theme.BeginFrame(1920, 1080, milliseconds: 0);
        var popup = new PopupPanel { Viewport = new(240, 600), WidthFraction = .7f, MinHeight = 1,
            BodyFont = theme.Font("text"), WrapLongLabels = true };
        popup.SetRows([PopupRow.Stat(LocalizedText.Raw("One"), default, Vector4.One)]);
        float shortHeight = popup.PanelRect().Height;
        popup.SetRows([PopupRow.Stat(LocalizedText.Raw("Wide words wrap across several lines when the dialog has the same width as before."), default, Vector4.One)]);
        Assert.True(popup.PanelRect().Height > shortHeight);
    }

    [Fact]
    public void Toggle_tint_uses_the_palette_that_created_it()
    {
        Toggle toggle;
        using (GuiTheme.Use(GuiTheme.Crisp))
            toggle = new Toggle(new(0, 0, 30, 15), true);
        using (GuiTheme.Use(GuiTheme.Legacy))
            Assert.Null(toggle.TrackTint);
    }

    private static InputState Tap(Vector2 position)
    {
        var keys = new HashSet<Key>();
        var left = new HashSet<MouseButton> { MouseButton.Left };
        return new(keys, keys, keys, new HashSet<MouseButton>(), left, position, Vector2.Zero, 0, 320, 220, mouseReleased: left);
    }

    private sealed class Warnings : ILogSink
    {
        internal List<LogEntry> Entries { get; } = [];
        public void Emit(in LogEntry entry) => Entries.Add(entry);
        public void Flush() { }
        public void Dispose() { }
    }
}
