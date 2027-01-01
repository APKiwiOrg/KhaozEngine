using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Tests.Gui;

/// <summary>Menus, dialogs, notices and tooltips with uneven padding and colours of the caller.</summary>
internal static class DetailOverlayCases
{
    private const string Family = "DetailOverlays";
    private static readonly Vector4 Red = new(.9f, .2f, .1f, .8f), Green = new(.2f, .8f, .3f, .9f), Blue = new(.1f, .3f, .9f, .7f), Lilac = new(.7f, .5f, .9f, 1), Gold = new(.9f, .8f, .2f, .6f);
    private static readonly SkewedViewport Skewed = new(1.25f, .8f, 7.5f, -3.25f);
    private static LocalizedText Text(string value) => LocalizedText.Raw(value);

    private static void Dropdowns(CanvasRecordScene s)
    {
        DropdownOption[] options = [.. Enumerable.Range(0, 9).Select(i => new DropdownOption(Text("Choice " + i), i))];
        Dropdown[] menus =
        [
            new(options[..3], new(20, 20, 130, 31)) { StyleName = "odd", MenuStyleName = "odd.line", RowStyleName = "odd.part", ShowChevron = true, TextColor = Green, SelectedTextColor = Red, ChevronColor = Blue, TextScale = .875f },
            new(options, new(180, 20, 130, 31)) { ShowChevron = true, Opacity = .75f, PopupViewport = new(170, 10, 200, 150) },
            new(options[..2], new(340, 20, 130, 31)) { StyleName = "bare" }, new(options[..2], new(340, 120, 130, 31)) { Opacity = 0 },
            new(options, new(500, 20, 130, 31)) { StyleName = "bare", ShowChevron = true, PopupViewport = new(490, 10, 200, 134) },
        ];
        var hand = new DetailHand(s);
        void Draw()
        {
            foreach (Dropdown menu in menus) menu.Draw(s.Batch, s.White, s.Font);
            foreach (Dropdown menu in menus) menu.DrawOverlay(s.Batch, s.White, s.Font, hand.Pointer);
        }
        void Step(double time, Action step) => s.At(time, () => { step(); foreach (Dropdown menu in menus) menu.Update(hand.Input, true); Draw(); });
        Step(0, hand.Away);
        Step(20, () => hand.Move(new(60, 30)));
        Step(40, () => hand.Press(new(60, 30)));
        foreach (Dropdown menu in menus) menu.Open();
        s.At(60, Draw);
        menus[1].HighlightNext();
        menus[1].HighlightNext();
        menus[4].HighlightPrevious();
        foreach (Dropdown menu in menus) s.Note("popup", menu.PopupBounds);
        Rect row = menus[0].OptionBounds(1);
        Vector2 inside = new(row.X + 20, row.Y + 9);
        s.At(80, () => { hand.Move(inside); foreach (Dropdown menu in menus) menu.Update(hand.Pointer); Draw(); });
        s.At(100, () => { hand.Press(inside); foreach (Dropdown menu in menus) menu.Update(hand.Pointer, -1); Draw(); });
        s.At(120, Draw);
        s.At(140, Draw);
        s.Through(Skewed, 160, Draw);
    }

    private static void Menus(CanvasRecordScene s)
    {
        ContextMenuEntry[] entries =
        [
            ContextMenuEntry.Of(Text("Take"), Text("12")), ContextMenuEntry.Of(Text("Take the long way round"), enabled: false), ContextMenuEntry.Of(Text("Ink"), Text("3")) with { LabelColor = Red, DetailColor = Blue },
            ContextMenuEntry.Segmented([new(Text("Use "), Green), new(Text("the gear"))], Text("far")), ContextMenuEntry.Segmented([new(Text("Not "), Green), new(Text("now"))], Text("no"), enabled: false),
        ];
        ContextMenu[] menus =
        [
            new(s.Font, s.Font) { Viewport = new(900, 600), StyleName = "odd", RowStyleName = "odd.part", TitleStyleName = "odd.line", TitleColor = Green, TextColor = Lilac, DetailColor = Gold },
            new(s.Font, s.Font) { Viewport = new(900, 600) },
            new(s.Font, s.Font) { Viewport = new(900, 600), RowStyleName = "glow.part", Metrics = ContextMenuMetrics.Default with { PadX = 13, RowPadY = 9, TitleGap = 2, DetailGap = 27, Margin = 3 } },
            new(s.Font, s.Font) { Viewport = new(900, 600), StyleName = "window.title" },
        ];
        menus[0].Open(Text("Chest"), entries, new(20, 20));
        menus[1].Open(Text("A heading wider than all of its rows together"), entries[..2], new(890, 20));
        menus[2].Open(Text("Gate"), entries[2..], new(20, 590));
        menus[3].Open(Text("None"), [], new(480, 300));
        var hand = new DetailHand(s);
        void Draw() { foreach (ContextMenu menu in menus) menu.Draw(s.Batch, s.White); }
        void Step(double time, Action step) => s.At(time, () => { step(); foreach (ContextMenu menu in menus) menu.Update(hand.Pointer); Draw(); });
        s.At(0, Draw);
        foreach (ContextMenu menu in menus) s.Note("menu", menu.Bounds);
        Rect row = menus[0].EntryBounds(0);
        Vector2 inside = new(row.X + 9, row.Y + 9);
        Step(20, () => hand.Move(inside));
        Step(40, () => hand.Press(inside));
        Step(60, () => hand.Move(inside + new Vector2(0, row.Height + 3), down: true));
        s.At(80, Draw);
        s.At(100, Draw);
        s.Through(Skewed, 120, Draw);
    }

