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

/// <summary>Widgets that seldom meet: without a theme in every form, with almost no room, cut by others, hidden for a while or broken in the middle.</summary>
internal static class DetailSeldomCases
{
    private const string Family = "DetailSeldom";
    private static readonly Vector4 Gold = new(.9f, .7f, .2f, 1);

    private static LocalizedText Text(string text) => LocalizedText.Raw(text);

    private sealed class Broken : Exception;

    /// <summary>Gives each key as its text. The key "Broken" throws.</summary>
    private sealed class BrokenCatalog : IStringCatalog
    {
        internal static readonly LocalizedText Word = LocalizedText.Of(new StringId("Broken"));
        public string Get(string key) => key == "Broken" ? throw new Broken() : key;
        public string Format(string key, params object?[] args) => Get(key);
        public bool TryGet(string key, out string value) { value = Get(key); return true; }
    }

    private static void Frames(CanvasRecordScene s) => s.At(0, () =>
    {
        float y = 20;
        foreach (PanelFrameMetrics? metrics in (PanelFrameMetrics?[])[null, PanelFrameMetrics.Default with { FrameThickness = 9, Bevel = 3, TitleHeight = 31, CloseSize = 17, TextPad = 11 }])
        foreach (bool closes in (bool[])[true, false])
        {
            Rect box = new(closes ? 23 : 423, y, 311, 133);
            PanelFrame.DrawFrame(s.Batch, s.White, box, metrics);
            PanelFrame.DrawTitle(s.Batch, s.Font, s.White, box, 12, Text("Gate"), Text("3 left"), closes, closeHovered: metrics is null, metrics);
            y += closes ? 0 : 160;
        }
        var own = GuiTheme.Default with { Border = Gold, BorderHover = Vector4.One, BorderShadow = new(.1f, 0, .2f, 1), Surface = new(.2f, .3f, .1f, 1), TitleFill = new(.3f, .1f, .1f, 1), Text = new(.1f, .9f, .8f, 1), TextMuted = new(.6f, .2f, .7f, 1), Accent = new(.9f, .1f, .5f, 1) };
        Rect last = new(823, 20, 311, 133);
        PanelFrame.DrawFrame(s.Batch, s.White, last, theme: own);
        PanelFrame.DrawTitle(s.Batch, s.Font, s.White, last, 12, Text("Gate"), Text("3 left"), showClose: true, theme: own);
        PanelFrame.DrawClose(s.Batch, s.White, new(823, 180, 40, 16), hovered: true, own);
        PanelFrame.DrawClose(s.Batch, s.White, new(883, 180, 16, 40), hovered: false);
    });

    private static void Notes(CanvasRecordScene s)
    {
        Ribbon[] notes = [.. new Rect[] { new(20, 20, 16.5f, 70), new(20, 100, 200, 12.5f), new(20, 140, 200, 60), new(20, 220, 12, 9) }.Select(bounds => new Ribbon { Bounds = bounds })];
        foreach (Ribbon note in notes) note.Show(Text("Gate"), Text("is open"), s.Gear);
        s.At(0, () =>
        {
            foreach (Ribbon note in notes) note.Draw(s.Batch, s.White, s.Font);
            s.Batch.Draw(s.Gear, new Rect(300, 20, 24, 16), Color.White);
        });
    }

    private static void LeavingNote(CanvasRecordScene s)
    {
        var note = new Ribbon { Bounds = new(20, 20, 260, 70) };
        note.Show(Text("Gate"), Text("is open"), styleName: "loud");
        foreach (float elapsed in (float[])[.05f, .35f, .03f]) Next(elapsed);
        note.Show(Text("Gate"), Text("is open"), styleName: "calm.light");
        // A note without a way in is whole at once, and its light starts in the same moment.
        note.Update(.02f);
        foreach (float elapsed in (float[])[0, .1f, .24f]) Next(elapsed);
        note = new() { Bounds = new(20, 120, 260, 70) };
        note.Show(Text("Gate"), Text("is open"), styleName: "calm.light");
        Next(0);
        void Next(float elapsed)
        {
            note.Update(elapsed);
            s.At(20, () => note.Draw(s.Batch, s.White, s.Font));
        }
    }

