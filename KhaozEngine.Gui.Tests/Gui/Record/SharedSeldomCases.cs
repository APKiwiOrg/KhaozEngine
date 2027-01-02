using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using static KhaozEngine.Tests.Gui.SharedDrawingCases;

namespace KhaozEngine.Tests.Gui;

/// <summary>Questions to the drawing code outside the styles that widgets ask seldom: what is seen of a bag, which tab lies under a point, and words in boxes that are too narrow for a letter.</summary>
internal static class SharedSeldomCases
{
    private static void Bags(StringBuilder output)
    {
        var draws = new Draws(23);
        for (int i = 0; i < 150; i++)
        {
            Rect place = new(draws.Next(40), draws.Next(40), 9, 9), view = new(draws.Next(70), draws.Next(70), draws.Of(0, .5f, 15, 40, 80, float.PositiveInfinity), draws.Of(0, .5f, 15, 40, 80f));
            var bag = new SlotGrid(place, draws.Next(30), 1) { Columns = draws.Of(0, 2, 3, 5), SlotWidth = draws.Of(.5f, 15, 24), SlotHeight = draws.Of(.5f, 15, 24), Spacing = draws.Of(0, 3, 7f), VisibleBounds = view };
            output.Append("bag=").AppendJoin('|', Seen(bag)).Append('\n');
        }
        foreach (Rect other in new Rect[] { new(30, 10, 9, 9), new(10, 30, 9, 9), new(20, 10, 9, 9), new(10, 20, 9, 9), new(15, 15, 9, 9) })
        {
            bool meets = SlotGridCandidateEnumerable.TryIntersect(new(10, 10, 10, 10), other, out Rect both);
            Row(output, meets ? "meets" : "apart", both);
        }

        static IEnumerable<string> Seen(SlotGrid bag)
        {
            foreach (SlotGridCandidate slot in bag.VisibleSlotCandidates())
                yield return FormattableString.Invariant($"{slot.Index}:{slot.VisibleRect.X},{slot.VisibleRect.Y},{slot.VisibleRect.Width},{slot.VisibleRect.Height}");
        }
    }

    private static void Tabs(StringBuilder output)
    {
        foreach (Rect band in new Rect[] { new(10, 20, 90, 30), new(0, 0, 50, 9) })
        foreach (int count in (int[])[-1, 0, 1, 3])
            output.Append("under=").AppendJoin(' ', new Vector2[] { new(9, 25), new(10, 20), new(39, 5), new(45, 30), new(99, 49), new(100, 25), new(20, 50) }.Select(point =>
            {
                int tab = -2;
                string answer = ThemeFileCases.Refused(() => tab = TabStrip.EvenTabAt(band, point, count));
                return tab == -2 ? answer : tab.ToString(System.Globalization.CultureInfo.InvariantCulture);
            })).Append('\n');
    }

    private static void Lists(StringBuilder output)
    {
        foreach (var (trigger, view, later) in new (Rect, Rect, float)[] { (new(30, 60, 1, 20), new(0, 0, 220, 220), 220), (new(30, 60, 60, 20), new(0, 0, 220, 220), 130), (new(30, 60, 60, 20), new(0, 0, 220, 221), 130) })
        {
            var popup = new DropdownPopup();
            popup.Resolve(trigger, view, 200);
            popup.Reset(100);
            popup.Resolve(trigger, view with { Height = later }, 200);
            output.Append(System.Globalization.CultureInfo.InvariantCulture, $"list={popup.FirstVisibleIndex}+{popup.VisibleOptionCount}\trows=")
                .AppendJoin(' ', Enumerable.Range(popup.FirstVisibleIndex - 2, popup.VisibleOptionCount + 5).Select(popup.VisibleBounds).Select(row => FormattableString.Invariant($"{row.X},{row.Y},{row.Width},{row.Height}"))).Append('\n');
        }
    }

    private static void Words(StringBuilder output)
    {
        foreach (string text in (string[])["", "a", "Iron"]) output.Append("cut=").Append(GuiDraw.TruncateWithEllipsis(text, -5, part => part.Length * 10)).Append('\n');
        foreach (string text in (string[])["a\uD83D\uDE00b cd", "ab\uDE00c", "a\uDE00bc", "ae\u0301 \uD83D\uDE00\uD83D\uDE00"])
        foreach (float width in (float[])[.5f, 1, 1.5f, 10, 20])
        {
            var lines = TextAreaLayout.Wrap(Small, text, width);
            output.Append("lines=").AppendJoin(' ', lines.Select(line => FormattableString.Invariant($"{line.Start}+{line.Length}"))).Append("\tends=").AppendJoin(' ', Enumerable.Range(0, lines.Count).Select(line => TextAreaLayout.EndOfLine(text, lines, line))).Append('\n');
        }
        Vector4 ink = new(.25f, .5f, .75f, 1);
        TooltipLine marked = TooltipLine.OfMarkup(MarkupText.Of(new StringId("Sells [alert]ten[/] nails")), new InlineTextStyles(new InlineTextStyle("alert", new(.9f, .2f, .1f, 1))), ink);
        foreach (float width in (float[])[float.PositiveInfinity, .5f])
            output.Append("note=").AppendJoin('|', TooltipBodyLayout.Build(Small, Small, [marked], TooltipMetrics.Default, width).Lines.Select(line => line.Line.Text)).Append('\t').Append(marked.Text).Append('\n');
    }

    private static void Sweeps(StringBuilder output)
    {
        foreach (float side in (float[])[.5f, 1, 2])
        {
            var quads = new GuiDraw.CooldownQuad[GuiDraw.MaxCooldownQuads];
            int count = GuiDraw.CooldownSweepQuads(new(10, 20, side, side), .9f, quads);
            Row(output, "sweep", [.. quads[..count].SelectMany(quad => (float[])[quad.P1.X, quad.P1.Y, quad.P2.X, quad.P2.Y])]);
        }
    }

    internal static IEnumerable<(string, Action<StringBuilder>)> All =>
    [
        ("shared code: what is seen of a bag through a window", Bags), ("shared code: the tab under a point in a strip of even tabs", Tabs), ("shared code: lists that end at a row", Lists),
        ("shared code: words in boxes that are too narrow for a letter", Words), ("shared code: sweeps in tiny boxes", Sweeps),
    ];
}
