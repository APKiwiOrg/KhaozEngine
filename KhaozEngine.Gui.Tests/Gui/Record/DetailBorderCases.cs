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

/// <summary>Widgets at the borders of their own rules, and draws that fail half way.</summary>
internal static class DetailBorderCases
{
    private const string Family = "DetailBorders";
    private static readonly Vector4 Red = new(.9f, .2f, .1f, .8f), Green = new(.2f, .8f, .3f, .9f), Blue = new(.1f, .3f, .9f, .7f), Lilac = new(.7f, .5f, .9f, 1), Gold = new(.9f, .8f, .2f, .6f);
    private static readonly SkewedViewport Skewed = new(1.25f, .8f, 7.5f, -3.25f);
    private static LocalizedText Text(string value) => LocalizedText.Raw(value);

    private static void Chats(CanvasRecordScene s)
    {
        var local = new DateTime(2001, 1, 15, 9, 5, 0);
        var morning = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        using var catalog = LocalizationContext.Use(new KhaozEngine.Tests.App.DictionaryCatalog().Add("Detail.Chat", "Sells [alert]ten[/] bars"));
        ChatEntry Say(string key, string? author, LocalizedText text, ChatEntryKind kind = ChatEntryKind.Ordinary) => new(morning, key, author is null ? null : Text(author), text, key, kind, false);
        ChatHistory Talk(params ChatEntry[] entries)
        {
            var history = new ChatHistory(20);
            foreach (ChatEntry entry in entries) history.Add(entry);
            return history;
        }
        ChatEntry marked = new(morning, "m", Text("Ann"), MarkupText.Of(new StringId("Detail.Chat")), "m", ChatEntryKind.Ordinary, false, RepeatCount: 3);
        ChatEntry gate = Say("g", null, Text("The  gate   opens wide for all"), ChatEntryKind.System);
        SpriteFont author = s.Theme.Font("text.label"), body = s.Theme.PartFont("chat", ThemePass.Default);
        float half = 2 * (author.Measure("Ann").X + body.Measure(" ").X);
        ChatBox[] boxes =
        [
            new(Talk(marked, marked, gate, gate, Say("a", "Ann", Text("Two  words   apart and more of them"))), new(20, 20, 200, 180), s.Font) { StyleName = "glow.card" },
            new(Talk(Say("a", "Ann", Text("Half"))), new(240, 20, half, 120), s.Font) { StyleName = "bare", ShowTimestamps = false }, new(Talk(Say("a", "Ann", Text("Less"))), new(340, 20, half - .5f, 120), s.Font) { StyleName = "bare", ShowTimestamps = false },
            new(Talk(Say("a", "A", Text("Thin")), gate), new(440, 20, 21, 120), s.Font), new(Talk(Say("a", "A", Text("Low")), gate), new(480, 20, 90, 30), s.Font), new(Talk(), new(600, 20, 90, 90), s.Font),
        ];
        var hand = new DetailHand(s);
        void Draw() { foreach (ChatBox box in boxes) box.Draw(s.Batch, s.White); ThemeDraw.Box(s.Batch, new(700, 20, 20, 20), "glow.part"); }
        s.At(0, Draw);
        s.At(20, () => { hand.Move(new(60, 60)); foreach (ChatBox box in boxes) box.Update(hand.Pointer, hand.State, .1f); Draw(); });
        s.At(40, Draw);
        s.At(60, Draw);
    }

