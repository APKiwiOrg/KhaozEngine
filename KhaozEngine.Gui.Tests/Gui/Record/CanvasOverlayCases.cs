using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Chat;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Tests.App;
using KhaozEngine.Windowing;
using FrameChrome = KhaozEngine.Gui.PanelFrame;

namespace KhaozEngine.Tests.Gui;

internal static partial class CanvasWidgetCases
{
    internal static void Dropdown(CanvasRecordScene s)
    {
        var c = s.Case;
        var options = c.Expanded
            ? Enumerable.Range(0, 12).Select(i => new DropdownOption(Text($"Option {i}"), i)).ToArray()
            : [new DropdownOption(c.Text, 0), new DropdownOption(Text("Other"), 1)];
        var menu = new Dropdown(options, c.Box)
        {
            StyleName = Style, Opacity = c.Opacity,
            PopupViewport = new(0, 0, 370, 230),
            ShowChevron = c.Expanded,
        };
        var pointer = new Pointer();
        pointer.Update(s.Input(new(-10)));
        if (c.Icon || c.Focus) menu.Open();
        void Draw()
        {
            menu.Draw(s.Batch, s.White, s.Font);
            menu.DrawOverlay(s.Batch, s.White, s.Font, pointer);
        }
        if (!c.Expanded)
        {
            s.Draw(Draw, p => menu.Update(p));
            return;
        }
        s.At(80, Draw);
        menu.Open();
        Rect row = menu.OptionBounds(0);
        var point = new Vector2(row.X + row.Width / 2, row.Y + row.Height / 2);
        s.At(140, () => Select(false));
        s.At(160, () => Select(true));

        void Select(bool pushed)
        {
            pointer.Update(s.Input(point, down: pushed, edge: pushed));
            menu.Update(pointer);
            Draw();
        }
    }

    internal static void ContextMenu(CanvasRecordScene s)
    {
        var menu = new ContextMenu(s.Font, s.Font) { Viewport = new(420, 260), StyleName = Style };
        var entries = s.Case.Expanded
            ? new[] { ContextMenuEntry.Segmented([new(Text("Use "), new(.8f, .3f, .4f, 1)), new(Text("gear"), Vector4.One)], Text("2")),
                ContextMenuEntry.Of(Text("Discard"), Text("10"), enabled: false) }
            : [ContextMenuEntry.Of(Text("Use")), ContextMenuEntry.Of(Text("Discard"))];
        menu.Open(s.Case.Text, entries, new(35, 45));
        s.Draw(() => menu.Draw(s.Batch, s.White), p => menu.Update(p));
    }

    internal static void PopupPanel(CanvasRecordScene s)
    {
        var c = s.Case;
        var panel = new PopupPanel { Viewport = new(430, 320), BodyFont = s.Font, TitleFont = s.Font,
            TitleContent = c.Text, ShowPrimaryAction = c.Icon, PrimaryActionEnabled = c.Enabled, Opacity = c.Opacity };
        panel.SetRows(c.Expanded
            ? [PopupRow.Header(Text("Options")), PopupRow.Stat(Text("Power"), Text("17"), new(.8f, .25f, .5f, 1)),
                PopupRow.Stat(Text("Speed"), Text("22"), new(.25f, .8f, .5f, 1)), PopupRow.Spacer(),
                PopupRow.Stat(Text("Reach"), Text("9"), new(.25f, .5f, .8f, 1), Vector4.One),
                PopupRow.Stat(Text("A long footer description can flow onto another line without a value"), default, Vector4.One)]
            : [PopupRow.Header(Text("Options")), PopupRow.Stat(c.Text, Text("17"), new(.8f, .25f, .5f, 1), c.Icon ? Vector4.One : null)]);
        var pointer = new Pointer();
        pointer.Update(s.Input(new(-10)));
        if (c.Expanded)
        {
            panel.WrapLongLabels = true;
            panel.SetFooterButtons([new(Text("Apply")), new(Text("Back"), enabled: false)]);
        }
        s.Draw(() => panel.Draw(s.Batch, s.White, pointer), p => panel.Update(p));
    }

