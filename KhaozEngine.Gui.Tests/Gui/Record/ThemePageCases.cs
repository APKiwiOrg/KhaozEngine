using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Imaging;
using KhaozEngine.Render2D;

namespace KhaozEngine.Tests.Gui;

/// <summary>How pictures share the pages of an atlas.</summary>
internal static class ThemePageCases
{
    private static string Text(ThemeAtlasRect rect) => FormattableString.Invariant($"{rect.X},{rect.Y},{rect.Width},{rect.Height}");

    private static void Placing(StringBuilder output)
    {
        foreach (int side in (int[])[20, 48, 100, 128, 256])
        {
            var page = new ThemeAtlasPage(side);
            uint seed = (uint)side;
            int Next(int range) => (int)((seed = seed * 1_664_525 + 1_013_904_223) >> 16) % range;
            for (int step = 0; step < 40; step++)
            {
                var cards = new ThemeAtlasRect[1 + Next(3)];
                for (int i = 0; i < cards.Length; i++) cards[i] = new(0, 0, 1 + Next(step < 20 ? 23 : 9), 1 + Next(step % 3 == 0 ? 40 : 12));
                var places = new ThemeAtlasRect[cards.Length];
                bool grow = step % 4 != 1;
                int budget = step % 5 == 2 ? Next(900) : step % 5 == 4 ? 0 : int.MaxValue;
                bool placed = page.TryPlace(cards, places, grow, budget);
                output.Append("place=").Append(placed ? string.Join(' ', places.Select(Text)) : "none")
                    .Append(CultureInfo.InvariantCulture, $"\tpage={page.Width},{page.Height}\n");
            }
        }
    }

    private static void Budget(StringBuilder output)
    {
        foreach (int budget in (int[])[0, 89, 90, 91, 149, 150, 151, 239, 240, 241])
        {
            var page = new ThemeAtlasPage(64);
            var places = new ThemeAtlasRect[1];
            page.TryPlace([new(0, 0, 10, 15)], places, grow: true);
            bool second = page.TryPlace([new(0, 0, 9, 10)], places, grow: true, budget);
            output.Append(CultureInfo.InvariantCulture, $"budget={budget}\tsecond={second}\tpage={page.Width},{page.Height}");
            bool third = page.TryPlace([new(0, 0, 12, 16)], places, grow: true);
            output.Append(CultureInfo.InvariantCulture, $"\tthird={third} {Text(places[0])}\tpage={page.Width},{page.Height}\n");
        }
    }