    private static void Menus(CanvasRecordScene s)
    {
        SpriteFont pixels = s.Theme.Font("text", ThemePass.Pixels), points = s.Theme.Font("text", ThemePass.Points);
        ContextMenuEntry[] entries = [ContextMenuEntry.Of(Text("Take"), Text("12")), ContextMenuEntry.Of(Text("Leave"))];
        ContextMenu[] menus =
        [
            new(pixels, points) { Viewport = new(900, 600), RowStyleName = "menu.tall" }, new(points, pixels) { Viewport = new(900, 600), StyleName = "menu.wide" }, new(points, points) { Viewport = new(900, 600), StyleName = "menu.high", TitleStyleName = "deep.line" },
        ];
        for (int i = 0; i < menus.Length; i++) menus[i].Open(Text("Chest"), entries, new(20 + 280 * i, 20));
        var hand = new DetailHand(s);
        void Draw() { foreach (ContextMenu menu in menus) menu.Draw(s.Batch, s.White); }
        s.At(0, Draw);
        Rect row = menus[0].EntryBounds(1);
        s.At(20, () => { hand.Move(new(row.X + 5, row.Y + 5)); foreach (ContextMenu menu in menus) menu.Update(hand.Pointer); Draw(); });
        s.At(40, Draw);
        s.At(60, Draw);
        s.Through(Skewed, 80, Draw);
        foreach (ContextMenu menu in menus) s.Note("menu", menu.Bounds);
    }

    private static void Dropdowns(CanvasRecordScene s)
    {
        DropdownOption[] options = [.. ((string[])["First", "Second", "Third", "Fourth", "Fifth"]).Select((name, i) => new DropdownOption(Text(name), i))];
        float rows = 31;
        Dropdown[] menus =
        [
            new(options, new(20, 20, 130, rows)) { ShowChevron = true, PopupViewport = new(10, 10, 200, 20 + rows * 4) }, new(options, new(240, 20, 130, rows)) { ShowChevron = true, PopupViewport = new(230, 10, 200, 20 + rows * 3.5f) },
            new(options[..2], new(460, 20, 130, rows)) { PopupViewport = new(450, 10, 200, 300) }, new(options[..3], new(680, 20, 130, rows)) { RowStyleName = "paint" },
        ];
        var hand = new DetailHand(s);
        void Draw()
        {
            foreach (Dropdown menu in menus) menu.Draw(s.Batch, s.White, s.Font);
            foreach (Dropdown menu in menus) menu.DrawOverlay(s.Batch, s.White, s.Font, hand.Pointer);
        }
        s.At(0, () => { foreach (Dropdown menu in menus) menu.Update(hand.Input, true); Draw(); });
        foreach (Dropdown menu in menus) menu.Open();
        for (int i = 0; i < 6; i++)
        {
            s.At(20 + 20 * i, Draw);
            foreach (Dropdown menu in menus) { menu.HighlightNext(); s.Note("list", menu.PopupBounds); }
        }
        foreach (float wheel in (float[])[-.5f, -1, 1, .5f])
            s.At(200 + 10 * wheel, () => { hand.Move(new(60, 90), scroll: wheel); foreach (Dropdown menu in menus) menu.Update(hand.Pointer, wheel); Draw(); });
    }

    private static void Surfaces(CanvasRecordScene s)
    {
        GuiStyle loud = GuiStyle.Default with { Text = Red, HoverText = Green, PressText = Blue, DisabledText = Lilac, Border = Gold, HoverBorder = Red, PressBorder = Green, DisabledBorder = Blue, SelectedBorder = Lilac, BorderThickness = 2 };
        GuiStyle plain = GuiStyle.Default;
        var hand = new DetailHand(s);
        GuiSurface[] strips = [.. Enumerable.Range(0, 5).Select(_ => new GuiSurface(s.White))];
        var gui = new GuiSurface(s.White);
        void Draw(double time, Vector2 place, bool down = false, bool edge = false) => s.At(time, () =>
        {
            hand.Move(place, down, edge);
            gui.Begin(s.Batch, hand.Pointer);
            for (int i = 0; i < 2; i++)
            for (int state = 0; state < 4; state++)
            {
                GuiStyle style = i == 0 ? loud : plain;
                gui.Button(s.Font, new(20 + 100 * state, 20 + 50 * i, 90, 40), Text("Press"), style, enabled: state % 2 == 0, selected: state > 1);
                gui.IconButton(new(20 + 100 * state, 130 + 50 * i, 90, 40), "mark", style, enabled: state % 2 == 0, selected: state > 1);
            }
            gui.Slider(new(440, 20, 100, 5), -.5f);
            gui.Slider(new(440, 40, 100, 30), .5f);
            gui.Label(s.Font, new Rect(440, 80, 90, 30), Text("Free"), Red);
            gui.StatChip(new(440, 120, 90, 30), "mark", Text("Iron"), Text("3"), s.Font, plain);
            gui.Panel(new(440, 160, 90, 30), Red);
            for (int i = 0; i < strips.Length; i++)
            {
                strips[i].Begin(s.Batch, hand.Pointer);
                for (int n = 0; n < 12 + i; n++) strips[i].Panel(new(600 + 12 * n, 20 + 40 * i, 9, 9), Blue);
                strips[i].Slider(new(600, 32 + 40 * i, 90, 20), .4f, plain, enabled: time < 30);
            }
        });
        Draw(0, new(-10));
        foreach (float y in (float[])[40, 90, 150, 200])
        foreach (float x in (float[])[40, 140, 240, 340])
        {
            Draw(20 + y * 4 + x, new(x, y));
            if (x < 100) Draw(25 + y * 4 + x, new(x, y), true, true);
        }
        Draw(1200, new(480, 55), true, true);
    }