    internal static void RadialMenu(CanvasRecordScene s)
    {
        var c = s.Case;
        var menu = new RadialMenu { SafeBounds = new(0, 0, s.Width, s.Height),
            SegmentStyleName = c.Expanded ? "record.arc" : null };
        var entries = c.Expanded
            ? new[] { new RadialMenuEntry(Text("Read the long name of the heavy brass gear with a silver handle"), 1, "mark", Detail: Text("Available")),
                new RadialMenuEntry(Text("Discard the locked item"), 2, Enabled: false, Detail: Text("Requires a key")) }
            : [new RadialMenuEntry(Text("Use"), 1, c.Icon ? "mark" : null), new RadialMenuEntry(Text("Discard"), 2, Enabled: c.Enabled)];
        menu.Open(c.Text, entries, new(250, 180),
            c.Expanded ? [new(Text("Use"), 3), new(Text("Close"), 4, false)] : null);
        var icons = new IconAtlas();
        icons.Register("mark", s.White, Full);
        s.Draw(() => menu.Draw(s.Batch, s.White, s.Font, c.Expanded ? icons : null),
            p => menu.Update(p, 1f / 60), new Rect(220, 120, 60, 30));
    }

    internal static void ChatBox(CanvasRecordScene s)
    {
        var c = s.Case;
        var chat = new ChatHistory(4);
        var localNoon = new DateTime(2001, 1, 15, 12, 0, 0);
        var noon = new DateTimeOffset(localNoon, TimeZoneInfo.Local.GetUtcOffset(localNoon));
        using var catalog = LocalizationContext.Use(c.Expanded
            ? new DictionaryCatalog().Add("Record.Chat", "One [alert]red[/] and [cool]blue[/] word")
            : LocalizationContext.Catalog);
        chat.Add(c.Expanded
            ? new(noon, "a", Text("A"), MarkupText.Of(new StringId("Record.Chat")), "a", ChatEntryKind.Ordinary, false)
            : new(noon, "a", Text("A"), c.Text, "a", ChatEntryKind.Ordinary, false));
        chat.Add(new(noon.AddMinutes(1), "b", null, Text("System"), "b", ChatEntryKind.System, false));
        var view = new ChatBox(chat, c.Box with { Height = 118 }, s.Font)
        { ShowTimestamps = c.Icon, HistoryAlignment = ChatHistoryAlignment.Bottom };
        if (c.Expanded)
            view.Theme = new ChatBoxTheme { InlineStyles = new(
                new InlineTextStyle("alert", new(.8f, .25f, .25f, 1)),
                new InlineTextStyle("cool", new(.25f, .5f, .9f, 1))) };
        view.Composer.PlaceholderContent = Text("Type a message");
        if (c.Focus) view.Composer.Focus();
        s.Draw(() => view.Draw(s.Batch, s.White));
    }

    internal static void ToastView(CanvasRecordScene s)
    {
        var c = s.Case;
        var stack = new ToastStack();
        var view = new ToastView(stack, s.Font, new ToastTheme { Width = c.Box.Width, MinHeight = 33, Corner = OverlayCorner.TopLeft })
        { Bounds = c.Box with { Height = 150 } };
        var toast = stack.Show(c.Text, c.Expanded ? ToastKind.Danger : c.Selected ? ToastKind.Warning : ToastKind.Standard, duration: 1,
            key: c.Expanded ? "notice" : null,
            icon: c.Content == 3 ? "missing" : c.Icon ? "mark" : null);
        if (c.Content == 3) stack.Update(.5f);
        void Draw() => view.Draw(s.Batch, s.White, s.Font);
        s.Before(0, Draw);
        if (c.Expanded)
        {
            s.At(130, Draw);
            stack.Dismiss(toast);
            stack.Update(.5f);
            s.At(180, Draw);
            stack.Show(Text("Replacement"), ToastKind.Danger, duration: 1, key: "notice");
            s.At(240, Draw);
            s.At(370, Draw);
        }
        else if (c.Motion && c.Turn < 0)
        {
            s.Before(130, Draw);
            stack.Dismiss(toast);
            s.Before(131, Draw);
            s.At(176, Draw);
        }
        else s.At(c.Motion ? 60 : c.Time, Draw);
    }

