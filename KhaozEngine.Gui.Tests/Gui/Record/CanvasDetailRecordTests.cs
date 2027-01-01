using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Xunit;

namespace KhaozEngine.Tests.Gui;

public sealed class CanvasDetailRecordTests
{
    private static readonly RecordLines Lines = new("canvas-record-v1", "canvas-dictionary-v1");

    private static readonly DetailCase[] Cases =
    [
        .. DetailPaintCases.All, .. DetailTimeCases.All, .. DetailPlaceCases.All, .. DetailSpriteCases.All,
        .. DetailControlCases.All, .. DetailOverlayCases.All, .. DetailHolderCases.All, .. DetailProbeCases.All, .. DetailBorderCases.All, .. DetailRareCases.All, .. DetailCornerCases.All, .. DetailChangeCases.All, .. DetailSharedCases.All, .. Naked(), .. Tiny(), .. WithoutTheme(),
    ];

    /// <summary>The first frames of the widgets under a theme that gives no pad, no smallest size and no icons.</summary>
    private static IEnumerable<DetailCase> Naked()
    {
        string[] names = ["sliders", "toggles", "buttons", "tabs", "labels and panels", "number fields", "text fields", "text areas", "bars in all directions", "dropdowns", "context menus", "dialogs", "rings", "notices",
            "tooltips", "ribbons", "immediate widgets", "slots", "lists", "frames", "windows", "sheets", "chats", "rows", "measures", "direct calls on screen 0",
            "slots with sizes of the theme", "notes shown again in each frame", "lists that are resized and dragged", "open dropdowns cut at their ends", "chats with typed words, lines said twice and no room"];
        DetailCase[] all = [.. DetailControlCases.All, .. DetailOverlayCases.All, .. DetailHolderCases.All, .. DetailProbeCases.All, .. DetailBorderCases.All, .. DetailPlaceCases.All, .. DetailCornerCases.All];
        return names.Select(name => all.Single(entry => entry.Name == name) with { Family = "DetailNaked", Theme = CanvasRecordFixture.Naked, Screen = 1, Frames = 2 });
    }

    /// <summary>One frame of the widgets under a theme whose pads, gaps and smallest sizes are all half a unit.</summary>
    private static IEnumerable<DetailCase> Tiny() =>
        Naked().Select(entry => entry with { Family = "DetailTiny", Theme = CanvasRecordFixture.Tiny, Screen = 0, Frames = 1 });

    /// <summary>The first frames of the widgets in a window without a theme, where each of them draws itself.</summary>
    private static IEnumerable<DetailCase> WithoutTheme()
    {
        string[] names = ["sliders", "toggles", "buttons", "tabs", "labels and panels", "number fields", "text fields", "text areas", "bars in all directions", "dropdowns", "context menus", "dialogs", "rings", "notices",
            "tooltips", "ribbons", "immediate widgets", "slots", "lists", "windows", "sheets", "chats", "rows", "what the direct calls answer", "menus with two fonts"];
        DetailCase[] all = [.. DetailControlCases.All, .. DetailOverlayCases.All, .. DetailHolderCases.All, .. DetailRareCases.All];
        return names.Select(name => all.Single(entry => entry.Name == name) with { Family = "DetailWithoutTheme", Theme = null, Frames = 2, SystemCurves = name == "rings" });
    }

    private static readonly Lazy<SortedDictionary<string, string>> Records = new(() => Draw(reverse: false));

    public static IEnumerable<object[]> Families() => Cases.Select(entry => entry.Family).Distinct(StringComparer.Ordinal).Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(Families))]
    public void Detail_cases_match_their_render_submission(string family)
    {
        string? difference = RecordGolden.Check(family, Lines.Pack(Records.Value[family]), Lines.Expand, dense: true);
        Assert.True(difference is null, difference);
    }

    [Fact]
    public void Detail_cases_are_independent_of_their_order()
    {
        var turned = Draw(reverse: true);
        var failures = Records.Value.Select(pair => RecordGolden.Difference(pair.Key, pair.Value, turned[pair.Key])).OfType<string>().ToArray();
        Assert.True(failures.Length == 0, string.Join("\n", failures));
    }

    private static SortedDictionary<string, string> Draw(bool reverse)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            using var fixture = new CanvasRecordFixture().WithDetail().WithNaked().WithTiny();
            var records = new string[Cases.Length];
            foreach (var screen in Enumerable.Range(0, Cases.Length).GroupBy(index => (Cases[index].Theme, Cases[index].Screen)))
            {
                using var scene = new CanvasRecordScene(fixture, screen.Key.Screen, theme: screen.Key.Theme);
                foreach (int index in reverse ? screen.Reverse() : screen)
                    records[index] = Record(scene, Cases[index]);
            }
            var families = new SortedDictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < records.Length; i++)
                families[Cases[i].Family] = families.GetValueOrDefault(Cases[i].Family, "canvas-record-v1\n") + records[i];
            return families;
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    private static string Record(CanvasRecordScene scene, DetailCase entry)
    {
        var output = new StringBuilder();
        scene.FrameLimit = entry.Frames;
        scene.SystemCurves = entry.SystemCurves;
        scene.Record(entry.Variant, output, entry.Draw);
        return output.ToString();
    }
}
