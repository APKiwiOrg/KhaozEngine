using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeParagraphTests
{
    [Fact]
    public void Mixed_runs_keep_their_inks_share_a_baseline_and_reflow_around_an_icon()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "texts/text/color", """ "#ff0000" """);
            Set(json, "texts/more", """{"size":22,"color":"#0000ff"}""");
            Set(json, "icons", """{"font":"plain","names":{"mark":"0078"}}""");
        });
        fixture.WriteRenderableFont();
        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, 1, false));
        var rows = new CanvasRows();
        var drawing = new ThemeParagraphDrawing(rows);
        var box = new ThemeBox(default, default, default, assets.Styles.Style("box"), ThemeBlend.At(StyleState.Rest), false, false);
        var paragraph = new ThemeParagraph([
            ThemeParagraphPiece.Text("two ", assets.Styles.Text("text")),
            ThemeParagraphPiece.Text("large ", assets.Styles.Text("more"), Hex("#00ff00")),
            ThemeParagraphPiece.Icon(assets.Styles.Icon("mark"), 12),
            ThemeParagraphPiece.Text(" words", assets.Styles.Text("text")),
        ]);

        drawing.Paragraph(assets, box, paragraph, new(0, 0, 300, 80));
        Assert.Equal(4, rows.Tables.Texts.Length);
        Assert.Equal(16, rows.Tables.Texts[0].style.size);
        Assert.Equal(22, rows.Tables.Texts[1].style.size);
        Assert.Equal(12, rows.Tables.Texts[2].style.size);
        Assert.Equal(rows.Written[1].bounds[1], rows.Written[2].bounds[1]);
        Assert.NotEqual(0u, rows.Written[2].flags & (uint)KHAOZ_CANVAS_BASELINE);
        Assert.Equal(1, rows.Written[1].color[0]);
        Assert.Equal(1, rows.Written[2].color[1]);

        Vector2 wide = paragraph.Measure(assets, 300);
        Assert.True(paragraph.Measure(assets, 65).Y > wide.Y);
    }

    [Fact]
    public void Text_effects_scale_with_the_factor_and_follow_ink_alpha()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "texts/text/outline", """{"width":2,"color":"#00ff00"}""");
            Set(json, "texts/text/shadow", """{"offset":[2,3],"soft":3,"color":"#0000ff"}""");
        });
        fixture.WriteRenderableFont();
        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, 2, false));
        var rows = new CanvasRows();
        new ThemeTextDrawing(rows).Text(assets, assets.Styles.Text("text"), "AB",
            new Vector4(6, 4, 80, 40), new ThemeTextLayout(), color: Hex("#ffffff80"));

        Assert.Equal(5, rows.Written.Length);
        var shadow = rows.Written[1];
        var outline = rows.Written[2];
        var body = rows.Written[3];
        Assert.Equal((4f, 6f), (shadow.parameters[0], shadow.parameters[1]));
        Assert.Equal((4f, 6f), (shadow.bounds[0] - body.bounds[0], shadow.bounds[1] - body.bounds[1]));
        Assert.Equal(4, outline.parameters[0]);
        Assert.Equal(body.color[3], outline.color[3]);
        Assert.Equal(body.color[3], shadow.color[3]);
    }
}