    private static void BrokenWords(CanvasRecordScene s)
    {
        using var catalog = LocalizationContext.Use(new BrokenCatalog());
        var note = new Ribbon { Bounds = new(20, 20, 260, 70) };
        note.Show(BrokenCatalog.Word, Text("is open"), styleName: "loud");
        note.Update(.05f);
        var history = new ChatHistory(3);
        history.Add(new(DateTimeOffset.UnixEpoch, "a", null, BrokenCatalog.Word, "a", ChatEntryKind.Ordinary, false));
        foreach (Action draw in (Action[])[() => note.Draw(s.Batch, s.White, s.Font), () => new ChatBox(history, new(20, 120, 200, 90), s.Font) { ShowTimestamps = false }.Draw(s.Batch, s.White)])
            s.At(20, () =>
            {
                s.Note("draw", ThemeFileCases.Refused(draw));
                ThemeDraw.Box(s.Batch, new(30, 30, 20, 20), "still.light");
                s.Batch.Draw(s.Gear, new Rect(60, 30, 24, 16), Color.White);
            });
    }

    private static void RingWords(CanvasRecordScene s)
    {
        RadialMenuEntry[] entries =
            [new(Text("Mend"), 1, Detail: Text("needs iron"), InitialChoiceTag: 12), new(Text("Break"), 2, Enabled: false, Detail: Text("too heavy")), new(Text("Lift"), 3, Detail: Text("two hands")), new(Text(""), 4)];
        RadialMenuChoice[] choices = [new(Text("Once"), 11), new(Text("Ever"), 12)];
        Vector2 up = new(400, 200), right = new(500, 300), down = new(400, 400), left = new(300, 300);
        foreach (string again in (string[])["Again", ""])
        {
            var ring = new RadialMenu { SafeBounds = new(0, 0, 900, 700), QuickSelectLabel = Text(again), InteractionMode = RadialMenuInteractionMode.EntryThenChoice };
            ring.Open(Text("Forge"), entries, new(400, 300), choices, Text("How long"));
            var hand = new DetailHand(s);
            foreach (var (place, quick, move) in new (Vector2, bool, Action<Vector2>)[] { (up, true, Rest), (right, true, Rest), (left, true, Rest), (down, false, Rest), (right, false, Rest), (up, false, hand.Press), (up, false, hand.Release), (new(400, 300), false, Rest) })
                s.At(20, () =>
                {
                    move(place);
                    ring.Update(hand.Pointer, .03f, quick);
                    ring.Draw(s.Batch, s.White, s.Font, new IconAtlas());
                });

            void Rest(Vector2 place) => hand.Move(place);
        }
        var narrow = new RadialMenu { SafeBounds = new(0, 0, 900, 700), Metrics = RadialMenuMetrics.Default with { InnerRadius = 5 } };
        narrow.Open(Text("Forge"), [new(Text("Go"), 1, Detail: Text("now"))], new(400, 300), [], Text("How long"));
        s.At(20, () => narrow.Draw(s.Batch, s.White, s.Font, new IconAtlas()));
    }

    private static void RingChoices(CanvasRecordScene s)
    {
        RadialMenuChoice[] choices = [new(Text("Once"), 11), new(Text("Ever"), 12), new(Text("No"), 13, false)];
        Vector2 centre = new(400, 300), wedge = new(400, 200);
        foreach (RadialMenuInteractionMode mode in Enum.GetValues<RadialMenuInteractionMode>())
        {
            var ring = new RadialMenu { SafeBounds = new(0, 0, 900, 700), InteractionMode = mode };
            ring.Open(Text("Forge"), [new(Text("Mend"), 1, InitialChoiceTag: 12), new(Text("Lift"), 2)], centre, choices, Text("How long"));
            var hand = new DetailHand(s);
            Rect first = RadialMenu.ChoiceBounds(centre, choices.Length, 0, ring.Metrics), second = RadialMenu.ChoiceBounds(centre, choices.Length, 1, ring.Metrics);
            double time = s.Theme.Clock;
            Step(() => hand.Move(wedge));
            if (mode == RadialMenuInteractionMode.EntryThenChoice)
            {
                Step(() => hand.Press(wedge));
                Step(() => hand.Release(wedge));
            }
            Step(() => hand.Move(new(second.X + 5, second.Y + 5)));
            Step(() => hand.Move(new(first.X + 5, first.Y + 5)));
            // A ring that does not hear of the mouse lets go of it after one frame.
            for (int i = 0; i < 3; i++) Step(null);

            void Step(Action? move) => s.At(time += 300, () =>
            {
                move?.Invoke();
                if (move is not null) ring.Update(hand.Pointer, .03f);
                s.Note("ring", $"{mode}\t{ring.LockedEntryIndex}\t{ring.HoveredChoiceIndex}");
                ring.Draw(s.Batch, s.White, s.Font, new IconAtlas());
            });
        }
    }

