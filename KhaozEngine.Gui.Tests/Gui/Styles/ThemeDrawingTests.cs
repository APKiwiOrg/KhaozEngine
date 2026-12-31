using System;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeDrawingTests
{
    [Theory]
    [InlineData(0.8f)]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.33f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void An_edge_picture_preserves_its_inner_thickness_and_extrudes_from_the_box(float factor)
    {
        using var fixture = new ThemeFixture();
        fixture.WritePicture("test.png", 32, 28);
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "pictures/rail", """{"file":"test.png","density":2,"parts":3,"cut":[6,0,6,0],"over":[1,2,1,2],"middle":"repeat"}""");
            Set(json, "styles/box/rest/picture", """{"name":"rail","at":"top","over":[2,0,3,0],"move":[0,-3]}""");
        });

        Theme theme = fixture.Read();
        ThemePicture picture = theme.Pictures[0];
        ThemePictureLayout layout = ThemePictureLayout.Create(picture, factor);
        PlacedPicture placed = theme.Ordinary.Pictures(theme.Ordinary.Look(0, StyleState.Rest).Picture)[0];
        var box = new Vector4(5, 8, 101, 45);
        Vector4 drawn = ThemePictureDrawing.Place(box, placed, picture, layout, factor);
        Assert.Equal(MathF.Floor(box.X - 2 * factor + 0.5f), drawn.X + MathF.Floor(factor + 0.5f));
        Assert.Equal(MathF.Floor(box.Y - 3 * factor + 0.5f), drawn.Y + MathF.Floor(2 * factor + 0.5f));
        Assert.Equal(MathF.Floor(box.X + box.Z + 3 * factor + 0.5f), drawn.X + drawn.Z - MathF.Floor(factor + 0.5f));
        Assert.Equal(MathF.Floor(10 * factor + 0.5f), drawn.W - 2 * MathF.Floor(2 * factor + 0.5f));
        Assert.Equal(MathF.Floor(4 * factor + 0.5f), layout.Period.X);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0.001f, 0, true)]
    [InlineData(0.01f, 1, true)]
    [InlineData(0.5f, 50, true)]
    [InlineData(0.99f, 99, true)]
    [InlineData(1, 100, false)]
    public void The_bar_cuts_the_full_size_fill_and_only_interior_values_have_a_front(float value, int cut, bool front)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "styles/box/rest/fill", "\"#aa0000\"");
            Set(json, "styles/front/rest/fill", "\"#ffff00\"");
        });
        var styles = new ThemeStyles(fixture.Library, Main);
        var rows = new CanvasRows();
        var draw = new ThemeDrawing(rows);
        using var atlas = new ThemeAtlas([], []);
        draw.BeginFrame(styles, atlas, 1, 0, steady: false);
        draw.Bar(new(5, 10, 100, 10), styles.Style("box"), styles.Style("front"), StyleState.Rest, value, new(4, 4));

        if (front)
        {
            Assert.Equal(4, rows.Written.Length);
            Assert.Equal((uint)KHAOZ_CANVAS_CLIP_BEGIN, rows.Written[0].kind);
            Assert.Equal(5 + cut, rows.Written[0].bounds[0] + rows.Written[0].bounds[2]);
            Assert.Equal(100, rows.Written[1].bounds[2]);
            Assert.Equal(5 + cut - 2, rows.Written[^1].bounds[0]);
        }
        else if (cut == 0)
            Assert.True(rows.Written.IsEmpty);
        else
        {
            Assert.Equal(1, rows.Written.Length);
            Assert.Equal((uint)KHAOZ_CANVAS_BOX, rows.Written[0].kind);
            Assert.Equal(100, rows.Written[0].bounds[2]);
        }
    }

    [Theory]
    [InlineData(25, false, 0.25f)]
    [InlineData(75, false, 0.75f)]
    [InlineData(25, true, 0)]
    [InlineData(75, true, 1)]
    public void A_transition_reverses_where_it_stands_or_branches_from_its_nearer_state(double now, bool third, float expected)
    {
        var transition = new ThemeTransition();
        transition.Advance(StyleState.Rest, 100, 0);
        transition.Advance(StyleState.Hover, 100, 0);
        ThemeBlend change = transition.Advance(third ? StyleState.Selected : StyleState.Rest, 100, now);

        float hover = change.To == StyleState.Hover ? change.Share : change.From == StyleState.Hover ? 1 - change.Share : 0;
        Assert.Equal(expected, hover);
        if (!third)
            Assert.Equal(expected / 2, transition.Advance(StyleState.Rest, 100, now + now / 2).Share);
    }

    [Fact]
    public void A_clock_reset_resumes_progress_from_the_last_share()
    {
        var transition = new ThemeTransition();
        transition.Advance(StyleState.Rest, 100, 60000);
        transition.Advance(StyleState.Hover, 100, 60000);
        Assert.Equal(0.25f, transition.Advance(StyleState.Hover, 100, 60025).Share);
        Assert.Equal(0.25f, transition.Advance(StyleState.Hover, 100, 0).Share);
        Assert.Equal(0.5f, transition.Advance(StyleState.Hover, 100, 25).Share);
    }

    [Theory]
    [InlineData(0, false, 0.75f)]
    [InlineData(200, false, 0.5f)]
    [InlineData(400, false, 0.25f)]
    [InlineData(800, false, 0.75f)]
    [InlineData(400, true, 0.75f)]
    public void A_pulse_varies_the_outer_shadow_only(double time, bool steady, float alpha)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "styles/box/pulse", """{"low":0.25,"high":0.75,"time":800}""");
            Set(json, "styles/box/rest/shadow", """{"color":"#ffffff","spread":2}""");
            Set(json, "styles/box/rest/inner", """{"color":"#ffffff","spread":2}""");
        });
        var styles = new ThemeStyles(fixture.Library, Main);
        var rows = new CanvasRows();
        var draw = new ThemeDrawing(rows);
        using var atlas = new ThemeAtlas([], []);
        draw.BeginFrame(styles, atlas, 1, time, steady);
        draw.Box(new(2, 2, 10, 10), styles.Style("box"), StyleState.Rest);

        Assert.Equal(2, rows.Written.Length);
        Assert.Equal(alpha, rows.Written[0].color[3]);
        Assert.Equal(1, rows.Written[1].color[3]);
    }
}
