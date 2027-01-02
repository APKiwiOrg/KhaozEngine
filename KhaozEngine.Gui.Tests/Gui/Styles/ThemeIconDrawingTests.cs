using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_text_flags;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

[Trait("Category", "Native")]
public sealed class ThemeIconDrawingTests
{
    [Fact]
    public void An_icon_records_the_state_paint_without_fitting_or_growing_its_outline()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "icons", """{"font":"plain","names":{"mark":"0078"}}""");
            Set(json, "styles/box", """
                {"ink":"#ff8000","content":{"tint":"#80ff40","grey":0.5,"bright":0.25,"opacity":0.5}}
                """);
        });
        fixture.WriteRenderableFont();
        using var device = new TreeViewDrawRig.Device();
        var notices = new List<ThemeNotice>();
        using var assets = new ThemeAssets(device, fixture.Prepare(1), notices.Add);
        using var rows = new CanvasRows();
        var draw = new ThemeIconDrawing(rows);
        var box = new ThemeBox(default, default, default, assets.Styles.Style("box"), ThemeBlend.At(StyleState.Rest), false, false);
        var glyph = assets.Font(0).GlyphBounds('x');
        var origin = new Vector2(12.622f, 26.497f) + new Vector2(glyph.X + glyph.Z, glyph.Y + glyph.W) * 12 - new Vector2(12);
        IconNumber icon = assets.Styles.Icon("mark");

        draw.Icon(assets, box, icon, origin, 24);
        var row = rows.Written[0];
        var style = rows.Tables.Texts[0].style;
        Assert.Equal((24f, 0f, (uint)KHAOZ_TEXT_NO_HEIGHT_FIT), (style.size, style.thicken, style.flags));
        Assert.Equal(12.5f, row.bounds[0]);
        Assert.Equal(26f, row.bounds[1] + assets.Font(0).VerticalMetrics(24).X, 4);
        Assert.Equal(0.60483f, row.color[0], 4);
        Assert.Equal(0.60483f, row.color[1], 4);
        Assert.Equal(0.29107f, row.color[2], 4);
        Assert.Equal(0.5f, row.color[3]);

        draw.Icon(assets, box, assets.Styles.Icon("missing"), origin, 24);
        draw.Icon(assets, box, assets.Styles.Icon("missing"), origin, 24);
        Assert.Single(rows.Written.ToArray());
        Assert.Single(notices, notice => notice.Kind == ThemeNoticeKind.IconUnknown);
    }

    [Fact]
    public void Pressed_icon_inherits_the_same_content_displacement_as_its_box()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "icons", """{"font":"plain","names":{"mark":"0078"}}""");
            Set(json, "styles/box/pressed", """{"move":[4,3]}""");
        });
        fixture.WriteRenderableFont();
        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, fixture.Prepare(2));
        using var rows = new CanvasRows();
        var painter = new ThemeDrawing(rows);
        painter.BeginFrame(assets, 0, true);
        var icons = new ThemeIconDrawing(rows);
        StyleNumber style = assets.Styles.Style("box");
        IconNumber symbol = assets.Styles.Icon("mark");
        var bounds = new Vector4(0, 0, 40, 40);
        var rest = painter.BeginBox(bounds, style, ThemeBlend.At(StyleState.Rest), false, false, 1);
        icons.Icon(assets, rest, symbol, new(2, 2), 12);
        var pressed = painter.BeginBox(bounds, style, ThemeBlend.At(StyleState.Pressed), false, false, 1);
        icons.Icon(assets, pressed, symbol, new(2, 2), 12);
        Assert.Equal(2, rows.Written.Length);
        Assert.Equal(pressed.Move * assets.Factor,
            new Vector2(rows.Written[1].bounds[0] - rows.Written[0].bounds[0],
                rows.Written[1].bounds[1] - rows.Written[0].bounds[1]));
    }

    [Fact]
    public void An_icon_mapping_without_a_glyph_refuses_the_theme()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json => Set(json, "icons", """{"font":"plain","names":{"mark":"10ffff"}}"""));
        fixture.WriteRenderableFont();
        var refusal = Assert.Throws<ThemeRefusedException>(() => fixture.Prepare(1));
        Assert.Equal((ThemeRefusal.IconGlyphMissing, "plain.ttf", "icons", "names", "mark"),
            (refusal.Reason, refusal.File, refusal.Part, refusal.Name, refusal.Field));
    }
}