    private static void Dialogs(CanvasRecordScene s)
    {
        PopupRow[] rows =
        [
            PopupRow.Header(Text("Trade")), PopupRow.Stat(Text("Iron"), Text("14"), Red, Green), PopupRow.Spacer(), PopupRow.Stat(Text("Wood"), Text("9"), Vector4.One),
            PopupRow.Stat(Text("A line without a value that runs on and on over the width of the dialog"), default, Blue, Lilac), PopupRow.Header(Text("Rest")), PopupRow.Stat(Text("Salt"), Text("3"), Gold),
        ];
        PopupPanel[] panels =
        [
            new() { Viewport = new(460, 330), BodyFont = s.Font, TitleFont = s.Font, TitleContent = Text("Market"), WrapLongLabels = true, ShowPrimaryAction = true, ScrimOpacity = .25f },
            new() { Viewport = new(460, 260), BodyFont = s.Font, TitleFont = s.Font, TitleContent = Text("Market"), StyleName = "odd", TitleStyleName = "odd.part", FooterStyleName = "odd.line",
                TitleAlignment = GuiAlign.Right, TitleColor = Red, HeaderColor = Green, LabelColor = Lilac, Opacity = .7f, IconSize = 14, RowHeight = 26, HeaderRowHeight = 31, SpacerHeight = 17 },
            new() { Viewport = new(460, 260), TitleFont = s.Font, TitleContent = Text("Short"), ContentPadding = 19, TitleBarHeight = 47, FooterHeight = 52, MinHeight = 90, ShowPrimaryAction = true, PrimaryActionEnabled = false },
            new() { Viewport = new(460, 260), BodyFont = s.Font, TitleContent = Text("Bare"), StyleName = "bare", WidthFraction = .5f, MaxHeightFraction = .6f },
        ];
        foreach (PopupPanel panel in panels) panel.SetRows(rows);
        panels[2].SetRows(rows[..1]);
        panels[1].SetFooterButtons([new(Text("Buy")), new(Text("Sell all of it now"), enabled: false), new(Text("Go"))]);
        foreach (PopupPanel panel in panels)
        {
            var hand = new DetailHand(s);
            void Draw() => panel.Draw(s.Batch, s.White, hand.Pointer);
            void Step(double time, Action step, float wheel = 0) => s.At(time, () => { step(); panel.Update(hand.Pointer, wheel); Draw(); });
            s.At(0, Draw);
            s.Note("panel", panel.PanelRect());
            s.Note("content", panel.ContentRect());
            Rect target = panel.FooterButtonBounds() is { Count: > 0 } buttons ? buttons[0] : panel.ShowPrimaryAction ? panel.PrimaryBounds() : panel.DismissBounds();
            Vector2 inside = new(target.X + 7, target.Y + 7), middle = new(200, 140);
            Step(20, () => hand.Move(inside));
            Step(40, () => hand.Press(inside));
            Step(60, () => hand.Move(middle), wheel: -1.3f);
            Step(80, () => hand.Move(middle), wheel: -9);
            s.At(100, Draw);
            s.At(120, Draw);
        }
        panels[0].SetRows(rows[3..]);
        s.Through(Skewed, 140, () => panels[0].Draw(s.Batch, s.White, new DetailHand(s).Pointer));
    }