    private static void Lists(CanvasRecordScene s, bool themed)
    {
        var hand = new DetailHand(s);
        ScrollablePanel List(float x, float more, string? bar = null)
        {
            var list = new ScrollablePanel(new(x, 20, 150, 100)) { Theme = themed ? s.Theme : null, ItemCount = 3, ItemSpacing = 0, ScrollbarStyleName = bar };
            list.ItemHeight = (list.ContentBounds.Height + more) / 3;
            return list;
        }
        ScrollablePanel[] lists = [List(20, .5f), List(200, 80), List(380, 80, themed ? "scrollbar.full" : null)];
        void Step(double time, Action move, bool hears = true) => s.At(time, () =>
        {
            move();
            foreach (ScrollablePanel list in lists)
            {
                if (hears) list.Update(hand.Pointer, hand.State, .02f);
                list.DrawBackground(s.Batch, s.White);
                list.BeginClip(s.Batch);
                ThemeDraw.Box(s.Batch, list.ItemBounds(0), "list.row");
                list.EndClip(s.Batch);
                s.Note("list", $"{RecordBits.Four(new(list.MaxScroll, list.ScrollOffset, list.ItemBounds(0).Width, list.ItemBounds(0).Y))}\t{hand.Pointer.IsConsumed}");
            }
        });
        Step(0, () => hand.Move(new(60, 60)));
        Step(20, () => hand.Press(new(240, 100)));
        Step(40, () => hand.Move(new(240, 70), down: true));
        Step(60, () => hand.Move(new(240, 50), down: true));
        Step(80, () => hand.Release(new(240, 50)));
        Step(100, () => hand.Press(new(345, 105)));
        Step(120, () => hand.Release(new(345, 105)));
        Step(140, () => hand.Press(new(525, 105)));
        Step(160, () => hand.Release(new(525, 105)));
        Step(180, () => hand.Press(new(345, 90)));
        Step(200, () => hand.Move(new(345, 80), down: true));
        Step(220, () => hand.Move(new(345, 70), down: true), hears: false);
    }

