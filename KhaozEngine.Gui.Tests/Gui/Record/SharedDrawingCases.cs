using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Tests.Gui;

/// <summary>The places and sizes that the drawing code outside the styles works out, for many boxes, counts and texts.</summary>
internal static class SharedDrawingCases
{
    private sealed class Ruler(float letter, float line) : ITextMeasurer
    {
        public float LineHeight => line;
        public Vector2 Measure(string text) => new(text.Length * letter, line);
    }

    internal sealed class Draws(uint seed)
    {
        private uint _seed = seed;
        internal int Next(int range) => (int)((_seed = _seed * 1_664_525 + 1_013_904_223) >> 16) % range;
        internal T Of<T>(params T[] values) => values[Next(values.Length)];
    }

    private static readonly Vector2[] Turns = [new(1, 0), new(.875f, .5f), new(.5f, .875f), new(0, 1), new(-.5f, .875f), new(-.875f, .5f), new(-1, 0), new(-.875f, -.5f), new(-.5f, -.875f), new(0, -1), new(.5f, -.875f), new(.875f, -.5f)];
    internal static readonly ITextMeasurer Small = new Ruler(10, 12), Large = new Ruler(14, 21);

    internal static void Row(StringBuilder output, string name, params float[] values)
    {
        output.Append(name).Append('=');
        RecordBits.Fields(output, values);
        output.Append('\n');
    }

    internal static void Row(StringBuilder output, string name, Rect box) => Row(output, name, box.X, box.Y, box.Width, box.Height);

    private static void Sweeps(StringBuilder output)
    {
        foreach (Rect box in new Rect[] { new(20, 30, 64, 64), new(5, 7, 40, 18), new(1, 2, 11, 50), new(3, 4, 0, 9) })
        foreach (float share in (float[])[-1, 0, .001f, .05f, .124f, .125f, .2f, .25f, .375f, .5f, .63f, .875f, .97f, 1, 2])
        {
            var quads = new GuiDraw.CooldownQuad[GuiDraw.MaxCooldownQuads];
            int count = GuiDraw.CooldownSweepQuads(box, share, quads);
            Row(output, FormattableString.Invariant($"sweep {share}"), [.. quads[..count].SelectMany(quad => (float[])[quad.P0.X, quad.P0.Y, quad.P1.X, quad.P1.Y, quad.P2.X, quad.P2.Y, quad.P3.X, quad.P3.Y])]);
        }
        output.Append("no room=").Append(ThemeFileCases.Refused(() => GuiDraw.CooldownSweepQuads(new(0, 0, 9, 9), .5f, new GuiDraw.CooldownQuad[GuiDraw.MaxCooldownQuads - 1]))).Append('\n');
        foreach (string text in (string[])["", "a", "abc", "Ten iron nails"])
            output.Append("cut=").AppendJoin('|', ((float[])[0, 5, 10, 20, 30, 40, 50, 75, 130, 139, 140, 141]).Select(width => GuiDraw.TruncateWithEllipsis(text, width, part => part.Length * 10))).Append('\n');
    }

    private static void Bars(StringBuilder output)
    {
        foreach (FillDirection direction in Enum.GetValues<FillDirection>())
        foreach (int count in (int[])[0, 1, 2, 3, 7])
        foreach (float spacing in (float[])[-2, 0, 3, 40])
        {
            var bar = new ProgressBar(new(13, 29, 90, 40)) { FillDirection = direction, SegmentCount = count, SegmentSpacing = spacing };
            Row(output, FormattableString.Invariant($"pieces {direction},{count},{spacing}"), [.. bar.SegmentRects().SelectMany(piece => (float[])[piece.X, piece.Y, piece.Width, piece.Height])]);
            output.Append("full=").AppendJoin(',', ((float[])[-1, 0, .00005f, .1f, 1 / 3f, .5f, .9999f, 1, 2]).Select(value =>
            {
                bar.Fraction = value;
                return FormattableString.Invariant($"{bar.FilledSegmentCount}:{RecordBits.Float(bar.Fraction)}");
            })).Append('\n');
            bar.Fraction = .3f;
            Row(output, "fill", bar.FillRect);
        }
    }