    private static void Fields(CanvasRecordScene s)
    {
        NumberField[] numbers = [new(new(20, 20, 90, 30), 12) { StyleName = "paint", CaretColor = Red }, new(new(120, 20, 90, 30), 12) { StyleName = "paint", Enabled = false }];
        TextInput[] inputs =
        [
            new(new(20, 70, 130, 30), s.Font) { StyleName = "paint", CursorColor = Green, PlaceholderContent = Text("Search the whole long list") }, new(new(160, 70, 130, 30), s.Font) { StyleName = "paint", Text = "Iron", TextColor = Blue }, new(new(300, 70, 130, 30), s.Font),
        ];
        TextArea[] areas =
        [
            new(new(20, 120, 130, 70), s.Font, s.Font) { StyleName = "paint" }, new(new(160, 120, 130, 70), s.Font) { TextScale = .75f },
            new(new(300, 120, 130, 70), s.Font, s.Font) { TextScale = 0 }, new(new(440, 120, 130, 70), s.Font, s.Font) { TextScale = float.NaN }, new(new(580, 120, 130, 70), s.Font, s.Font) { StyleName = "paint", PlaceholderContent = Text("Write") },
        ];
        for (int i = 0; i < 4; i++) areas[i].SetText("Iron bars " + i);
        var hand = new DetailHand(s);
        void Draw()
        {
            foreach (NumberField number in numbers) number.Draw(s.Batch, s.White, s.Font);
            foreach (TextInput input in inputs) input.Draw(s.Batch, s.White);
            foreach (TextArea area in areas) area.Draw(s.Batch, s.White);
        }
        void Step(double time, Vector2 place, bool down = false) => s.At(time, () =>
        {
            hand.Move(place, down, down);
            foreach (NumberField number in numbers) number.Update(hand.Input, .1f);
            foreach (TextInput input in inputs) input.Update(hand.Pointer, hand.State, .1f);
            foreach (TextArea area in areas) area.Update(hand.Pointer, hand.State, .1f);
            Draw();
        });
        s.At(0, Draw);
        foreach (float y in (float[])[35, 85, 150]) Step(100 + y, new(60, y));
        foreach (float y in (float[])[35, 85, 150]) { Step(300 + y * 2, new(60, y), true); Step(305 + y * 2, new(60, y)); }
        s.Resize(1.3f, 890);
        s.At(900, Draw);
        s.Resize(1, 940);
        s.At(950, Draw);
    }

