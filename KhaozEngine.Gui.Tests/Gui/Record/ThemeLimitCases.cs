using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using KhaozEngine.Gui.Styles;

namespace KhaozEngine.Tests.Gui;

/// <summary>Every number of a theme file at the edge of what its field takes, and pictures at the edge of their cuts and margins.</summary>
internal static class ThemeLimitCases
{
    private static readonly (string Way, string Value, double Low, double High)[] Fields =
    [
        ("texts/text/size", "@", 1, 128), ("texts/text/line", "@", .5, 4), ("texts/text/spacing", "@", -64, 64), ("texts/text/thicken", "@", 0, 4),
        ("texts/text/outline", """{"width":@,"color":"#102030"}""", 0, 8), ("texts/text/shadow", """{"soft":@,"color":"#102030"}""", 0, 8),
        ("sizes/one", "@", -10_000, 10_000), ("sizes/compact", """{"one":@}""", -10_000, 10_000),
        ("styles/a/radius", "@", 0, 4096), ("styles/a/gap", "@", 0, 4096), ("styles/a/move", "[@,0]", -4096, 4096), ("styles/a/move", "[0,@]", -4096, 4096),
        ("styles/a/change", "@", 0, 10_000), ("styles/a/pulse", """{"low":0.25,"high":0.75,"time":@}""", 800, 10_000), ("styles/a/pulse", """{"low":@,"high":1,"time":900}""", 0, 1),
        ("styles/a/rest/shadow", """{"soft":@,"color":"#102030"}""", 0, 256), ("styles/a/rest/shadow", """{"spread":@,"color":"#102030"}""", -4096, 4096), ("styles/a/rest/shadow", """{"offset":[@,0],"color":"#102030"}""", -4096, 4096),
        ("styles/a/rest/border", """{"width":@,"color":"#102030"}""", 0, 256), ("styles/a/rest/border", """{"width":1,"outside":@,"color":"#102030"}""", 0, 256),
        ("styles/a/content", """{"grey":@}""", 0, 1), ("styles/a/content", """{"bright":@}""", -1, 1), ("styles/a/content", """{"opacity":@}""", 0, 1),
        ("styles/a/rest/picture", """{"name":"p","opacity":@}""", 0, 1), ("styles/a/rest/picture", """{"name":"p","move":[0,@]}""", -4096, 4096),
        ("pictures/p", """{"file":"p.png","density":@}""", .25, 16), ("pictures/p", """{"file":"p.png","density":1,"frames":{"count":@,"columns":1,"per.second":2}}""", 1, 1024),
        ("pictures/p", """{"file":"p.png","density":1,"frames":{"count":2,"columns":1,"per.second":@}}""", .1, 120),
    ];

    private static void Numbers(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(ThemeFixture.Main, _ => { });
        fixture.WritePicture("p.png", 1, 1024);
        foreach (var (way, value, low, high) in Fields)
        {
            output.Append("field=").Append(way).Append('\t').Append(value);
            foreach (double number in (double[])[low - .05, low, high - .5, high, high + .05])
            {
                output.Append('\t').Append(number.ToString(CultureInfo.InvariantCulture)).Append('=').Append(ThemeFileCases.Refused(() => fixture.ReadSmall(json =>
                {
                    ThemeFixture.Set(json, "sizes/one", "1");
                    ThemeFixture.Set(json, "pictures/p", """{"file":"p.png","density":1}""");
                    ThemeFixture.Set(json, way, value.Replace("@", number.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
                })));
            }
            output.Append('\n');
        }
    }

    private static void Pictures(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteFile("long.png", [.. ThemeFixture.PngStart(30, 20), .. new byte[5_000]]);
        fixture.WritePicture("p.png", 30, 20);
        fixture.WritePicture("high.png", 4, 30);
        fixture.WritePicture("wide.png", 30, 4);
        var folder = new ThemeFolder(ThemeFixture.Main, fixture.Folder());
        void Try(string file, double density, int parts, bool repeats, double[] cut, double[] margin)
        {
            static ThemeEdges Edges(double[] of) => new((float)of[0], (float)of[1], (float)of[2], (float)of[3]);
            var place = new ThemePlace(ThemeFixture.Main).Under("pictures").Under("p");
            var raw = new RawPicture(folder, new RawName(file, place.Under("file")), place, (float)density, parts, Edges(cut), repeats, Edges(margin), new(1, 1, 0));
            try { output.Append('\t').Append(PictureLoader.Load(new() { ["p"] = raw })[0].Direction); }
            catch (ThemeRefusedException error) { output.Append(CultureInfo.InvariantCulture, $"\t{error.Reason} {error.Field}"); }
        }
        output.Append("long=");
        Try("long.png", 1, 1, false, [0, 0, 0, 0], [0, 0, 0, 0]);
        foreach (double density in (double[])[.25, 1, 16])
        foreach (double past in (double[])[-1.01, -1, -.9995, -.99, -.01, -.0005, 0, .0005, .01])
        {
            double across = (30 + past) / density, down = (20 + past) / density;
            output.Append(CultureInfo.InvariantCulture, $"\nedge={density},{past}");
            foreach (bool repeats in (bool[])[false, true])
            {
                Try("p.png", density, 9, repeats, [across, 1 / density, 0, 1 / density], [0, 0, 0, 0]);
                Try("p.png", density, 9, repeats, [1 / density, down, 1 / density, 0], [0, 0, 0, 0]);
            }
            Try("p.png", density, 1, false, [0, 0, 0, 0], [across, 0, 0, 0]);
            Try("p.png", density, 1, false, [0, 0, 0, 0], [0, down, 0, 0]);
        }
        double[] cuts = [4, 6, 3, 5];
        output.Append("\nmargins=");
        Try("p.png", 1, 9, false, cuts, cuts);
        for (int side = 0; side < 4; side++) Try("p.png", 1, 9, false, cuts, [.. cuts.Select((cut, i) => i == side ? cut + .5 : 0)]);
        for (int side = 0; side < 4; side++) Try("p.png", 1, 9, false, [.. cuts.Select((cut, i) => i == side ? 0 : cut)], cuts);
        Try("p.png", 1, 1, false, [0, 0, 0, 0], cuts);
        Try("p.png", 1, 1, true, [1, 1, 1, 1], [2, 2, 2, 2]);
        output.Append("\nthree=");
        foreach (bool repeats in (bool[])[false, true])
        {
            Try("high.png", 1, 3, repeats, [2, 5, 1.5, 6], [0, 0, 0, 0]);
            Try("wide.png", 1, 3, repeats, [5, 2, 6, 1.5], [0, 0, 0, 0]);
            Try("high.png", 1, 3, repeats, [0, 15, 0, 14.5], [0, 0, 0, 0]);
            Try("wide.png", 1, 3, repeats, [15, 0, 14.5, 0], [0, 0, 0, 0]);
            Try("p.png", 1, 3, repeats, [5, 2, 0, 3], [0, 0, 0, 0]);
        }
        output.Append('\n');
    }

    internal static IEnumerable<(string, Action<StringBuilder>)> All => [("numbers at the edge of their fields", Numbers), ("pictures at the edge of their cuts", Pictures)];
}
