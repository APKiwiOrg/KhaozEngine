using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeLookTests
{
    private const string Ink = "#eef1f4", Quiet = "#aab2ba", Line = "#3d444c", Accent = "#2f76b2", None = "";

    [Theory]
    [InlineData("button", "rest", "#2c3239", Line, 1, 0, Ink, 90, 0, 0)]
    [InlineData("button", "hover", "#363d45", Line, 1, 0, Ink, 60, 0, 0)]
    [InlineData("button", "pressed", "#1b1e22", Line, 0, 0, Ink, 0, 1, 0)]
    [InlineData("button", "selected", "#25618f", Accent, 1, 0, Ink, 90, 0, 0)]
    [InlineData("button", "selected.hover", "#2f76b2", Accent, 1, 0, Ink, 90, 0, 0)]
    [InlineData("button", "disabled", "#22262b", Line, 0, 0, Quiet, 90, 0, 1)]
    [InlineData("button", "focus", None, Ink, 0, 0, Ink, 90, 0, 0)]
    [InlineData("button.primary", "rest", "#2f76b2", Line, 1, 1, Ink, 90, 0, 0)]
    [InlineData("button.primary", "hover", "#3a86c6", Line, 1, 1, Ink, 60, 0, 0)]
    [InlineData("button.primary", "pressed", "#25618f", Line, 0, 1, Ink, 0, 1, 0)]
    [InlineData("button.primary", "selected", "#25618f", Accent, 1, 1, Ink, 90, 0, 0)]
    [InlineData("button.primary", "selected.hover", "#2f76b2", Accent, 1, 1, Ink, 90, 0, 0)]
    [InlineData("button.primary", "disabled", "#2c3239", Line, 0, 0, Quiet, 90, 0, 1)]
    [InlineData("button.primary", "focus", None, Ink, 0, 0, Ink, 90, 0, 0)]
    [InlineData("bar", "rest", "#1b1e22", None, 0, 0, Ink, 90, 0, 0)]
    [InlineData("bar", "hover", "#1b1e22", None, 0, 0, Ink, 90, 0, 0)]
    [InlineData("bar", "pressed", "#1b1e22", None, 0, 0, Ink, 90, 0, 0)]
    [InlineData("bar", "selected", "#1b1e22", None, 0, 0, Ink, 90, 0, 0)]
    [InlineData("bar", "selected.hover", "#1b1e22", None, 0, 0, Ink, 90, 0, 0)]
    [InlineData("bar", "disabled", "#1b1e22", None, 0, 0, Ink, 90, 0, 0)]
    [InlineData("bar", "focus", None, None, 0, 0, Ink, 90, 0, 0)]
    public void The_neutral_example_gives_the_looks_worked_out_by_hand(string style, string state, string fill, string border,
        int shadows, int lights, string ink, float change, float moveDown, float grey)
    {
        using ThemeFixture themes = Neutral();
        StyleLook look = Look(themes.Read(), style, state);

        Assert.Equal(fill == None ? default : new ThemeFill(FillKind.Plain, Hex(fill), default), look.Fill);
        Assert.Equal((border == None ? default : Hex(border), border == None ? BorderSides.None : BorderSides.All), (look.Border.Color, look.Border.Sides));
        Assert.Equal((shadows, lights), (look.Shadow.Count, look.Light.Count));
        Assert.Equal((Hex(ink), change, new Vector2(0, moveDown), grey), (look.Ink, look.Change, look.Move, look.Content.Grey));
    }

    [Fact]
    public void A_small_window_changes_the_sizes_and_nothing_else()
    {
        using ThemeFixture themes = Neutral();
        Theme theme = themes.Read();
        int button = theme.StyleRow("button", out _), title = theme.TextRow("text.title", out _);
        StyleLook wide = theme.Ordinary.Look(button, StyleState.Rest), small = theme.Compact.Look(button, StyleState.Rest);

        Assert.Equal((new ThemeEdges(12, 12, 12, 12), 8f, new Vector2(96, 40)), (wide.Pad, wide.Gap, wide.Min));
        Assert.Equal((new ThemeEdges(8, 8, 8, 8), 6f, new Vector2(96, 34)), (small.Pad, small.Gap, small.Min));
        Assert.Equal((26f, 21f), (theme.Ordinary.Text(title).Size, theme.Compact.Text(title).Size));
        Assert.Equal((wide.Fill, wide.Radius, wide.TextRow), (small.Fill, small.Radius, small.TextRow));
    }

    [Fact]
    public void Shared_layers_and_texts_hold_the_values_of_the_file()
    {
        using ThemeFixture themes = Neutral();
        Theme theme = themes.Read();
        ThemeTable table = theme.Ordinary;
        StyleLook button = Look(theme, "button", "rest"), window = Look(theme, "window", "rest"), ring = Look(theme, "button", "focus");
        TextLook number = table.Text(theme.TextRow("text.number", out _));

        Assert.Equal([new ThemeShadow(new Vector2(0, 1), 3, 0, Hex("#00000066"))], table.Shadows(button.Shadow).ToArray());
        Assert.Equal(FillKind.FromTop, window.Fill.Kind);
        Assert.Equal([new ThemeStop(0, Hex("#2c3239")), new ThemeStop(1, Hex("#22262b"))], table.Stops(window.Fill.Stops).ToArray());
        Assert.Equal(new ThemeBorder(2, Hex(Ink), BorderSides.All, 3), ring.Border);
        Assert.Equal(new ThemeCorners(6, 6, 6, 6), ring.Radius);
        Assert.Equal((16f, 16f * 1.35f, "strong", Hex(Ink)), (number.Size, number.LineHeight, theme.Fonts[number.Font].Name, number.Color));
        Assert.Equal(new ThemeShadow(new Vector2(0, 1), 2, 0, Hex("#000000cc")), number.Shadow);
        Assert.Equal((0xE002, "icons"), (theme.Letter("search"), theme.Fonts[theme.IconFont].Name));
    }

    [Fact]
    public void Fields_that_the_neutral_example_leaves_out_reach_the_table()
    {
        using var themes = new ThemeFixture();
        themes.WriteSmall(Main, static json =>
        {
            Set(json, "sizes/slow", "5000");
            Set(json, "styles/box", """
                {
                  "change": "$slow", "pad": [1, 2, 3, 4], "radius": [5, 6, 7, 8], "move": [-3, 4], "content": { "tint": "#112233", "grey": 0.25, "bright": -0.5, "opacity": 0.75 },
                  "rest": {
                    "fill": { "from": "centre", "stops": [[0.25, "#445566"], [0.75, "#77889900"]] },
                    "shadow": [{ "color": "#010101", "spread": -2 }, { "color": "#020202", "offset": [9, 8], "soft": 7 }],
                    "border": { "width": 3, "color": "#030303", "sides": ["top", "left"], "outside": 2 }
                  }
                }
                """);
            Set(json, "texts/loud", """
                { "spacing": -1.5, "wrap": true, "end": "dots", "outline": { "width": 2, "color": "#040404" }, "shadow": { "offset": [1, 2], "soft": 8, "color": "#050505" } }
                """);
            Set(json, "texts/calm", "{ \"parent\": \"loud\", \"outline\": \"none\", \"shadow\": \"none\", \"end\": \"cut\" }");
        });

        Theme theme = themes.Read();
        StyleLook box = Look(theme, "box", "rest");
        Assert.Equal((new ThemeEdges(1, 2, 3, 4), new ThemeCorners(5, 6, 7, 8), new Vector2(-3, 4)), (box.Pad, box.Radius, box.Move));
        Assert.Equal((new ThemeContent(Hex("#112233"), 0.25f, -0.5f, 0.75f), Hex("#ffffff"), 5000f), (box.Content, box.Ink, box.Change));
        Assert.Equal((FillKind.FromCentre, new ThemeBorder(3, Hex("#030303"), BorderSides.Left | BorderSides.Top, 2)), (box.Fill.Kind, box.Border));
        Assert.Equal([new ThemeStop(0.25f, Hex("#445566")), new ThemeStop(0.75f, Hex("#77889900"))], theme.Ordinary.Stops(box.Fill.Stops).ToArray());
        Assert.Equal([new ThemeShadow(default, 0, -2, Hex("#010101")), new ThemeShadow(new Vector2(9, 8), 7, 0, Hex("#020202"))],
            theme.Ordinary.Shadows(box.Shadow).ToArray());

        TextLook loud = theme.Ordinary.Text(theme.TextRow("loud", out _)), calm = theme.Ordinary.Text(theme.TextRow("calm", out _));
        Assert.Equal((-1.5f, true, true, 2f, Hex("#040404")), (loud.Spacing, loud.Wraps, loud.EndsWithDots, loud.OutlineWidth, loud.OutlineColor));
        Assert.Equal((true, new ThemeShadow(new Vector2(1, 2), 8, 0, Hex("#050505"))), (loud.HasShadow, loud.Shadow));
        Assert.Equal((-1.5f, true, false, 0f, false), (calm.Spacing, calm.Wraps, calm.EndsWithDots, calm.OutlineWidth, calm.HasShadow));
    }

    [Fact]
    public void Stroke_growth_resolves_named_sizes_and_inherits_unless_overridden()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "sizes/weight", "0.5");
            Set(json, "sizes/compact/weight", "1.25");
            Set(json, "texts/weighted/thicken", """ "$weight" """);
            Set(json, "texts/inherited/parent", """ "weighted" """);
            Set(json, "texts/cleared", """{"parent":"weighted","thicken":0}""");
        });

        var styles = new ThemeStyles(fixture.Library, Main);
        var root = styles.Text("text");
        var inherited = styles.Text("inherited");
        var cleared = styles.Text("cleared");
        Assert.Equal(0, styles.Look(root).Thicken);
        Assert.Equal(0.5f, styles.Look(inherited).Thicken);
        Assert.Equal(0, styles.Look(cleared).Thicken);
        styles.Compact = true;
        Assert.Equal(1.25f, styles.Look(inherited).Thicken);
        Assert.Equal(0, styles.Look(cleared).Thicken);
    }

    public static TheoryData<string, int> Steps()
    {
        var rows = new TheoryData<string, int>();
        foreach (string state in (string[])["hover", "selected.hover"])
            for (int step = 0; step <= Ways(state).Count; step++) rows.Add(state, step);
        return rows;
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void A_missing_property_takes_the_first_step_that_names_it(string state, int first)
    {
        using var themes = new ThemeFixture();
        List<string> ways = Ways(state);
        themes.WriteSmall(Main, json =>
        {
            Set(json, "styles/middle/parent", "\"box\"");
            Set(json, "styles/child/parent", "\"middle\"");
            for (int step = first; step < ways.Count; step++) Set(json, $"styles/{ways[step]}/fill", $"\"#0000{step:x2}\"");
        });

        Color expected = first < ways.Count ? Hex($"#0000{first:x2}") : default;
        Assert.Equal(expected, Look(themes.Read(), "child", state).Fill.Color);
    }

    [Theory]
    [InlineData("child/rest", "hover")]
    [InlineData("child/hover", "hover")]
    [InlineData("middle/rest", "rest")]
    [InlineData("middle/hover", "hover")]
    public void None_takes_a_layer_away_and_ends_the_search(string way, string state)
    {
        using var themes = new ThemeFixture();
        themes.WriteSmall(Main, json =>
        {
            Set(json, "styles/box/rest/fill", "\"#111111\"");
            Set(json, "styles/box/hover/fill", "\"#222222\"");
            Set(json, "styles/middle/parent", "\"box\"");
            Set(json, "styles/child/parent", "\"middle\"");
            Set(json, $"styles/{way}/fill", "\"none\"");
        });

        Theme theme = themes.Read();
        Assert.Equal(FillKind.None, Look(theme, "child", state).Fill.Kind);
        Assert.Equal(FillKind.Plain, Look(theme, "box", state).Fill.Kind);
    }

    [Theory]
    [InlineData("fill", "\"#101010\"", "\"#202020\"")]
    [InlineData("picture", "\"glow\"", "\"corner.mark\"")]
    [InlineData("cover", "\"glow\"", "\"corner.mark\"")]
    [InlineData("light", "\"glow\"", "\"none\"")]
    public void A_state_that_a_parent_changes_and_a_child_hides_is_noticed(string layer, string own, string ofParent)
    {
        using ThemeFixture themes = Neutral();
        void Write(string? rest, string? disabled, string? parent, string state = "disabled")
        {
            JsonObject json = NeutralNode();
            Set(json, "styles/below", "{ \"parent\": \"box\" }");
            Set(json, "styles/between", "{ \"parent\": \"below\" }");
            Set(json, "styles/above", "{ \"parent\": \"between\" }");
            if (parent is not null) Set(json, $"styles/below/{state}/{layer}", parent);
            if (rest is not null) Set(json, $"styles/above/rest/{layer}", rest);
            if (disabled is not null) Set(json, $"styles/above/{(state == "selected.hover" ? "selected" : state)}/{layer}", disabled);
            themes.WriteTheme(json);
        }

        Write(own, null, ofParent);
        Assert.Equal(new ThemeNotice(ThemeNoticeKind.StateHidden, Main, "above", layer, "disabled"), Assert.Single(themes.Read(findHiddenStates: true).Notices));
        Assert.Empty(themes.Read().Notices);

        Write("\"none\"", null, ofParent);
        Assert.Empty(themes.Read(findHiddenStates: true).Notices);
        Write(own, ofParent, ofParent);
        Assert.Empty(themes.Read(findHiddenStates: true).Notices);
        Write(own, null, null);
        Assert.Empty(themes.Read(findHiddenStates: true).Notices);
        Write(null, null, ofParent);
        Assert.Empty(themes.Read(findHiddenStates: true).Notices);
        Write(own, ofParent, ofParent, "selected.hover");
        Assert.Empty(themes.Read(findHiddenStates: true).Notices);
    }

    [Fact]
    public void A_notice_names_the_theme_that_holds_the_style()
    {
        using var themes = new ThemeFixture();
        themes.Offer("below");
        themes.WriteSmall("below", static json =>
        {
            Set(json, "styles/one", "{ \"hover\": { \"fill\": \"#101010\" } }");
            Set(json, "styles/two", "{ \"parent\": \"one\", \"rest\": { \"fill\": \"#202020\" } }");
        });
        themes.WriteSmall(Main, static json => json["extends"] = "below");

        Assert.Equal(new ThemeNotice(ThemeNoticeKind.StateHidden, "below", "two", "fill", "hover"), Assert.Single(themes.Read(findHiddenStates: true).Notices));
    }

    [Theory]
    [InlineData(1280, 720, 1, 1, true)]
    [InlineData(1920, 1080, 1, 1, false)]
    [InlineData(2560, 1080, 1, 1, false)]
    [InlineData(3840, 2160, 1, 2, false)]
    [InlineData(1920, 1080, 1.5, 1.5, true)]
    [InlineData(3840, 2160, 1.5, 3, true)]
    [InlineData(1920, 2000, 1.5, 1.5, true)]
    [InlineData(4000, 1080, 1.5, 1.5, true)]
    [InlineData(1500, 900, 1, 1, false)]
    [InlineData(1499, 900, 1, 1, true)]
    [InlineData(1500, 899, 1, 1, true)]
    [InlineData(3840, 1080, 0.5, 0.5, false)]
    public void The_factor_and_the_compact_sizes_follow_the_window_and_the_player(float width, float height, float player, float factor, bool compact)
    {
        Assert.Equal(factor, ThemeScreen.Factor(width, height, player));
        Assert.Equal(compact, ThemeScreen.IsCompact(width, height, factor));
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(-1, -1, 1)]
    [InlineData(float.NaN, 1080, 1)]
    [InlineData(float.PositiveInfinity, float.PositiveInfinity, 1)]
    [InlineData(float.MaxValue, float.MaxValue, float.MaxValue)]
    [InlineData(1920, 1080, 0)]
    [InlineData(1920, 1080, float.NaN)]
    [InlineData(1920, 1080, float.NegativeInfinity)]
    public void A_window_or_player_size_without_sense_still_gives_a_factor(float width, float height, float player)
    {
        float factor = ThemeScreen.Factor(width, height, player);
        Assert.True(float.IsFinite(factor) && factor > 0, $"factor {factor}");
    }

    private static List<string> Ways(string state)
    {
        var ways = new List<string>();
        foreach (string style in (string[])["child", "middle", "box"])
        {
            ways.Add($"{style}/{state}");
            if (state == "selected.hover") ways.Add($"{style}/selected");
            ways.Add($"{style}/rest");
        }
        return ways;
    }

    private static StyleLook Look(Theme theme, string style, string state)
    {
        Assert.True(StyleStates.TryRead(state, out StyleState number));
        int row = theme.StyleRow(style, out bool known);
        Assert.True(known);
        return theme.Ordinary.Look(row, number);
    }
}
