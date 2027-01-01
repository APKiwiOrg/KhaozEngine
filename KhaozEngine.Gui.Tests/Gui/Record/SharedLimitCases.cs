using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using static KhaozEngine.Tests.Gui.SharedDrawingCases;

namespace KhaozEngine.Tests.Gui;

/// <summary>The drawing code outside the styles at its limits: sizes that just fit, places outside the window and broken words.</summary>
internal static class SharedLimitCases
{
    private sealed class Uneven : ITextMeasurer
    {
        public float LineHeight => 11;
        public Vector2 Measure(string text) => new(text.Sum(letter => 3 + letter % 7 * 2), 11);
    }

    private static readonly Uneven Letters = new();

    private static LocalizedText Text(string text) => LocalizedText.Raw(text);

    private static void Places(StringBuilder output)
    {
        foreach (var (trigger, view, count, first, later) in new (Rect, Rect, int, int, float)[]
        {
            (new(30, -40, 60, 20), new(0, 0, 220, 220), 4, 0, 220), (new(30, 100, 60, 20), new(0, 0, 220, 220), 9, 0, 220), (new(30, 60, 60, 20), new(0, 0, 220, 220), 200, 100, 220),
            (new(30, 60, 2, 20), new(0, 0, 220, 220), 30, 4, 220), (new(30, 60, 1, 20), new(0, 0, 220, 220), 30, 4, 220), (new(30, 60, 60, 1), new(0, 0, 220, 64), 9, 7, 64), (new(0, 60, 60, 20), new(0, 0, 1, 220), 30, 3, 220),
            (new(30, 0, 60, 1), new(0, 0, 220, 2), 9, 7, 2), (new(30, 0, 60, 1), new(0, 0, 220, 1), 9, 7, 1), (new(30, 0, 60, 20), new(0, 0, 220, 99.5f), 4, 3, 99.5f), (new(30, 0, 60, 20), new(0, 0, 220, 115), 9, 8, 160), (new(30, 0, 60, 20), new(0, 0, 220, 115), 9, 8, 0),
        })
        {
            var popup = new DropdownPopup();
            popup.Resolve(trigger, view, count);
            popup.Reset(first);
            popup.Resolve(trigger, view with { Height = later }, count);
            output.Append(CultureInfo.InvariantCulture, $"list={popup.FirstVisibleIndex}+{popup.VisibleOptionCount}\n");
            Row(output, "bounds", popup.Bounds);
            Row(output, "mark", popup.ScrollIndicatorBounds());
            Row(output, "row", popup.VisibleBounds(first));
        }
        ContextMenuEntry[] entries = [ContextMenuEntry.Of(Text("Open")), ContextMenuEntry.Of(Text("Lock the gate"))];
        ContextMenuMetrics metrics = ContextMenuMetrics.Default;
        Rect Menu(float y) => ContextMenu.ComputeBounds(Letters, "", Small, entries, new(50, y), new(260, 400), metrics);
        Rect free = Menu(50);
        foreach (float y in (float[])[400 - metrics.Margin - free.Height, 398, 400, 430]) Row(output, "menu", Menu(y));
        foreach (float less in (float[])[.0005f, .5f])
            output.Append("shorter menu=").Append(ThemeFileCases.Refused(() => ContextMenu.RowBounds(free with { Height = free.Height - less }, Letters, Small, 1, metrics))).Append('\n');
        Row(output, "control", new ListRow { Bounds = new(3, 4, 5, 6), ControlWidth = 30 }.ControlBounds);
        Row(output, "control", new ListRow { Bounds = new(3, 4, 90, 30), ControlWidth = -5 }.ControlBounds);
        Row(output, "low dialog", new PopupPanel { Viewport = new(300, 80), MinHeight = 10, MaxHeightFraction = .5f }.ContentRect());
        var grid = new SlotGrid(new(0, 0, 100, 100), 7, 3) { Columns = 0, SlotWidth = 10, SlotHeight = 10, Spacing = 2 };
        Row(output, "no columns", grid.Rows, grid.ContentBounds.Width, grid.ContentBounds.Height, grid.SlotRect(1).X, grid.SlotRect(1).Y);
        var bar = new TabBar([Text("One"), Text("Two")], null, new(10, 20, 90, 30));
        output.Append("wrong tab=").AppendJoin(',', ((int[])[-1, 0, 2]).Select(at => ThemeFileCases.Refused(() => bar.TabRect(at))))
            .Append("\tgap=").AppendJoin(',', ((float[])[float.NaN, -1, 0, .5f]).Select(gap => ThemeFileCases.Refused(() => bar.Spacing = gap) + bar.Spacing.ToString(CultureInfo.InvariantCulture)))
            .Append("\tno tabs=").Append(ThemeFileCases.Refused(() => TabStrip.EvenTabRect(new(0, 0, 9, 9), 0, 0))).Append('\n');
    }