    private static void Rings(CanvasRecordScene s)
    {
        var icons = new IconAtlas();
        icons.Register("mark", s.Gear, new(.25f, .5f, .75f, 1));
        RadialMenuEntry[] entries =
        [
            new(Text("Mend"), 1, "mark", Detail: Text("needs iron"), InitialChoiceTag: 12), new(Text("Break the old anvil"), 2, Enabled: false, Detail: Text("too heavy")), new(Text("Lift"), 3, "unknown", InitialChoiceTag: 11), new(Text("Go"), 4),
        ];
        RadialMenuChoice[] choices = [new(Text("Once"), 11), new(Text("Ever and ever"), 12), new(Text("No"), 13, false)];
        foreach (var (name, menu) in ((string, RadialMenu)[])
            [("own styles", new() { SafeBounds = new(0, 0, 900, 700), SegmentStyleName = "ring", CentreStyleName = "odd.line", InteractionMode = RadialMenuInteractionMode.EntryThenChoice }),
             ("details", new() { SafeBounds = new(0, 0, 900, 700), ShowEnabledEntryDetails = true, Metrics = RadialMenuMetrics.Default with { InnerRadius = 57, OuterRadius = 171, LabelScale = 1 } })])
        {
            s.Note("menu", name);
            menu.Open(Text("Forge"), entries, new(400, 300), choices, Text("How long"));
            var hand = new DetailHand(s);
            void Draw() => menu.Draw(s.Batch, s.White, s.Font, icons);
            void Step(double time, Action step) => s.At(time, () => { step(); menu.Update(hand.Pointer, .03f); Draw(); });
            s.At(0, Draw);
            Vector2 wedge = new(400, 200), side = new(500, 300);
            Step(40, () => hand.Move(wedge));
            Step(80, () => hand.Press(wedge));
            Step(120, () => hand.Release(wedge));
            Step(160, () => hand.Move(side));
            Step(200, () => hand.Move(new(menu.Bounds.X + menu.Bounds.Width / 2, menu.Bounds.Bottom - 20)));
            s.At(240, Draw);
            s.At(280, Draw);
            s.Through(Skewed, 320, Draw);
        }
    }

    private static void Toasts(CanvasRecordScene s)
    {
        ToastTheme[] themes =
        [
            new() { Corner = OverlayCorner.TopLeft }, new() { Corner = OverlayCorner.BottomRight, Width = 150, MinHeight = 30, PaddingX = 9, PaddingY = 7, Gap = 11, TimerBarHeight = 4, MarginX = 12, MarginY = 17 },
        ];
        foreach (ToastTheme theme in themes)
        foreach (string? style in (string?[])[null, "odd", "bare"])
        {
            var stack = new ToastStack();
            var view = new ToastView(stack, s.Font, theme) { Bounds = new(20, 20, 420, 330), StyleName = style, TimerStyleName = style is null ? null : "odd.line" };
            var hand = new DetailHand(s);
            var first = stack.Show(Text("The gate is open"), duration: 2, key: "gate", icon: "mark");
            stack.Show(Text("A storm is coming up over the whole of the northern pass"), ToastKind.Warning, duration: 4);
            stack.ShowSticky(Text("Lost"), ToastKind.Danger, icon: "unknown");
            stack.Show(Text("Held"), duration: -5);
            void Draw(double time) => s.At(time, () => view.Draw(s.Batch, s.White, s.Font));
            Draw(0);
            Draw(40);
            stack.Update(.5f);
            s.At(80, () => { hand.Move(new(view.GetToastBounds(1).X + 20, view.GetToastBounds(1).Y + 10)); view.Update(hand.Pointer); view.Draw(s.Batch, s.White, s.Font); });
            for (int i = 0; i < stack.Active.Count; i++) s.Note("toast", view.GetToastBounds(i));
            Draw(110);
            Draw(130);
            stack.Dismiss(first);
            Draw(150);
            Draw(170);
            stack.Show(Text("The gate is shut"), duration: 1, key: "gate");
            Draw(190);
            Draw(230);
            stack.ClearAll();
            Draw(240);
            Draw(270);
            Draw(320);
        }
    }