    private static void Dialogs(CanvasRecordScene s)
    {
        SpriteFont points = s.Theme.Font("text", ThemePass.Points);
        PopupRow[] rows =
        [
            PopupRow.Header(Text("A heading that runs on and on over the whole width of the dialog and further")), PopupRow.Stat(Text("A label with a value that runs on and on over the whole width"), Text("3"), Red),
            PopupRow.Stat(Text("A label without a value that runs on and on over the whole width"), default, Red), PopupRow.Spacer(), PopupRow.Stat(Text("Iron"), Text("14"), Red, Green), PopupRow.Stat(Text("Wood"), Text("9"), Gold), PopupRow.Stat(Text("Salt"), Text("2"), Gold), PopupRow.Stat(Text("Tin"), Text("1"), Gold),
        ];
        PopupPanel[] panels =
        [
            new() { Viewport = new(460, 900), TitleFont = points, TitleContent = Text("Title only"), StyleName = "glow.card", WrapLongLabels = true }, new() { Viewport = new(460, 300), BodyFont = s.Font, TitleFont = points, TitleContent = Text("One button"), ShowPrimaryAction = false, StyleName = "glow.card" },
            new() { Viewport = new(460, 300), BodyFont = s.Font, TitleContent = Text("No button"), ShowPrimaryAction = false, RowHeight = 20, MaxHeightFraction = .8f }, new() { Viewport = new(60, 300), BodyFont = s.Font, TitleContent = Text("Narrow"), WrapLongLabels = true },
        ];
        foreach (PopupPanel panel in panels) panel.SetRows(rows);
        panels[1].SetFooterButtons([new(Text("Buy"))]);
        foreach (PopupPanel panel in panels)
        {
            var hand = new DetailHand(s);
            void Draw() { panel.Draw(s.Batch, s.White, hand.Pointer); ThemeDraw.Box(s.Batch, new(700, 20, 20, 20), "glow.part"); }
            s.At(0, Draw);
            s.Note("panel", panel.PanelRect());
            s.Note("content", panel.ContentRect());
            foreach (float wheel in (float[])[-1, -2, -99])
                s.At(20 - wheel, () => { hand.Move(new(200, 140), scroll: wheel); panel.Update(hand.Pointer, wheel); Draw(); });
            panel.SetRows(rows[3..6]);
            s.At(150, Draw);
            panel.SetRows(rows);
        }
    }

    private static void Bars(CanvasRecordScene s)
    {
        ProgressBar[] bars =
        [
            .. Enum.GetValues<FillDirection>().Select((direction, i) => new ProgressBar(new(20 + 60 * i, 20, 50, 41), .4f) { FillDirection = direction, LossFraction = .7f }),
            new(new(260, 20, 90, 21), .55f) { SegmentCount = 2, FillColor = Red }, new(new(260, 50, 90, 21), .55f) { SegmentCount = 5, FillColor = Red, SegmentFillMode = SegmentFillMode.Discrete, SegmentSpacing = .5f },
            new(new(260, 80, 90, 21), .55f) { SegmentCount = 5, SegmentSpacing = 0 }, new(new(260, 110, 90, 21), .55f) { LossFraction = float.NaN }, new(new(360, 20, 90, 21), .55f) { LossFraction = -3 }, new(new(360, 50, 90, 21), .55f) { LossFraction = 3 }, new(new(360, 80, 90, 21), .55f) { LossFraction = .55f },
            new(new(360, 110, 90, 21), 0) { LossFraction = .3f }, new(new(460, 20, 90, 21), 1), new(new(460, 50, 21, 90), .5f) { FillDirection = FillDirection.BottomToTop, SegmentCount = 3, FillStyleName = "glow.part" },
            new(new(500, 50, 90, 31), .5f) { Style = GuiStyle.Default with { Skin = new() { Texture = s.Gear, SourcePixelWidth = 24, SourcePixelHeight = 16, InsetLeft = 3, InsetTop = 4, InsetRight = 5, InsetBottom = 6 } } },
        ];
        s.At(0, () => { foreach (ProgressBar bar in bars) bar.Draw(s.Batch, s.White, s.Font); });
        s.Through(Skewed, 20, () => { foreach (ProgressBar bar in bars) bar.Draw(s.Batch, s.White, s.Font); });
        for (uint walk = 1; walk <= 5; walk++)
        {
            uint seed = walk;
            int Next(int range) => (int)((seed = seed * 1_664_525 + 1_013_904_223) >> 16) % range;
            var bar = new ProgressBar(new(0, 0, 100, 10), .8f) { FollowLoss = true };
            double now = 0;
            for (int i = 0; i < 40; i++)
            {
                now += new[] { 0, 10, 30, 60, 200, -20 }[Next(6)];
                if (Next(3) == 0) bar.Fraction = Next(11) / 10f;
                bar.FollowLoss = Next(12) != 0;
                bar.LossFraction = new[] { .5f, float.NaN, -1, 2 }[Next(4)];
                s.Note("loss", RecordBits.Float(bar.TrailingValue(now, Next(9) == 0 ? 0 : Next(7) == 0 ? 50 : 100)));
            }
        }
    }