    private static void Words(StringBuilder output)
    {
        foreach (string label in (string[])["Wi ll mm nn oo", "Trail  ", "Mend it now", "o Mend it"])
        foreach (float width in (float[])[20, 45, 70])
            Label(Letters, label, width);
        Label(Small, "Mend it xx", 75);
        foreach (float width in (float[])[24, 27, 30, 40, 44])
            output.Append("cut=").Append(GuiDraw.TruncateWithEllipsis("iiiW", width, part => part.Sum(letter => letter == 'W' ? 30 : 5))).Append('\n');
        foreach (string text in (string[])["Ten", "\uD83Da", "a\uDE00b", "\uDE00", "b\uD83D"])
        foreach (float width in (float[])[.5f, 10, 15])
        {
            IReadOnlyList<TextAreaLine> lines = TextAreaLayout.Wrap(Small, text, width);
            output.Append("half letters=").AppendJoin(' ', lines.Select(line => FormattableString.Invariant($"{line.Start}+{line.Length}"))).Append("\tcaret=")
                .AppendJoin(' ', ((int[])[-1, 0, 99]).Select(at => TextAreaLayout.CaretPosition(Small, text, lines, at)).Select(at => FormattableString.Invariant($"{at.Line}:{at.X}"))).Append('\n');
        }

        void Label(ITextMeasurer font, string label, float width)
        {
            var layout = RadialMenuTextLayout.ComputeEntry(font, label, "x", true, false, new(100, 100), width, RadialMenuMetrics.Default with { LabelScale = 1 });
            output.Append("label=").Append(layout.FirstLabelLine).Append('|').Append(layout.SecondLabelLine ?? "none").Append('\n');
            Row(output, "at", layout.FirstLabelPosition.X, layout.SecondLabelPosition.X, layout.DetailPosition.X, layout.DetailPosition.Y, layout.LabelScale, layout.DetailScale);
        }
    }