    private static void Tooltips(CanvasRecordScene s)
    {
        TooltipLine[] lines =
        [
            TooltipLine.Of(Text("Plain words that go over more than one line of the card"), Vector4.One), TooltipLine.Of(Text("Red"), Red, 1.25f) with { GapBefore = 5 },
            TooltipLine.Of(Text("With a gear"), Vector4.One) with { Icon = new(s.Gear, new(.25f, 0, 1, .5f), 23), TitleFont = true },
            TooltipLine.OfSegments([new(Text("Ink ")), new(Text("and gold"), Gold)], Vector4.One),
        ];
        Tooltip[] tips =
        [
            new(s.Font, s.Font) { Viewport = new(900, 600), MaxWidth = 190, ShowTitleSeparator = true },
            new(s.Font, s.Font) { Viewport = new(900, 600), StyleName = "odd", TitleStyleName = "deep.line", DividerStyleName = "odd.line", ShowTitleSeparator = true, Opacity = .6f, TitleScale = .75f, TitleColor = Green, TitleRightColor = Blue,
                Metrics = TooltipMetrics.Default with { PadX = 12, PadY = 3, TitleGap = 9, LineSpacing = 1, TitleRightGap = 21, AnchorOffsetY = 4, IconGap = 6 }, Backdrop = new(s.Gear, 31, new(.5f, .25f, .75f, .5f)) },
            new(s.Font, s.Font) { Viewport = new(900, 600), StyleName = "bare", MaxWidthFraction = .2f }, new(s.Font, s.Font) { Viewport = new(900, 600), StyleName = "brief" }, new(s.Font, s.Font) { Viewport = new(900, 600), Opacity = 0 },
        ];
        tips[0].Show(Text("Hammer"), Text("rare"), lines, new(150, 140));
        tips[1].Show(Text("Hammer"), Text("rare"), lines, new(450, 140));
        tips[2].Show(Text("No lines"), [], new(700, 140));
        tips[3].Show(Text("x"), [lines[1]], new(150, 400));
        tips[4].Show(Text("Unseen"), lines, new(150, 400));
        Tooltip changing = new(s.Font, s.Font) { Viewport = new(900, 600) };
        changing.Show(Text("Hammer"), [lines[1]], new(150, 440));
        void Draw(double time) => s.At(time, () => { foreach (Tooltip tip in (Tooltip[])[.. tips, changing]) tip.Draw(s.Batch, s.White); });
        Draw(0);
        Draw(40);
        changing.Show(Text("Hammer"), [lines[1] with { Color = Blue }], new(150, 440));
        Draw(60);
        changing.Show(Text("Hammer"), [lines[1] with { Color = Blue }], new(160, 440));
        Draw(70);
        Draw(90);
        Draw(140);
        tips[0].Show(Text("Hammer"), Text("rare"), lines, new(160, 150));
        Draw(150);
        tips[3].Show(Text("y"), [lines[1]], new(150, 400));
        tips[1].Show(Text("Hammer"), Text("rare"), lines[..2], new(450, 140));
        Draw(160);
        tips[3].Show(Text("y"), [lines[1] with { Color = Blue }], new(150, 400));
        s.At(170, () => { });
        Draw(180);
        s.At(190, () => { });
        s.At(200, () => { });
        Draw(210);
        Draw(250);
        s.Through(Skewed, 400, () => { foreach (Tooltip tip in tips) tip.Draw(s.Batch, s.White); });
    }

    private static void Ribbons(CanvasRecordScene s)
    {
        var card = new Ribbon { Bounds = new(20, 20, 260, 70) };
        var brief = new Ribbon { Bounds = new(20, 110, 260, 70) };
        var still = new Ribbon { Bounds = new(20, 200, 260, 70) };
        Ribbon[] all = [card, brief, still];
        void Draw(double time) => s.At(time, () => { foreach (Ribbon ribbon in all) ribbon.Draw(s.Batch, s.White, s.Font); });
        Draw(0);
        card.Show(Text("New rank"), Text("Smith"), s.Gear, "card");
        card.Show(Text("Second"), Text(""), styleName: "card.child");
        brief.Show(Text("Brief"), Text("Gone soon"), s.Gear, "brief");
        still.Show(Text("Still"), Text("No steps"), styleName: "odd");
        double time = 10;
        foreach (float step in (float[])[.001f, .05f, .049f, .03f, .03f, .04f, .02f, .14f, .01f, .04f, .03f, .05f, .1f])
        {
            foreach (Ribbon ribbon in all) ribbon.Update(step);
            Draw(time += step * 1000);
        }
        s.Note("waiting", card.Count + "," + brief.Count + "," + still.Count);
    }

    internal static IEnumerable<DetailCase> All =>
    [
        new(Family, "dropdowns", Dropdowns), new(Family, "context menus", Menus), new(Family, "dialogs", Dialogs), new(Family, "dialogs in a small window", Dialogs, 3),
        new(Family, "rings", Rings), new(Family, "rings in a larger window", Rings, 1), new(Family, "notices", Toasts), new(Family, "notices with less motion", Toasts, Reduce: true),
        new(Family, "tooltips", Tooltips), new(Family, "tooltips in a larger window", Tooltips, 1), new(Family, "ribbons", Ribbons), new(Family, "context menus in points", Menus, 1, ThemePass.Points), new(Family, "dialogs in points", Dialogs, 1, ThemePass.Points),
    ];
}
