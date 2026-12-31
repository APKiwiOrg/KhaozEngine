using System;
using System.Text.Json.Nodes;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Gui;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using Xunit;

namespace KhaozEngine.Tests.Gui;

[Trait("Category", "Native")]
public sealed class ThemeSpriteFontTests
{
    [Fact]
    public void Retained_font_uses_the_live_compact_table_and_pass_scale_before_drawing()
    {
        using var folder = new ThemeFixture();
        folder.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","sizes":{"body":24,"compact":{"body":32}},
             "texts":{"text.title":{"size":"$body","spacing":1,"thicken":0.5}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        using var theme = new WindowTheme(surface.Batch, folder.Library, ThemeFixture.Main);
        SpriteFont font = theme.Font("text.title", ThemePass.Points);

        theme.BeginFrame(1920, 1080, 1, 0, steady: true);
        float ordinary = font.Measure("WA").X;
        Assert.True(ordinary > 0);
        Assert.Equal(0.5f, font.CanvasSource!.Get().Format.Thicken);
        theme.BeginFrame(1280, 720, 1, 16, steady: true);
        float compact = font.Measure("WA".AsSpan()).X;
        float compactHeight = font.LineHeight;
        float compactAscent = font.Ascent;
        Assert.True(compact > ordinary);
        Assert.True(compactAscent > 0);
        Assert.True(compactHeight > compactAscent);
        theme.BeginFrame(1280, 720, 1, 32, steady: true, new ThemePassScales(1, points: 2));
        Assert.Same(font, theme.Font("text.title", ThemePass.Points));
        Assert.Equal(compact, font.Measure("WA").X * 2);
        Assert.Equal(compactHeight, font.LineHeight * 2);
        Assert.Equal(compactAscent, font.Ascent * 2);
    }

    [Fact]
    public void Insertion_before_a_kerned_letter_uses_its_drawn_position()
    {
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, new ThemeLibrary(), ThemeLibrary.Plain);
        SpriteFont font = theme.Font("text");
        const string value = "AV";
        var layout = TextAreaLayout.Wrap(font, value, 150);

        float expected = font.Measure(value).X - font.Measure("V").X;
        Assert.NotEqual(font.Measure("A").X, expected);
        Assert.Equal(expected, TextAreaLayout.CaretPosition(font, value, layout, 1).X);
    }

    [Fact]
    public void Borrowed_font_shares_its_theme_lifetime_and_refuses_coloured_runs()
    {
        using var surface = new TreeViewDrawRig();
        using var theme = new WindowTheme(surface.Batch, new ThemeLibrary(), ThemeLibrary.Plain);
        SpriteFont font = theme.Font("text.number");
        font.Dispose();
        Assert.Equal(font.Measure("001").X, font.Measure("888").X);
        Assert.Throws<NotSupportedException>(() => surface.Batch.DrawStringRuns(font, [new("1", Color.White)], default));
        theme.Dispose();
        Assert.Throws<ObjectDisposedException>(() => font.Measure("1"));
    }
}
