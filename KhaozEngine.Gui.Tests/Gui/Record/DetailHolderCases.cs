using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Chat;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;
using FrameChrome = KhaozEngine.Gui.PanelFrame;

namespace KhaozEngine.Tests.Gui;

/// <summary>Lists, grids, windows, sheets and the chat, scrolled, clipped and dragged.</summary>
internal static class DetailHolderCases
{
    private const string Family = "DetailHolders";
    private static readonly Vector4 Red = new(.9f, .2f, .1f, .8f), Green = new(.2f, .8f, .3f, .9f), Blue = new(.1f, .3f, .9f, .7f), Lilac = new(.7f, .5f, .9f, 1), Gold = new(.9f, .8f, .2f, .6f);
    private static readonly SkewedViewport Skewed = new(1.25f, .8f, 7.5f, -3.25f);
    private static LocalizedText Text(string value) => LocalizedText.Raw(value);

    private static void Surfaces(CanvasRecordScene s)
    {
        var icons = new IconAtlas();
        icons.Register("gear", s.Gear, new(.25f, .5f, .75f, 1));
        icons.Register("mark", s.Gear, new(0, .5f, .25f, 1));
        GuiSurface[] surfaces =
        [
            new(s.White) { IconAtlas = icons, PanelStyleName = "paint", LabelStyleName = "odd.part", ButtonStyleName = "odd.line", IconButtonStyleName = "odd.mark", StatChipStyleName = "bare" },
            new(s.White) { IconAtlas = icons },
            new(s.White),
        ];
        GuiStyle colored = GuiStyle.Default with { Text = Red, Border = Green, SelectedBorder = Blue, DisabledText = Lilac, BorderThickness = 3 };
        var hand = new DetailHand(s);
        void Draw(double time, Vector2 place, bool down = false, bool edge = false) => s.At(time, () =>
        {
            hand.Move(place, down, edge);
            for (int i = 0; i < surfaces.Length; i++) Fill(surfaces[i], new(20 + 440 * i, 20));
        });
        void Fill(GuiSurface gui, Vector2 at)
        {
            Rect Box(float x, float y, float w, float h) => new(at.X + x, at.Y + y, w, h);
            gui.Begin(s.Batch, hand.Pointer);
            gui.Panel(Box(0, 0, 90, 41), Red);
            gui.Panel(Box(100, 0, 90, 41), Blue, Green, 2.5f);
            gui.Panel(Box(200, 0, 90, 41), colored);
            gui.Panel(Box(300, 0, 90, 41), GuiStyle.Default);
            gui.Label(s.Font, Box(0, 50, 120, 29), Text("Left"), Gold, GuiAlign.Left, .75f);
            gui.Label(s.Font, Box(130, 50, 120, 29), Text("Right"), Vector4.One, GuiAlign.Right);
            gui.Label(s.Font, Text("Free"), at + new Vector2(260, 50), Lilac, 1.5f);
            gui.Button(s.Font, Box(0, 90, 90, 33), Text("Plain"));
            gui.Button(s.Font, Box(100, 90, 90, 33), Text("Paint"), colored, scale: .75f);
            gui.Button(s.Font, Box(200, 90, 90, 33), Text("Off"), colored, enabled: false);
            gui.Button(s.Font, Box(300, 90, 90, 33), Text("On"), colored, selected: true);
            gui.IconButton(Box(0, 130, 50, 33), "mark", GuiStyle.Default);
            gui.IconButton(Box(60, 130, 33, 50), "gear", colored);
            gui.IconButton(Box(110, 130, 50, 33), "mark", colored, enabled: false);
            gui.IconButton(Box(170, 130, 50, 33), "gear", colored, selected: true);
            gui.IconButton(Box(230, 130, 50, 33), "nothing", colored);
            gui.StatChip(Box(0, 190, 120, 37), "mark", Text("Iron"), Text("3"), s.Font, colored, .875f);
            gui.StatChip(Box(130, 190, 120, 37), "gear", Text("Wood"), Text("4"), s.Font, GuiStyle.Default);
            gui.StatChip(Box(400, 190, 40, 37), "gear", Text("Wood"), Text("4"), s.Font, colored);
            gui.StatChip(Box(260, 190, 30, 37), "mark", Text("Thin"), Text("4"), s.Font, GuiStyle.Default);
            gui.StatChip(Box(300, 190, 90, 37), "mark", Text("None"), Text("4"), null!, colored);
            gui.Icon(Box(0, 240, 41, 27), "mark", Red);
            gui.Icon(Box(50, 240, 41, 27), "gear", Green);
            gui.Image(Box(100, 240, 41, 27), s.Gear, new(0, .25f, .5f, 1), Blue);
            gui.Image(Box(150, 240, 0, 27), s.Gear, new(0, 0, 1, 1), Blue);
            gui.Image(Box(150, 240, 27, 0), s.Gear, new(0, 0, 1, 1), Blue);
            gui.Image(Box(150, 240, 27, 27), s.Gear, new(0, 0, 1, 1), Blue with { W = 0 });
            gui.Swatch(Box(200, 240, 41, 27), Gold);
            gui.Swatch(Box(250, 240, 0, 27), Gold);
            gui.Swatch(Box(250, 240, 27, 0), Gold);
            gui.Swatch(Box(250, 240, 27, 27), Gold with { W = 0 });
            int pie = 0;
            foreach (float share in (float[])[-1, 0, .1f, .25f, .375f, .5f, .6f, .8f, .95f, 1, 2])
                gui.CooldownOverlay(Box(36 * pie++, 275, 31, 23), share, share > .5f ? Lilac : null);
            gui.CooldownOverlay(Box(0, 275, 0, 0), .4f);
            gui.Slider(Box(0, 310, 130, 27), .3f);
            gui.Slider(Box(140, 310, 20, 27), .7f);
            gui.Slider(Box(180, 310, 130, 27), 1.5f, colored, enabled: false);
        }
        Draw(0, new(-10));
        Draw(30, new(50, 120));
        Draw(40, new(40, 160));
        Draw(50, new(50, 340));
        Draw(60, new(50, 120), true, true);
        Draw(70, new(50, 120), true);
        Draw(80, new(40, 160));
        Draw(90, new(40, 160), true, true);
        Draw(100, new(40, 160), true);
        Draw(105, new(60, 340));
        Draw(115, new(60, 340));
        Draw(120, new(60, 340), true, true);
        Draw(150, new(90, 340), true);
        Draw(180, new(-10));
        s.Through(Skewed, 210, () => { hand.Away(); Fill(surfaces[0], new(20)); });
    }

