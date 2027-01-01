using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;
using KhaozEngine.Gui.Styles;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeStylesTests
{
    [Fact]
    public void Four_themes_are_laid_over_each_other_name_by_name()
    {
        using var themes = new ThemeFixture();
        string[] names = ["one", "two", "three", "four"];
        for (int i = 0; i < names.Length; i++)
        {
            string own = names[i], below = i == 0 ? "" : names[i - 1], color = $"\"#00000{i}\"";
            int number = i;
            themes.Offer(own);
            themes.WritePicture("own.png", 10 + i, 10, own);
            themes.WriteSmall(own, json =>
            {
                if (below.Length > 0) json["extends"] = below;
                Set(json, "colors/everywhere", color);
                Set(json, $"colors/only-{own}", color);
                Set(json, "sizes/everywhere", $"{number}");
                Set(json, $"sizes/compact/{(number == 0 ? "everywhere" : $"only-{own}")}", "7");
                if (number > 0) Set(json, $"sizes/only-{own}", $"{number}");
                Set(json, $"pictures/only-{own}", "{ \"file\": \"own.png\", \"density\": 1 }");
                Set(json, $"styles/only-{own}", $"{{ \"gap\": \"$everywhere\", \"rest\": {{ \"fill\": \"$only-{own}\" }}, \"hover\": {{ \"fill\": \"$everywhere\" }} }}");
                Set(json, "styles/everywhere", number == 0 ? "{ \"pad\": 9, \"gap\": 1 }" : "{ \"gap\": 2 }");
                Set(json, $"icons/names/only-{own}", $"\"e00{number}\"");
                Set(json, "icons/names/everywhere", $"\"e01{number}\"");
                if (number == 1) Set(json, "fonts/signs", "{ \"file\": \"plain.ttf\" }");
                if (number < 2) Set(json, "icons/font", number == 0 ? "\"plain\"" : "\"signs\"");
            });
        }
        themes.WriteSmall(Main, static json => { json.Clear(); json["format"] = 1; json["extends"] = "four"; });

        Theme theme = themes.Read();
        for (int i = 0; i < names.Length; i++)
        {
            int row = theme.StyleRow($"only-{names[i]}", out bool known);
            Assert.True(known);
            Assert.Equal((Hex($"#00000{i}"), Hex("#000003")), (theme.Ordinary.Look(row, StyleState.Rest).Fill.Color, theme.Ordinary.Look(row, StyleState.Hover).Fill.Color));
            Assert.Equal((3f, 7f), (theme.Ordinary.Look(row, StyleState.Rest).Gap, theme.Compact.Look(row, StyleState.Rest).Gap));
            Assert.Equal(0xE000 + i, theme.Letter($"only-{names[i]}"));
            Assert.Contains(theme.Pictures, picture => picture.Name == $"only-{names[i]}" && picture.Size == new Vector2(10 + i, 10));
        }
        StyleLook replaced = theme.Ordinary.Look(theme.StyleRow("everywhere", out _), StyleState.Rest);
        Assert.Equal((default, 2f), (replaced.Pad, replaced.Gap));
        Assert.Equal((0xE013, "signs"), (theme.Letter("everywhere"), theme.Fonts[theme.IconFont].Name));
    }

    [Theory]
    [InlineData("main", nameof(ThemeRefusal.ThemeCircle), "main")]
    [InlineData("back", nameof(ThemeRefusal.ThemeCircle), "back")]
    [InlineData("nobody", nameof(ThemeRefusal.ThemeUnknown), "main")]
    [InlineData("../back", nameof(ThemeRefusal.NameForm), "main")]
    [InlineData("/back", nameof(ThemeRefusal.NameForm), "main")]
    [InlineData("back/theme.json", nameof(ThemeRefusal.NameForm), "main")]
    [InlineData("Back", nameof(ThemeRefusal.NameForm), "main")]
    [InlineData("", nameof(ThemeRefusal.NameForm), "main")]
    public void A_theme_extends_only_a_registered_name_and_never_itself(string extends, string reason, string place)
    {
        using var themes = new ThemeFixture();
        themes.Offer("back");
        themes.WriteSmall("back", static json => json["extends"] = Main);
        themes.WriteSmall(Main, json => json["extends"] = extends);

        var refused = Assert.Throws<ThemeRefusedException>(() => themes.Read());
        Assert.Equal((reason, place, "extends"), (refused.Reason.ToString(), refused.Theme, refused.Part));
    }

    [Fact]
    public void A_name_keeps_its_number_and_an_unknown_one_takes_its_longest_known_part()
    {
        using ThemeFixture themes = Neutral();
        var notices = new List<ThemeNotice>();
        var styles = new ThemeStyles(themes.Read(findHiddenStates: true), notices.Add);
        StyleNumber known = styles.Style("button.primary"), part = styles.Style("button.primary.large.left"), none = styles.Style("nobody.at.all");
        TextNumber text = styles.Text("text.title.long"), noText = styles.Text("nobody");
        IconNumber icon = styles.Icon("close"), noIcon = styles.Icon("nobody");

        Assert.Equal(known, styles.Style("button.primary"));
        Assert.Equal(styles.Look(known, StyleState.Hover), styles.Look(part, StyleState.Hover));
        Assert.Equal(styles.Look(styles.Style("box"), StyleState.Rest), styles.Look(none, StyleState.Rest));
        Assert.Equal((26f, 16f), (styles.Look(text).Size, styles.Look(noText).Size));
        Assert.Equal((0xE001, Theme.NoLetter), (styles.Letter(icon), styles.Letter(noIcon)));
        styles.Style("nobody.at.all");
        Assert.Equal(
        [
            new(ThemeNoticeKind.StyleUnknown, Main, "button.primary.large.left"), new(ThemeNoticeKind.StyleUnknown, Main, "nobody.at.all"),
            new(ThemeNoticeKind.TextUnknown, Main, "text.title.long"), new(ThemeNoticeKind.TextUnknown, Main, "nobody"),
            new(ThemeNoticeKind.IconUnknown, Main, "nobody"),
        ], notices);

        JsonObject json = NeutralNode();
        Set(json, "styles/button.primary.large", "{ \"parent\": \"button.primary\", \"hover\": { \"fill\": \"#123456\" } }");
        Set(json, "styles/button.primary.bright", "{ \"parent\": \"button.primary\", \"rest\": { \"light\": \"glow\" } }");
        Set(json, "icons/names/nobody", "\"e004\"");
        Set(json, "icons/names/close", null);
        // Two texts more in front of the others give every text another row.
        var texts = new JsonObject { ["text.first"] = new JsonObject(), ["text.second"] = new JsonObject() };
        foreach ((string name, JsonNode? value) in json["texts"]!.AsObject()) texts[name] = value!.DeepClone();
        texts["text.title"]!["size"] = 30;
        json["texts"] = texts;
        themes.WriteTheme(json);
        notices.Clear();
        styles.Replace(themes.Read(findHiddenStates: true));
        styles.ReportNotices();
        Assert.Equal((30f, 16f), (styles.Look(text).Size, styles.Look(noText).Size));
        Assert.Equal(
        [
            new(ThemeNoticeKind.StateHidden, Main, "button.primary.bright", "light", "disabled"),
            new(ThemeNoticeKind.StyleUnknown, Main, "button.primary.large.left"), new(ThemeNoticeKind.StyleUnknown, Main, "nobody.at.all"),
            new(ThemeNoticeKind.TextUnknown, Main, "text.title.long"), new(ThemeNoticeKind.TextUnknown, Main, "nobody"),
            new(ThemeNoticeKind.IconUnknown, Main, "close"),
        ], notices);
        Assert.Equal(Hex("#123456"), styles.Look(part, StyleState.Hover).Fill.Color);
        Assert.Equal(Hex("#3a86c6"), styles.Look(known, StyleState.Hover).Fill.Color);
        Assert.Equal((0xE004, Theme.NoLetter), (styles.Letter(noIcon), styles.Letter(icon)));
    }

    [Fact]
    public void A_refused_theme_leaves_the_running_one_as_it_was()
    {
        using ThemeFixture themes = Neutral();
        var styles = new ThemeStyles(themes.Read(), null) { Compact = true };
        StyleNumber button = styles.Style("button");
        Theme before = styles.Theme;
        StyleLook look = styles.Look(button, StyleState.Rest);

        JsonObject json = NeutralNode();
        Set(json, "styles/button/rest/fill", "\"#123456\"");
        Set(json, "styles/bar/rest/fill", "\"$nobody\"");
        themes.WriteTheme(json);
        Assert.Throws<ThemeRefusedException>(() => styles.Replace(themes.Read()));
        Assert.Same(before, styles.Theme);
        Assert.Equal((look, true), (styles.Look(button, StyleState.Rest), styles.Compact));

        Set(json, "styles/bar/rest/fill", "\"#000000\"");
        themes.WriteTheme(json);
        styles.Replace(themes.Read());
        Assert.Equal((Hex("#123456"), look.Gap), (styles.Look(button, StyleState.Rest).Fill.Color, styles.Look(button, StyleState.Rest).Gap));
    }
}
