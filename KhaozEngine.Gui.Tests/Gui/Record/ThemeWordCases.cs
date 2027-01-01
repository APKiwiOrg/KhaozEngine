using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Imaging;

namespace KhaozEngine.Tests.Gui;

/// <summary>Theme files with a wrong word, a missing key, a circle or too much of something, and the place that the refusal names.</summary>
internal static class ThemeWordCases
{
    private static readonly string Letters = new('a', 65);
    private const string Signs = "_'.|-^jW~";

    private static readonly (string Way, string? Value)[] Words =
    [
        ("texts/text/font", null), ("texts/text/size", null), ("texts/text/line", null), ("texts/text/color", null),
        ("texts/text/shadow", """{"color":"#102030","spread":1}"""), ("texts/text/rest", "1"), ("texts/text/end", "\"cut\""), ("texts/text/end", "\"dots\""), ("texts/text/end", "\"none\""),
        ("texts/text/wrap", "false"), ("texts/text/wrap", "null"), ("texts/text/wrap", "1"), ("texts/text/outline", """{"width":1}"""), ("texts/text/outline", """{"color":"#102030"}"""),
        ("styles/a/rest/fill", """{"from":"top"}"""), ("styles/a/rest/fill", """{"stops":[[0,"#102030"],[1,"#203040"]]}"""), ("styles/a/rest/fill", "\"#10203q\""), ("styles/a/rest/fill", "\"#1020 0\""),
        ("styles/a/rest/fill", """{"from":"top","stops":{"a":1,"b":1,"c":1,"d":1,"e":1,"f":1,"g":1,"h":1,"i":1}}"""), ("styles/a/rest/fill", """{"from":"top","stops":[[0],[1,"#203040"]]}"""), ("styles/a/rest/fill", """{"from":"top","stops":[[0,"#102030",1],[1,"#203040"]]}"""),
        ("styles/a/rest/border", """{"color":"#102030"}"""), ("styles/a/rest/border", """{"width":1}"""), ("styles/a/rest/border", """{"width":1,"color":"#102030","sides":[]}"""),
        ("styles/a/rest/border", """{"width":1,"color":"#102030","sides":["top","right","bottom","left","top"]}"""), ("styles/a/rest/shadow", """{"soft":1}"""),
        ("styles/a/rest/picture", """{"at":"top"}"""), ("styles/a/rest/picture", """{"name":"p","at":"bottom.right"}"""), ("styles/a/rest/picture", """{"name":"p","at":"bottom.left"}"""), ("styles/a/rest/picture", """{"name":"p","at":"nowhere"}"""),
        ("styles/a/pulse", """{"high":1,"time":900}"""), ("styles/a/pulse", """{"low":0,"time":900}"""), ("styles/a/pulse", """{"low":0,"high":1}"""), ("styles/a/pulse", "\"none\""),
        ("styles/a/hover/rest", "1"), ("styles/a/rest/hover", "1"), ("sizes/hover", "\"$nobody\""), ("sizes/one", """{"hover":1}"""), ("colors/one", "\"$nobody\""),
        ("styles//radius", "1"), ("styles/" + Letters[..64] + "/radius", "1"), ("styles/" + Letters + "/radius", "1"), ("styles/a~ /radius", "1"), ("styles/a..b/radius", "1"), ("styles/.a/radius", "1"), ("styles/a./radius", "1"), ("sizes/one", "\"$\""), ("sizes/one", "\"$" + Letters[..64] + "\""), ("sizes/one", "\"$" + Letters + "\""), ("extends", "\"\""), ("extends", "\"" + Letters[..64] + "\""), ("extends", "\"" + Letters + "\""), ("styles/a/parent", "\"" + Letters[..64] + "\""), ("styles/a/parent", "\"" + Letters + "\""),
        ("pictures/p/middle", "\"stretch\""), ("pictures/p/middle", "\"repeat\""), ("pictures/p/middle", "\"none\""), ("icons/names/mark", "\"00 1\""),
    ];

    private static void Try(StringBuilder output, ThemeFixture fixture, Action<JsonObject> change)
    {
        try
        {
            fixture.ReadSmall(change);
            output.Append("\ttaken\n");
        }
        catch (ThemeRefusedException error)
        {
            output.Append('\n');
            ThemeReaderRecordTests.WriteRefusal(output, error);
        }
    }

