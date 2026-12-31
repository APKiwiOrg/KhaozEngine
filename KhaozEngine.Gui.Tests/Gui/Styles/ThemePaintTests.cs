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
        var rows = new CanvasRows();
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
        var rows = new CanvasRows();
        Record(fixture, rows, 0, 1.5f, y);
        khaoz_canvas_row row = Assert.Single(rows.Written.ToArray());
        Assert.Equal(45, row.bounds[3]);
        Assert.Equal((3 * y + 1) / 2, row.bounds[1]);
    }

    [Fact]
    public void Same_direction_gradient_changes_sample_the_union_of_stop_offsets()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "styles/box/rest/fill", """{"from":"left","stops":[[0,"#000000"],[0.5,"#ffffff"],[1,"#000000"]]}""");
            Set(json, "styles/box/hover/fill", """{"from":"left","stops":[[0,"#000000"],[0.25,"#000000"],[1,"#000000"]]}""");
        });
        var rows = new CanvasRows();
        Record(fixture, rows, 25);
        khaoz_canvas_fill gradient = Assert.Single(rows.Tables.Fills.ToArray());

        Assert.Equal((uint)KHAOZ_CANVAS_FILL_LINEAR, gradient.kind);
        Assert.Equal(60, gradient.geometry[2]);
        Assert.Equal(0, gradient.geometry[3]);
        Assert.Equal(new float[] { 0, 0.25f, 0.5f, 1 }, gradient.offsets[..(int)gradient.stop_count].ToArray());
        Assert.Equal(0.375f, gradient.colors[4]);
        Assert.Equal(0.75f, gradient.colors[8]);
    }

    [Theory]
    [InlineData("#ffffff", 1)]
    [InlineData("#ffffff80", 128f / 255 * 0.75f)]
    public void A_gradient_that_changes_direction_draws_both_fills(string start, float oldAlpha)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "styles/box/rest/fill", $$"""{"from":"centre","stops":[[0,"{{start}}"],[1,"#000000"]]}""");
            Set(json, "styles/box/hover/fill", """{"from":"top","stops":[[0,"#ffffff"],[1,"#000000"]]}""");
        });
        var rows = new CanvasRows();
        Record(fixture, rows, 25);
        khaoz_canvas_fill[] fills = rows.Tables.Fills.ToArray();

        Assert.Equal(2, fills.Length);
        Assert.Equal((uint)KHAOZ_CANVAS_FILL_RADIAL, fills[0].kind);
        Assert.Equal(oldAlpha, fills[0].colors[3], 5);
        Assert.Equal((uint)KHAOZ_CANVAS_FILL_LINEAR, fills[1].kind);
        Assert.Equal(0.25f, fills[1].colors[3]);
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
        var rows = new CanvasRows();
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
        var styles = new ThemeStyles(fixture.Library, Main);
        var draw = new ThemeDrawing(rows);
        var transition = new ThemeTransition();
        transition.Advance(StyleState.Rest, 100, 0);
        transition.Advance(StyleState.Hover, 100, 0);
        using var atlas = new ThemeAtlas([], []);
        draw.BeginFrame(styles, atlas, factor, time, steady: false);
        draw.Box(new(0, y, 60, y == 0 ? 40 : 30), styles.Style("box"), StyleState.Hover, ref transition);
    }
}
