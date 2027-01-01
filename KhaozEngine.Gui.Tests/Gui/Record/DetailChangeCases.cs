using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Chat;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Tests.Gui;

/// <summary>Widgets that keep their layout while one thing after the other changes, and the lines of a text area with the letters of a theme.</summary>
internal static class DetailChangeCases
{
    private const string Family = "DetailRare";

    private static LocalizedText Text(string text) => LocalizedText.Raw(text);

    private static void Talks(CanvasRecordScene s)
    {
        using var catalog = LocalizationContext.Use(new KhaozEngine.Tests.App.DictionaryCatalog().Add("Detail.Change", "Sells [alert]ten[/] nails"));
        var noon = new DateTimeOffset(2001, 1, 15, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2001, 1, 15, 12, 0, 0)));
        ChatEntry Said(int i) => new(noon.AddMinutes(i), "k" + i, i % 3 == 0 ? null : Text("Ann"), Text("The gate opens " + new string('b', i % 4)), "k" + i, i % 3 == 0 ? ChatEntryKind.System : ChatEntryKind.Ordinary, i % 3 == 2);
        var history = new ChatHistory(40);
        for (int i = 0; i < 5; i++) history.Add(Said(i));
        history.Add(new(noon, "m", Text("Bo"), MarkupText.Of(new StringId("Detail.Change")), "m", ChatEntryKind.Ordinary, false));
        var box = new ChatBox(history, new(20, 20, 300, 260), s.Font) { Theme = new ChatBoxTheme { InlineStyles = new InlineTextStyles(new InlineTextStyle("alert", new(.9f, .2f, .1f, 1))) } };
        var hand = new DetailHand(s);
        Action[] changes =
        [
            () => { }, () => box.Bounds = new(25, 20, 300, 260), () => box.Bounds = new(25, 20, 220, 260), () => box.ShowTimestamps = false, () => box.ShowTimestamps = true, () => history.Add(Said(7)),
            () => box.Theme.InlineStyles = new InlineTextStyles(new InlineTextStyle("alert", new(.1f, .9f, .2f, 1))), () => box.Theme.OrdinaryText = new(.3f, .4f, .5f, 1), () => box.Theme.OwnText = new(.5f, .4f, .3f, 1),
            () => box.Theme.SystemText = new(.6f, .1f, .5f, 1), () => box.Theme.TimestampText = new(.1f, .6f, .6f, 1), () => { for (int i = 8; i < 30; i++) history.Add(Said(i)); },
            () => { hand.Move(new(60, 80), scroll: 4); box.Update(hand.Pointer, hand.State, .1f); }, () => history.Add(Said(31)), () => box.Font = s.FontOf("plain.line"), () => box.HistoryAlignment = ChatHistoryAlignment.Bottom,
        ];
        for (int i = 0; i < changes.Length; i++)
            s.At(20 * i, () =>
            {
                changes[i]();
                box.Draw(s.Batch, s.White);
            });
    }

    private static void Quick(CanvasRecordScene s)
    {
        RadialMenuEntry[] entries = [new(Text("Mend the gate"), 1, Detail: Text("needs iron"), InitialChoiceTag: 1), new(Text("Break"), 2, Enabled: false, Detail: Text("too heavy")), new(Text("Lift"), 3), new(Text("Go on"), 4, Detail: Text("far"))];
        RadialMenuChoice[] choices = [new(Text("Once"), 0), new(Text("Ever and ever"), 1)];
        var hand = new DetailHand(s);
        float time = 0;
        foreach (var (count, offered, inner) in new[] { (4, 2, 54f), (4, 0, 44f), (2, 2, 60f), (1, 0, 54f) })
        {
            var ring = new RadialMenu { SafeBounds = new(0, 0, 900, 700), QuickSelectLabel = Text("Hold to take it"), Metrics = RadialMenuMetrics.Default with { InnerRadius = inner } };
            ring.Open(Text("Forge"), [.. entries[..count].Select(entry => offered == 0 ? entry with { InitialChoiceTag = 0 } : entry)], new(400, 300), choices[..offered], Text("How long"));
            void Step(Vector2 place, bool quick) => s.At(time += 20, () =>
            {
                hand.Move(place);
                ring.Update(hand.Pointer, .03f, quickSelect: quick);
                ring.Draw(s.Batch, s.White, s.Font, null);
                s.Note("open", ring.IsOpen.ToString());
            });
            for (int i = 0; i < count; i++) Step(RadialMenu.LabelPoint(new(400, 300), i, count, ring.Metrics), quick: true);
            Step(new(400, 300), quick: true);
            Step(RadialMenu.LabelPoint(new(400, 300), 0, count, ring.Metrics), quick: false);
        }
    }

    private static void Rows(CanvasRecordScene s)
    {
        TabBarItem[] items = [.. ((string[])["Arms", "Gems", "Maps", "Keys", "Rope"]).Select(name => new TabBarItem(Text(name)))];
        TabBar[] bars = [new(items, null, new(20, 20, 400, 90)) { TabWidth = 90, TabHeight = 30, Columns = 2, BlockAlign = GuiAlign.Right }, new(items, null, new(20, 130, 400, 90)) { TabWidth = 90, TabHeight = 30, Columns = 3, Spacing = 11, BlockAlign = GuiAlign.Center }];
        ListRow[] rows = [new() { Bounds = new(460, 20, 120, 40), Theme = s.Theme, Name = Text("A name that is far too long for it") }, new() { Bounds = new(460, 70, 120, 40), Theme = s.Theme, Name = Text("A name that is far too long for it"), Value = Text("12"), Detail = Text("and a note that is too long") }];
        ContextMenuEntry[] entries = [ContextMenuEntry.Segmented([new(Text("Take ")), new(Text("iron"), new Vector4(1, .5f, .2f, 1))], labelColor: new(.2f, .9f, .4f, 1)), ContextMenuEntry.Of(Text("Leave"))];
        ContextMenu[] menus = [.. Enumerable.Range(0, 2).Select(i => new ContextMenu(s.Font, s.Font) { Viewport = new(900, i == 0 ? 90 : 700) })];
        for (int i = 0; i < menus.Length; i++) menus[i].Open(Text("Gate"), entries, new(500 + 200 * i, i == 0 ? 60 : 690));
        Tooltip[] notes = [.. new (float Width, float Share)[] { (0, .2f), (90, .2f), (.5f, 0), (0, 0) }.Select(size => new Tooltip(s.Font, s.Font) { Viewport = new(700, 500), MaxWidth = size.Width, MaxWidthFraction = size.Share })];
        for (int i = 0; i < notes.Length; i++) notes[i].Show(Text("Hammer"), [TooltipLine.Of(Text("Plain words that go over more than one line"), Vector4.One), TooltipLine.OfSegments([new(Text("Ink "))], Vector4.One, 1.5f)], new(200 + 130 * i, 400));
        var ribbon = new Ribbon { Bounds = new(20, 600, 260, 70) };
        foreach (string? style in (string?[])[null, "odd", "bare"]) ribbon.Show(Text("The gate"), Text("is open"), styleName: style);
        for (int i = 0; i < 6; i++)
            s.At(900 * i, () =>
            {
                foreach (TabBar bar in bars) bar.Draw(s.Batch, s.White);
                foreach (ListRow row in rows) row.Draw(s.Batch, s.White, s.Font);
                foreach (ContextMenu menu in menus) menu.Draw(s.Batch, s.White);
                foreach (Tooltip note in notes) note.Draw(s.Batch, s.White);
                ribbon.Update(.9f);
                ribbon.Draw(s.Batch, s.White, s.Font);
            });
    }

    private static void Lines(CanvasRecordScene s) => s.At(0, () =>
    {
        foreach (string text in (string[])["AVATAR To Ty. WAVE", "aa  bb   cc", "One\nlong line that wraps", "AVAVAVAVAVAVAVAV", "a\U0001F600b \U0001F600\U0001F600 Te"])
        foreach (float width in (float[])[9, 31.5f, 58, 120])
        foreach (float scale in (float[])[1, 1.4f])
        {
            IReadOnlyList<TextAreaLine> lines = TextAreaLayout.Wrap(s.Font, text, width, scale);
            s.Note("lines", string.Join(' ', lines.Select(line => FormattableString.Invariant($"{line.Start}+{line.Length}"))));
            s.Note("carets", string.Join(' ', Enumerable.Range(0, text.Length + 1).Where(at => at == 0 || at == text.Length || !char.IsLowSurrogate(text[at])).Select(at => TextAreaLayout.CaretPosition(s.Font, text, lines, at, scale)).Select(at => at.Line.ToString(CultureInfo.InvariantCulture) + ":" + RecordBits.Float(at.X))));
            s.Note("under", string.Join(' ', Enumerable.Range(0, lines.Count).SelectMany(line => ((float[])[0, 4, 19, 44]).Select(x => TextAreaLayout.IndexAt(s.Font, text, lines, line, x, scale)))));
        }
    });

    internal static IEnumerable<DetailCase> All =>
    [
        new(Family, "a chat in which one thing changes at a time", Talks), new(Family, "quick choices of rings with few entries", Quick),
        new(Family, "tabs in rows, rows without a value and notes with a share of the window", Rows), new(Family, "lines of a text area in the letters of a theme", Lines),
    ];
}
