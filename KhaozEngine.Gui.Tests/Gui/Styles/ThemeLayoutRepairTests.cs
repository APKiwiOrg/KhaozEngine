using System;
using System.Numerics;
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
}