    private static void Slots(CanvasRecordScene s)
    {
        var icons = new IconAtlas();
        icons.Register("gear", s.Gear, new(.25f, .5f, .75f, 1));
        SlotGrid[] grids =
        [
            new(new(20, 20, 400, 200), 6, 3) { Theme = s.Theme, StyleName = "odd", GroundStyleName = "odd.line", EmptyStyleName = "odd.mark", DropStyleName = "odd.part", AmountStyleName = "odd.part", CountStyleName = "text.number", KeyStyleName = "text.label",
                CooldownStyleName = "scrim", CooldownTextStyleName = "text.title", IconAtlas = icons, KeybindLabels = ["Q", "", null, "4"], KeybindLabelColor = Red, KeybindLabelScale = 1.25f, KeybindLabelPad = 2, CountColor = Green, CountScale = .8f, CountPad = 4, CooldownTint = Blue, Opacity = .9f },
            new(new(20, 240, 400, 200), 6, 3) { SlotWidth = 61, SlotHeight = 47, Spacing = 5, IconAtlas = icons, IconInset = 7, KeybindLabels = ["Q", "W", "E", "R", "T", "Z", "U"], AmountStyleName = "odd.line", VisibleBounds = new(30, 250, 150, 70),
                CellStyle = index => index == 1 ? "glow.part" : null, CountFormatter = (_, content) => content.Count == 0 ? null : content.Count + " k" },
            new(new(480, 20, 400, 200), 4, 2) { SlotWidth = 33, SlotHeight = 29, AmountStyleName = "odd", CooldownStyleName = "scrim", CountFormatter = (_, content) => content.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), Opacity = .5f },
        ];
        foreach (SlotGrid grid in grids)
        {
            grid.SetContent(0, new SlotContent("gear", Gold, .4f, 7) { CooldownSeconds = 4.2f });
            grid.SetContent(1, new SlotContent("mark", Lilac, 0, 1234, disabled: true) { CooldownSeconds = float.PositiveInfinity });
            grid.SetContent(2, new SlotContent("gear", Green, 1, 100_000, disabled: true) { CooldownSeconds = .5f });
            grid.SetContent(3, new SlotContent(null, Vector4.One, .7f, -3));
        }
        foreach (SlotGrid grid in grids) s.Note("slot", grid.SlotRect(4));
        var hand = new DetailHand(s);
        void Draw() { foreach (SlotGrid grid in grids) grid.Draw(s.Batch, s.White, s.Font); }
        void Step(double time, Action step) => s.At(time, () => { step(); foreach (SlotGrid grid in grids) grid.Update(hand.Pointer); Draw(); });
        s.At(0, Draw);
        foreach (SlotGrid grid in grids) s.Note("slot", grid.SlotRect(4));
        Rect first = grids[0].SlotRect(0);
        Vector2 inside = new(first.X + 9, first.Y + 9);
        Step(20, () => hand.Move(inside));
        Step(40, () => hand.Press(inside));
        foreach (SlotGrid grid in grids)
        {
            grid.SetContent(0, new SlotContent("gear", Gold, .4f, 8) { CooldownSeconds = 2.9f });
            grid.SetContent(1, new SlotContent("mark", Lilac, 0, 0));
        }
        s.At(60, Draw);
        s.At(80, Draw);
        s.At(95, Draw);
        var drag = new GuiDragContext();
        foreach (bool accepted in (bool[])[true, false])
        {
            grids[0].CanAcceptDrop = (_, _) => accepted;
            s.At(100, () =>
            {
                hand.Press(new(600, 300));
                drag.BeginFrame(hand.Pointer, 0);
                drag.Begin(hand.Pointer, new DragPayload("gear"), new(590, 290, 30, 30));
                hand.Move(inside, down: true);
                drag.BeginFrame(hand.Pointer, 0);
                grids[0].Update(hand.Pointer, drag);
                Draw();
            });
            foreach (double time in (double[])[112, 124, 136, 148]) s.At(time, Draw);
            drag.Cancel();
            Rect last = grids[2].SlotRect(1);
            s.At(150, () =>
            {
                hand.Press(new(600, 300));
                drag.BeginFrame(hand.Pointer, 0);
                drag.Begin(hand.Pointer, new DragPayload("gear"), new(590, 290, 30, 30));
                hand.Move(new(last.X + 5, last.Y + 5), down: true);
                drag.BeginFrame(hand.Pointer, 0);
                grids[2].Update(hand.Pointer, drag);
                Draw();
            });
            drag.Cancel();
        }
        s.Through(Skewed, 160, Draw);
    }

    private static void Lists(CanvasRecordScene s)
    {
        ScrollablePanel[] lists =
        [
            new(new(20, 20, 180, 150)) { Theme = s.Theme, ItemCount = 12, StyleName = "odd", HeaderStyleName = "odd.line", ScrollbarStyleName = "scrollbar", HeaderHeight = 29, HeaderTextColor = Red, Scrim = new(10, 10, 210, 170), TransitionAlpha = .8f },
            new(new(230, 20, 180, 150)) { Theme = s.Theme, ItemCount = 9, HeaderHeight = 25, Resizable = true, MinHeight = 50, MaxHeight = 190, ScrollbarStyleName = "window" },
            new(new(440, 20, 180, 150)) { ItemCount = 7, ItemHeight = 31, ItemSpacing = 3, ScrollbarStyleName = "odd.mark" }, new(new(650, 20, 11, 150)) { Theme = s.Theme, ItemCount = 90 },
            new(new(700, 20, 180, 150)) { Theme = s.Theme, ItemCount = 2 }, new(new(900, 20, 180, 20)) { Theme = s.Theme, ItemCount = 3, HeaderHeight = 20 },
        ];
        var hand = new DetailHand(s);
        void Draw()
        {
            foreach (ScrollablePanel list in lists)
            {
                list.DrawScrim(s.Batch, s.White);
                list.DrawBackground(s.Batch, s.White);
                list.DrawHeader(s.Batch, s.White, s.Font, Text("Goods"));
                list.BeginClip(s.Batch);
                var (from, to) = list.VisibleItems;
                for (int i = from; i < Math.Min(to, from + 3); i++) ThemeDraw.Box(s.Batch, list.ItemBounds(i), "bare");
                list.EndClip(s.Batch);
            }
        }
        void Step(double time, Action step) => s.At(time, () => { step(); foreach (ScrollablePanel list in lists) list.Update(hand.Pointer, hand.State); Draw(); });
        foreach (ScrollablePanel list in lists) s.Note("item", list.ItemBounds(1));
        s.At(0, Draw);
        foreach (ScrollablePanel list in lists) s.Note("item", list.ItemBounds(1));
        Step(20, hand.Away);
        Step(40, () => hand.Move(new(60, 90), scroll: -1.5f));
        Step(60, () => hand.Press(new(193, 60)));
        Step(80, () => hand.Move(new(193, 79), down: true));
        Step(100, () => hand.Release(new(193, 79)));
        Step(120, () => hand.Press(new(193, 160)));
        Step(140, () => hand.Press(new(300, 30)));
        Step(160, () => hand.Move(new(300, 11), down: true));
        Step(180, () => hand.Release(new(300, 11)));
        Step(200, () => hand.Move(new(500, 90), scroll: -99));
        s.At(220, Draw);
        s.At(240, Draw);
        foreach (ScrollablePanel list in lists) s.Note("item", list.ItemBounds(1));
        s.Through(Skewed, 260, Draw);
    }

    private static void Frames(CanvasRecordScene s) => s.At(0, () =>
    {
        PanelFrameMetrics themed = s.Theme.Frame(), other = s.Theme.Frame("odd");
        foreach (PanelFrameMetrics metrics in (PanelFrameMetrics[])[themed, other, PanelFrameMetrics.Default with { TitleAlignment = GuiAlign.Center, TextPad = 13 }, themed with { TitleAlignment = GuiAlign.Right }])
            s.Note("frame", $"{RecordBits.Four(metrics.Insets ?? new(-1))};{RecordBits.Four(new(metrics.TitleHeight, metrics.CloseSize, metrics.FooterHeight, metrics.TextPad))}");
        int at = 0;
        foreach (PanelFrameMetrics metrics in (PanelFrameMetrics[])[themed, other, PanelFrameMetrics.Default with { TitleAlignment = GuiAlign.Center, TextPad = 13 }, themed with { TitleAlignment = GuiAlign.Right }])
        {
            Rect box = new(20 + 300 * (at % 2), 20 + 180 * (at / 2), 280, 160);
            FrameChrome.DrawFrame(s.Batch, s.White, box, metrics);
            FrameChrome.DrawTitle(s.Batch, s.Font, s.White, box, 7, Text("Chest"), at == 1 ? default : Text("a readout of this whole long chest"), showClose: at != 2, closeHovered: at == 3, metrics: metrics);
            at++;
        }
        FrameChrome.DrawTitle(s.Batch, s.Font, s.White, new(640, 20, 60, 90), 0, Text("Narrow"), Text("9"), showClose: true, metrics: themed);
        FrameChrome.DrawClose(s.Batch, s.White, new(640, 200, 47, 31), true);
        FrameChrome.DrawClose(s.Batch, s.White, new(700, 200, 12, 47), false);
    });

    internal sealed class DetailWindow(Rect bounds, string style, Action<SpriteBatch> draw, bool closes = true) : IStackWindow
    {
        public Rect Bounds { get; set; } = bounds;
        public bool IsOpen { get; set; } = true;
        public bool DrawsWhileClosing => closes;
        public string StyleName => style;
        public void Draw(SpriteBatch batch, Pointer pointer) => draw(batch);
        public void Update(in WindowUpdate update) { }
        public void Close() => IsOpen = false;
    }

    private static void Windows(CanvasRecordScene s)
    {
        var stack = new WindowStack();
        void Inside(SpriteBatch batch, Rect box)
        {
            FrameChrome.DrawFrame(batch, s.White, box);
            ThemeDraw.Box(batch, box with { Width = 40, Height = 30 }, "glow.part");
            var outer = new ScrollablePanel(new(box.X + 10, box.Y + 20, 90, 60)) { Theme = s.Theme, ItemCount = 4 };
            outer.BeginClip(batch);
            ThemeDraw.Box(batch, new(box.X + 5, box.Y + 15, 50, 40), "glow.part");
            var inner = new ScrollablePanel(new(box.X + 20, box.Y + 30, 120, 30)) { Theme = s.Theme, ItemCount = 4 };
            inner.BeginClip(batch);
            ThemeDraw.Box(batch, new(box.X + 15, box.Y + 25, 50, 40), "glow.part", new WidgetBlend(WidgetState.Rest, WidgetState.Hover, .4f));
            new ProgressBar(new(box.X + 25, box.Y + 35, 70, 14), .6f) { FillStyleName = "glow.part" }.Draw(batch, s.White, s.Font);
            inner.EndClip(batch);
            ThemeDraw.Box(batch, new(box.X + 60, box.Y + 40, 50, 40), "glow.part");
            outer.EndClip(batch);
            batch.Draw(s.Gear, new Rect(box.X + 70, box.Y + 10, 24, 16), Color.White);
            ThemeDraw.Key(batch, new(box.X + 75, box.Y + 15), Text("K"));
            ThemeDraw.Box(batch, new(box.X + 90, box.Y + 70, 40, 30), "paint", new WidgetBlend(WidgetState.Rest, WidgetState.Hover, .4f));
        }
        Rect back = new(20, 20, 160, 110), front = new(90, 60, 160, 110), plain = new(300, 20, 120, 90);
        var first = new DetailWindow(back, "window", batch => Inside(batch, back));
        var second = new DetailWindow(front, "window", batch => Inside(batch, front));
        var third = new DetailWindow(plain, "toast.danger", batch => ThemeDraw.Box(batch, plain, "window"), closes: false);
        var fourth = new DetailWindow(plain with { Y = 150 }, "odd", batch => ThemeDraw.Box(batch, plain with { Y = 150 }, "window"));
        DetailWindow[] all = [first, second, third, fourth];
        foreach (DetailWindow window in all) stack.Add(window);
        second.IsOpen = third.IsOpen = false;
        var hand = new DetailHand(s);
        void Draw(double time) => s.At(time, () => stack.Draw(s.Batch, hand.Pointer));
        Draw(0);
        Draw(60);
        second.IsOpen = third.IsOpen = true;
        Draw(70);
        Draw(130);
        second.IsOpen = false;
        Draw(140);
        Draw(160);
        second.IsOpen = true;
        Draw(170);
        Draw(240);
        Draw(330);
        foreach (DetailWindow window in all) window.IsOpen = false;
        Draw(340);
        Draw(375);
        Draw(420);
        second.IsOpen = true;
        Draw(430);
        s.Through(Skewed, 600, () => stack.Draw(s.Batch, hand.Pointer));
    }

    private static void Drags(CanvasRecordScene s)
    {
        foreach (string? style in (string?[])["odd", null])
        {
            var drag = new GuiDragContext { StyleName = style, GhostOpacity = .7f, GhostScale = 1.5f };
            if (style is not null) drag.RejectTint = Red;
            var hand = new DetailHand(s);
            void Draw() => drag.Draw(s.Batch, s.White, s.Font);
            s.At(0, Draw);
            hand.Press(new(60, 50));
            drag.BeginFrame(hand.Pointer, 0);
            drag.Begin(hand.Pointer, new DragPayload("gear", ghost: style is null ? null : (batch, _, _, box) => batch.Draw(s.Gear, box with { Width = 24 }, Color.White)), new(40, 40, 40, 30));
            void Step(double time, Vector2 place, bool? offer) => s.At(time, () =>
            {
                hand.Move(place, down: time < 100, release: time >= 100);
                drag.BeginFrame(hand.Pointer, .03f);
                if (offer is { } accepted) drag.OfferTarget("slot", 0, accepted);
                drag.EndFrame();
                Draw();
            });
            Step(20, new(90, 70), null);
            Step(40, new(120, 80), true);
            Step(60, new(125, 80), false);
            Step(100, new(130, 85), null);
            Step(120, new(130, 85), null);
        }
    }

    private static void Sheets(CanvasRecordScene s)
    {
        DraggableBottomSheet[] sheets =
        [
            new([BottomSheetDetent.Fixed("low", 90), BottomSheetDetent.Fixed("high", 190)], "low") { Theme = s.Theme, StyleName = "odd", HandleStyleName = "odd.part" },
            new([BottomSheetDetent.Fixed("low", 90), BottomSheetDetent.Fixed("high", 190)], "high") { Theme = s.Theme }, new([BottomSheetDetent.Fixed("low", 120)], "low") { StyleName = "bare", HandleStyleName = "bare" },
        ];
        var hand = new DetailHand(s);
        void Step(double time, Action step) => s.At(time, () =>
        {
            step();
            for (int i = 0; i < sheets.Length; i++)
            {
                DraggableBottomSheet sheet = sheets[i];
                sheet.Update(hand.Input, new Rect(20 + 260 * i, 20, 240, 260), default, 300, .03f);
                sheet.Draw(s.Batch, (box, offset) => ThemeDraw.Box(s.Batch, box with { Y = box.Y - offset, Height = 50 }, "glow.part"));
            }
        });
        Step(0, hand.Away);
        Vector2 handle = new(140, 196);
        Step(20, () => hand.Move(handle));
        Step(40, () => hand.Press(handle));
        Step(60, () => hand.Move(handle - new Vector2(0, 25), down: true));
        Step(80, () => hand.Release(handle - new Vector2(0, 25)));
        Step(100, () => hand.Move(new(400, 200), scroll: -1));
        s.Through(Skewed, 120, () => sheets[0].Draw(s.Batch, (box, _) => ThemeDraw.Box(s.Batch, box, "bare")));
    }

    private static void Chats(CanvasRecordScene s)
    {
        var local = new DateTime(2001, 1, 15, 9, 5, 0);
        var morning = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        using var catalog = LocalizationContext.Use(new KhaozEngine.Tests.App.DictionaryCatalog().Add("Detail.Chat", "Sells [alert]ten[/] bars and [cool]two[/] old nails for the gate"));
        ChatHistory Talk(int count)
        {
            var history = new ChatHistory(20);
            ChatEntry[] entries =
            [
                new(morning, "a", Text("Ann"), Text("Hello all of you out there at the gate"), "a", ChatEntryKind.Ordinary, false), new(morning.AddMinutes(1), "b", Text("Ben"), Text("Mine"), "b", ChatEntryKind.Ordinary, true),
                new(morning.AddMinutes(2), "c", null, Text("The gate opens"), "c", ChatEntryKind.System, false), new(morning.AddMinutes(2), "c", null, Text("The gate opens"), "c", ChatEntryKind.System, false),
                new(morning.AddMinutes(3), "d", Text("Constantine of the far north"), MarkupText.Of(new StringId("Detail.Chat")), "d", ChatEntryKind.Ordinary, false), new(morning.AddMinutes(4), "e", Text(""), Text("No name"), "e", ChatEntryKind.Ordinary, false),
            ];
            foreach (ChatEntry entry in entries[..count]) history.Add(entry);
            return history;
        }
        var inks = new InlineTextStyles(new InlineTextStyle("alert", Red), new InlineTextStyle("cool", Blue));
        ChatBox[] boxes =
        [
            new(Talk(6), new(20, 20, 260, 170), s.Font) { StyleName = "odd", Theme = new ChatBoxTheme { InlineStyles = inks, OrdinaryText = Green, OwnText = Gold, SystemText = Lilac, TimestampText = Red } },
            new(Talk(6), new(300, 20, 260, 250), s.Font) { Theme = new ChatBoxTheme { InlineStyles = inks }, ShowTimestamps = false },
            new(Talk(3), new(580, 20, 260, 250), s.Font) { HistoryAlignment = ChatHistoryAlignment.Bottom }, new(Talk(2), new(580, 300, 260, 250), s.Font), new(Talk(1), new(20, 300, 90, 60), s.Font) { StyleName = "bare" },
        ];
        foreach (ChatBox box in boxes) box.Composer.PlaceholderContent = Text("Say a word");
        var hand = new DetailHand(s);
        void Draw() { foreach (ChatBox box in boxes) box.Draw(s.Batch, s.White); }
        void Step(double time, Action step) => s.At(time, () => { step(); foreach (ChatBox box in boxes) box.Update(hand.Pointer, hand.State, .1f); Draw(); });
        s.At(0, Draw);
        Step(20, () => hand.Move(new(60, 60)));
        boxes[1].Composer.Focus();
        Step(40, () => hand.Move(new(60, 60), scroll: 1));
        Step(60, () => hand.Move(new(60, 60), scroll: 9));
        boxes[3].Theme = new ChatBoxTheme { OwnText = Red };
        s.At(80, Draw);
        s.At(100, Draw);
        s.Through(Skewed, 120, Draw);
    }

    private static void Rows(CanvasRecordScene s)
    {
        ListRow[] rows =
        [
            new() { Bounds = new(20, 20, 260, 52), Name = Text("Iron bar"), Detail = Text("from the old mine"), Value = Text("12"), Picture = s.Gear, StyleName = "odd", ValueStyleName = "text.title", ControlWidth = 31 },
            new() { Bounds = new(20, 90, 260, 41), Name = Text("Wood"), Value = Text("7"), Theme = s.Theme }, new() { Bounds = new(20, 140, 90, 41), Name = Text("A name that is too long"), Value = Text("1000"), StyleName = "bare" },
            new() { Bounds = new(20, 190, 260, 41), Name = Text("Shut"), Disabled = true, Detail = Text("none"), ControlWidth = 999 }, new() { Bounds = new(20, 240, 30, 30), Name = Text("x"), Value = Text("99999"), Picture = s.Gear },
        ];
        var hand = new DetailHand(s);
        void Draw() { foreach (ListRow row in rows) row.Draw(s.Batch, s.White, s.Font); }
        void Step(double time, Action step) => s.At(time, () => { step(); foreach (ListRow row in rows) row.Update(hand.Pointer); Draw(); });
        foreach (ListRow row in rows) s.Note("height", RecordBits.Float(row.MeasureHeight(s.Font)));
        s.At(0, Draw);
        foreach (ListRow row in rows) s.Note("height", RecordBits.Float(row.MeasureHeight(s.Font)));
        foreach (ListRow row in rows) s.Note("control", row.ControlBounds);
        Step(20, () => hand.Move(new(60, 30)));
        Step(40, () => hand.Press(new(60, 110)));
        s.At(60, Draw);
        s.At(80, Draw);
        s.Through(Skewed, 100, Draw);
    }

    internal static IEnumerable<DetailCase> All =>
    [
        new(Family, "immediate widgets", Surfaces), new(Family, "slots", Slots), new(Family, "slots in a larger window", Slots, 1), new(Family, "lists", Lists), new(Family, "lists in a larger window", Lists, 1),
        new(Family, "frames", Frames), new(Family, "frames in a small window", Frames, 3), new(Family, "windows", Windows), new(Family, "windows with less motion", Windows, 1, Reduce: true), new(Family, "drags", Drags),
        new(Family, "sheets", Sheets), new(Family, "chats", Chats), new(Family, "chats in a larger window", Chats, 1), new(Family, "rows", Rows), new(Family, "rows in points", Rows, 1, ThemePass.Points), new(Family, "slots in points", Slots, 1, ThemePass.Points),
    ];
}
