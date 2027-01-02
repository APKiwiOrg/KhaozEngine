using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Chat;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Tests.Gui;

/// <summary>Widgets at the limits of the drawing code that they share, such as a field that just fits below its chat.</summary>
internal static class DetailSharedCases
{
    private const string Family = "DetailShared";

    private static LocalizedText Text(string text) => LocalizedText.Raw(text);

    private static void Rings(CanvasRecordScene s)
    {
        RadialMenuEntry[] entries = [new(Text("Mend"), 1, Detail: Text("x")), new(Text("Lift"), 2, Detail: Text("needs a lot of iron nails")), new(Text("Go"), 3, Enabled: false, Detail: Text("y"))];
        var hand = new DetailHand(s);
        double time = 0;
        foreach (float border in (float[])[1, 5])
        {
            var ring = new RadialMenu { SafeBounds = new(0, 0, 900, 700), ShowEnabledEntryDetails = true, Metrics = RadialMenuMetrics.Default with { InnerRadius = 76, BorderThickness = border, LabelScale = .9f } };
            ring.Open(Text("The old smith"), entries, new(400, 300), [], Text("How long"));
            for (int i = 0; i < entries.Length; i++)
            {
                Vector2 wedge = RadialMenu.LabelPoint(new(400, 300), i, entries.Length, ring.Metrics);
                s.At(time += 20, () => { hand.Move(wedge); ring.Update(hand.Pointer, .03f); ring.Draw(s.Batch, s.White, s.Font, null); });
            }
        }
        foreach (int count in (int[])[1, 2, 6, 8, 3])
        {
            var ring = new RadialMenu { SafeBounds = new(0, 0, 900, 700) };
            if (count == 3) ring.Metrics = ring.Metrics with { InnerRadius = 100, OuterRadius = 106 };
            string words = count < 3 ? "Mend the old iron gate of the smith at the far end of the village by the river" : "Unbreakable lock";
            ring.Open(Text("Forge"), [.. Enumerable.Range(0, count).Select(i => new RadialMenuEntry(Text(words), i))], new(400, 300), [], Text("How long"));
            s.At(time += 20, () => ring.Draw(s.Batch, s.White, s.Font, null));
        }
    }

    private static void Crowded(CanvasRecordScene s)
    {
        var hand = new DetailHand(s);
        double time = 0;
        void Draw(RadialMenuMetrics metrics, string title, string entry, string label, string choice, bool quick)
        {
            var ring = new RadialMenu { SafeBounds = new(0, 0, 900, 700), QuickSelectLabel = Text(label), Metrics = metrics };
            ring.Open(Text(title), [new(Text(entry), 1, InitialChoiceTag: 0)], new(400, 300), [new(Text(choice), 0)], Text("How long"));
            s.At(time += 20, () =>
            {
                hand.Move(RadialMenu.LabelPoint(new(400, 300), 0, 1, ring.Metrics));
                ring.Update(hand.Pointer, .03f, quickSelect: quick);
                ring.Draw(s.Batch, s.White, s.Font, null);
            });
        }
        foreach (float inner in (float[])[14, 22, 46, 54, 70]) Draw(RadialMenuMetrics.Default with { InnerRadius = inner }, "Forge", "Mend the gate", "Hold to take it", "Ever and ever", true);
        Draw(RadialMenuMetrics.Default with { InnerRadius = 51, LabelScale = 1.1f }, "Forge", "tttttttt mmmmmmmmm mm", "aaaa s", "mmmmmmmm iiiiiiii aaaaaaa", true);
        for (int more = 0; more < 8; more++) Draw(RadialMenuMetrics.Default with { InnerRadius = 76, BorderThickness = 5 }, "The old " + new string('i', 2 * more), "Mend", "Hold", "Once", false);
    }