    private static ThemeFixture Small()
    {
        var fixture = new ThemeFixture();
        fixture.WriteSmall(ThemeFixture.Main, _ => { });
        fixture.WritePicture("p.png", 9, 6);
        return fixture;
    }

    private static void Wrong(StringBuilder output)
    {
        using ThemeFixture fixture = Small();
        foreach (var (way, value) in Words)
        {
            output.Append(way).Append('\t').Append(value);
            Try(output, fixture, json =>
            {
                ThemeFixture.Set(json, "pictures/p", """{"file":"p.png","density":1,"parts":3,"cut":[3,0,3,0]}""");
                ThemeFixture.Set(json, way, value);
            });
        }
        foreach (string at in (string[])["top.left", "top", "left"])
            for (int side = 0; side < 4; side++)
            {
                string over = string.Join(',', Enumerable.Range(0, 4).Select(i => i == side ? "3" : "0"));
                output.Append(at).Append('\t').Append(over);
                Try(output, fixture, json =>
                {
                    ThemeFixture.Set(json, "pictures/p", """{"file":"p.png","density":1,"parts":9,"cut":[3,1,3,1]}""");
                    ThemeFixture.Set(json, "styles/a/rest/picture", $$"""{"name":"p","at":"{{at}}","over":[{{over}}]}""");
                });
            }
    }

    private static void Circles(StringBuilder output)
    {
        using ThemeFixture fixture = Small();
        foreach (string part in (string[])["sizes", "colors"])
        foreach (int length in (int[])[1, 2, 3, 8, 9])
        foreach (int back in (int[])[-1, 0, 1])
        {
            bool closed = back >= 0;
            if (back >= length) continue;
            output.Append(CultureInfo.InvariantCulture, $"{part}\t{length}\tback to {back}");
            Try(output, fixture, json =>
            {
                for (int i = 0; i < length; i++) ThemeFixture.Set(json, FormattableString.Invariant($"{part}/n{i}"), FormattableString.Invariant($"\"$n{(closed && i + 1 == length ? back : i + 1)}\""));
                if (!closed) ThemeFixture.Set(json, FormattableString.Invariant($"{part}/n{length}"), part == "sizes" ? "1" : "\"#102030\"");
            });
        }
    }

    private static void Texts(StringBuilder output)
    {
        foreach (int depth in (int[])[14, 15, 16, 17, 70])
        foreach (var (open, close) in new[] { ("{\"a\":", "}"), ("[", "]") })
        {
            string text = string.Concat(Enumerable.Repeat(open, depth)) + "1" + string.Concat(Enumerable.Repeat(close, depth));
            output.Append(CultureInfo.InvariantCulture, $"deep={depth}{close}\n");
            Parse(output, text);
        }
        foreach (string text in (string[])["{\n  \"format\": 1,\n    bad\n}", "{ bad", "{\n\"a\": 1,,", ""])
        {
            output.Append("text=").Append(JsonValue.Create(text)!.ToJsonString()).Append('\n');
            Parse(output, text);
        }

        static void Parse(StringBuilder output, string text)
        {
            try { ThemeJson.Parse(Encoding.UTF8.GetBytes(text), new ThemePlace(ThemeFixture.Main)).Dispose(); }
            catch (ThemeRefusedException error) { ThemeReaderRecordTests.WriteRefusal(output, error); }
        }
    }