    private static void Rings(CanvasRecordScene s)
    {
        RadialMenuEntry[] entries = [new(Text("Mend"), 1, "mark", InitialChoiceTag: 0), new(Text("Lift"), 3, InitialChoiceTag: 2), new(Text("Go"), 4, InitialChoiceTag: 1)];
        RadialMenuChoice[] choices = [new(Text("Once"), 0), new(Text("Twice"), 1), new(Text("Thrice"), 2)];
        var inner = new ContextMenu(s.Font, s.Font) { Viewport = new(900, 700) };
        RadialMenu[] menus = [new() { SafeBounds = new(0, 0, 900, 700) }, new() { SafeBounds = new(0, 0, 900, 700), InteractionMode = RadialMenuInteractionMode.EntryThenChoice, EntryContextMenu = inner, CentreStyleName = "glow.part" }];
        foreach (RadialMenu menu in menus)
        {
            menu.Open(Text("Forge"), entries, new(400, 300), choices, Text("How often"));
            var hand = new DetailHand(s);
            void Draw() { menu.Draw(s.Batch, s.White, s.Font, null); ThemeDraw.Box(s.Batch, new(700, 20, 20, 20), "glow.part"); }
            s.At(0, Draw);
            double time = 20;
            foreach (Key key in (Key[])[Key.Right, Key.Down, Key.Right, Key.Left, Key.Up, Key.Right])
            {
                s.At(time += 20, () => { hand.Move(new(-10), key: key); menu.Update(hand.Input, .03f, focused: true); Draw(); });
                hand.Away();
            }
            s.At(time += 20, Draw);
            s.At(time += 20, Draw);
            inner.Open(Text("More"), [ContextMenuEntry.Of(Text("Hold"))], new(420, 320));
            s.At(time += 20, Draw);
            inner.Close();
        }
    }

    private static void Lists(CanvasRecordScene s)
    {
        ScrollablePanel[] lists =
        [
            new(new(20, 20, 180, 150)) { Theme = s.Theme, ItemCount = 12 }, new(new(230, 20, 180, 150)) { Theme = s.Theme, ItemCount = 12, HeaderHeight = 25, Resizable = true, MinHeight = 50, MaxHeight = 190 },
            new(new(440, 20, 0, 150)) { Theme = s.Theme, ItemCount = 12 }, new(new(460, 20, 90, 0)) { Theme = s.Theme, ItemCount = 12 }, new(new(560, 20, 90, 12)) { Theme = s.Theme, ItemCount = 50 }, new(new(660, 20, 90, 150)) { Theme = s.Theme, ItemCount = 12, TransitionAlpha = 0 },
        ];
        var hand = new DetailHand(s);
        void Draw()
        {
            foreach (ScrollablePanel list in lists)
            {
                list.DrawBackground(s.Batch, s.White);
                if (list.HeaderHeight > 0) list.DrawHeader(s.Batch, s.White, s.Font, Text("Goods"));
                list.BeginClip(s.Batch);
                var (from, to) = list.VisibleItems;
                for (int i = from; i < Math.Min(to, from + 2); i++) ThemeDraw.Box(s.Batch, list.ItemBounds(i), "bare");
                list.EndClip(s.Batch);
            }
        }
        void Step(double time, Vector2 place, bool down = false, bool edge = false, bool release = false, float wheel = 0) =>
            s.At(time, () => { hand.Move(place, down, edge, release, scroll: wheel); foreach (ScrollablePanel list in lists) list.Update(hand.Pointer, hand.State); Draw(); });
        s.At(0, Draw);
        Rect header = lists[1].HeaderBounds;
        Vector2 grip = new(header.X + 20, header.Y + 9);
        Step(20, grip);
        Step(40, grip, true, true);
        Step(60, grip - new Vector2(0, 9), true);
        Step(80, grip - new Vector2(0, 21), true);
        Step(100, grip - new Vector2(0, 21), release: true);
        Step(120, grip);
        foreach (ScrollablePanel list in lists) s.Note("list", list.CurrentBounds);
        Vector2 bar = new(194, 40);
        Step(140, bar);
        Step(160, bar, true, true);
        Step(180, bar + new Vector2(0, 30), true);
        Step(200, bar + new Vector2(0, 30), release: true);
        Step(220, new(194, 160), true, true);
        Step(240, new(194, 160), release: true);
        Step(260, new(194, 25), true, true);
        Step(280, new(60, 60), wheel: -1);
        s.At(300, Draw);
        s.Through(Skewed, 320, Draw, 1.5f);
    }