    internal static void Ribbon(CanvasRecordScene s)
    {
        var c = s.Case;
        var ribbon = new Ribbon { Bounds = c.Box with { Width = 270, Height = 65 } };
        void Draw() => ribbon.Draw(s.Batch, s.White, s.Font);
        s.Before(0, Draw);
        ribbon.Show(c.Text, Text("Rank 2"), c.Icon ? s.White : null, c.Selected ? "ribbon.alert" : "ribbon");
        ribbon.Update(c.Motion ? c.Turn < 0 ? .485f : .06f : c.Content == 3 ? .38f : .18f);
        s.At(c.Time, Draw);
    }

    internal static void Tooltip(CanvasRecordScene s)
    {
        var c = s.Case;
        var tooltip = new Tooltip(s.Font, s.Font) { StyleName = "tooltip", Viewport = new(420, 280),
            MaxWidth = c.Box.Width, Opacity = c.Opacity };
        if (c.Expanded)
        {
            tooltip.ShowTitleSeparator = true;
            if (c.Content == 1) tooltip.Backdrop = new(s.White, 64, new(.2f, .3f, .4f, .5f));
            var lines = Enumerable.Range(0, c.Content == 2 ? 8 : 2).Select(i => TooltipLine.OfSegments(
                [new(Text($"Detail {i} "), new(.8f, .3f, .1f, 1)), new(Text("ink"), new(.1f, .6f, .8f, 1))],
                Vector4.One)).ToArray();
            tooltip.Show(c.Text, Text("Info"), lines, new(155, 105));
            tooltip.Show(c.Text, Text("Info"), lines, new(155, 105));
        }
        else tooltip.Show(c.Text, [TooltipLine.Of(Text("Detail line"), Vector4.One)], new(155, 105));
        void Draw() => tooltip.Draw(s.Batch, s.White);
        s.Before(0, Draw);
        s.At(c.Motion ? 60 : c.Time, Draw);
    }

    internal static void Drag(CanvasRecordScene s)
    {
        var c = s.Case;
        var drag = new GuiDragContext { GhostOpacity = c.Opacity, StyleName = Style };
        if (c.Expanded) drag.RejectTint = new(.8f, .2f, .2f, .8f);
        var pointer = new Pointer();
        pointer.Update(s.Input(new(62, 57), down: true, edge: true));
        drag.BeginFrame(pointer, 0);
        drag.Begin(pointer, new DragPayload("item", ghost: c.Icon ? (batch, _, _, rect) =>
            batch.Draw(s.White, rect, Color.White) : null), c.Box);
        s.Draw(() => drag.Draw(s.Batch, s.White, s.Font));
    }

    internal static void Sheet(CanvasRecordScene s)
    {
        var c = s.Case;
        var sheet = new DraggableBottomSheet([BottomSheetDetent.Fixed("one", 130), BottomSheetDetent.Fixed("two", 200)], "one");
        var input = new InputManager();
        input.Update(s.Input(new(-10)));
        sheet.Update(input, new Rect(17, 23, 350, 260), default, 120, 1f / 60);
        if (c.Motion)
        {
            s.Before(0, () => sheet.Draw(s.Batch, (bounds, _) => ThemeDraw.Text(s.Batch, bounds, "text", c.Text)));
            sheet.SetDetent("two", animated: true);
            sheet.Update(input, new Rect(17, 23, 350, 260), default, 120, .06f);
        }
        s.Draw(() => sheet.Draw(s.Batch, (bounds, _) => ThemeDraw.Text(s.Batch, bounds, "text", c.Text)));
    }

    internal static void ScrollablePanel(CanvasRecordScene s)
    {
        var c = s.Case;
        var scroll = new ScrollablePanel(c.Box with { Height = 100 }) { Theme = s.Theme, StyleName = Style, ItemCount = 12,
            ItemHeight = 22, Scrim = new(4, 5, 340, 210) };
        void Draw()
        {
            scroll.DrawScrim(s.Batch, s.White);
            scroll.DrawBackground(s.Batch, s.White);
            scroll.DrawHeader(s.Batch, s.White, s.Font, c.Text);
            scroll.BeginClip(s.Batch);
            ThemeDraw.Text(s.Batch, scroll.ItemBounds(0), "text", c.Text);
            scroll.EndClip(s.Batch);
        }
        if (!c.Expanded)
        {
            s.Draw(Draw);
            return;
        }
        scroll.HeaderHeight = 19;
        scroll.ScrollbarStyleName = "scrollbar";
        if (c.Content == 2) scroll.ItemCount = 1;
        var pointer = new Pointer();
        var thumb = new Vector2(scroll.Bounds.Right - 4, scroll.Bounds.Y + 27);
        s.At(0, () => Step(new Vector2(-10)));
        s.At(80, () => Step(thumb));
        s.At(130, () => Step(thumb, pressed: true, down: true));
        s.At(160, () => Step(thumb + new Vector2(0, 23), down: true));

        void Step(Vector2 point, bool pressed = false, bool down = false)
        {
            var state = s.Input(point, down: down, edge: pressed);
            pointer.Update(state);
            scroll.Update(pointer, state);
            Draw();
        }
    }

