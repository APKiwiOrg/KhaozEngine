using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.Gui.Styles;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeLimitTests
{
    public static TheoryData<string> All() => new(Enum.GetNames<ThemeLimit>());

    [Theory]
    [MemberData(nameof(All))]
    public void A_limit_holds_at_its_value_and_refuses_one_above_it(string name)
    {
        var limit = Enum.Parse<ThemeLimit>(name);
        int maximum = ThemeLimits.Maximum(limit);
        using var themes = new ThemeFixture();

        Write(themes, limit, maximum);
        // No key of the form lies as deep as the limit, so at the limit another rule speaks.
        if (limit == ThemeLimit.JsonDepth) Assert.Equal(ThemeRefusal.KeyUnknown, Refused(themes).Reason);
        else Assert.Equal(Main, themes.Read().Name);

        Write(themes, limit, maximum + 1);
        ThemeRefusedException refused = Refused(themes);
        Assert.Equal((ThemeRefusal.LimitPassed, limit, maximum, maximum + 1), (refused.Reason, refused.Limit, refused.Maximum, refused.Found));
    }

    [Fact]
    public void The_entries_of_all_themes_together_stay_within_the_limits()
    {
        using var themes = new ThemeFixture();
        themes.Offer("base");
        themes.WriteSmall("base", static json => Entries(json, "styles", "a", 500, "{}"));
        themes.WriteSmall(Main, static json =>
        {
            json["extends"] = "base";
            Entries(json, "styles", "b", 500, "{}");
        });

        // The two roots stand in both files and count once.
        ThemeRefusedException refused = Refused(themes);
        Assert.Equal((ThemeLimit.Styles, 1_002), (refused.Limit, refused.Found));
    }

    private static ThemeRefusedException Refused(ThemeFixture themes) => Assert.Throws<ThemeRefusedException>(() => themes.Read());

    private static void Write(ThemeFixture themes, ThemeLimit limit, int count)
    {
        switch (limit)
        {
            case ThemeLimit.ThemeBytes:
                themes.WriteSmall(Main, static _ => { });
                themes.WriteFile("theme.json", Encoding.UTF8.GetBytes(SmallNode().ToJsonString().PadRight(count)));
                break;
            case ThemeLimit.JsonDepth:
                themes.WriteSmall(Main, json => Set(json, "deep", new string('[', count - 1) + new string(']', count - 1)));
                break;
            case ThemeLimit.NameLength:
                themes.WriteSmall(Main, json => Set(json, "colors/" + new string('a', count), "\"#ffffff\""));
                break;
            case ThemeLimit.PathLength:
                WriteFontAt(themes, string.Join('/', Enumerable.Repeat(new string('a', 49), 3)) + "/" + new string('a', count - 150));
                break;
            case ThemeLimit.PathParts:
                WriteFontAt(themes, string.Concat(Enumerable.Repeat("a/", count - 1)) + "b");
                break;
            case ThemeLimit.ExtendsInARow:
                string next = "";
                for (int i = count; i > 0; i--)
                {
                    string theme = $"below-{count}-{i}", extends = next;
                    themes.Offer(theme);
                    themes.WriteSmall(theme, json => { if (extends.Length > 0) json["extends"] = extends; });
                    next = theme;
                }
                themes.WriteSmall(Main, json => json["extends"] = next);
                break;
            case ThemeLimit.Styles:
                themes.WriteSmall(Main, json =>
                {
                    Entries(json, "styles", "a", count / 2 - 1, "{}");
                    Entries(json, "texts", "a", count - count / 2 - 1, "{}");
                });
                break;
            case ThemeLimit.ParentsInARow:
                themes.WriteSmall(Main, json =>
                {
                    for (int i = 1; i <= count; i++) Set(json, $"styles/a{i}/parent", i == 1 ? "\"box\"" : $"\"a{i - 1}\"");
                });
                break;
            case ThemeLimit.AliasesInARow:
                themes.WriteSmall(Main, json =>
                {
                    Set(json, "sizes/a0", "1");
                    for (int i = 1; i <= count; i++) Set(json, $"sizes/a{i}", $"\"$a{i - 1}\"");
                });
                break;
            case ThemeLimit.Fonts:
                themes.WriteSmall(Main, json => Entries(json, "fonts", "a", count - 1, "{ \"file\": \"plain.ttf\" }"));
                break;
            case ThemeLimit.FontBytes:
                themes.WriteSmall(Main, static _ => { });
                Resize(themes, "plain.ttf", count);
                break;
            case ThemeLimit.Pictures:
                WritePictures(themes, count, 1, 1);
                break;
            case ThemeLimit.PictureBytes:
                WritePictures(themes, 1, 16, 16);
                Resize(themes, "it.png", count);
                break;
            case ThemeLimit.PictureSide:
                WritePictures(themes, 1, 1, count);
                break;
            case ThemeLimit.PicturePixels:
                WritePictures(themes, 4, 4_000, 4_000, json =>
                {
                    if (count > 4 * 4_000 * 4_000) Set(json, "pictures/last", "{ \"file\": \"last.png\" }");
                });
                themes.WritePicture("last.png", 1, 1);
                break;
            case ThemeLimit.GradientStops:
                themes.WriteSmall(Main, json => Set(json, "styles/box/rest/fill",
                    $"{{ \"from\": \"left\", \"stops\": [{string.Join(", ", Enumerable.Range(0, count).Select(static i => $"[0.{i}, \"#ffffff\"]"))}] }}"));
                break;
            case ThemeLimit.ShadowsInALayer:
                themes.WriteSmall(Main, json => Set(json, "styles/box/rest/inner", Repeated("{ \"color\": \"#ffffff\" }", count)));
                break;
            case ThemeLimit.PicturesInALayer:
                WritePictures(themes, 1, 16, 16, json => Set(json, "styles/box/rest/light", Repeated("\"a1\"", count)));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(limit), limit, "A limit without a row.");
        }
    }

    private static void WriteFontAt(ThemeFixture themes, string path)
    {
        themes.WriteFile(path, "font"u8);
        themes.WriteSmall(Main, json => json["fonts"]!["plain"]!["file"] = path);
    }

    private static void WritePictures(ThemeFixture themes, int count, int width, int height, Action<JsonObject>? change = null)
    {
        themes.WritePicture("it.png", width, height);
        themes.WriteSmall(Main, json =>
        {
            Entries(json, "pictures", "a", count, "{ \"file\": \"it.png\" }");
            change?.Invoke(json);
        });
    }

    private static void Entries(JsonObject json, string part, string name, int count, string value)
    {
        for (int i = 1; i <= count; i++) Set(json, $"{part}/{name}{i}", value);
    }

    private static string Repeated(string value, int count) => $"[{string.Join(", ", Enumerable.Repeat(value, count))}]";

    private static void Resize(ThemeFixture themes, string path, long length)
    {
        using FileStream stream = File.OpenWrite(Path.Combine(themes.Folder(), path));
        stream.SetLength(length);
    }
}