    private static void Notes(StringBuilder output)
    {
        using var catalog = LocalizationContext.Use(new KhaozEngine.Tests.App.DictionaryCatalog().Add("Shared.Note", "Sells [alert]ten[/] nails"));
        Vector4 ink = new(.25f, .5f, .75f, 1);
        TooltipLine marked = TooltipLine.OfMarkup(MarkupText.Of(new StringId("Shared.Note")), new InlineTextStyles(new InlineTextStyle("alert", new(.9f, .2f, .1f, 1))), ink, 1.5f);
        TooltipLine plain = TooltipLine.Of(Text("Iron bars"), ink), pictured = plain with { Icon = new TooltipIcon(null!, default, 15) };
        foreach (var (name, line, width) in new (string, TooltipLine, float)[]
        {
            ("marked", marked, 90), ("nothing", default, 90), ("narrow", plain, .5f), ("tiny picture", plain with { Icon = new TooltipIcon(null!, default, .5f) }, 90),
            ("picture without room", pictured, 18), ("picture that fills the line", pictured, 20), ("picture with room", pictured, 21), ("picture without an end", pictured, float.PositiveInfinity),
        })
        {
            TooltipBodyLayout? body = null;
            output.Append(name).Append('=').Append(ThemeFileCases.Refused(() => body = TooltipBodyLayout.Build(Small, Small, [line], TooltipMetrics.Default with { IconGap = 5 }, width))).Append('\n');
            foreach (TooltipVisualLine row in body?.Lines ?? [])
            {
                output.Append("line=").Append(row.Line.Text).Append('\t').AppendJoin('|', row.Line.Runs.ToArray().Select(run => run.Text + RecordBits.Four(run.Color))).Append('\n');
                Row(output, "size", row.Width, row.Height, row.Line.Scale);
            }
        }
        TooltipMetrics metrics = TooltipMetrics.Default with { TopMargin = 12, AnchorOffsetY = 10 };
        Rect Note(float y) => Tooltip.ComputeLayout(Small, "Hammer", "", Small, Small, [plain], new(200, y), new(400, 300), metrics, 200, 1, TooltipAnchorMode.Centered, out _, default);
        float just = Note(200).Height + metrics.AnchorOffsetY + metrics.TopMargin;
        Row(output, "just above", Note(just));
        Row(output, "just below", Note(just - 1));
    }

    private static void Shares(StringBuilder output)
    {
        var bar = new ProgressBar(new(0, 0, 90, 20));
        output.Append("pieces that round=");
        for (int count = 1; count <= 60; count++)
        for (int full = 0; full <= count; full++)
        foreach (float share in (float[])[(float)full / count, full * (1f / count), MathF.BitDecrement((float)full / count)])
        {
            bar.SegmentCount = count;
            bar.Fraction = share;
            if ((int)(bar.Fraction * count) != bar.FilledSegmentCount) output.Append(CultureInfo.InvariantCulture, $"{full}/{count}:{bar.FilledSegmentCount} ");
        }
        output.Append('\n');
        foreach (Rect safe in new Rect[] { new(30, 40, 250, 240), new(30, 40, 340, 700), new(30, 40, 900, 320) })
        {
            Vector2 centre = default;
            output.Append("ring without room=").Append(ThemeFileCases.Refused(() => centre = RadialMenu.ComputeCenter(new(200, 200), safe, 3, 2, RadialMenuMetrics.Default))).Append('\n');
            Row(output, "centre", centre.X, centre.Y);
        }
    }

    private static void Edited(StringBuilder output)
    {
        using var fixture = new CanvasRecordFixture().WithDetail();
        using var scene = new CanvasRecordScene(fixture, 0, development: true, theme: CanvasRecordFixture.Detail);
        var ribbon = new Ribbon { Bounds = new(20, 20, 260, 70) };
        ribbon.Show(Text("New rank"), Text("Smith"), styleName: "still");
        void Show(double time) => scene.Record(new("ribbon", 0, WidgetState.Rest), output, s => s.At(time, () => ribbon.Draw(s.Batch, s.White, s.Font)));
        Show(0);
        string file = Path.Combine(fixture.Theme.Root, CanvasRecordFixture.Detail, "theme.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"still.text\"", "\"still.title\"", StringComparison.Ordinal));
        scene.Theme.BeginFrame(scene.Width, scene.Height, 2000);
        scene.Theme.PendingPreparation?.GetAwaiter().GetResult();
        Show(2001);
    }

    internal static IEnumerable<(string, Action<StringBuilder>)> All =>
    [
        ("shared code: lists, menus and rows that just fit or stand outside", Places), ("shared code: words that just fit and half letters", Words),
        ("shared code: notes with marked words and pictures without room", Notes), ("shared code: shares that round and rings without room", Shares),
        ("shared code: a ribbon whose theme is edited while it is shown", Edited),
    ];
}
