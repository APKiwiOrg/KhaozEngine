using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Chat;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Tests.Gui;

/// <summary>Widgets in corners that no other case reaches: too little room, a stale pointer, a font from elsewhere, text that was typed.</summary>
internal static class DetailCornerCases
{
    private const string Family = "DetailRare";

    private static LocalizedText Text(string text) => LocalizedText.Raw(text);

    private static SpriteFont Foreign(CanvasRecordScene s) => SpriteFont.Build(s.Batch.Device, DefaultFont.Bytes, 17);

    private static void Chats(CanvasRecordScene s)
    {
        using var catalog = LocalizationContext.Use(new KhaozEngine.Tests.App.DictionaryCatalog().Add("Detail.Corner", "Sells [alert]ten[/] nails"));
        var noon = new DateTimeOffset(2001, 1, 15, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2001, 1, 15, 12, 0, 0)));
        ChatHistory Talk()
        {
            var history = new ChatHistory(20);
            for (int i = 0; i < 2; i++) history.Add(new(noon, "a", Text("Ann"), MarkupText.Of(new StringId("Detail.Corner")), "a", ChatEntryKind.Ordinary, false));
            history.Add(new(noon, "b", null, Text("The gate opens"), "b", ChatEntryKind.System, false));
            return history;
        }
        var theme = new ChatBoxTheme { InlineStyles = new InlineTextStyles(new InlineTextStyle("alert", new(.9f, .2f, .1f, 1))) };
        ChatBox[] boxes =
        [
            new(Talk(), new(20, 20, 260, 170), s.Font) { Theme = theme }, new(Talk(), new(300, 20, 260, 24), s.Font), new(Talk(), new(580, 20, 260, 200), s.Font) { ShowTimestamps = false },
            new(Talk(), new(860, 20, 3, 200), s.Font) { StyleName = "bare" }, new(Talk(), new(880, 20, 1, 200), s.Font) { StyleName = "bare" }, new(Talk(), new(20, 240, 260, 170)),
        ];
        foreach (ChatBox box in boxes) box.Composer.Text = "Typed words";
        boxes[0].Composer.Focus();
        boxes[2].Composer.StyleName = null;
        var hand = new DetailHand(s);
        foreach (double time in (double[])[0, 20])
            s.At(time, () =>
            {
                foreach (ChatBox box in boxes) box.Update(hand.Pointer, hand.State, .1f);
                foreach (ChatBox box in boxes) box.Draw(s.Batch, s.White);
            });
    }

    private static void Foreigners(CanvasRecordScene s)
    {
        SpriteFont foreign = Foreign(s);
        var panel = new PopupPanel { Viewport = new(460, 330), BodyFont = foreign, TitleFont = foreign, TitleContent = Text("Market"), WrapLongLabels = true };
        panel.SetRows([PopupRow.Stat(Text("A line with a mark that runs on over the whole of the width"), default, Vector4.One, new Vector4(.2f, .8f, .4f, 1)), PopupRow.Stat(Text("Iron"), Text("14"), Vector4.One)]);
        var stack = new ToastStack();
        stack.Show(Text("The gate         is      open      and     stays      open"), duration: 2, icon: "mark");
        stack.Show(Text("Lost" + new string(' ', 90) + "Lost"), duration: 2);
        var view = new ToastView(stack, foreign) { Bounds = new(480, 20, 300, 330) };
        var font = s.FontOf("plain.line");
        TextArea[] areas = [new(new(20, 400, 190, 90), font, foreign) { StyleName = "window.title" }, new(new(230, 400, 190, 90), foreign, font) { StyleName = "window.title" }];
        foreach (TextArea area in areas) area.SetText("One line that wraps around the field");
        var hand = new DetailHand(s);
        foreach (var (time, size) in new[] { (0d, 10f), (20, 90), (40, 90), (60, 400) })
            s.At(time, () =>
            {
                panel.IconSize = size;
                panel.Draw(s.Batch, s.White, hand.Pointer);
                s.Note("panel", panel.PanelRect());
                hand.Move(new(view.GetToastBounds(1).X + 20, view.GetToastBounds(1).Y + 9));
                view.Update(hand.Pointer);
                view.Draw(s.Batch, s.White, foreign);
                foreach (TextArea area in areas) area.Draw(s.Batch, s.White);
            });
    }

    private static void Lists(CanvasRecordScene s)
    {
        DropdownOption[] options = [.. ((string[])["First", "Second", "Third", "Fourth"]).Select((name, i) => new DropdownOption(Text(name), i))];
        Dropdown[] menus = [new(options, new(20, 20, 27, 31)) { ShowChevron = true }, new(options, new(240, 20, 130, 31)) { PopupViewport = new(230, 10, 200, 120) }, new(options, new(460, 20, 130, 31)) { PopupViewport = new(450, 10, 200, 105) }];
        var hand = new DetailHand(s);
        void Draw()
        {
            foreach (Dropdown menu in menus) menu.Draw(s.Batch, s.White, s.Font);
            foreach (Dropdown menu in menus) menu.DrawOverlay(s.Batch, s.White, s.Font, hand.Pointer);
        }
        foreach (Dropdown menu in menus) menu.Open();
        foreach (Dropdown menu in menus) { menu.Update(hand.Input, true); menu.HighlightNext(); menu.HighlightNext(); menu.HighlightNext(); }
        s.At(0, Draw);
        foreach (float wheel in (float[])[.4f, .4f]) s.At(20 + wheel, () => { hand.Move(new(300, 90), scroll: wheel); menus[1].Update(hand.Pointer, wheel); menus[2].Update(hand.Pointer, wheel); Draw(); });
        menus[1].PopupViewport = null;
        s.At(40, Draw);
    }

    private static void Tabs(CanvasRecordScene s)
    {
        TabBarItem[] items = [new(Text("Arms and armour")), new(Text("Gems")) { Icon = "mark" }, new(Text("Illwill")), new(Text("AVATAR"))];
        float at = 20;
        var bars = new List<TabBar>();
        foreach (float scale in (float[])[.83f, 1.1f, 1.37f])
        foreach (float width in (float[])[41, 58, 77])
        {
            bars.Add(new(items, null, new(20, at, 400, 40)) { TabWidth = width, TabHeight = 30, DrawMode = TabBarDrawMode.Flat, TextScale = scale });
            bars.Add(new(items, null, new(440, at, 400, 40)) { TabWidth = width, TabHeight = 30, TextScale = scale });
            at += 44;
        }
        var hand = new DetailHand(s);
        Rect tab = bars[0].TabRect(1);
        hand.Move(new(tab.X + 9, tab.Y + 9));
        void Draw() { foreach (TabBar bar in bars) bar.Draw(s.Batch, s.White); }
        s.At(0, () => { foreach (TabBar bar in bars) bar.Update(hand.Pointer); Draw(); });
        s.At(20, () => { hand.Press(new(tab.X + 9, tab.Y + 9)); bars[0].Update(hand.Pointer); Draw(); });
        foreach (double time in (double[])[40, 60, 80]) s.At(time, Draw);
    }

    private static void Sheets(CanvasRecordScene s)
    {
        var sheet = new DraggableBottomSheet([BottomSheetDetent.Fixed("low", 90), BottomSheetDetent.Fixed("high", 190)], "high") { Theme = s.Theme };
        ProgressBar[] bars = [new(new(300, 20, 120, 20), .9f) { FillStyleName = "come.go" }, new(new(300, 60, 120, 20), .9f) { FillStyleName = "come.go", FrontStyleName = "come.go" }];
        var swiped = new DraggableBottomSheet([BottomSheetDetent.Fixed("low", 90), BottomSheetDetent.Fixed("high", 190)], "low") { Theme = s.Theme };
        DetailHand hand = new(s), fingers = new(s);
        Vector2 body = new(140, 200);
        foreach (var (time, step) in ((double, Action)[])
            [(0, () => hand.Move(body)), (20, () => hand.Move(body)), (40, () => hand.Press(body)), (60, () => hand.Move(body + new Vector2(0, 30), down: true)), (80, () => hand.Move(body + new Vector2(0, 45), down: true)), (100, () => hand.Move(body + new Vector2(0, 50), down: true))])
            s.At(time, () =>
            {
                step();
                sheet.Update(hand.Input, new Rect(20, 20, 240, 260), default, 300, .03f);
                s.Note("content", sheet.ContentBounds);
                sheet.Draw(s.Batch, (box, _) => ThemeDraw.Box(s.Batch, box with { Height = 30 }, "bare"));
                foreach (ProgressBar bar in bars) bar.Draw(s.Batch, s.White, s.Font);
            });
        Vector2 held = new(570, 250);
        for (int step = 0; step < 7; step++)
            s.At(140 + 20 * step, () =>
            {
                Rect handle = swiped.HandleBounds;
                if (step is 2 or 3) fingers.Swipe(new(handle.X + handle.Width / 2, handle.Y + handle.Height / 2), 2, step == 2 ? PointerGestureInputPhase.Began : PointerGestureInputPhase.Ended);
                else if (step == 4) fingers.Press(held);
                else if (step > 4) fingers.Move(held + new Vector2(0, 20 * (step - 4)), down: true);
                swiped.Update(fingers.Input, new Rect(450, 20, 240, 260), default, 300, .03f);
                swiped.Draw(s.Batch, (box, _) => ThemeDraw.Box(s.Batch, box with { Height = 30 }, "bare"));
            });
    }

    private static void Narrow(CanvasRecordScene s) => s.At(330, () =>
    {
        Xunit.Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
        WidgetPart part = default;
        int at = 0;
        foreach (float width in (float[])[18, 30, 60])
        foreach (string? icon in (string?[])[null, "mark"])
            paint.Button(new(20 + 70 * at++, 20, width, 120), "button", "Gate", StyleState.Rest, 1, 1, ref part, icon: icon);
        paint.Button(new(20, 150, 60, 5.5f), "button", "Gate", StyleState.Rest, 1, 1, ref part, icon: "mark");
        foreach (string words in (string[])["Gate\nWay", "Gate \nWay"]) paint.Button(new(20 + 70 * at++, 20, 60, 120), "button", words, StyleState.Rest, 1, 1, ref part);
        s.Batch.SetScissor(new(20, 160, 60, 20));
        var box = paint.Begin(new(30, 165, 90, 40), "glow.part", StyleState.Rest, ref part);
        paint.Flare(box, .7f);
        paint.End(box);
        s.Batch.ClearScissor();
    });

    private static void Pieces(CanvasRecordScene s) => s.At(0, () =>
    {
        Xunit.Assert.True(WidgetPaint.TryOpen(s.Batch, out var paint));
        Vector4 ink = new(.2f, .4f, .6f, 1);
        ColoredTextRun[][] lines = [[new("a", ink), new("bc", ink)], [new(null!, ink), new("ab", ink), new(null!, ink), new("c", ink)], [new("abc", ink), new("", ink)]];
        for (int i = 0; i < lines.Length; i++) paint.Lines(s.Font, "abc", lines[i], new(20, 20 + 30 * i), 1, 1, ink);
        WidgetPart part = default;
        foreach (string style in (string[])["bare", "odd", "last.place", "edge.over"])
        foreach (float at in (float[])[120.499999f, 180.25f, 240.5f])
            paint.Box(new(at, at - 100, 41, 37), style, style == "odd" ? StyleState.Hover : StyleState.Rest, ref part);
        ThemeAssets assets = s.Theme.Assets;
        new ThemeIconDrawing(s.Batch.OpenCanvas(out _)!).Icon(assets, paint.Begin(new(300, 20, 30, 30), "bare", StyleState.Rest, ref part).Draw, assets.Styles.Icon("nobody"), new(300, 20), 12);
    });

    private static void Strips(CanvasRecordScene s)
    {
        GuiSurface[] strips = [.. Enumerable.Range(0, 2).Select(_ => new GuiSurface(s.White))];
        var hand = new DetailHand(s);
        foreach (var (time, place) in new[] { (0d, new Vector2(-10)), (20, new(60, 110)), (40, new(60, 110)), (60, new(60, 110)) })
            s.At(time, () =>
            {
                hand.Move(place);
                for (int i = 0; i < strips.Length; i++)
                {
                    strips[i].Begin(s.Batch, hand.Pointer);
                    for (int at = 0; at < 14 + i; at++) strips[i].Button(s.Font, new(20 + 50 * at, 20 + 30 * i, 44, 24), Text("b"));
                    strips[i].Slider(new(20, 100 + 40 * i, 120, 20), .4f);
                }
            });
        for (int gone = 1; gone < 3; gone++)
        {
            var strip = new GuiSurface(s.White);
            foreach (var (time, before, place) in new[] { (0, 3, new Vector2(-10)), (20, 3, new(60, 190)), (40, 3 - gone, new(60, 190)), (60, 3 - gone, new(60, 190)) })
                s.At(100 * gone + time, () =>
                {
                    hand.Move(place);
                    strip.Begin(s.Batch, hand.Pointer);
                    for (int at = 0; at < before; at++) strip.Button(s.Font, new(20 + 50 * at, 150, 44, 24), Text("b"));
                    strip.Slider(new(20, 180, 120, 20), .4f);
                });
        }
    }

    private static void Notes(CanvasRecordScene s)
    {
        TooltipLine[] lines =
        [
            TooltipLine.Of(Text("Plain words that go over more than one line"), Vector4.One), TooltipLine.OfSegments([new(Text("Ink ")), new(Text("and gold"), new Vector4(1, .8f, .2f, 1))], Vector4.One) with { TitleFont = true, Scale = 1.25f },
            TooltipLine.Of(Text("Gear"), Vector4.One) with { Icon = new(s.Gear, new(0, 0, 1, 1), 15) },
        ];
        var still = new Tooltip(s.Font, s.Font) { Viewport = new(900, 600), StyleName = "bare", MaxWidth = 190 };
        TooltipMetrics own = TooltipMetrics.Default with { PadX = 12, PadY = 3, TitleGap = 9, LineSpacing = 1, TitleRightGap = 21, IconGap = 6 };
        still.Show(Text("Hammer"), Text("rare"), lines, new(450, 300));
        TooltipMetrics[] changes =
        [
            own, own with { PadX = 20 }, own with { PadX = 20, PadY = 14 }, own with { PadX = 20, PadY = 14, RightPad = 2 }, own with { PadX = 20, PadY = 14, RightPad = 2, BottomPad = 1 }, own with { PadX = 9, PadY = 14, RightPad = 2, BottomPad = 1 }, own with { PadX = 9, PadY = 5, RightPad = 2, BottomPad = 1 },
            own with { TitleGap = 17 }, own with { TitleGap = 17, TitleRightGap = 2 }, own with { TitleGap = 17, TitleRightGap = 2, LineSpacing = 8 }, own with { TitleGap = 17, TitleRightGap = 2, LineSpacing = 8, IconGap = 19 },
        ];
        for (int i = 0; i < changes.Length; i++)
            s.At(20 * i, () =>
            {
                still.Metrics = changes[i];
                still.Draw(s.Batch, s.White);
            });
        var moving = new Tooltip(s.Font, s.Font) { Viewport = new(900, 600) };
        moving.Show(Text("Hammer"), lines[..1], new(300, 200));
        foreach (var (time, x) in new[] { (200d, 300f), (220, 300), (240, 330), (260, 330) })
            s.At(time, () =>
            {
                moving.Show(Text("Hammer"), lines[..1], new(x, 200));
                moving.Draw(s.Batch, s.White);
            });
    }

    private static void Sizes(CanvasRecordScene s)
    {
        SlotGrid[] grids = [new(new(20, 20, 400, 100), 3, 1) { StyleName = "slot.high", SlotHeight = 30 }, new(new(20, 140, 400, 100), 3, 1) { StyleName = "slot.wide", SlotWidth = 30 }, new(new(20, 260, 400, 100), 3, 1), new(new(20, 380, 400, 100), 3, 1) { SlotSize = 40, CountFormatter = (index, _) => "n" + index }];
        foreach (SlotGrid grid in grids) grid.SetContent(0, new SlotContent("gear", Vector4.One, 0, 3));
        NumberField[] numbers = [new(new(460, 20, 90, 34), 0) { Decimals = 0 }, new(new(460, 60, 90, 34), 0)];
        var hand = new DetailHand(s);
        void Draw()
        {
            foreach (SlotGrid grid in grids) grid.Draw(s.Batch, s.White, s.Font);
            foreach (NumberField number in numbers) number.Draw(s.Batch, s.White, s.Font);
        }
        s.At(0, Draw);
        Rect first = grids[2].SlotRect(0);
        hand.Move(new(first.X + 1, first.Y + 3));
        s.At(20, () => { grids[2].Update(hand.Pointer); Draw(); });
        foreach (double time in (double[])[40, 60, 80, 100]) s.At(time, Draw);
    }

    private static void Words(CanvasRecordScene s)
    {
        TextInput hint = new(new(20, 20, 90, 30), s.Font) { StyleName = "bare", PlaceholderContent = Text("A hint that is far too long for its field") };
        SpriteFont points = s.Theme.Font("plain.line", ThemePass.Points), plain = s.FontOf("plain.line");
        TextArea[] areas = [new(new(20, 60, 150, 90), plain, points) { StyleName = "odd" }, new(new(200, 60, 150, 90), points, plain) { StyleName = "odd" }];
        foreach (TextArea area in areas) area.SetText("One line that wraps around the field");
        void Draw()
        {
            hint.Draw(s.Batch, s.White);
            foreach (TextArea area in areas) area.Draw(s.Batch, s.White);
        }
        s.At(0, Draw);
        s.Through(new SkewedViewport(1.25f, 1.25f, 4, 6), 20, Draw, 1.5f);
        foreach (float size in (float[])[1.5f, 1])
        {
            s.Resize(size, 30);
            s.At(40, Draw);
        }
    }

    private sealed class Ruler(float letter) : ITextMeasurer
    {
        public float LineHeight => letter * 2;
        public Vector2 Measure(string text) => new(text.Length * letter, letter * 2);
    }

    private static void Late(CanvasRecordScene s)
    {
        var panel = new PopupPanel { Viewport = new(460, 330), BodyFont = s.Font, TitleFont = s.Font, TitleContent = Text("Market"), ShowPrimaryAction = true };
        panel.SetRows([PopupRow.Stat(Text("Iron"), Text("14"), Vector4.One)]);
        var ring = new RadialMenu { SafeBounds = new(460, 0, 440, 440) };
        ring.Open(Text("Forge"), [new(Text("Mend"), 1, Enabled: false), new(Text("Lift"), 2, Enabled: false)], new(680, 220), [new(Text("Once"), 0), new(Text("Twice"), 1)], Text("How long"));
        var list = new ScrollablePanel(new(20, 400, 120, 90)) { Theme = s.Theme, ItemCount = 9, ItemHeight = 20, ScrollbarStyleName = "amount.fat" };
        var hand = new DetailHand(s);
        void Draw()
        {
            panel.Draw(s.Batch, s.White, hand.Pointer);
            ring.Draw(s.Batch, s.White, s.Font, null);
            list.DrawBackground(s.Batch, s.White);
            list.BeginClip(s.Batch);
            list.EndClip(s.Batch);
        }
        s.At(0, Draw);
        Rect primary = panel.PrimaryBounds();
        panel.ShowPrimaryAction = false;
        s.At(20, () => { hand.Move(new(primary.X + 7, primary.Y + 7)); panel.Update(hand.Pointer, 0); ring.Update(hand.Pointer, .03f); panel.ShowPrimaryAction = true; Draw(); });
        s.At(40, Draw);
        var bar = new ProgressBar(new(200, 400, 120, 20), .8f) { FollowLoss = true };
        foreach (var (time, value, length) in new[] { (0d, .8f, 100f), (10, .5f, 100), (30, .5f, 100), (200, .3f, 100), (250, .3f, 100), (260, .3f, .5f), (270, .1f, .5f), (280, .1f, .5f), (290, .1f, .5f) })
        {
            bar.Fraction = value;
            s.Note("trailing value", RecordBits.Float(bar.TrailingValue(time, length)));
        }
    }

    private static void Turning(CanvasRecordScene s)
    {
        IconAtlas first = new(), second = new();
        first.Register("gear", s.Gear, new(0, 0, .5f, .5f));
        second.Register("gear", s.Gear, new(.5f, .5f, 1, 1));
        RadialMenuEntry[] three = [new(Text("Mend"), 1, "gear", Detail: Text("needs iron")), new(Text("Break the old anvil"), 2, Enabled: false, Detail: Text("too heavy")), new(Text("Lift"), 3, Detail: Text("light"))];
        RadialMenuEntry[] others = [three[2], three[0] with { IconId = null }, three[1]], five = [.. three, new(Text("Go"), 4), new(Text("Stay where you are"), 5)];
        RadialMenuChoice[] two = [new(Text("Once"), 0), new(Text("Twice"), 1)], swapped = [two[1], two[0]], one = [two[0]];
        var ring = new RadialMenu { SafeBounds = new(0, 0, 900, 700) };
        var hand = new DetailHand(s);
        IconAtlas icons = first;
        Vector2 place = new(400, 300);
        (RadialMenuEntry[] Entries, RadialMenuChoice[] Choices) shown = (three, two);
        void Open(RadialMenuEntry[] entries, RadialMenuChoice[] choices)
        {
            shown = (entries, choices);
            ring.Open(Text("Forge"), entries, place, choices, Text("How long"));
        }
        Action[] changes =
        [
            () => Open(three, two), () => Open(others, two), () => Open(others, swapped), () => Open(others, one), () => Open(five, one), () => { place = new(410, 300); Open(five, one); },
            () => ring.Metrics = ring.Metrics with { OuterRadius = 160 }, () => ring.Metrics = ring.Metrics with { LabelScale = .6f }, () => ring.Metrics = ring.Metrics with { BorderThickness = 6 }, () => ring.ShowEnabledEntryDetails = true, () => ring.ShowEnabledEntryDetails = false,
            () => { Open(three, two); icons = second; }, () => icons = first, () => { Vector2 wedge = RadialMenu.LabelPoint(place, 2, shown.Entries.Length, ring.Metrics); hand.Move(wedge); ring.Update(hand.Pointer, .03f); }, () => { hand.Press(hand.Pointer.Position); ring.Update(hand.Pointer, .03f); }, () => { },
        ];
        for (int i = 0; i < changes.Length; i++)
            s.At(20 * i, () =>
            {
                changes[i]();
                ring.Draw(s.Batch, s.White, s.Font, icons);
            });
    }

    private static void Measured(CanvasRecordScene s)
    {
        ContextMenuEntry[] entries = [ContextMenuEntry.Of(Text("Open"), Text("12")), ContextMenuEntry.Of(Text("Lock the gate"))];
        var menu = new ContextMenu(new Ruler(11), new Ruler(6)) { Viewport = new(700, 500) };
        menu.Open(Text("Gate"), entries, new(60, 70));
        s.Note("menu", menu.Bounds);
        s.Note("entry", menu.EntryBounds(1));
    }

    internal static IEnumerable<DetailCase> All =>
    [
        new(Family, "chats with typed words, lines said twice and no room", Chats), new(Family, "widgets with a font of another maker", Foreigners), new(Family, "open dropdowns cut at their ends", Lists),
        new(Family, "tabs whose words just fit at another scale", Tabs), new(Family, "a sheet drawn down by its body, and one after a swipe on its handle", Sheets), new(Family, "a strip that grows in the middle of a slider", Strips),
        new(Family, "notes whose measures change one by one", Notes), new(Family, "slots with one side set and a pointer that is gone", Sizes), new(Family, "words in another pass and another size", Words), new(Family, "a menu that only measures", Measured), new(Family, "a ring in which one thing changes at a time", Turning), new(Family, "a button that comes late, a ring with nothing to choose and a bar without room", Late), new(Family, "narrow high buttons and a light behind a scissor", Narrow),
        new(Family, "a line in pieces of one letter or none, pictures just below half a pixel and an icon that nobody knows", Pieces),
    ];
}