    /// <summary>A theme whose styles join pictures of one shape in every pair of states, on every layer and in the small sizes only.</summary>
    private static ThemeFixture Joined()
    {
        var fixture = new ThemeFixture();
        fixture.WriteSmall(ThemeFixture.Main, json =>
        {
            ThemeFixture.Set(json, "sizes/one", "1");
            ThemeFixture.Set(json, "sizes/compact/one", "2");
            string[] states = ["rest", "hover", "pressed", "selected", "disabled", "focus"], layers = ["picture", "cover", "light"];
            int at = 0;
            string Add(int width, int height, int count = 1)
            {
                string name = FormattableString.Invariant($"p{at++}");
                fixture.WriteFile(name + ".png", PngWriter.Encode(new byte[width * height * 4], width, height));
                ThemeFixture.Set(json, "pictures/" + name, count == 1 ? $$"""{"file":"{{name}}.png","density":1}""" :
                    FormattableString.Invariant($$$"""{"file":"{{{name}}}.png","density":1,"frames":{"count":{{{count}}},"columns":1,"per.second":2}}"""));
                return name;
            }
            for (int from = 0; from < states.Length; from++)
            for (int to = from + 1; to < states.Length; to++)
            {
                string layer = layers[(from + to) % 3], style = FormattableString.Invariant($"s{from}{to}");
                int width = 3 + from * 2, height = 4 + to * 3;
                foreach (string state in states)
                    ThemeFixture.Set(json, $"styles/{style}/{state}", $$"""{"{{layer}}":"none"}""");
                ThemeFixture.Set(json, $"styles/{style}/{states[from]}/{layer}", $"\"{Add(width, height)}\"");
                ThemeFixture.Set(json, $"styles/{style}/{states[to]}/{layer}", $"\"{Add(width, height)}\"");
            }
            string small = Add(21, 5), smaller = Add(21, 5);
            ThemeFixture.Set(json, "styles/small/rest/cover", $$"""{"name":"{{small}}","over":["$one",0,0,0]}""");
            ThemeFixture.Set(json, "styles/small/hover/cover", $$"""{"name":"{{smaller}}","over":[2,0,0,0]}""");
            string large = Add(23, 5), larger = Add(23, 5);
            ThemeFixture.Set(json, "styles/large/rest/cover", $$"""{"name":"{{large}}","over":["$one",0,0,0]}""");
            ThemeFixture.Set(json, "styles/large/hover/cover", $$"""{"name":"{{larger}}","over":[1,0,0,0]}""");
            string first = Add(9, 24, 3), second = Add(9, 24, 3), third = Add(9, 24, 3), fourth = Add(9, 24, 3);
            ThemeFixture.Set(json, "styles/chain.a/rest/picture", $$"""["{{first}}","{{second}}"]""");
            ThemeFixture.Set(json, "styles/chain.a/hover/picture", $$"""["{{second}}","{{third}}"]""");
            ThemeFixture.Set(json, "styles/chain.b/rest/light", $"\"{fourth}\"");
            ThemeFixture.Set(json, "styles/chain.b/selected/light", $"\"{first}\"");
            Add(61, 2);
            Add(2, 61);
            Add(40, 40);
        });
        return fixture;
    }

    private static void Groups(StringBuilder output)
    {
        using var fixture = Joined();
        Theme theme = fixture.Read();
        Show(theme);
        using var small = new ThemeFixture();
        small.WriteSmall(ThemeFixture.Main, _ => { });
        small.WritePicture("a.png", 5, 6);
        Show(small.ReadSmall(json =>
        {
            foreach (var (name, state) in new[] { ("a", "rest"), ("b", "hover") })
            {
                ThemeFixture.Set(json, "pictures/" + name, """{"file":"a.png"}""");
                ThemeFixture.Set(json, $"styles/box/{state}/picture", $"\"{name}\"");
            }
        }));

        void Show(Theme theme)
        {
            foreach (var group in new ThemeAtlasGroups(theme).Groups())
                output.Append("group=").AppendJoin(',', group.Select(index => theme.Pictures[index].Name)).Append('\n');
        }
    }

    private static void Pages(StringBuilder output)
    {
        using var fixture = Joined();
        Theme theme = fixture.Read();
        foreach (var (factor, side) in new[] { (1f, 8192), (1f, 63), (1f, 64), (1.5f, 72), (2f, 64), (2.5f, 128), (1f, 62), (.5f, 33) })
        {
            output.Append(CultureInfo.InvariantCulture, $"pages={factor},{side}\n");
            Build(output, theme, factor, side);
        }
    }

    private static void Build(StringBuilder output, Theme theme, float factor, int side)
    {
        try { ThemeAtlasRecordTests.WriteAtlas(output, ThemeAtlasData.Build(theme, factor, side), crop: false); }
        catch (ThemeRefusedException error) { ThemeReaderRecordTests.WriteRefusal(output, error); }
    }

    private static void Detail(StringBuilder output)
    {
        using var fixture = new CanvasRecordFixture().WithDetail();
        Theme theme = fixture.Theme.Read(CanvasRecordFixture.Detail);
        foreach (float factor in (float[])[1, 1.25f, 2.5f])
        {
            output.Append(CultureInfo.InvariantCulture, $"pages={factor}\n");
            Build(output, theme, factor, 128);
        }
        ThemeAtlasData atlas = ThemeAtlasData.Build(theme, 1);
        foreach (ThemeAtlasImage image in atlas.Images)
        foreach (double time in (double[])[0, 249, 250, 999.5, 1000, 1249, 1250, 1251, 3_600_250])
            output.Append(CultureInfo.InvariantCulture, $"frame={image.Picture.Name},{time}\t")
                .Append(Array.IndexOf(image.Frames, image.Frame(time, steady: false))).Append(',').Append(Array.IndexOf(image.Frames, image.Frame(time, steady: true))).Append('\n');
    }

