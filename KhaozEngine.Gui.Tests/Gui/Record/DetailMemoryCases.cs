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

/// <summary>What widgets remember from one frame to the next, and files of a theme that has the same names as the one behind it.</summary>
internal static class DetailMemoryCases
{
    private const string Family = "DetailMemory";
    private static readonly Rect Box = new(50, 50, 80, 40);
    private static readonly Vector2 Outside = new(-10);

    private static LocalizedText Text(string text) => LocalizedText.Raw(text);

    private static void EqualNotices(CanvasRecordScene s)
    {
        var stack = new ToastStack();
        var view = new ToastView(stack, s.Font);
        void Draw(double time) => s.At(time, () => view.Draw(s.Batch, s.White, s.Font));
        Toast first = stack.Show(Text("Saved"));
        Draw(0);
        Draw(200);
        stack.Show(Text("Saved"));
        Draw(210);
        Draw(240);
        stack.Dismiss(first);
        Draw(260);
        Draw(280);
    }

    private static void ScrolledBag(CanvasRecordScene s)
    {
        var hand = new DetailHand(s);
        var bag = new SlotGrid(new(20, 20, 50, 200), 4, 1) { SlotWidth = 50, SlotHeight = 40, Spacing = 0, VisibleBounds = new(20, 20, 50, 80) };
        foreach (var (time, place, scrolled) in new[] { (0, Outside, 0f), (20, new(30, 30), 0), (60, new(30, 30), 0), (80, Outside, 40), (100, Outside, 40) })
            s.At(time, () =>
            {
                bag.Bounds = new(20, 20 - scrolled, 50, 200);
                hand.Move(place);
                bag.Update(hand.Pointer);
                bag.Draw(s.Batch, s.White, s.Font);
            });
    }

    private static void FullChat(CanvasRecordScene s)
    {
        var noon = new DateTimeOffset(2001, 1, 15, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2001, 1, 15, 12, 0, 0)));
        ChatEntry Said(string text) => new(noon, text, Text("Ann"), Text(text), text, ChatEntryKind.Ordinary, false);
        var history = new ChatHistory(3);
        foreach (string text in (string[])["one", "two", "three"]) history.Add(Said(text));
        var chat = new ChatBox(history, new(20, 20, 300, 260), s.Font);
        foreach (string? text in (string?[])[null, "four", "four"])
        {
            if (text is not null) history.Add(Said(text));
            s.At(20, () => chat.Draw(s.Batch, s.White));
        }
    }

    private static void ClosingWindow(CanvasRecordScene s)
    {
        DetailHolderCases.DetailWindow Window(Rect bounds) => new(bounds, "window", batch => PanelFrame.DrawFrame(batch, s.White, bounds));
        var above = Window(new(60, 60, 200, 150));
        var stack = new WindowStack();
        stack.Add(Window(new(20, 20, 200, 150)));
        stack.Add(above);
        void Draw(double time) => s.At(time, () => stack.Draw(s.Batch, new Pointer()));
        Draw(0);
        Draw(300);
        above.IsOpen = false;
        Draw(310);
        Draw(350);
        Draw(450);
    }

    private static void Accent(CanvasRecordScene s)
    {
        const string text = "ae\u0301o";
        var lines = TextAreaLayout.Wrap(s.Font, text, 200);
        s.At(0, () =>
        {
            s.Note("clicks", string.Join(' ', Enumerable.Range(0, 40).Select(x => TextAreaLayout.IndexAt(s.Font, text, lines, 0, x))));
            s.Note("carets", string.Join(' ', Enumerable.Range(0, text.Length + 1).Select(at => RecordBits.Float(TextAreaLayout.CaretPosition(s.Font, text, lines, at).X))));
        });
    }

    private static void FarLetter(CanvasRecordScene s) => s.At(0, () => s.Note("drawn", ThemeDraw.Icon(s.Batch, Box, "far").ToString()));

    private static void EqualFileNames(CanvasRecordScene s)
    {
        s.At(0, () => ThemeDraw.Box(s.Batch, Box, "last.place"));
        s.Note("uploads", s.Uploads);
    }

    private static void Shadows(CanvasRecordScene s)
    {
        foreach (string style in (string[])["inset", "raised"])
            s.At(20, () => ThemeDraw.Box(s.Batch, Box, style, new WidgetBlend(WidgetState.Rest, WidgetState.Hover, .5f)));
    }

    private static void StillNote(CanvasRecordScene s)
    {
        var note = new Ribbon { Bounds = new(20, 20, 260, 70) };
        note.Show(Text("Gate"), Text("is open"), styleName: "still.light");
        s.At(0, () => note.Draw(s.Batch, s.White, s.Font));
    }

    private static void CutFlare(CanvasRecordScene s)
    {
        var note = new Ribbon { Bounds = new(40, 40, 260, 70) };
        note.Show(Text("Gate"), Text("is open"), styleName: "loud");
        s.Before(0, () => note.Draw(s.Batch, s.White, s.Font));
        note.Update(.16f);
        var stack = new WindowStack();
        stack.Add(new DetailHolderCases.DetailWindow(new(20, 20, 400, 300), "bare", batch =>
        {
            batch.SetScissor(new(20, 20, 100, 60));
            note.Draw(batch, s.White, s.Font);
            batch.ClearScissor();
        }));
        s.At(160, () => stack.Draw(s.Batch, new Pointer()));
    }

    private static void Hidden(CanvasRecordScene s)
    {
        var hand = new DetailHand(s);
        var tabs = new TabBar(new TabBarItem[] { new(Text("Arms")), new(Text("Gems")) }, null, new(20, 20, 200, 40));
        var choice = new Dropdown([new(Text("Arms"), 0), new(Text("Gems"), 1)], new(20, 80, 200, 40));
        foreach (float y in (float[])[40, 100])
        foreach (var (time, over, opacity) in new[] { (0, false, 1f), (20, true, 0), (50, true, 0), (60, true, 1), (70, true, 1) })
            s.At(time + (y > 40 ? 1000 : 0), () =>
            {
                hand.Move(over ? new(60, y) : Outside);
                tabs.Opacity = choice.Opacity = opacity;
                tabs.Update(hand.Pointer);
                choice.Update(hand.Pointer);
                tabs.Draw(s.Batch, s.White);
                choice.Draw(s.Batch, s.White, s.Font);
            });
    }

    internal static IEnumerable<DetailCase> All =>
    [
        new(Family, "two notices with the same words", EqualNotices), new(Family, "a bag that scrolls while a slot fades", ScrolledBag), new(Family, "a full chat that gets a new line", FullChat),
        new(Family, "clicks and carets beside an accent", Accent), new(Family, "tabs and a choice that were hidden", Hidden),
        new(Family, "a window below one that closes", ClosingWindow, Theme: CanvasRecordFixture.Nearer), new(Family, "an icon above the first 65536 letters", FarLetter, Theme: CanvasRecordFixture.Nearer),
        new(Family, "a picture whose file name stands in two folders", EqualFileNames, Theme: CanvasRecordFixture.Nearer), new(Family, "shadows that fade out alone", Shadows, Theme: CanvasRecordFixture.Nearer),
        new(Family, "a note with a light and without steps", StillNote, Theme: CanvasRecordFixture.Nearer), new(Family, "a flare in a window that is cut", CutFlare, Theme: CanvasRecordFixture.Nearer),
    ];
}
