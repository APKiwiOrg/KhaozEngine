using System;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.Gui.Styles;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeRefusalTests
{
    [Theory]
    [InlineData("format", null, nameof(ThemeRefusal.FormatUnsupported), "format")]
    [InlineData("format", "2", nameof(ThemeRefusal.FormatUnsupported), "format")]
    [InlineData("extra", "1", nameof(ThemeRefusal.KeyUnknown), "extra")]
    [InlineData("colors/Loud", "\"#ffffff\"", nameof(ThemeRefusal.NameForm), "colors", "Loud")]
    [InlineData("colors/ink", "\"#fff\"", nameof(ThemeRefusal.ColorForm), "colors", "ink")]
    [InlineData("colors/ink", "\"#gggggg\"", nameof(ThemeRefusal.ColorForm), "colors", "ink")]
    [InlineData("colors/ink", "\"eef1f4ff\"", nameof(ThemeRefusal.ColorForm), "colors", "ink")]
    [InlineData("colors/ink", "\"#fff\\u0000\\u0000\\u0000\"", nameof(ThemeRefusal.ColorForm), "colors", "ink")]
    [InlineData("colors/ink", "\"$nobody\"", nameof(ThemeRefusal.ColorUnknown), "colors", "ink")]
    [InlineData("colors/ink", "\"$ink\"", nameof(ThemeRefusal.AliasCircle), "colors", "ink")]
    [InlineData("sizes/pad", "\"12\"", nameof(ThemeRefusal.ValueKind), "sizes", "pad")]
    [InlineData("sizes/pad", "1e999", nameof(ThemeRefusal.NumberNotFinite), "sizes", "pad")]
    [InlineData("sizes/compact/nobody", "1", nameof(ThemeRefusal.SizeUnknown), "sizes", "compact", null, "nobody")]
    [InlineData("sizes/compact/text", "0", nameof(ThemeRefusal.NumberOutOfRange), "texts", "text", null, "size")]
    [InlineData("fonts/plain/weight", "500", nameof(ThemeRefusal.KeyUnknown), "fonts", "plain", null, "weight")]
    [InlineData("fonts/plain/file", null, nameof(ThemeRefusal.ValueMissing), "fonts", "plain", null, "file")]
    [InlineData("icons/font", null, nameof(ThemeRefusal.ValueMissing), "icons", "font")]
    [InlineData("icons/font", "\"nobody\"", nameof(ThemeRefusal.FontUnknown), "icons", "font")]
    [InlineData("icons/names/close", "\"e01\"", nameof(ThemeRefusal.IconLetter), "icons", "names", null, "close")]
    [InlineData("icons/names/close", "\"e01\\u0000\"", nameof(ThemeRefusal.IconLetter), "icons", "names", null, "close")]
    [InlineData("icons/names/close", "\"00e0010\"", nameof(ThemeRefusal.IconLetter), "icons", "names", null, "close")]
    [InlineData("icons/names/close", "\"d800\"", nameof(ThemeRefusal.IconLetter), "icons", "names", null, "close")]
    [InlineData("icons/names/close", "\"110000\"", nameof(ThemeRefusal.IconLetter), "icons", "names", null, "close")]
    [InlineData("texts/text/font", null, nameof(ThemeRefusal.ValueMissing), "texts", "text", null, "font")]
    [InlineData("texts/text/font", "\"nobody\"", nameof(ThemeRefusal.FontUnknown), "texts", "text", null, "font")]
    [InlineData("texts/text/figures", "\"even\"", nameof(ThemeRefusal.KeyUnknown), "texts", "text", null, "figures")]
    [InlineData("texts/text/end", "\"fade\"", nameof(ThemeRefusal.WordUnknown), "texts", "text", null, "end")]
    [InlineData("texts/text/wrap", "\"yes\"", nameof(ThemeRefusal.ValueKind), "texts", "text", null, "wrap")]
    [InlineData("texts/text.number/shadow/soft", "9", nameof(ThemeRefusal.NumberOutOfRange), "texts", "text.number", null, "shadow.soft")]
    [InlineData("texts/text", null, nameof(ThemeRefusal.RootMissing), "texts", "text")]
    [InlineData("styles/box", null, nameof(ThemeRefusal.RootMissing), "styles", "box")]
    [InlineData("styles/box/parent", "\"button\"", nameof(ThemeRefusal.ParentCircle), "styles", "box", null, "parent")]
    [InlineData("styles/button/parent", "\"button.primary\"", nameof(ThemeRefusal.ParentCircle), "styles", "button.primary", null, "parent")]
    [InlineData("styles/button/parent", "\"nobody\"", nameof(ThemeRefusal.ParentUnknown), "styles", "button", null, "parent")]
    [InlineData("styles/button/active", "{}", nameof(ThemeRefusal.KeyUnknown), "styles", "button", null, "active")]
    [InlineData("styles/button/fill", "\"#ffffff\"", nameof(ThemeRefusal.KeyUnknown), "styles", "button", null, "fill")]
    [InlineData("styles/button/rest/glow", "\"#ffffff\"", nameof(ThemeRefusal.KeyUnknown), "styles", "button", "rest", "glow")]
    [InlineData("styles/button/rest/radius", "4", nameof(ThemeRefusal.KeyTwice), "styles", "button", "rest", "radius")]
    [InlineData("styles/button/hover/fill", "\"$nobody\"", nameof(ThemeRefusal.ColorUnknown), "styles", "button", "hover", "fill")]
    [InlineData("styles/button/hover/fill", "\"$Ink\"", nameof(ThemeRefusal.NameForm), "styles", "button", "hover", "fill")]
    [InlineData("styles/button/hover/gap", "\"$nobody\"", nameof(ThemeRefusal.SizeUnknown), "styles", "button", "hover", "gap")]
    [InlineData("styles/button/hover/gap", "-1", nameof(ThemeRefusal.NumberOutOfRange), "styles", "button", "hover", "gap")]
    [InlineData("styles/button/hover/pad", "[1, 2]", nameof(ThemeRefusal.ValueCount), "styles", "button", "hover", "pad")]
    [InlineData("styles/button/hover/text", "\"nobody\"", nameof(ThemeRefusal.TextUnknown), "styles", "button", "hover", "text")]
    [InlineData("styles/button/pressed/move", "[0, 0.5]", nameof(ThemeRefusal.NumberNotWhole), "styles", "button", "pressed", "move[1]")]
    [InlineData("styles/button/disabled/content/grey", "1.5", nameof(ThemeRefusal.NumberOutOfRange), "styles", "button", "disabled", "content.grey")]
    [InlineData("styles/button/rest/border/color", null, nameof(ThemeRefusal.ValueMissing), "styles", "button", "rest", "border.color")]
    [InlineData("styles/button/rest/border/sides", "[\"top\", \"top\"]", nameof(ThemeRefusal.KeyTwice), "styles", "button", "rest", "border.sides[1]")]
    [InlineData("styles/button/rest/border/sides", "[\"middle\"]", nameof(ThemeRefusal.WordUnknown), "styles", "button", "rest", "border.sides[0]")]
    [InlineData("styles/button/rest/shadow", "[]", nameof(ThemeRefusal.ValueCount), "styles", "button", "rest", "shadow")]
    [InlineData("styles/window/rest/fill/from", "\"below\"", nameof(ThemeRefusal.WordUnknown), "styles", "window", "rest", "fill.from")]
    [InlineData("styles/window/rest/fill/stops", "[[0, \"#ffffff\"]]", nameof(ThemeRefusal.ValueCount), "styles", "window", "rest", "fill.stops")]
    [InlineData("styles/window/rest/fill/stops", "[[0.5, \"#ffffff\"], [0.5, \"#ffffff\"]]", nameof(ThemeRefusal.StopsOrder), "styles", "window", "rest", "fill.stops[1][0]")]
    [InlineData("styles/window/rest/cover/name", "\"nobody\"", nameof(ThemeRefusal.PictureUnknown), "styles", "window", "rest", "cover.name")]
    [InlineData("styles/window/rest/cover/at", "\"middle\"", nameof(ThemeRefusal.WordUnknown), "styles", "window", "rest", "cover.at")]
    public void A_mistake_names_its_reason_and_its_place(string way, string? value, string reason, string part, string? name = null, string? state = null, string? field = null)
    {
        using ThemeFixture themes = Neutral();
        JsonObject json = NeutralNode();
        Set(json, way, value);
        themes.WriteTheme(json);

        var refused = Assert.Throws<ThemeRefusedException>(() => themes.Read());
        Assert.Equal((reason, Main, "theme.json"), (refused.Reason.ToString(), refused.Theme, refused.File));
        Assert.Equal((part, name, state, field), (refused.Part, refused.Name, refused.State, refused.Field));
    }

    [Theory]
    [InlineData("pictures/glow/density", 0.25, 0.2499)]
    [InlineData("pictures/glow/density", 16, 16.01)]
    [InlineData("pictures/glow/frames/per.second", 0.1, 0.0999)]
    [InlineData("pictures/glow/frames/per.second", 120, 120.5)]
    [InlineData("sizes/slow", 10_000, 10_000.5)]
    [InlineData("texts/text/size", 1, 0.99)]
    [InlineData("texts/text/size", 128, 128.5)]
    [InlineData("texts/text/thicken", 0, -0.01)]
    [InlineData("texts/text/thicken", 4, 4.01)]
    [InlineData("texts/text/outline/width", 8, 8.01)]
    [InlineData("texts/text/line", 0.5, 0.49)]
    [InlineData("texts/text/line", 4, 4.01)]
    [InlineData("texts/text/spacing", -64, -64.5)]
    [InlineData("texts/text.number/shadow/soft", 8, 8.5)]
    [InlineData("styles/button/rest/shadow/soft", 256, 256.5)]
    [InlineData("styles/button/rest/shadow/spread", -4096, -4096.5)]
    [InlineData("styles/button/rest/border/width", 256, 256.5)]
    [InlineData("styles/button/hover/change", 10_000, 10_000.5)]
    [InlineData("styles/button/hover/gap", 4096, 4096.0000000001)]
    public void The_last_number_that_the_README_allows_is_read_and_the_next_one_is_not(string way, double last, double next)
    {
        using ThemeFixture themes = Neutral();
        JsonObject json = NeutralNode();
        if (way == "texts/text/outline/width") Set(json, "texts/text/outline/color", """ "#000000" """);
        Set(json, way, last.ToString("R", CultureInfo.InvariantCulture));
        themes.WriteTheme(json);
        Assert.Equal(Main, themes.Read().Name);

        Set(json, way, next.ToString("R", CultureInfo.InvariantCulture));
        themes.WriteTheme(json);
        var refused = Assert.Throws<ThemeRefusedException>(() => themes.Read());
        Assert.Equal((ThemeRefusal.NumberOutOfRange, next), (refused.Reason, refused.Found));
        Assert.Equal(last, next < last ? refused.Minimum : refused.Maximum);
    }

    [Theory]
    [InlineData("{ \"format\": 1, \"format\": 1 }", nameof(ThemeRefusal.KeyTwice), "format", null)]
    [InlineData("{ \"format\": 1, \"colors\": { \"a\": \"#000000\", \"\\u0061\": \"#000000\" } }", nameof(ThemeRefusal.KeyTwice), "colors", "a")]
    [InlineData("{ \"format\": 1, \"\\ud800\": 1 }", nameof(ThemeRefusal.TextInvalid), null, null)]
    [InlineData("[]", nameof(ThemeRefusal.ValueKind), null, null)]
    [InlineData("{ \"format\": NaN }", nameof(ThemeRefusal.JsonForm), null, null)]
    [InlineData("{ \"format\": 1, }", nameof(ThemeRefusal.JsonForm), null, null)]
    [InlineData("{ \"format\": 1 } {}", nameof(ThemeRefusal.JsonForm), null, null)]
    public void A_file_that_JSON_writers_do_not_make_is_refused(string text, string reason, string? part, string? name)
    {
        using var themes = new ThemeFixture();
        themes.WriteFile("theme.json", Encoding.UTF8.GetBytes(text));

        var refused = Assert.Throws<ThemeRefusedException>(() => themes.Read());
        Assert.Equal((reason, part, name), (refused.Reason.ToString(), refused.Part, refused.Name));
    }

    [Fact]
    public void Bytes_that_are_no_text_are_refused_and_a_byte_order_mark_is_not()
    {
        using var themes = new ThemeFixture();
        themes.WriteSmall(Main, static _ => { });
        byte[] good = Encoding.UTF8.GetBytes(SmallNode().ToJsonString());

        themes.WriteFile("theme.json", [0xEF, 0xBB, 0xBF, .. good]);
        Assert.Equal(Main, themes.Read().Name);
        good[good.AsSpan().IndexOf("plain"u8)] = 0xFF;
        themes.WriteFile("theme.json", good);
        Assert.Equal(ThemeRefusal.TextInvalid, Assert.Throws<ThemeRefusedException>(() => themes.Read()).Reason);
    }

    [Fact]
    public void A_name_from_a_file_cannot_write_a_line_of_its_own_into_a_log()
    {
        using var themes = new ThemeFixture();
        themes.WriteSmall(Main, static json => Set(json, "colors/ink\r\nforged\u202E", "\"#ffffff\""));

        var refused = Assert.Throws<ThemeRefusedException>(() => themes.Read());
        Assert.Equal(ThemeRefusal.NameForm, refused.Reason);
        Assert.Equal("ink??forged?", refused.Name);
        Assert.DoesNotContain('\n', refused.Message);
    }
}