    private static void Chats(CanvasRecordScene s)
    {
        var morning = new DateTimeOffset(2001, 1, 15, 9, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2001, 1, 15, 9, 0, 0)));
        ChatEntry Said(int i) => new(morning.AddMinutes(i), "k" + i, Text("Ann"), Text("Line " + i), "k" + i, ChatEntryKind.Ordinary, false);
        var history = new ChatHistory(40);
        for (int i = 0; i < 20; i++) history.Add(Said(i));
        using var catalog = LocalizationContext.Use(new KhaozEngine.Tests.App.DictionaryCatalog().Add("Detail.Shared", "Sells [alert]ten[/] nails"));
        var marked = new ChatHistory(4);
        foreach (ChatEntryKind kind in (ChatEntryKind[])[ChatEntryKind.Ordinary, ChatEntryKind.System])
            marked.Add(new(morning, "m" + kind, null, MarkupText.Of(new StringId("Detail.Shared")), "m", kind, kind == ChatEntryKind.Ordinary));
        ChatBox box = new(history, new(20, 20, 300, 200), s.Font), coloured = new(marked, new(400, 20, 300, 200), s.Font);
        var hand = new DetailHand(s);
        float field = 0;
        void Size(float height) => box.Bounds = box.Bounds with { Height = height };
        void Scroll(float up)
        {
            hand.Move(new(100, 60), scroll: up / 30);
            box.Update(hand.Pointer, hand.State, .02f);
        }
        Action[] changes =
        [
            () => { }, () => { field = box.Composer.Bounds.Height; Size(150); }, () => Size(200), () => Scroll(.25f), () => history.Add(Said(20)), () => Scroll(1), () => history.Add(Said(21)), () => Scroll(-99), () => history.Add(Said(22)),
            () => box.Composer.Focus(), () => Size(field), () => Size(field - 1), () => Size(200), () => box.Bounds = new(20, 20, 0, 200), () => box.Bounds = new(20, 20, 300, 200),
            () => coloured.Theme.OwnText = new(.5f, .4f, .3f, 1), () => coloured.Theme.SystemText = new(.6f, .1f, .5f, 1),
        ];
        for (int i = 0; i < changes.Length; i++)
            s.At(20 * i, () =>
            {
                changes[i]();
                box.Draw(s.Batch, s.White);
                if (i >= changes.Length - 3) coloured.Draw(s.Batch, s.White);
                s.Note("focus", box.Composer.IsFocused.ToString());
            });
    }

    private static void Ribbons(CanvasRecordScene s)
    {
        Ribbon[] all = [new() { Bounds = new(20, 20, 260, 70) }, new() { Bounds = new(20, 110, 260, 70) }, new() { Bounds = new(20, 200, 60, 90) }, new() { Bounds = new(20, 300, 260, 90) }];
        all[0].Show(Text("New rank"), Text("Smith"), s.Gear, "still");
        all[1].Show(Text("New rank"), Text(""), styleName: "still");
        all[2].Show(Text("New"), Text("Smith"), s.Gear, "still");
        all[3].Show(Text("New rank"), Text("Smith"), styleName: "tooltip");
        void Draw() { foreach (Ribbon ribbon in all) ribbon.Draw(s.Batch, s.White, s.Font); }
        double time = 0;
        foreach (float step in (float[])[.1f, .9f, 3.3f])
            s.At(time += 20, () => { foreach (Ribbon ribbon in all) ribbon.Update(step); Draw(); });
        s.Through(new SkewedViewport(1.25f, 1, 4, 6), 80, Draw);
    }

    private static void Slots(CanvasRecordScene s)
    {
        var icons = new IconAtlas();
        icons.Register("gear", s.Gear, new(0, 0, .5f, .5f));
        SlotGrid[] grids = [.. ((string?[])["gear", "nobody knows it either", null]).Select((fallback, i) => new SlotGrid(new(20, 20 + 60 * i, 200, 50), 3, 3) { IconAtlas = icons, FallbackIconId = fallback, SlotWidth = 40, SlotHeight = 40 })];
        foreach (SlotGrid grid in grids) { grid.SetContent(0, new("gear")); grid.SetContent(1, new("nobody knows it")); }
        s.At(0, () => { foreach (SlotGrid grid in grids) grid.Draw(s.Batch, s.White, s.Font); });
    }

    private static void Dialogs(CanvasRecordScene s)
    {
        PopupPanel Panel(int buttons, string label)
        {
            var panel = new PopupPanel { Viewport = new(900, 700), WidthFraction = .2f, BodyFont = s.Font, TitleFont = s.Font, TitleContent = Text("Market"), WrapLongLabels = true };
            panel.SetRows([PopupRow.Stat(Text(label), Text(""), Vector4.One), PopupRow.Stat(Text("Iron"), Text("14"), Vector4.One)]);
            panel.SetFooterButtons([.. Enumerable.Range(0, buttons).Select(i => new PopupAction(Text("Go " + i)))]);
            return panel;
        }
        var hand = new DetailHand(s);
        double time = 0;
        foreach (var (buttons, label) in new[] { (0, "Iron bars and brass gears"), (1, "Iron"), (3, "Iron bars and brass gears for the gate of the old smith") })
        {
            PopupPanel panel = Panel(buttons, label);
            s.At(time += 20, () => panel.Draw(s.Batch, s.White, hand.Pointer));
            foreach (Rect button in panel.FooterButtonBounds()) s.Note("button", button);
        }
        s.Note("heights", string.Join(',', Enumerable.Range(0, 20).Select(more => Panel(0, "Iron bars and " + new string('i', more)).PanelRect().Height)));
    }

    private static void Sheets(CanvasRecordScene s)
    {
        var hand = new DetailHand(s);
        double time = 0;
        foreach (Rect safe in new Rect[] { new(20, 20, 200, 12), new(20, 20, 200, 3), new(20, 20, 9, 200) })
        {
            var sheet = new DraggableBottomSheet([BottomSheetDetent.Fixed("low", 90)], "low") { Theme = s.Theme };
            s.At(time += 20, () =>
            {
                sheet.Update(hand.Input, safe, default, 50, .1f);
                sheet.Draw(s.Batch, static (_, _) => { });
                s.Note("handle", sheet.HandleBounds);
                s.Note("content", sheet.ContentBounds);
            });
        }
    }

    private static void Notes(CanvasRecordScene s)
    {
        var note = new Tooltip(s.Font, s.Font) { Viewport = new(900, 700) };
        note.Show(Text("Hammer"), [TooltipLine.Of(Text("for the smith"), Vector4.One)], new(300, 200));
        void Draw() { note.Draw(s.Batch, s.White); s.Note("shown", note.IsVisible.ToString()); }
        s.At(0, Draw);
        s.At(200, Draw);
        s.At(220, () => { note.Hide(); Draw(); });
        s.At(240, Draw);
        var stack = new ToastStack();
        var view = new ToastView(stack, s.Font, new ToastTheme()) { Bounds = new(20, 20, 420, 330), StyleName = "bare" };
        stack.Show(Text(""), duration: 2, icon: "mark");
        s.At(300, () => view.Draw(s.Batch, s.White, s.Font));
        s.Note("picture without words", view.GetToastBounds(0));
    }

    private static void Kept(CanvasRecordScene s)
    {
        using var catalog = LocalizationContext.Use(new KhaozEngine.Tests.App.DictionaryCatalog().Add("Detail.Kept", "The gate of the old smith opens at nine"));
        var history = new ChatHistory(4);
        history.Add(new(new(2001, 1, 15, 9, 0, 0, TimeSpan.Zero), "a", Text("Ann"), LocalizedText.Of(new StringId("Detail.Kept")), "a", ChatEntryKind.Ordinary, false));
        var box = new ChatBox(history, new(20, 20, 200, 220), s.Font) { ShowTimestamps = false };
        var ring = new RadialMenu { SafeBounds = new(300, 0, 600, 600) };
        ring.Open(Text("Forge"), [new(Text("Mend the old gate"), 1), new(Text("Lift"), 2)], new(600, 300), [], Text("How long"));
        void Draw() { box.Draw(s.Batch, s.White); ring.Draw(s.Batch, s.White, s.Font, null); }
        foreach (string style in (string[])["odd.calm", "odd.loud", "bare"])
        {
            box.StyleName = ring.SegmentStyleName = style;
            s.At(20, Draw);
        }
        s.Resize(1.25f, 40);
        s.At(40, Draw);
        s.Resize(1, 60);
        s.At(60, Draw);
        CultureInfo before = CultureInfo.CurrentUICulture;
        using var other = LocalizationContext.Use(new KhaozEngine.Tests.App.DictionaryCatalog().Add("Detail.Kept", "Das Tor geht auf"));
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
        try { s.At(80, Draw); }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    internal static IEnumerable<DetailCase> All =>
    [
        new(Family, "rings with a thick border, a thin band and notes of one letter", Rings), new(Family, "rings whose centre is full of words", Crowded), new(Family, "a note that is hidden and a notice without words", Notes), new(Family, "chats that are resized at their last line", Chats), new(Family, "ribbons without steps and with one text of their own", Ribbons),
        new(Family, "slots whose picture nobody knows", Slots), new(Family, "dialogs with long lines and many buttons", Dialogs), new(Family, "sheets lower than their handle", Sheets), new(Family, "widgets that stay open while their size, style or language changes", Kept),
    ];
}