    private static void Kept(StringBuilder output)
    {
        using var fixture = new CanvasRecordFixture();
        Theme theme = fixture.Theme.Read();
        var sources = new ImageRgba[theme.Pictures.Length];
        ThemeAtlasData.Build(theme, 1, sources: sources);
        output.Append("kept=").AppendJoin(',', sources.Select(source => source.Pixels?.Length ?? 0)).Append('\n');
        foreach (ThemePicture picture in theme.Pictures) fixture.Theme.WriteFile(picture.File.RelativePath, "gone"u8);
        ThemeAtlasData again = ThemeAtlasData.Build(theme, 1.5f, sources: sources);
        ThemeAtlasRecordTests.WriteAtlas(output, again, crop: false);
    }

    private static void Forms(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        uint seed = 7;
        int Next(int range) => (int)((seed = seed * 1_664_525 + 1_013_904_223) >> 16) % range;
        string Sides(params double[] of) => "[" + string.Join(',', Enumerable.Range(0, 4).Select(_ => of[Next(of.Length)].ToString(CultureInfo.InvariantCulture))) + "]";
        for (int i = 0; i < 90; i++)
        {
            int across = 1 + Next(13), down = 1 + Next(11), columns = 1 + Next(2), rows = 1 + Next(2), width = across * columns, height = down * rows;
            var rgba = new byte[width * height * 4];
            for (int at = 0; at < rgba.Length; at++) rgba[at] = (byte)Next(256);
            fixture.WriteFile("a.png", PngWriter.Encode(rgba, width, height));
            string parts = new[] { "1", "3", "9", "9" }[Next(4)], density = new[] { "1", "0.5", "2", "1.3" }[Next(4)];
            string picture = $$"""{"file":"a.png","density":{{density}}""";
            if (parts != "1" && Next(6) != 0) picture += $$""","parts":{{parts}},"cut":{{(parts == "3" ? Next(2) == 0 ? $"[{1 + Next(4)},0,{1 + Next(3)},0]" : $"[0,{1 + Next(4)},0,{1 + Next(3)}]" : Sides(0, 1, 2, 1.5, 3, 4))}}""";
            if (Next(3) != 0) picture += $",\"over\":{Sides(0, 0, 1, .5, 2)}";
            if (parts != "1" && Next(3) == 0) picture += ",\"middle\":\"repeat\"";
            if (columns * rows > 1) picture += FormattableString.Invariant($$$""","frames":{"count":{{{columns * rows}}},"columns":{{{columns}}},"per.second":3}""");
            picture += "}";
            if (i == 0) fixture.WriteSmall(ThemeFixture.Main, _ => { });
            output.Append("form=").Append(picture).Append(CultureInfo.InvariantCulture, $"\t{width}x{height}\n");
            try
            {
                Theme theme = fixture.ReadSmall(json => ThemeFixture.Set(json, "pictures/a", picture));
                ThemePicture read = theme.Pictures[0];
                output.Append("size=").Append(RecordBits.Float(read.Size.X)).Append(',').Append(RecordBits.Float(read.Size.Y)).Append('\t').Append(read.Direction).Append('\n');
                foreach (var (factor, side) in new[] { (1f, 8192), (.4f + Next(20) * .1f, 8192), (6f, 40) }) Build(output, theme, factor, side);
            }
            catch (ThemeRefusedException error) { ThemeReaderRecordTests.WriteRefusal(output, error); }
        }
    }

