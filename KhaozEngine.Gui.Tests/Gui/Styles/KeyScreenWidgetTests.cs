using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Gui;

[Trait("Category", "Native")]
public sealed class KeyScreenWidgetTests
{
    [Fact]
    public void The_window_body_begins_after_the_title_and_ends_before_the_themed_footer()
    {
        using var file = new ThemeFixture();
        file.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{"window":{"pad":[5,8,11,13]},
                "window.title":{"min":[0,35]},"window.footer":{"min":[0,42]}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, file.Library, ThemeFixture.Main);
        theme.BeginFrame(1920, 1080, milliseconds: 0);
        Rect outer = new(12, 14, 240, 180);
        PanelFrameMetrics frame = theme.Frame();
        Rect under = PanelFrame.UnderTitleRect(outer, 0, frame), body = PanelFrame.BodyRect(outer, 0, frame);
        Assert.Equal(42, frame.FooterHeight);
        Assert.Equal(PanelFrame.TitleRect(outer, 0, frame).Bottom, body.Y);
        Assert.Equal(under.Bottom - 42, body.Bottom);
        Assert.Equal(PanelFrame.UnderTitleRect(outer, 0), PanelFrame.BodyRect(outer, 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_a_themed_scrollbar_can_page_and_drag(bool themed)
    {
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, new ThemeLibrary(), ThemeLibrary.Plain);
        theme.BeginFrame(1920, 1080, milliseconds: 0);
        var list = new ScrollablePanel(new(0, 0, 100, 120))
            { Theme = themed ? theme : null, ItemCount = 40, ItemHeight = 24, ItemSpacing = 0, DragScrollingEnabled = false };
        var pointer = new Pointer();
        Step(pointer, list, new(96, 112), false);
        Step(pointer, list, new(96, 112), true);
        Assert.Equal(themed ? 120 : 0, list.ScrollOffset);

        list.ScrollTo(0);
        Step(pointer, list, new(96, 6), false);
        Step(pointer, list, new(96, 6), true);
        Step(pointer, list, new(96, 48), true);
        if (!themed)
        {
            Assert.Equal(0, list.ScrollOffset);
            return;
        }

        Assert.True(list.ScrollOffset > 120);
        Assert.True(list.ScrollbarDragging);
        Step(pointer, list, new(96, 48), false);
        Assert.False(list.ScrollbarDragging);
        float afterDrag = list.ScrollOffset;
        Step(pointer, list, new(96, 2), true);
        Assert.Equal(afterDrag - list.ContentBounds.Height, list.ScrollOffset);
        Step(pointer, list, new(96, 2), false);
        float beforeTap = list.ScrollOffset;
        Step(pointer, list, new(96, 116), false, tap: true);
        Assert.Equal(beforeTap + list.ContentBounds.Height, list.ScrollOffset);
        Assert.True(pointer.IsConsumed);
    }

    [Theory]
    [InlineData("window")]
    [InlineData("list")]
    [InlineData("skipped")]
    [InlineData("fresh")]
    public void Losing_the_grab_preserves_the_next_rows_position(string interruption)
    {
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, new ThemeLibrary(), ThemeLibrary.Plain);
        theme.BeginFrame(1920, 1080, milliseconds: 0);
        var list = new ScrollablePanel(new(0, 0, 100, 120))
            { Theme = theme, ItemCount = 40, ItemHeight = 24, ItemSpacing = 0, DragScrollingEnabled = false };
        var pointer = new Pointer();
        Step(pointer, list, new(96, 6), true);
        Step(pointer, list, new(96, 58), true);
        float offset = list.ScrollOffset;
        Assert.True(offset > 120);

        var input = Mouse(new(96, 90), interruption != "fresh", focus: interruption != "window");
        pointer.Update(input);
        if (interruption == "list") pointer.OccludeAll();
        if (interruption == "window" || interruption == "list")
            list.Update(pointer, input);

        if (interruption == "fresh")
        {
            var rowPoint = new Vector2(15, 24);
            int expected = (int)((list.ScrollOffset + rowPoint.Y) / list.Stride);
            Assert.True(list.ItemBounds(expected).Contains(rowPoint));
            Step(pointer, list, rowPoint, true);
            Step(pointer, list, rowPoint, false);
            Assert.Equal(expected, list.TappedItemIndex(pointer));
        }
        else
        {
            Step(pointer, list, new(96, 108), true);
        }
        Assert.False(list.ScrollbarDragging);
        Assert.Equal(offset, list.ScrollOffset);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_list_rows_right_control_does_not_select_its_row(bool themed)
    {
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, new ThemeLibrary(), ThemeLibrary.Plain);
        theme.BeginFrame(1920, 1080, milliseconds: 0);
        var row = new ListRow
        {
            Theme = themed ? theme : null, Bounds = new(0, 0, 220, 48), ControlWidth = 40,
            Name = LocalizedText.Raw("Row"), Detail = LocalizedText.Raw("Detail"),
        };
        var pointer = new Pointer();
        pointer.Update(Mouse(new(row.ControlBounds.X + 2, 20), false, tap: true));
        Assert.False(row.Update(pointer));
        pointer.Update(Mouse(new(4, 20), false, tap: true));
        Assert.True(row.Update(pointer));
        row.Disabled = true;
        pointer.Update(Mouse(new(4, 20), false, tap: true));
        Assert.False(row.Update(pointer));
        Assert.True(row.MeasureHeight(surface.Font) > surface.Font.LineHeight);
    }

    [Fact]
    public void Loss_covers_only_the_interval_and_follows_the_style_duration()
    {
        var bar = new ProgressBar(new(0, 0, 100, 10), .8f) { FollowLoss = true };
        Assert.Equal(.8f, bar.TrailingValue(0, 100), 3);
        bar.Fraction = .3f;
        Assert.Equal(.8f, bar.TrailingValue(10, 100), 3);
        Assert.Equal(.55f, bar.TrailingValue(60, 100), 3);
        bar.Fraction = .2f;
        Assert.Equal(.425f, bar.TrailingValue(85, 100), 4);
        Assert.Equal(.3125f, bar.TrailingValue(135, 100), 4);
        Assert.Equal(.3125f, bar.TrailingValue(100, 100), 4);
        Assert.InRange(bar.TrailingValue(150, 100), .2562f, .2563f);
        bar.FollowLoss = false;
        bar.LossFraction = .7f;
        Assert.Equal(.7f, bar.TrailingValue(150, 100));
        var inner = new Rect(0, 0, 100, 10);
        Assert.Equal(new Rect(25, 0, 50, 10), bar.LossBounds(inner, new(0, 0, 25, 10), .75f));
        bar.FillDirection = FillDirection.RightToLeft;
        Assert.Equal(new Rect(25, 0, 50, 10), bar.LossBounds(inner, new(75, 0, 25, 10), .75f));
    }

    [Fact]
    public void Ribbon_advances_one_notification_at_a_time()
    {
        var ribbon = new Ribbon();
        ribbon.Show(LocalizedText.Raw("One"), default);
        ribbon.Show(LocalizedText.Raw("Two"), default);
        ribbon.Update(4.2f);
        Assert.Equal(2, ribbon.Count);
        ribbon.Update(.8f);
        Assert.Equal(1, ribbon.Count);
        ribbon.Update(-2);
        ribbon.Update(4);
        Assert.Equal(0, ribbon.Count);
    }

    [Fact]
    public void Unthemed_direct_drawing_leaves_room_for_the_callers_fallback()
    {
        using var surface = new TreeViewDrawRig();
        Assert.Equal(default, ThemeDraw.Key(surface.Batch, new(20, 20), LocalizedText.Raw("1")));
        Assert.False(ThemeDraw.Picture(surface.Batch, new(0, 0, 50, 50), "box", WidgetState.Rest,
            surface.White, new(0, 0, 1, 1), Color.White));
    }

    private static void Step(Pointer pointer, ScrollablePanel list, Vector2 point, bool down, bool tap = false)
    {
        var state = Mouse(point, down, tap);
        pointer.Update(state);
        list.Update(pointer, state);
    }

    private static InputState Mouse(Vector2 point, bool down, bool tap = false, bool focus = true)
    {
        var keys = new HashSet<Key>();
        var left = new HashSet<MouseButton> { MouseButton.Left };
        var idle = new HashSet<MouseButton>();
        return new(keys, keys, keys, down ? left : idle, tap ? left : idle, point, Vector2.Zero, 0, 400, 240,
            windowFocused: focus, mouseReleased: tap ? left : idle);
    }
}
