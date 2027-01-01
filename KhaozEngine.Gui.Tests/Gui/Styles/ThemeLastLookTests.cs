using System.Numerics;
using System.Text.Json.Nodes;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeLastLookTests
{
    [Fact]
    public void Ribbon_text_tries_each_style_parent_before_the_legacy_name()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","texts":{"ribbon.title":{"size":32},"ribbon.toast.title":{"size":46}}}
            """)!);
        Theme theme = fixture.Read();
        Assert.Equal("ribbon.toast.title", theme.RibbonText("ribbon.toast", ".title", "text.heading"));
        Assert.Equal("ribbon.toast.title", theme.RibbonText("ribbon.toast.special", ".title", "text.heading"));
        Assert.Equal("ribbon.title", theme.RibbonText("ribbon.other", ".title", "text.heading"));
        Assert.Equal("text", theme.RibbonText("ribbon.toast", ".text", "text"));
    }

    [Fact]
    public void Button_insets_give_way_until_the_cap_for_ellipsis()
    {
        Rect outer = new(10, 10, 80, 30), content = new(28, 12, 44, 26);
        Assert.Equal(content, WidgetMetrics.FitSides(outer, content, 40, 4));
        Assert.Equal(new Rect(20, 12, 60, 26), WidgetMetrics.FitSides(outer, content, 60, 4));
        Assert.Equal(new Rect(14, 12, 72, 26), WidgetMetrics.FitSides(outer, content, 90, 4));
    }

    [Fact]
    public void Badge_floor_keeps_thirteen_units_and_respects_an_explicit_smaller_scale()
    {
        Assert.Equal(13, 15 * SlotGrid.BadgeMinimum(1, 15), precision: 4);
        Assert.Equal(.6f, SlotGrid.BadgeMinimum(.6f, 15));
    }

    [Fact]
    public void Named_hint_ink_keeps_its_alpha_and_a_missing_name_leaves_the_field_default()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{"field.hint":{"ink":"#ff000099"}}}
            """)!);
        var authored = new ThemeStyles(fixture.Read(), notices: null);
        var plain = new ThemeStyles(new ThemeLibrary(), ThemeLibrary.Plain);
        Assert.Equal(new Vector4(1, 0, 0, .6f), authored.HintInk(StyleState.Rest));
        Assert.Null(plain.HintInk(StyleState.Rest));
    }
}
