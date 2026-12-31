using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;
using static KhaozEngine.Native.Interop.khaoz_text_flags;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

[Trait("Category", "Native")]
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
    public void Paragraph_dots_are_independent_of_storage_grown_by_earlier_widths()
    {
        using var font = new NativeFont(KhaozEngine.Render2D.DefaultFont.Bytes);
        var used = new CanvasParagraphLines();
        var random = new Random(3211);
        const string letters = "Wi.Q ";
        for (int trial = 0; trial < 200; trial++)
        {
            string value = trial == 0 ? "Wiiiii" : new string(Enumerable.Range(0, random.Next(2, 28))
                .Select(_ => letters[random.Next(letters.Length)]).ToArray());
            var part = new CanvasParagraphPart(font, new(16, 0, 0), 20, 0, value.Length);
            float width = trial == 0 ? 12 : random.Next(4, 50);
            used.Break(value, [part], 1, int.MaxValue, true);
            used.Break(value, [part], width, int.MaxValue, true);
            var fresh = new CanvasParagraphLines();
            fresh.Break(value, [part], width, int.MaxValue, true);

            Assert.Equal(fresh.LineCount, used.LineCount);
            Assert.Equal(fresh.Size, used.Size);
            Assert.True(used.Count > 0 || value.All(letter => letter == ' '));
            Assert.Equal(fresh.Count, used.Count);
            var first = new CanvasRows();
            var second = new CanvasRows();
            for (int run = 0; run < fresh.Count; run++)
            {
                fresh.Record(first, font, part.Format, value, run, fresh.Position(run), Vector4.One, default, default);
                used.Record(second, font, part.Format, value, run, used.Position(run), Vector4.One, default, default);
            }
            Assert.Equal(first.Tables.Units.ToArray(), second.Tables.Units.ToArray());
            Assert.Equal(first.Tables.Texts.ToArray().Select(text => text.style.flags),
                second.Tables.Texts.ToArray().Select(text => text.style.flags));

            if (trial == 0)
                Assert.NotEqual(0u, second.Tables.Texts[0].style.flags & (uint)KHAOZ_TEXT_ELLIPSIS);
        }
    }

    [Theory]
    [InlineData("dots", true)]
    [InlineData("cut", false)]
    public void Paragraph_uses_the_height_of_mixed_lines_to_mark_the_visible_end(string end, bool dots)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "texts/text/end", System.Text.Json.JsonSerializer.Serialize(end));
            Set(json, "texts/tall", """{"size":24,"line":1.5}""");
        });
        fixture.WriteRenderableFont();
        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, 1, false));
        var box = new ThemeBox(default, default, default, assets.Styles.Style("box"), ThemeBlend.At(StyleState.Rest), false, false);
        var paragraph = new ThemeParagraph([
            ThemeParagraphPiece.Text("Tall first\n", assets.Styles.Text("tall")),
            ThemeParagraphPiece.Text("Short second", assets.Styles.Text("text")),
        ]);
        Vector2 full = paragraph.Measure(assets, 160);
        var rows = new CanvasRows();
        var drawing = new ThemeParagraphDrawing(rows);

        foreach (float height in new[] { 1, full.Y - 1 })
        {
            rows.Clear();
            drawing.Paragraph(assets, box, paragraph, new(0, 0, 160, height));
            Assert.Equal(1, rows.Tables.Texts.Length);
            Assert.Equal(dots, (rows.Tables.Texts[0].style.flags & (uint)KHAOZ_TEXT_ELLIPSIS) != 0);
        }
        Assert.Equal(full, paragraph.Measure(assets, 160));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(2f)]
    public void One_piece_paragraph_and_label_anchor_to_the_same_baseline(float factor)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, _ => { });
        fixture.WriteRenderableFont();
        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, factor, false));
        var label = new CanvasRows();
        var paragraphRows = new CanvasRows();
        var text = new ThemeTextDrawing(label);
        var paragraphDraw = new ThemeParagraphDrawing(paragraphRows);
        var box = new ThemeBox(default, default, default, assets.Styles.Style("box"), ThemeBlend.At(StyleState.Rest), false, false);
        TextNumber style = assets.Styles.Text("text");
        var paragraph = new ThemeParagraph([ThemeParagraphPiece.Text("Text\nAgain", style)]);
        var layout = new ThemeTextLayout();
        var bounds = new Vector4(1.7f, 3.3f, 126.25f, 61.75f);

        foreach (ThemeTextAnchor anchor in Enum.GetValues<ThemeTextAnchor>())
        {
            label.Clear();
            paragraphRows.Clear();
            text.Text(assets, style, "Text\nAgain", bounds, layout, anchor);
            paragraphDraw.Paragraph(assets, box, paragraph, bounds, anchor);
            Assert.Equal(2, label.Tables.Texts.Length);
            Assert.Equal(2, paragraphRows.Tables.Texts.Length);
            for (int line = 1; line <= 2; line++)
            {
                Assert.Equal(label.Written[line].bounds[0], paragraphRows.Written[line].bounds[0], 4);
                Assert.Equal(label.Written[line].bounds[1] + layout.Ascent, paragraphRows.Written[line].bounds[1], 4);
            }
        }
    }

    [Fact]
    public void Text_effects_scale_with_the_factor_and_follow_ink_alpha()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "texts/text/outline", """{"width":2,"color":"#00ff00"}""");
            Set(json, "texts/text/shadow", """
                [{"offset":[2,3],"soft":3,"color":"#0000ff"},{"offset":[4,5],"soft":2,"color":"#ff0000"}]
                """);
        });
        fixture.WriteRenderableFont();
        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, 2, false));
        var rows = new CanvasRows();
        new ThemeTextDrawing(rows).Text(assets, assets.Styles.Text("text"), "AB",
            new Vector4(6, 4, 80, 40), new ThemeTextLayout(), color: Hex("#ffffff80"));

        Assert.Equal(6, rows.Written.Length);
        var outer = rows.Written[1];
        var shadow = rows.Written[2];
        var outline = rows.Written[3];
        var body = rows.Written[4];
        Assert.Equal((8f, 10f), (outer.bounds[0] - body.bounds[0], outer.bounds[1] - body.bounds[1]));
        Assert.Equal(1, outer.color[0]);
        Assert.Equal((4f, 6f), (shadow.parameters[0], shadow.parameters[1]));
        Assert.Equal((4f, 6f), (shadow.bounds[0] - body.bounds[0], shadow.bounds[1] - body.bounds[1]));
        Assert.Equal(4, outline.parameters[0]);
        Assert.Equal(body.color[3], outline.color[3]);
        Assert.Equal(body.color[3], shadow.color[3]);
    }
}