    private static void Paths(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteFile(".hidden.bin", new byte[4]);
        fixture.WriteFile("held.bin", new byte[4]);
        fixture.WriteFile("large.bin", new byte[(1 << 20) + 1]);
        var folder = new ThemeFolder(ThemeFixture.Main, fixture.Folder());
        foreach (string path in (string[])["com1.png", "comx.png", "LPT9", "lptx.a", "abc1.png", "con", "prn.a", "Aux", "nul.txt", "conx", ".con", "a.con", ".hidden.bin", "large.bin"])
        {
            output.Append("path=").Append(path).Append('\t');
            try { output.Append(folder.Find(path, ThemeLimit.PictureBytes, new(ThemeFixture.Main)).ReadAll().Length.ToString(CultureInfo.InvariantCulture)).Append('\n'); }
            catch (ThemeRefusedException error) { ThemeReaderRecordTests.WriteRefusal(output, error); }
        }
        var gone = new List<ThemeFileStamp>();
        output.Append("no folder=").Append(ThemeFileCases.Refused(() => new ThemeFolder(ThemeFixture.Main, Path.Combine(fixture.Root, "nowhere")).Find("a.bin", ThemeLimit.PictureBytes, new(ThemeFixture.Main), gone)))
            .Append(CultureInfo.InvariantCulture, $",{gone.Count}\n");
        ThemeFile held = folder.Find("held.bin", ThemeLimit.PictureBytes, new(ThemeFixture.Main));
        output.Append("other root=").Append(held.HasSamePath(new ThemeFolder(ThemeFixture.Main, fixture.Folder()).Find("held.bin", ThemeLimit.PictureBytes, new(ThemeFixture.Main))));
        fixture.WriteFile("held.bin", new byte[4], "other");
        output.Append(',').Append(held.HasSamePath(new ThemeFolder(ThemeFixture.Main, fixture.Folder("other")).Find("held.bin", ThemeLimit.PictureBytes, new(ThemeFixture.Main)))).Append('\n');
        using (new FileStream(Path.Combine(fixture.Folder(), "held.bin"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            output.Append("held=");
            try { output.Append(held.ReadAll().Length); }
            catch (ThemeRefusedException error) { ThemeReaderRecordTests.WriteRefusal(output, error); }
        }
        using (new FileStream(Path.Combine(fixture.Folder(), "held.bin"), FileMode.Open, FileAccess.Read, FileShare.Read))
            output.Append(CultureInfo.InvariantCulture, $"read by two={held.ReadAll().Length}\n");
        foreach (ThemeLimit limit in Enum.GetValues<ThemeLimit>())
            output.Append(CultureInfo.InvariantCulture, $"limit={limit}\t{ThemeLimits.Maximum(limit)}\n");
        try { ThemeFile.CheckLength(long.MaxValue, ThemeLimit.FontBytes, "deep/a.ttf", new(ThemeFixture.Main)); }
        catch (ThemeRefusedException error) { ThemeReaderRecordTests.WriteRefusal(output, error); }
    }

    private static void Together(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        fixture.Offer("other");
        foreach (var (part, each) in new[] { ("fonts", 4), ("fonts", 5), ("pictures", 250), ("pictures", 251) })
        {
            foreach (string theme in (string[])[ThemeFixture.Main, "other"])
                fixture.WriteSmall(theme, json =>
                {
                    if (theme == ThemeFixture.Main) ThemeFixture.Set(json, "extends", "\"other\"");
                    for (int i = part == "fonts" && theme == "other" ? 1 : 0; i < each; i++) ThemeFixture.Set(json, FormattableString.Invariant($"{part}/{theme}{i}"), """{"file":"plain.ttf"}""");
                });
            output.Append(CultureInfo.InvariantCulture, $"together={part}\t{each}\n");
            try { output.Append(ThemeStack.Read(fixture.Library, ThemeFixture.Main).Fonts.Count.ToString(CultureInfo.InvariantCulture)).Append('\n'); }
            catch (ThemeRefusedException error) { ThemeReaderRecordTests.WriteRefusal(output, error); }
        }
    }

    private static void Hidden(StringBuilder output)
    {
        using ThemeFixture fixture = Small();
        foreach (bool find in (bool[])[false, true])
        {
            Theme theme = fixture.ReadSmall(json =>
            {
                ThemeFixture.Set(json, "pictures/p", """{"file":"p.png","density":1}""");
                foreach (string layer in (string[])["fill", "picture", "cover", "light"])
                {
                    string value = layer == "fill" ? "\"#102030\"" : "\"p\"";
                    ThemeFixture.Set(json, "styles/above/hover/" + layer, value);
                    ThemeFixture.Set(json, "styles/above/parent", "\"box\"");
                    ThemeFixture.Set(json, "styles/" + layer + "/parent", "\"above\"");
                    ThemeFixture.Set(json, "styles/" + layer + "/rest/" + layer, value);
                }
            }, find);
            output.Append("notices=").AppendJoin(';', theme.Notices.Select(notice => $"{notice.Kind} {notice.Name} {notice.Layer} {notice.State}")).Append('\n');
            fixture.WriteSmall(ThemeFixture.Main, json =>
            {
                ThemeFixture.Set(json, "styles/above/hover/fill", "\"#102030\"");
                ThemeFixture.Set(json, "styles/b/parent", "\"above\"");
                ThemeFixture.Set(json, "styles/b/rest/fill", "\"#203040\"");
            });
            output.Append("notices of its files=").Append(ThemeReader.Read(fixture.Library, ThemeFixture.Main, find).Notices.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
    }

    private static void Replaced(StringBuilder output)
    {
        using ThemeFixture fixture = Small();
        Theme Lettered(string letter, string other) => fixture.ReadSmall(json =>
        {
            ThemeFixture.Set(json, "icons/font", "\"plain\"");
            ThemeFixture.Set(json, "icons/names/mark", $"\"{letter}\"");
            ThemeFixture.Set(json, "icons/names/gear", $"\"{other}\"");
            ThemeFixture.Set(json, $"styles/{other}/radius", "1");
            ThemeFixture.Set(json, "styles/z/radius", "2");
            ThemeFixture.Set(json, $"texts/{other}/parent", "\"text\"");
            ThemeFixture.Set(json, "texts/z/parent", "\"text\"");
        });
        var styles = new ThemeStyles(Lettered("0041", "0042"), null);
        void Show() => output.Append("numbers=").AppendJoin(',', styles.Letter(styles.Icon("mark")), styles.Letter(styles.Icon("gear")), styles.Look(styles.Style("z"), StyleState.Rest).Radius.TopLeft, styles.Row(styles.Text("z"))).Append('\n');
        Show();
        styles.Replace(Lettered("0043", "0044"));
        Show();
    }

    private static void Images(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteRenderableFont();
        fixture.WriteTheme(Theme());
        var rgba = new byte[30 * 30 * 4];
        for (int at = 0; at < rgba.Length; at++) rgba[at] = (byte)(at * 31 + at / 120 * 7);
        foreach (string name in (string[])["a", "b", "c"]) fixture.WriteFile(name + ".png", PngWriter.Encode(rgba, 30, 30));
        fixture.WriteFile("cut.png", PngWriter.Encode(rgba.AsSpan(0, 6 * 5 * 4), 6, 5));
        using (PreparedTheme prepared = fixture.Prepare(keepImages: true))
        {
            output.Append("pages=1\n");
            ThemeAtlasRecordTests.WriteAtlas(output, prepared.Atlas, crop: false);
            output.Append("small pages\n");
            ThemeAtlasRecordTests.WriteAtlas(output, ThemeAtlasData.Build(prepared.Theme, 1, 128), crop: false);
            foreach (string name in (string[])["a", "b", "c", "cut"]) fixture.WriteFile(name + ".png", "gone"u8);
            output.Append("pages=2\n");
            using ThemeFonts fonts = prepared.TakeFonts();
            output.Append("centres=").AppendJoin(',', Signs.Select(sign => RecordBits.Float(fonts.IconCentre(sign).X) + "/" + RecordBits.Float(fonts.IconCentre(sign).Y))).Append('\n');
            using PreparedTheme larger = PreparedTheme.Rescale(prepared.Theme, 2, prepared.Stamps, fonts, prepared.Sources!);
            ThemeAtlasRecordTests.WriteAtlas(output, larger.Atlas, crop: false);
        }

        static JsonObject Theme()
        {
            JsonObject json = ThemeFixture.SmallNode();
            ThemeFixture.Set(json, "icons/font", "\"plain\"");
            foreach (char sign in Signs) ThemeFixture.Set(json, FormattableString.Invariant($"icons/names/s{(int)sign}"), FormattableString.Invariant($"\"{(int)sign:x4}\""));
            foreach (string name in (string[])["a", "b", "c"]) ThemeFixture.Set(json, "pictures/" + name, $$"""{"file":"{{name}}.png","density":1}""");
            ThemeFixture.Set(json, "pictures/cut", """{"file":"cut.png","density":2,"cut":[1,0.5,0.5,1]}""");
            return json;
        }
    }

    internal static IEnumerable<(string, Action<StringBuilder>)> All =>
    [
        ("words that a theme may not hold", Wrong), ("names that lead to names", Circles), ("texts that are no JSON or too deep", Texts), ("paths of devices, held files and limits", Paths),
        ("themes that are too large together", Together), ("states that a style hides", Hidden), ("names that outlive their theme", Replaced), ("pictures that grow a page and stay when their files go", Images),
    ];
}