    private static void Rings(StringBuilder output)
    {
        var draws = new Draws(5);
        for (int i = 0; i < 70; i++)
        {
            int entries = 1 + draws.Next(8), choices = draws.Next(9);
            var metrics = RadialMenuMetrics.Default with
            {
                InnerRadius = draws.Of(40, 54, 61f), OuterRadius = draws.Of(120, 148, 153f), WedgeGap = draws.Of(0, .035f, .2f), FooterGap = draws.Of(0, 10, 23f), Margin = draws.Of(0, 8, 17f),
                FooterButtonSize = draws.Of(new Vector2(56, 30), new(31, 44), new(90, 20)), BorderThickness = draws.Of(1.5f, 6), ShadowOffset = draws.Of(new Vector2(0, 5), new(7, -9), new(-6, 3)), SheenSpeed = .12f,
            };
            Rect safe = new(draws.Of(0, 11), draws.Of(0, 23), draws.Of(500, 900), draws.Of(480, 700));
            Vector2 wanted = new(draws.Of(-50, 250, 400, 1000), draws.Of(-50, 200, 350, 900)), centre = default;
            output.Append(CultureInfo.InvariantCulture, $"ring={entries},{choices}\t");
            output.Append(ThemeFileCases.Refused(() => centre = RadialMenu.ComputeCenter(wanted, safe, entries, choices, metrics))).Append('\n');
            Row(output, "centre", centre.X, centre.Y);
            Row(output, "around", RadialMenu.ComputeBounds(centre, entries, choices, metrics));
            int entry = draws.Next(entries);
            (float start, float end) = RadialMenu.WedgeAngles(entry, entries, metrics);
            Vector2 label = RadialMenu.LabelPoint(centre, entry, entries, metrics);
            Row(output, "wedge", start, end, label.X, label.Y);
            if (choices > 0) Row(output, "choice", RadialMenu.ChoiceBounds(centre, choices, draws.Next(choices), metrics));
            output.Append("under=").AppendJoin(',', Enumerable.Range(0, 12).Select(at =>
            {
                float far = draws.Of(metrics.InnerRadius, metrics.OuterRadius, 100, metrics.OuterRadius + 1, 3);
                return RadialMenu.EntryAt(centre + Turns[at] * far, centre, entries, metrics);
            })).Append('\n');
        }
        string[] labels = ["", "Mend", "Mend it", "Break the old anvil", "Two  spaces here", " Lead", "Trail ", "A B", "AB C D", "Longlonglong x"];
        for (int i = 0; i < 90; i++)
        {
            string label = draws.Of(labels), detail = draws.Of("", "iron", "needs a lot of iron");
            bool shown = draws.Next(3) != 0, icon = draws.Next(2) == 0;
            var layout = RadialMenuTextLayout.ComputeEntry(Small, label, detail, shown, icon, new(draws.Of(0, 300.25f), draws.Of(0, 190.5f)), draws.Of(0, 20, 30, 45, 60, 75, 100, 400f),
                RadialMenuMetrics.Default with { LabelScale = draws.Of(.5f, .82f, 1), DetailGap = draws.Of(0, 2, 9f) });
            output.Append("label=").Append(label).Append('|').Append(detail).Append('|').Append(shown).Append('|').Append(icon).Append('\t').Append(layout.FirstLabelLine).Append('|').Append(layout.SecondLabelLine ?? "none").Append('\n');
            Row(output, "at", layout.FirstLabelPosition.X, layout.FirstLabelPosition.Y, layout.SecondLabelPosition.X, layout.SecondLabelPosition.Y, layout.DetailPosition.X, layout.DetailPosition.Y, layout.LabelScale, layout.DetailScale, layout.BlockHeight);
        }
    }