    private static void Slots(CanvasRecordScene s)
    {
        SlotGrid[] grids =
        [
            new(new(20, 20, 200, 100), 4, 2) { Theme = s.Theme, StyleName = "slot.wide", AmountStyleName = "amount.fat", KeybindLabels = ["Q", "W"], KeybindLabelPad = 30 }, new(new(240, 20, 200, 100), 4, 2) { Theme = s.Theme, StyleName = "slot.high", AmountStyleName = "odd.part", CountPad = 30 },
            new(new(460, 20, 200, 100), 4, 2) { Theme = s.Theme, AmountStyleName = "odd.line", IconInset = 40 }, new(new(20, 200, 90, 50), 4, 2) { Theme = s.Theme, AmountStyleName = "odd.part", CountScale = 1.5f },
        ];
        foreach (SlotGrid grid in grids)
        {
            grid.SetContent(0, new SlotContent("mark", Gold, 0, 12_345) { CooldownSeconds = 3 });
            grid.SetContent(1, new SlotContent("mark", Gold, .2f, 99_999) { CooldownSeconds = 2.5f });
            grid.SetContent(2, new SlotContent("mark", Gold, 0, 100_000) { CooldownSeconds = -1 });
            grid.SetContent(3, new SlotContent("mark", Gold, 0, 1) { CooldownSeconds = 0 });
        }
        foreach (SlotGrid grid in grids) s.Note("slot", grid.SlotRect(5));
        var hand = new DetailHand(s);
        var drag = new GuiDragContext();
        void Draw() { foreach (SlotGrid grid in grids) grid.Draw(s.Batch, s.White, s.Font); }
        s.At(0, Draw);
        Rect cell = grids[2].SlotRect(5);
        Vector2 inside = new(cell.X + 5, cell.Y + 5);
        s.At(20, () => { hand.Move(inside); foreach (SlotGrid grid in grids) grid.Update(hand.Pointer); Draw(); });
        foreach (double time in (double[])[40, 60, 80]) s.At(time, Draw);
        foreach (bool accepted in (bool[])[true, false])
        {
            grids[2].CanAcceptDrop = (_, _) => accepted;
            s.At(accepted ? 100 : 120, () =>
            {
                hand.Press(new(700, 300));
                drag.BeginFrame(hand.Pointer, 0);
                drag.Begin(hand.Pointer, new DragPayload("mark"), new(690, 290, 30, 30));
                hand.Move(inside, down: true);
                drag.BeginFrame(hand.Pointer, 0);
                grids[2].Update(hand.Pointer, drag);
                Draw();
            });
            drag.Cancel();
        }
        s.Through(Skewed, 140, Draw, 1.25f);
    }