    private static void Shared(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        var rgba = new byte[24 * 8 * 4];
        for (int at = 0; at < rgba.Length; at++) rgba[at] = (byte)(at * 37 + at / 96 * 11);
        fixture.WriteFile("a.png", PngWriter.Encode(rgba, 24, 8));
        fixture.WriteFile("b.png", PngWriter.Encode(rgba.AsSpan(0, 4 * 4 * 4), 4, 4));
        fixture.WriteFile("c.png", PngWriter.Encode(rgba.AsSpan(0, 20 * 6 * 4), 20, 6));
        fixture.WriteFile("d.png", PngWriter.Encode(rgba.AsSpan(0, 8 * 11 * 4), 8, 11));
        fixture.WriteFile("e.png", PngWriter.Encode(rgba.AsSpan(0, 3 * 4 * 4), 3, 4));
        fixture.WriteSmall(ThemeFixture.Main, json =>
        {
            foreach (string name in (string[])["one", "two", "three", "four"]) ThemeFixture.Set(json, "pictures/" + name, """{"file":"a.png","density":1,"frames":{"count":3,"columns":3,"per.second":2}}""");
            foreach (var (name, cut) in new[] { ("near", "[2,2,0,0]"), ("far", "[0,0,2,2]"), ("between", "[1,1,1,1]") }) ThemeFixture.Set(json, "pictures/" + name, $$"""{"file":"b.png","density":2,"parts":9,"cut":{{cut}}}""");
            ThemeFixture.Set(json, "pictures/wide", """{"file":"c.png","density":1}""");
            ThemeFixture.Set(json, "pictures/gone", """{"file":"d.png","density":1,"parts":9,"cut":[5,7,0,0],"over":[0,0,4,6],"middle":"repeat"}""");
            ThemeFixture.Set(json, "pictures/lapped", """{"file":"c.png","density":1,"parts":9,"cut":[8.0009,2.0009,12,4]}""");
            ThemeFixture.Set(json, "pictures/shut", """{"file":"e.png","density":0.25,"parts":9,"cut":[12,16,0,0],"over":[10.2,13.6,0,0]}""");
        });
        Theme theme = ThemeReader.Read(fixture.Library, ThemeFixture.Main);
        foreach (var (factor, side) in new[] { (1f, 8192), (.2f, 8192), (.1f, 8192), (1f, 44) })
        {
            output.Append(CultureInfo.InvariantCulture, $"pages={factor},{side}\n");
            Build(output, theme, factor, side);
        }
    }