    internal static void PanelFrame(CanvasRecordScene s)
    {
        var c = s.Case;
        Rect box = c.Box with { Width = 260, Height = 160 };
        s.Draw(() =>
        {
            var metrics = c.Expanded ? s.Theme.Frame() : (PanelFrameMetrics?)null;
            FrameChrome.DrawFrame(s.Batch, s.White, box, metrics: metrics);
            FrameChrome.DrawTitle(s.Batch, s.Font, s.White, box, 10, c.Text, Text("7/9"),
                showClose: c.Icon, closeHovered: c.Selected, metrics: metrics);
            if (!c.Icon) FrameChrome.DrawClose(s.Batch, s.White, new(290, 25, 24, 24), c.Selected);
        });
    }

    internal static void WindowStack(CanvasRecordScene s)
    {
        var c = s.Case;
        var stack = new WindowStack();
        var pointer = new Pointer();
        pointer.Update(s.Input(new(-10)));
        var back = new TestWindow(new(18, 26, 206, 124), batch => FrameChrome.DrawFrame(batch, s.White, new(18, 26, 206, 124)));
        var front = new TestWindow(new(55, 53, 211, 106), batch =>
        {
            var scroll = new ScrollablePanel(new(68, 63, 130, 54)) { Theme = s.Theme, ItemHeight = 22, ItemCount = 8 };
            FrameChrome.DrawFrame(batch, s.White, new(55, 53, 211, 106));
            scroll.BeginClip(batch);
            if (c.Expanded)
            {
                var nested = new ScrollablePanel(new(75, 69, 82, 41)) { Theme = s.Theme, ItemCount = 6, ItemHeight = 21 };
                nested.BeginClip(batch);
                ThemeDraw.Box(batch, new(70, 65, 132, 54), Style, WidgetState.Rest);
                if (c.Content == 0)
                {
                    var bar = new ProgressBar(new(76, 91, 74, 10), .4f) { FillStyleName = "bar.fill.light" };
                    bar.Draw(batch, s.White, s.Font);
                }
                nested.EndClip(batch);
            }
            bool splitChildDraw = c.State == WidgetState.Rest && c.Turn == 0 && c.Content == 0;
            if (splitChildDraw)
            {
                ThemeDraw.Box(batch, new(71, 72, 83, 45), Style, c.State);
                batch.Draw(s.White, new Rect(80, 82, 8, 8), Color.White);
            }
            ThemeDraw.Text(batch, new(71, 75, 150, 60), "text", c.Text);
            batch.Draw(s.White, new Rect(73, 94, 14, 14), Color.White);
            if (splitChildDraw) ThemeDraw.Key(batch, new(78, 97), Text("K"));
            scroll.EndClip(batch);
        }) { IsOpen = !c.Motion };
        stack.Add(back);
        stack.Add(front);
        void Draw() => stack.Draw(s.Batch, pointer);
        if (c.Motion)
        {
            s.Before(0, Draw);
            front.IsOpen = true;
            s.Before(100, Draw);
            if (c.Turn < 0)
            {
                s.Before(230, Draw);
                front.IsOpen = false;
                s.Before(231, Draw);
                s.At(276, Draw);
            }
            else s.At(160, Draw);
        }
        else s.Draw(Draw);
    }

    private sealed class TestWindow(Rect bounds, Action<SpriteBatch> draw) : IStackWindow
    {
        public Rect Bounds { get; } = bounds;
        public bool IsOpen { get; set; } = true;
        public bool DrawsWhileClosing => true;
        public void Draw(SpriteBatch batch, Pointer pointer) => draw(batch);
        public void Update(in WindowUpdate update) { }
        public void Close() => IsOpen = false;
    }
}