    private static void Tabs(CanvasRecordScene s)
    {
        TabBarItem[] items = [new(Text("Arms")) { Icon = "mark" }, new(Text("Gems")), new(Text("Food"))];
        TabBar[] bars =
        [
            new(items, null, new(20, 20, 300, 40)), new(items, null, new(20, 70, 300, 40)) { TabWidth = 80, TabHeight = 30 }, new(items, null, new(20, 120, 300, 40)) { TabWidth = 80, TabHeight = 30, DrawMode = TabBarDrawMode.Flat },
        ];
        var hand = new DetailHand(s);
        void Draw() { foreach (TabBar bar in bars) bar.Draw(s.Batch, s.White); }
        s.At(0, Draw);
        double time = 0;
        foreach (TabBar target in bars)
        {
            Rect tab = target.TabRect(1);
            s.At(time += 20, () => { hand.Move(new(tab.X + 9, tab.Y + 9)); foreach (TabBar bar in bars) bar.Update(hand.Pointer); Draw(); });
            s.At(time += 20, () => { hand.Press(new(tab.X + 9, tab.Y + 9)); foreach (TabBar bar in bars) bar.Update(hand.Pointer); Draw(); });
        }
        s.At(time += 20, Draw);
        s.At(time + 20, Draw);
    }

    private static void Notes(CanvasRecordScene s)
    {
        SpriteFont points = s.Theme.Font("text", ThemePass.Points), pixels = s.Theme.Font("text", ThemePass.Pixels);
        TooltipLine[] lines = [TooltipLine.Of(Text("Plain words"), Vector4.One), TooltipLine.Of(Text("Red"), Red)];
        Tooltip[] tips =
        [
            new(points, pixels) { Viewport = new(900, 600), StyleName = "glow.card", ShowTitleSeparator = true }, new(s.Font, s.Font) { Viewport = new(900, 600), StyleName = "glow.card" }, new(s.Font, s.Font) { Viewport = new(900, 600), StyleName = "glow.card" },
        ];
        var stack = new ToastStack();
        var toasts = new ToastView(stack, points, new ToastTheme { Corner = OverlayCorner.TopLeft }) { Bounds = new(20, 300, 420, 200), StyleName = "glow.card" };
        stack.Show(Text("The gate is open"), duration: 2, icon: "mark");
        for (int i = 0; i < 6; i++)
            s.At(i * 25, () =>
            {
                tips[0].Show(Text("Hammer"), Text("rare"), [.. lines], new(150, 140));
                tips[1].Show(Text("Hammer"), Text("rare"), [.. lines], new(350 + (i == 3 ? 9 : 0), 140));
                tips[2].Show(Text("Hammer"), Text("rare"), i == 3 ? lines[..1] : [lines[0], lines[1] with { Color = i > 3 ? Blue : Red }], new(550, 140));
                foreach (Tooltip tip in tips) tip.Draw(s.Batch, s.White);
                toasts.Draw(s.Batch, s.White, s.Font);
                ThemeDraw.Box(s.Batch, new(700, 20, 20, 20), "glow.part");
            });
    }

    private static void Sheets(CanvasRecordScene s)
    {
        DraggableBottomSheet[] sheets = [new([BottomSheetDetent.Fixed("low", 90)], "low") { Theme = s.Theme, StyleName = "glow.card", HandleStyleName = "front.tall" }, new([BottomSheetDetent.Fixed("low", 90)], "low") { Theme = s.Theme, HandleStyleName = "bare" }];
        var hand = new DetailHand(s);
        foreach (double time in (double[])[0, 20])
            s.At(time, () =>
            {
                for (int i = 0; i < sheets.Length; i++)
                {
                    sheets[i].Update(hand.Input, new Rect(20 + 260 * i, 20, 240, 260), default, 300, .03f);
                    sheets[i].Draw(s.Batch, (box, _) => ThemeDraw.Box(s.Batch, box with { Height = 50 }, "glow.part"));
                }
                ThemeDraw.Box(s.Batch, new(700, 20, 20, 20), "glow.part");
            });
    }

    private sealed class Torn : Exception;

    private sealed class TornCatalog : IStringCatalog
    {
        internal bool Torn { get; set; }
        public string Get(string key) => Torn ? throw new Torn() : key;
        public string Format(string key, params object?[] args) => Get(key);
        public bool TryGet(string key, out string value) { value = Get(key); return true; }
    }