    private static void Notes(StringBuilder output)
    {
        var draws = new Draws(11);
        Vector4 ink = new(.25f, .5f, .75f, 1);
        for (int i = 0; i < 90; i++)
        {
            TooltipLine[] lines = [.. Enumerable.Range(0, draws.Next(4)).Select(_ =>
            {
                TooltipLine line = draws.Next(3) == 0
                    ? TooltipLine.OfSegments([new(LocalizedText.Raw("Ink ")), new(LocalizedText.Raw(draws.Of("", "and gold for the smith"))), new(LocalizedText.Raw("!"), ink)], ink, draws.Of(1, 1.5f))
                    : TooltipLine.Of(LocalizedText.Raw(draws.Of("", "Gear", "Plain words that go over more than one line", "Longlonglonglonglonglong")), ink);
                return line with
                {
                    Scale = draws.Of(1, .5f, 1.5f, 0), TitleFont = draws.Next(3) == 0, GapBefore = draws.Of(0, 0, 7f),
                    Icon = draws.Next(3) == 0 ? new TooltipIcon(null!, default, draws.Of(9, 15, 40)) : null,
                };
            })];
            var metrics = new TooltipMetrics
            {
                PadX = draws.Of(3, 10f), PadY = draws.Of(8, 2f), TitleGap = draws.Of(0, 5f), LineSpacing = draws.Of(0, 3f), AnchorOffsetY = draws.Of(0, 10f), AnchorOffsetX = draws.Of(6, 16f), Margin = draws.Of(0, 4f),
                TopMargin = draws.Of(0, 30f), TitleRightGap = draws.Of(0, 12f), IconGap = draws.Of(0, 5f), RightPad = draws.Of<float?>(null, 1), BottomPad = draws.Of<float?>(null, 6),
            };
            Vector2 anchor = new(draws.Of(0, 30, 200, 390f), draws.Of(0, 60, 150, 290f)), minimum = draws.Of(default, default, new Vector2(170, 90));
            string title = draws.Of("", "Hammer", "A hammer for the smith"), right = draws.Of("", "", "rare");
            float width = draws.Of(float.PositiveInfinity, 0, -5, .5f, 90, 130, 200), scale = draws.Of(1, 1.25f);
            TooltipAnchorMode mode = draws.Of(TooltipAnchorMode.Centered, TooltipAnchorMode.Offset);
            output.Append(CultureInfo.InvariantCulture, $"note={title}|{right}|{width}|{scale}|{mode}|{lines.Length}\t");
            Rect bounds = default;
            TooltipBodyLayout? body = null;
            output.Append(ThemeFileCases.Refused(() => bounds = Tooltip.ComputeLayout(Large, title, right, Large, Small, lines, anchor, new(400, 300), metrics, width, scale, mode, out body, minimum))).Append('\n');
            if (body is null) continue;
            Row(output, "box", bounds.X, bounds.Y, bounds.Width, bounds.Height, body.Width, body.Height);
            var cursor = new Vector2(bounds.X + metrics.PadX, bounds.Y);
            foreach (TooltipVisualLine line in body.Lines)
            {
                TooltipVisualLine placed = line.Place(ref cursor, metrics.LineSpacing);
                output.Append("line=").Append(placed.Line.Text).Append('\t').Append(placed.Line.Runs.Length).Append('\n');
                Row(output, "at", placed.TextPosition.X, placed.TextPosition.Y, placed.Width, placed.Height, placed.Line.Scale, placed.IconBounds?.X ?? -1, placed.IconBounds?.Y ?? -1, placed.IconBounds?.Width ?? -1);
            }
        }
        foreach (float gap in (float[])[-1, float.NaN])
            output.Append("wrong gap=").AppendJoin(',', ThemeFileCases.Refused(() => Measure(TooltipMetrics.Default with { IconGap = gap }, [])), ThemeFileCases.Refused(() => Measure(TooltipMetrics.Default, [TooltipLine.Of(LocalizedText.Raw("a"), ink) with { GapBefore = gap }])),
                ThemeFileCases.Refused(() => Measure(TooltipMetrics.Default, [TooltipLine.Of(LocalizedText.Raw("a"), ink) with { Icon = new TooltipIcon(null!, default, gap + 1) }]))).Append('\n');

        static void Measure(TooltipMetrics metrics, TooltipLine[] lines) => TooltipBodyLayout.Build(Large, Small, lines, metrics, 200);
    }

    private static void Texts(StringBuilder output)
    {
        foreach (string text in (string[])["", "a", "Ten nails", "aa  bb   c", " lead", "trail  ", "one\ntwo\n\nthree", "\n", "abcdefghij kl", "a\U0001F600b \U0001F600\U0001F600", "ab\U0001F600"])
        foreach (float width in (float[])[0, -1, 10, 20, 35, 50, 90, 400])
        foreach (float scale in (float[])[1, 1.5f])
        {
            IReadOnlyList<TextAreaLine> lines = TextAreaLayout.Wrap(Small, text, width, scale);
            output.Append(CultureInfo.InvariantCulture, $"wrap={width},{scale}\t").AppendJoin(' ', lines.Select(line => FormattableString.Invariant($"{line.Start}+{line.Length}"))).Append("\tcaret=")
                .AppendJoin(' ', Enumerable.Range(0, text.Length + 1).Where(at => at == 0 || at == text.Length || !char.IsLowSurrogate(text[at])).Select(at => TextAreaLayout.CaretPosition(Small, text, lines, at, scale)).Select(at => FormattableString.Invariant($"{at.Line}:{at.X}")))
                .Append("\tunder=").AppendJoin(' ', Enumerable.Range(-1, lines.Count + 2).SelectMany(line => ((float[])[-3, 0, 5, 7.5f, 14, 31, 500]).Select(x => TextAreaLayout.IndexAt(Small, text, lines, line, x, scale)))).Append('\n');
        }
        output.Append("no lines=").Append(TextAreaLayout.CaretPosition(Small, "ab", [], 1)).Append(',').Append(TextAreaLayout.IndexAt(Small, "ab", [], 0, 9)).Append(',').Append(TextAreaLayout.EndOfLine("ab", [], 0)).Append('\n');
    }