    private static void Limits(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        void Try(string name, int count, int side, bool joined)
        {
            string[] states = ["rest", "hover", "pressed", "selected", "disabled"];
            fixture.WriteSmall(ThemeFixture.Main, json =>
            {
                for (int i = 0; i < count; i++)
                {
                    string picture = FormattableString.Invariant($"p{i}");
                    fixture.WritePicture(picture + ".png", side, side);
                    ThemeFixture.Set(json, "pictures/" + picture, $$"""{"file":"{{picture}}.png","density":1}""");
                    if (joined) ThemeFixture.Set(json, FormattableString.Invariant($"styles/s{i / 5}/{states[i % 5]}/picture"), $"\"{picture}\"");
                }
            });
            output.Append("limit=").Append(name).Append('\n');
            try { ThemeAtlasData.Build(fixture.Read(), 2); }
            catch (ThemeRefusedException error) { ThemeReaderRecordTests.WriteRefusal(output, error); }
        }
        void Sides(string name, float factor, int side, params (int Width, int Height, double Density)[] pictures) => Moving(name, factor, side, "", pictures);
        void Moving(string name, float factor, int side, string frames, (int Width, int Height, double Density)[] pictures)
        {
            fixture.WriteSmall(ThemeFixture.Main, json =>
            {
                for (int i = 0; i < pictures.Length; i++)
                {
                    string picture = FormattableString.Invariant($"p{i}");
                    fixture.WritePicture(picture + ".png", pictures[i].Width, pictures[i].Height);
                    ThemeFixture.Set(json, "pictures/" + picture, FormattableString.Invariant($$"""{"file":"{{picture}}.png","density":{{pictures[i].Density}}{{(Math.Min(pictures[i].Width, pictures[i].Height) < 5 ? "" : ",\"over\":[1,1,1,1]")}}{{frames}}}"""));
                }
            });
            output.Append("limit=").Append(name).Append('\n').Append(ThemeFileCases.Refused(() => ThemeAtlasData.Build(fixture.Read(), factor, side))).Append('\t');
            try { ThemeAtlasData.Build(fixture.Read(), factor, side); }
            catch (ThemeRefusedException error) { output.Append(error.Reason).Append(' ').Append(error.File); }
            output.Append('\n');
        }
        // Seven pictures of 4000 by 4000 pixels with their border, and one or more that end just at the limit of the sum.
        (int, int, double)[] seven = [.. Enumerable.Repeat((1999, 1999, .5), 7)];
        Sides("the sum just at the limit", 1, 4000, [.. seven, (1999, 1999, .5), (4000, 1, 1)]);
        Sides("the sum one past the limit", 1, 4000, [.. seven, (3997, 3998, 1), (1, 1, 1), (6, 497, 1)]);
        Sides("a small picture before the large ones", 1, 4000, [(1, 1, 1), .. seven, (1999, 1999, .5)]);
        Sides("a small picture before the large ones, one past the limit", 1, 4000, [(1, 1, 1), .. seven, (3997, 3998, 1), (6, 497, 1)]);
        Sides("a picture that is too high before a wide one", 1, 62, (5, 61, 1), (62, 9, 1));
        Sides("a picture that is too wide before a high one", 1, 62, (61, 5, 1), (9, 62, 1));
        Sides("the sum of wide pictures", 2, 8192, (4000, 2000, 1), (4000, 2000, 1), (4000, 2000, 1), (4000, 2000, 1));
        Sides("the sum one past the limit and the smallest last", 1, 4000, [.. seven, (3997, 3998, 1), (6, 497, 1), (1, 1, 1)]);
        Sides("a page with a hole that passes the limit by one", 2, 8000, (3999, 3999, 1), (3988, 3999, 1), (355, 398, 2), (198, 91, 2));
        foreach (var (width, height) in new[] { (3000, 750), (2250, 1000) })
            Moving(FormattableString.Invariant($"pages with holes, pictures of {width}x{height}"), 1, 8192, ""","frames":{"count":3,"columns":3,"per.second":2}""", [(width, height, .25), (width, height, .25), (width, height, .25)]);
        foreach (int side in (int[])[39, 40, 41, 42])
        {
            Sides(FormattableString.Invariant($"a picture {side} high that may fall back to its own density"), 1.5f, 62, (9, side, 1));
            Sides(FormattableString.Invariant($"a picture {side} wide that may fall back to its own density"), 1.5f, 62, (side, 9, 1));
        }
        Moving("the sum of moving pictures, the largest last", 2, 8192, ""","frames":{"count":4,"columns":2,"per.second":2}""", [(3998, 3998, 1), (4000, 4000, 1)]);
        Sides("two pictures that are too high, the larger one last", 1, 62, (5, 61, 1), (9, 61, 1));
        Sides("two pictures that are too wide, the larger one last", 1, 62, (61, 5, 1), (61, 9, 1));
        foreach (var (width, height) in new[] { (60, 5), (61, 5), (5, 60), (5, 61), (58, 5), (5, 58), (59, 59) }) Sides(FormattableString.Invariant($"{width}x{height} on a page of 62"), 1, 62, (width, height, 1));
        Try("sum of the pictures", 4, 2998, joined: false);
        Try("sum of the pages", 15, 1349, joined: true);
        foreach (float factor in (float[])[0, -1, float.NaN, float.PositiveInfinity])
            output.Append(CultureInfo.InvariantCulture, $"factor={factor}\t").Append(ThemeFileCases.Refused(() => ThemeAtlasData.Build(fixture.Read(), factor))).Append('\n');
    }

    internal static IEnumerable<(string, Action<StringBuilder>)> All =>
    [
        ("cards on a page that grows", Placing), ("a page that may grow only so far", Budget), ("pictures that mix share a group", Groups),
        ("pages of joined pictures", Pages), ("pages and frames of the detail theme", Detail), ("kept pictures are not read again", Kept), ("pictures of many forms", Forms), ("atlas limits", Limits), ("moving pictures that share a page and parts without a middle", Shared),
    ];
}