    /// <summary>Every widget that opens a scope fails inside it, and the frame goes on with a light and a sprite.</summary>
    private static void Failures(CanvasRecordScene s)
    {
        var words = new TornCatalog();
        using var catalog = LocalizationContext.Use(words);
        LocalizedText torn = LocalizedText.Of(new StringId("Torn"));
        var history = new ChatHistory(5);
        history.Add(new(new DateTimeOffset(2001, 1, 15, 9, 5, 0, TimeSpan.Zero), "a", Text("Ann"), torn, "a", ChatEntryKind.Ordinary, false));
        var chat = new ChatBox(history, new(20, 20, 200, 90), s.Font) { StyleName = "glow.card", ShowTimestamps = false };
        var sheet = new DraggableBottomSheet([BottomSheetDetent.Fixed("low", 90)], "low") { Theme = s.Theme, StyleName = "glow.card" };
        sheet.Update(new DetailHand(s).Input, new Rect(20, 20, 240, 260), default, 300, .03f);
        var dialog = new PopupPanel { Viewport = new(400, 300), BodyFont = s.Font, TitleContent = Text("Torn"), DismissContent = torn, StyleName = "glow.card" };
        var stack = new ToastStack();
        stack.Show(torn, duration: 3);
        var toasts = new ToastView(stack, s.Font, new ToastTheme()) { Bounds = new(20, 20, 420, 330), StyleName = "glow.card" };
        var slots = new SlotGrid(new(20, 20, 200, 100), 4, 2) { Theme = s.Theme, StyleName = "slot", VisibleBounds = new(25, 25, 90, 90), DrawSlotContent = (_, _, _) => { if (words.Torn) throw new Torn(); } };
        slots.SetContent(0, new SlotContent("mark", Gold));
        (string Name, Action Draw)[] widgets =
        [
            ("chat", () => chat.Draw(s.Batch, s.White)), ("sheet", () => sheet.Draw(s.Batch, (_, _) => { if (words.Torn) throw new Torn(); })), ("dialog", () => dialog.Draw(s.Batch, s.White, new Pointer())),
            ("toasts", () => toasts.Draw(s.Batch, s.White, s.Font)), ("slots", () => slots.Draw(s.Batch, s.White, s.Font)),
        ];
        double time = 0;
        foreach (var (name, draw) in widgets)
        foreach (bool fails in (bool[])[false, true, false])
            s.At(time += 20, () =>
            {
                s.Note("widget", name);
                words.Torn = fails;
                s.Note("draw", ThemeFileCases.Refused(draw));
                words.Torn = false;
                ThemeDraw.Box(s.Batch, new(30, 30, 20, 20), "glow.part");
                s.Batch.Draw(s.Gear, new Rect(60, 30, 24, 16), Color.White);
                ThemeDraw.Box(s.Batch, new(90, 30, 20, 20), "odd");
            });
    }

    internal static IEnumerable<DetailCase> All =>
    [
        new(Family, "chats at their borders", Chats), new(Family, "menus with two fonts and large sizes", Menus, 1, ThemePass.Points), new(Family, "rows that fit a dropdown exactly or in part", Dropdowns), new(Family, "rows of a dropdown held still", Dropdowns, 1, Steady: true), new(Family, "immediate widgets in every state", Surfaces),
        new(Family, "fields whose states change the font", Fields), new(Family, "dialogs with one font, one button or none", Dialogs), new(Family, "dialogs with one font in points", Dialogs, 1, ThemePass.Points), new(Family, "bars and every way of a loss", Bars), new(Family, "rings moved by keys", Rings),
        new(Family, "lists that are resized and dragged", Lists), new(Family, "slots with sizes of the theme", Slots), new(Family, "tabs of both kinds", Tabs), new(Family, "notes shown again in each frame", Notes, 1, ThemePass.Points), new(Family, "sheets with other handles", Sheets), new(Family, "widgets that fail half way", Failures),
    ];
}