    private static void Strips(StringBuilder output)
    {
        Rect band = new(13, 29, 200, 50);
        foreach (int count in (int[])[0, 1, 4, 5])
        foreach (int columns in (int[])[0, 1, 2, 4, 9])
        foreach (GuiAlign align in Enum.GetValues<GuiAlign>())
        {
            var metrics = new TabStripMetrics(columns == 2 ? 120 : 31, 17, 3, columns, align);
            Row(output, FormattableString.Invariant($"block {count},{columns},{align}"), TabStrip.BlockRect(band, count, metrics));
            for (int i = 0; i < count; i++) Row(output, "tab", TabStrip.TabRect(band, i, count, metrics));
            output.Append("under=").AppendJoin(',', ((Vector2[])[new(13, 29), new(43.5f, 30), new(44, 46), new(47, 49), new(212, 66), new(213, 79), new(12, 29)]).Select(point => TabStrip.TabAt(band, point, count, metrics))).Append('\n');
        }
        foreach (int count in (int[])[1, 3, 7])
            for (int i = 0; i < count; i++) Row(output, "even", TabStrip.EvenTabRect(band, i, count));
        output.Append("wrong tab=").AppendJoin(',', ((int[])[-1, 3, 4]).Select(at => ThemeFileCases.Refused(() => TabStrip.TabRect(band, at, 3, new(30, 20, 2, 0))) + "/" + ThemeFileCases.Refused(() => TabStrip.EvenTabRect(band, at, 3)))).Append('\n');
    }

    private static void Lists(StringBuilder output)
    {
        var draws = new Draws(17);
        for (int i = 0; i < 80; i++)
        {
            var popup = new DropdownPopup();
            Rect trigger = new(draws.Of(-20, 30, 180, 260f), draws.Of(0, 60, 150, 205, 300f), draws.Of(0, 60, 260f), draws.Of(0, 20, 25f)), view = new(draws.Of(0, 11f), draws.Of(0, 10f), draws.Of(0, 220f), draws.Of(-1, 115, 220f));
            int count = draws.Of(0, 1, 4, 9);
            popup.Resolve(trigger, view, count);
            if (draws.Next(2) == 0) popup.Reset(draws.Next(9)); else popup.Reveal(draws.Next(9));
            popup.Resolve(trigger, view, count);
            output.Append(CultureInfo.InvariantCulture, $"list={count}\t{popup.FirstVisibleIndex}+{popup.VisibleOptionCount}\n");
            Row(output, "bounds", popup.Bounds);
            Row(output, "mark", popup.ScrollIndicatorBounds());
            for (int row = -1; row <= count; row += 2) Row(output, "row", popup.VisibleBounds(row));
        }
        ContextMenuEntry[] entries = [ContextMenuEntry.Of(LocalizedText.Raw("Open")), ContextMenuEntry.Of(LocalizedText.Raw("Lock the gate"), LocalizedText.Raw("12"))];
        foreach (float x in (float[])[0, 90, 395])
        foreach (float y in (float[])[0, 200, 236, 237, 295])
        foreach (string title in (string[])["", "A title that is long"])
        {
            Rect menu = ContextMenu.ComputeBounds(Large, title, Small, entries, new(x, y), new(400, 300), ContextMenuMetrics.Default);
            Row(output, "menu", menu);
            output.Append("rows=").AppendJoin(',', ((int[])[-1, 0, 1, 2]).Select(at => ThemeFileCases.Refused(() => ContextMenu.RowBounds(menu, Large, Small, at, ContextMenuMetrics.Default)))).Append('\n');
            Row(output, "row", ContextMenu.RowBounds(menu, Large, Small, 1, ContextMenuMetrics.Default));
        }
    }

