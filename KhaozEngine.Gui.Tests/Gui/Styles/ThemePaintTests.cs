using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_canvas_fill_kind;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemePaintTests
{
    [Theory]
    [InlineData("shadow", 0)]
    [InlineData("inner", 0)]
    [InlineData("shadow", 25)]
    public void Shadows_use_half_the_blur_as_sigma_and_draw_the_first_on_top(string layer, double time)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, $"styles/box/rest/{layer}", """[{"color":"#ff0000","soft":14},{"color":"#0000ff","soft":8}]""");
            Set(json, $"styles/box/hover/{layer}", """{"color":"#ff0000","soft":14}""");
        });
        using var rows = new CanvasRows();
        Record(fixture, rows, time, 2);

        khaoz_canvas_row[] shadows = rows.Written.ToArray();
        Assert.Equal(2, shadows.Length);
        Assert.All(shadows, row => Assert.Equal((uint)KHAOZ_CANVAS_SHADOW, row.kind));
        Assert.Equal(8, shadows[0].parameters[3]);
        Assert.Equal(14, shadows[1].parameters[3]);
        Assert.Equal(1, shadows[0].color[2]);
        Assert.Equal(1 - (float)time / 100, shadows[0].color[3]);
        Assert.Equal(1, shadows[1].color[0]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void A_whole_pixel_box_keeps_its_height_when_its_origin_is_half_a_pixel(int y)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json => Set(json, "styles/box/rest/fill", "\"#ffffff\""));
        using var rows = new CanvasRows();
        Record(fixture, rows, 0, 1.5f, y);
        khaoz_canvas_row row = Assert.Single(rows.Written.ToArray());
        Assert.Equal(45, row.bounds[3]);
        Assert.Equal((3 * y + 1) / 2, row.bounds[1]);
    }

    [Theory]
    [InlineData("left")]
    [InlineData("top")]
    public void Changing_gradients_keep_their_independent_stops_in_one_box(string direction)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "styles/box/rest/radius", "8");
            Set(json, "styles/box/hover/radius", "2");
            Set(json, "styles/box/rest/fill", """{"from":"left","stops":[[0,"#00000000"],[0.2,"#ffffff"],[0.4,"#ffffff"],[1,"#ffffff"]]}""");
            Set(json, "styles/box/hover/fill", $$"""{"from":"{{direction}}","stops":[[0,"#000000"],[0.3,"#000000"],[0.6,"#000000"],[0.8,"#000000"],[1,"#000000"]]}""");
        });
        using var rows = new CanvasRows();
        Record(fixture, rows, 50);

        khaoz_canvas_row row = Assert.Single(rows.Written.ToArray());
        Assert.Equal(5, row.radii[0]);
        Assert.Equal(0.5f, row.parameters[1]);
        Assert.NotEqual(row.fill, row.data);
        var first = rows.Tables.Fills[(int)row.fill - 1];
        var second = rows.Tables.Fills[(int)row.data - 1];
        Assert.Equal(new float[] { 0, 0.2f, 0.4f, 1 }, first.offsets[..(int)first.stop_count].ToArray());
        Assert.Equal(new float[] { 0, 0.3f, 0.6f, 0.8f, 1 }, second.offsets[..(int)second.stop_count].ToArray());
        Assert.Equal(60, first.geometry[2]);
        Assert.Equal(direction == "left" ? 60 : 0, second.geometry[2]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void A_bottom_only_border_uses_the_full_strip_in_a_short_box(int height)
    {
        using var rows = new CanvasRows();
        var paint = new ThemeBoxPaint(rows);
        var border = new ThemeBorder(2, Hex("#ffffff"), BorderSides.Bottom, 0);
        paint.Borders(new(2, 3, 8, height), default, border, border, 1, 1);
        khaoz_canvas_row row = Assert.Single(rows.Written.ToArray());
        Assert.Equal(System.Math.Min(2, height), row.bounds[3]);
        Assert.Equal(3 + System.Math.Max(0, height - 2), row.bounds[1]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 8)]
    [InlineData(25, 8)]
    public void A_border_that_changes_sides_keeps_its_round_ring_and_fades_in_the_bottom_line(double time, int radius)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "styles/box/radius", radius.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Set(json, "styles/box/rest/border", """{"width":2,"color":"#ffffff","outside":3}""");
            Set(json, "styles/box/hover/border", """{"width":2,"color":"#ff0000","sides":["bottom"]}""");
        });
        using var rows = new CanvasRows();
        Record(fixture, rows, time);
        khaoz_canvas_row[] borders = rows.Written.ToArray();

        Assert.Equal(time == 0 ? 1 : 2, borders.Length);
        Assert.Equal(-3, borders[0].bounds[0]);
        Assert.Equal(radius + 3, borders[0].radii[0]);
        Assert.Equal(1 - (float)time / 100, borders[0].extra[3]);
        if (time > 0)
        {
            Assert.Equal(38, borders[1].bounds[1]);
            Assert.Equal(0.25f, borders[1].color[3]);
        }
    }

    private static void Record(ThemeFixture fixture, CanvasRows rows, double time, float factor = 1, int y = 0)
    {
        var styles = new ThemeStyles(fixture.Read(), null);
        var draw = new ThemeDrawing(rows);
        var transition = new ThemeTransition();
        transition.Advance(StyleState.Rest, 100, 0);
        transition.Advance(StyleState.Hover, 100, 0);
        using var atlas = new ThemeAtlas([], []);
        draw.BeginFrame(styles, atlas, factor, time, steady: false);
        draw.EndBox(draw.BeginBox(new(0, y, 60, y == 0 ? 40 : 30), styles.Style("box"), StyleState.Hover, ref transition));
    }
}