    private static void Chats(CanvasRecordScene s)
    {
        var noon = new DateTimeOffset(2001, 1, 15, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2001, 1, 15, 12, 0, 0)));
        ChatHistory Said(params (string Text, MarkupText? Marked)[] lines)
        {
            var history = new ChatHistory(9);
            foreach (var (text, marked) in lines) history.Add(new ChatEntry(noon, text, Text("Ann"), Text(text), text, ChatEntryKind.Ordinary, false) { MarkupContent = marked });
            return history;
        }
        var styles = new InlineTextStyles(new InlineTextStyle("alert", Gold));
        ChatBoxTheme Colours() => new() { InlineStyles = styles };
        ChatHistory long1 = Said(("unbreakablelockofthenortherngate and more", null)), marked = Said(("x", MarkupText.Of(new StringId("See [alert]a[/] b"))), ("y", MarkupText.Of(new StringId("unbreakablelockofthe[alert]northerngate[/]"))));
        ChatBox[] chats =
        [
            new(long1, new(20, 20, 130, 200), s.Font) { Theme = Colours() }, new(long1, new(170, 20, 60, 200), s.Font) { Theme = Colours() }, new(marked, new(250, 20, 130, 200), s.Font) { Theme = Colours() },
            new(long1, new(400, 20, 130, 52.5f), s.Font) { Theme = Colours() },
        ];
        foreach (int step in (int[])[0, 1, 2, 3])
            s.At(step * 20, () =>
            {
                if (step == 1)
                    foreach (ChatBox chat in chats) chat.Font = s.FontOf("deep.line");
                if (step == 3) chats[2].Theme.TimestampText = new(.2f, .8f, .4f, 1);
                if (step == 2) s.Batch.SetScissor(new(30, 30, 300, 100));
                foreach (ChatBox chat in chats)
                {
                    chat.Composer.SetText("Ag 42");
                    chat.Draw(s.Batch, s.White);
                }
                if (step == 2) s.Batch.ClearScissor();
            });
    }

    private static void PassedChat(CanvasRecordScene s)
    {
        var history = new ChatHistory(3);
        history.Add(new(DateTimeOffset.UnixEpoch, "Gate", null, Text("Gate"), "Gate", ChatEntryKind.Ordinary, false));
        var chat = new ChatBox(history, new(20, 20, 200, 120), s.FontOf("text")) { ShowTimestamps = false, Font = s.Font };
        chat.Composer.SetText("Ag 42");
        var list = new ScrollablePanel(new(10, 10, 190, 150)) { Theme = s.Theme };
        s.At(0, () =>
        {
            list.BeginClip(s.Batch);
            chat.Draw(s.Batch, s.White);
            list.EndClip(s.Batch);
        });
    }

    /// <summary>Messages that hold what looks like their own time, two blanks in a row, and a chat that is lower than its input.</summary>
    private static void TimedChats(CanvasRecordScene s)
    {
        var noon = new DateTimeOffset(2001, 1, 15, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2001, 1, 15, 12, 0, 0)));
        var history = new ChatHistory(3);
        foreach (string text in (string[])["said at [12:00] noon", "[12:00] said  twice"]) history.Add(new(noon, text, null, Text(text), text, ChatEntryKind.Ordinary, false));
        ChatBox[] chats = [new(history, new(20, 20, 130, 160), s.Font) { Theme = new() }, new(history, new(170, 20, 130, 160), s.Font) { Theme = new(), ShowTimestamps = false }, new(history, new(320, 20, 130, 14), s.Font) { Theme = new() }];
        foreach (Vector4 ink in (Vector4[])[Gold, Vector4.One])
            s.At(20, () =>
            {
                foreach (ChatBox chat in chats)
                {
                    chat.Theme.TimestampText = ink;
                    chat.Draw(s.Batch, s.White);
                }
            });
    }

    private static void TwoFonts(CanvasRecordScene s)
    {
        SpriteFont large = SpriteFont.Build(s.Batch.Device, DefaultFont.Bytes, 23);
        foreach (var (title, body) in new[] { (large, s.Font), (s.Font, large) })
        {
            var note = new Tooltip(title, body) { Viewport = new(700, 500) };
            note.Show(Text("Iron"), Text("12"), [TooltipLine.Of(Text("Heavy"), Gold), TooltipLine.Of(Text("and cold"), Gold) with { TitleFont = true }], new(60, 70));
            s.At(0, () => note.Draw(s.Batch, s.White));
        }
    }

    private static void TurnedChat(CanvasRecordScene s)
    {
        var history = new ChatHistory(20);
        for (int i = 0; i < 12; i++) Say(i);
        var chat = new ChatBox(history, new(20, 20, 200, 180), s.Font) { ShowTimestamps = false };
        var hand = new DetailHand(s);
        foreach (float wheel in (float[])[0, 2, 0]) Turn(wheel);
        // A list that stands half a unit above its end still follows it.
        const float half = 1 / 60f;
        Turn(-9);
        Turn(half);
        Say(12);
        Turn(0);
        Turn(half);
        chat.Bounds = chat.Bounds with { Height = 150 };
        Turn(0);

        void Say(int line) => history.Add(new(DateTimeOffset.UnixEpoch, "line " + line, null, Text("line " + line), "line " + line, ChatEntryKind.Ordinary, false));
        void Turn(float wheel) => s.At(20, () =>
        {
            hand.Move(new(60, 60), scroll: wheel);
            chat.Update(hand.Pointer, hand.State, .02f);
            chat.Draw(s.Batch, s.White);
        });
    }

    /// <summary>The design is larger than the window, so a word that needs 105 pixels needs 140 units.</summary>
    private static void SmallDesign(CanvasRecordScene s)
    {
        LocalizedText word = Text("Leave it for now");
        TabBar[] tabs = [.. Enum.GetValues<TabBarDrawMode>().Select(mode => new TabBar([word], null, new(20, 20 + 40 * (int)mode, 125, 30)) { TabWidth = 125, TabHeight = 30, DrawMode = mode })];
        var dialog = new PopupPanel { Viewport = new(460, 400), BodyFont = s.Font, TitleFont = s.Font, DismissContent = word, PrimaryActionContent = word, ShowPrimaryAction = true };
        s.Through(new SkewedViewport(.75f, .75f, 0, 0), 0, () =>
        {
            foreach (TabBar bar in tabs) bar.Draw(s.Batch, s.White);
            dialog.Draw(s.Batch, s.White, new Pointer());
        });
    }

    private static void ColouredMenu(CanvasRecordScene s)
    {
        var menu = new ContextMenu(s.Font, s.Font) { Viewport = new(900, 700) };
        menu.Open(Text("Gate"), [ContextMenuEntry.Segmented([new(Text("Open ")), new(Text("now"), new Vector4(.2f, .8f, .4f, 1))]) with { LabelColor = Gold }], new(40, 40));
        s.At(0, () => menu.Draw(s.Batch, s.White));
    }

    private static void BagInAList(CanvasRecordScene s)
    {
        var list = new ScrollablePanel(new(20, 20, 200, 100)) { Theme = s.Theme };
        var bag = new SlotGrid(new(30, 30, 100, 50), 2, 2) { Theme = s.Theme };
        s.At(0, () =>
        {
            list.BeginClip(s.Batch);
            bag.Draw(s.Batch, s.White, s.Font);
            ThemeDraw.Box(s.Batch, new(150, 30, 90, 120), "odd");
            list.EndClip(s.Batch);
            ThemeDraw.Box(s.Batch, new(250, 30, 40, 40), "odd");
        });
    }

    private static void FewerButtons(CanvasRecordScene s)
    {
        var surface = new GuiSurface(s.White);
        foreach (int count in (int[])[14, 10, 12])
            s.At(20, () =>
            {
                surface.Begin(s.Batch, new Pointer());
                for (int i = 0; i < count; i++) surface.Panel(new(20 + 30 * i, 20, 20, 20), GuiStyle.Default);
            });
    }

    private static void Keys(CanvasRecordScene s) => s.At(0, () =>
    {
        foreach (string key in (string[])["Enter", "  Enter  ", "Page Up", "Page  Up"]) s.Note("key", ThemeDraw.Key(s.Batch, new(20, 20), Text(key)));
    });

    private static void NumberThatReturns(CanvasRecordScene s)
    {
        var field = new NumberField(new(20, 20, 120, 30), -7);
        foreach (float value in (float[])[-7, 0, 3])
            s.At(20, () =>
            {
                field.SetValue(value);
                field.Draw(s.Batch, s.White, s.Font);
            });
    }

    private static void MovingInside(CanvasRecordScene s)
    {
        var notices = new ToastStack();
        notices.Show(Text("The gate is open"), duration: 3);
        var toasts = new ToastView(notices, s.Font, new ToastTheme { Corner = OverlayCorner.TopLeft }) { Bounds = new(40, 40, 300, 200) };
        var window = new DetailHolderCases.DetailWindow(new(20, 20, 400, 300), "window", batch =>
        {
            toasts.Draw(batch, s.White, s.Font);
            ThemeDraw.Box(batch, new(40, 200, 120, 30), "odd");
        });
        var stack = new WindowStack();
        stack.Add(window);
        for (int i = 0; i < 3; i++)
        {
            s.At(s.Theme.Clock + 30, () => stack.Draw(s.Batch, new Pointer()));
            window.IsOpen = false;
        }
    }

    private static void CutFocus(CanvasRecordScene s)
    {
        var stack = new WindowStack();
        stack.Add(new DetailHolderCases.DetailWindow(new(20, 20, 400, 300), "bare", batch =>
        {
            batch.SetScissor(new(20, 20, 100, 60));
            ThemeDraw.Box(batch, new(40, 40, 120, 30), "slider", focused: true);
            batch.ClearScissor();
        }));
        s.At(0, () => stack.Draw(s.Batch, new Pointer()));
    }

    private static void HiddenTabs(CanvasRecordScene s)
    {
        var hand = new DetailHand(s);
        var tabs = new TabBar([Text("Arms"), Text("Gems")], null, new(20, 20, 200, 40)) { StyleName = "slow", StripStyleName = "slow" };
        foreach (var (chosen, opacity) in new[] { (0, 1f), (1, 0), (1, 0), (1, 1), (1, 1) })
            s.At(s.Theme.Clock + 30, () =>
            {
                tabs.ActiveIndex = chosen;
                tabs.Opacity = opacity;
                tabs.Update(hand.Pointer);
                tabs.Draw(s.Batch, s.White);
            });
    }

    private static void Wraps(CanvasRecordScene s)
    {
        string[] texts = ["AVAToWa Te Yo", "Wave, To. AV", "aTe\u0301 W\u0308o Yes"];
        foreach (string style in (string[])["plain.line", "deep.line"])
        foreach (string text in texts)
            s.Note("wraps", string.Join(" | ", Enumerable.Range(8, 60).Select(width => string.Join(' ', TextAreaLayout.Wrap(s.FontOf(style), text, width * 2.5f).Select(line => line.Start)))));
    }

    private static void Shades(CanvasRecordScene s)
    {
        foreach (string style in (string[])["inset.comes", "raised.comes"])
            s.At(20, () => ThemeDraw.Box(s.Batch, new(20, 20, 90, 40), style, new WidgetBlend(WidgetState.Rest, WidgetState.Hover, .5f)));
    }

    internal static IEnumerable<DetailCase> All =>
    [
        new(Family, "window frames without a theme", Frames, Theme: null), new(Family, "narrow and low notes without a theme", Notes, Theme: null), new(Family, "a menu entry with a colour and parts without one", ColouredMenu, Theme: null),
        new(Family, "the words in a ring without a theme", RingWords, Theme: null, SystemCurves: true), new(Family, "the choices of a ring", RingChoices), new(Family, "the words in a ring", RingWords),
        new(Family, "chats with long and marked words without a theme", Chats, Theme: null), new(Family, "the times of a chat without a theme", TimedChats, Theme: null), new(Family, "notes with two fonts without a theme", TwoFonts, Theme: null), new(Family, "chats with long and marked words, another font and a cut", Chats), new(Family, "a chat that the wheel turns", TurnedChat),
        new(Family, "a note that leaves and one with a light that stays", LeavingNote, Theme: CanvasRecordFixture.Nearer), new(Family, "words that fail in a moving note and a chat", BrokenWords, Theme: CanvasRecordFixture.Nearer),
        new(Family, "lists that are half a unit too long, dragged and paged", s => Lists(s, themed: true), Theme: CanvasRecordFixture.Nearer), new(Family, "lists that are dragged without a theme", s => Lists(s, themed: false), Theme: null),
        new(Family, "tabs and a dialog in a design that is larger than the window", SmallDesign), new(Family, "a chat in a list and in points", PassedChat, Pass: ThemePass.Points), new(Family, "shadows that fade in alone", Shades, Theme: CanvasRecordFixture.Nearer), new(Family, "a bag inside a list", BagInAList),
        new(Family, "a surface with fewer parts than before", FewerButtons), new(Family, "key caps with blanks", Keys), new(Family, "a focus in a window that is cut", CutFocus), new(Family, "a number that returns to 0", NumberThatReturns), new(Family, "a notice that comes in a window that closes", MovingInside, Theme: CanvasRecordFixture.Nearer), new(Family, "tabs that fade while they are hidden", HiddenTabs),
        new(Family, "words whose letters move together at a break", Wraps),
    ];
}