    private static void Slots(StringBuilder output)
    {
        var draws = new Draws(23);
        for (int i = 0; i < 110; i++)
        {
            var grid = new SlotGrid(new(draws.Of(10, 10, float.NaN), draws.Of(20, 33f), 300, 200), draws.Of(0, 1, 7, 12), draws.Of(0, 1, 3, 4, 5)) { SlotWidth = draws.Of(30, 40, 0f), SlotHeight = draws.Of(20, 30f), Spacing = draws.Of(0, 5, -45f) };
            Rect? clip = draws.Next(6) == 0 ? null : new Rect(draws.Of(0, 10, 40, 45, 79f), draws.Of(0, 20, 40, 53, 90f), draws.Of(0, 1, 35, 90, 400f), draws.Of(0, 1, 25, 60, float.PositiveInfinity));
            grid.VisibleBounds = clip;
            output.Append(CultureInfo.InvariantCulture, $"grid={grid.Count},{grid.Columns},{grid.Rows}\t");
            foreach (SlotGridCandidate slot in grid.VisibleSlotCandidates())
                output.Append(CultureInfo.InvariantCulture, $"{slot.Index}:{slot.SlotRect.X},{slot.SlotRect.Y}>{slot.VisibleRect.X},{slot.VisibleRect.Y},{slot.VisibleRect.Width},{slot.VisibleRect.Height} ");
            output.Append('\n');
            Row(output, "content", grid.ContentBounds);
        }
    }

    private static void Frames(StringBuilder output)
    {
        foreach (Rect box in new Rect[] { new(10, 20, 300, 200), new(3, 5, 12, 9) })
        foreach (Vector4? pad in (Vector4?[])[null, new(3, 7, 11, 15)])
        foreach (float strip in (float[])[-4, 0, 9])
        {
            PanelFrameMetrics metrics = PanelFrameMetrics.Default with { Insets = pad, TitleHeight = 31, CloseSize = 17, TextPad = 5, FooterHeight = 23 };
            Row(output, "inner", PanelFrame.Inner(box, metrics));
            Row(output, "title", PanelFrame.TitleRect(box, strip, metrics));
            Row(output, "close", PanelFrame.CloseRect(box, strip, metrics));
            Row(output, "plain", PanelFrame.Inner(box));
        }
        foreach (Vector2 view in (Vector2[])[new(300, 260), new(900, 700), new(90, 60), new(70, 400)])
        foreach (int count in (int[])[0, 1, 2, 5])
        foreach (bool primary in (bool[])[false, true])
        {
            var panel = new PopupPanel { Viewport = view, ShowPrimaryAction = primary, WidthFraction = view.X > 500 ? .2f : .9f };
            panel.SetRows([.. Enumerable.Range(0, count * 3).Select(at => PopupRow.Stat(LocalizedText.Raw("Iron"), LocalizedText.Raw("1"), Vector4.One))]);
            if (count > 0) panel.SetFooterButtons([.. Enumerable.Range(0, count).Select(_ => new PopupAction(LocalizedText.Raw("Go")))]);
            string placed = ThemeFileCases.Refused(() => panel.PanelRect());
            output.Append(CultureInfo.InvariantCulture, $"panel={view.X},{count},{primary}\t{placed}\n");
            if (placed != "taken") continue;
            Row(output, "panel", panel.PanelRect());
            Row(output, "content", panel.ContentRect());
            Row(output, "shade", panel.ScrimRect());
            Row(output, "buttons", [.. panel.FooterButtonBounds().SelectMany(button => (float[])[button.X, button.Y, button.Width, button.Height])]);
            Row(output, "dismiss", panel.DismissBounds());
            Row(output, "primary", panel.PrimaryBounds());
        }
        output.Append("no window=").Append(ThemeFileCases.Refused(() => new PopupPanel().PanelRect())).Append(',').Append(ThemeFileCases.Refused(() => new PopupPanel().ScrimRect())).Append('\n');
    }

    internal static IEnumerable<(string, Action<StringBuilder>)> All =>
    [
        ("shared code: the shade of a wait and texts cut to a width", Sweeps), ("shared code: pieces and fills of bars", Bars), ("shared code: rings and their labels", Rings), ("shared code: notes and their lines", Notes),
        ("shared code: lines and carets of a text area", Texts), ("shared code: tabs in rows", Strips), ("shared code: lists and menus at the edge of a window", Lists), ("shared code: slots in sight", Slots), ("shared code: frames and dialogs", Frames),
    ];
}
