using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Tests.Gui;

/// <summary>Controls with their own style names, colours of the caller and every step of a press.</summary>
internal static class DetailControlCases
{
    private const string Family = "DetailControls";
    private static readonly Vector4 Red = new(.9f, .2f, .1f, .8f), Green = new(.2f, .8f, .3f, .9f), Blue = new(.1f, .3f, .9f, .7f), Lilac = new(.7f, .5f, .9f, 1), Gold = new(.9f, .8f, .2f, .6f);
    private static readonly SkewedViewport Skewed = new(1.25f, .8f, 7.5f, -3.25f);
    private static LocalizedText Text(string value) => LocalizedText.Raw(value);

    private static void Sliders(CanvasRecordScene s)
    {
        var plain = new Slider(new(30, 20, 120, 14), .25f) { Opacity = .9f };
        var colored = new Slider(new(30, 60, 90, 9), .6f)
            { TrackColor = Red, BorderColor = Green, FillColor = Blue, ThumbColor = Lilac, ThumbDragColor = Gold, ThumbWidth = 16, Opacity = 2 };
        var closed = new Slider(new(30, 90, 90, 9), 1) { Enabled = false, Opacity = .5f };
        var empty = new Slider(new(30, 120, 90, 9), 0);
        var hand = new DetailHand(s);
        void Draw()
        {
            foreach (var slider in (Slider[])[plain, colored, closed, empty]) slider.Draw(s.Batch, s.White);
        }
        void Update(bool focused)
        {
            foreach (var slider in (Slider[])[plain, colored, closed, empty]) slider.Update(hand.Input, focused);
        }
        s.At(0, Draw);
        foreach (var (time, step) in ((double, Action)[])
            [(40, () => hand.Move(new(70, 26))), (80, () => hand.Press(new(70, 65))), (120, () => hand.Move(new(95, 65), down: true)), (160, () => hand.Release(new(95, 65)))])
            s.At(time, () => { step(); Update(time > 100); Draw(); });
        s.At(200, Draw);
        s.At(240, Draw);
        s.Through(Skewed, 280, () => { hand.Press(new(70, 26)); Update(true); Draw(); });
    }

    private static void Toggles(CanvasRecordScene s)
    {
        Toggle[] toggles =
        [
            new(new(20, 20, 50, 23), true), new(new(90, 20, 50, 23)), new(new(160, 20, 21, 40), true) { Opacity = .6f },
            new(new(20, 80, 50, 23), true) { OnColor = Red, OffColor = Green, BorderColor = Blue, OffBorderColor = Lilac, ThumbColor = Gold, DisabledColor = Green },
            new(new(90, 80, 50, 23)) { OnColor = Red, OffColor = Green, BorderColor = Blue, OffBorderColor = Lilac, ThumbColor = Gold, DisabledColor = Blue },
            new(new(160, 80, 50, 23), true) { Enabled = false, OnColor = Red, BorderColor = Green, OffBorderColor = Lilac, DisabledColor = Blue },
            new(new(230, 80, 50, 23), true) { Enabled = false }, new(new(230, 20, 50, 23), true) { Opacity = 0 },
        ];
        var hand = new DetailHand(s);
        void Draw() { foreach (Toggle toggle in toggles) toggle.Draw(s.Batch, s.White); }
        s.At(0, Draw);
        foreach (var (time, step) in ((double, Action)[])
            [(40, () => hand.Move(new(40, 30))), (80, () => hand.Press(new(110, 90))), (120, () => hand.Release(new(110, 90)))])
            s.At(time, () => { step(); foreach (Toggle toggle in toggles) toggle.Update(hand.Input, time > 50); Draw(); });
        s.At(160, Draw);
        s.At(200, Draw);
    }

    private static void Buttons(CanvasRecordScene s)
    {
        var font = s.FontOf("plain.line");
        float words = s.PartFontOf("odd").Measure("Forge").X;
        Button[] buttons =
        [
            new(new(20, 20, 140, 46), Text("Forge"), font) { StyleName = "odd" },
            new(new(20, 80, words + 10, 46), Text("Forge"), font) { StyleName = "odd", Opacity = .7f },
            new(new(20, 140, words + 9, 46), Text("Forge"), font) { StyleName = "odd" },
            new(new(20, 200, words + 6, 46), Text("Forge"), font) { StyleName = "odd" },
            new(new(20, 260, words + 2, 46), Text("Forge"), font) { StyleName = "odd", LabelScale = 1.5f },
            new(new(180, 20, 140, 46), Text(""), font) { StyleName = "odd" },
            new(new(180, 80, 140, 46), Text("Sell"), font) { Enabled = false },
            new(new(180, 140, 140, 46), Text("Keep"), font) { StyleName = "paint", Selected = true, LabelScale = .75f },
        ];
        var hand = new DetailHand(s);
        void Draw() { foreach (Button button in buttons) button.Draw(s.Batch, s.White); }
        s.At(0, Draw);
        foreach (var (time, step) in ((double, Action)[])
            [(30, () => hand.Move(new(60, 40))), (60, () => hand.Press(new(60, 40))), (90, () => hand.Release(new(60, 40))), (120, () => hand.Move(new(240, 160)))])
            s.At(time, () => { step(); foreach (Button button in buttons) button.Update(hand.Pointer); Draw(); });
        s.At(150, Draw);
        s.At(180, Draw);
        s.Through(Skewed, 210, Draw);
    }

    private static void Tabs(CanvasRecordScene s)
    {
        TabBarItem[] items = [new(Text("Arms")) { Icon = "mark" }, new(Text("Potions and scrolls of the north")) { Icon = "unknown" }, new(Text(""), false) { Icon = "close" }, new(Text("Gems"))];
        TabBar[] bars =
        [
            new(items, null, new(20, 20, 420, 44)) { StyleName = "odd", StripStyleName = "odd.line", DrawMode = TabBarDrawMode.Flat, TextScale = 1.25f },
            new(items, null, new(20, 90, 300, 40)), new(items, null, new(20, 150, 300, 40)) { DrawMode = TabBarDrawMode.Flat, Opacity = .5f },
            new(items, null, new(20, 210, 90, 30)) { StyleName = "bare", DrawMode = TabBarDrawMode.Flat }, new(items, null, new(20, 250, 90, 30)) { Opacity = 0 },
        ];
        bars[1].ActiveIndex = 1;
        var hand = new DetailHand(s);
        void Draw() { foreach (TabBar bar in bars) bar.Draw(s.Batch, s.White); }
        s.At(0, Draw);
        Vector2 third = new(bars[0].TabRect(3).X + 9, 41);
        foreach (var (time, step) in ((double, Action)[])
            [(30, () => hand.Move(third)), (60, () => hand.Press(third)), (90, () => hand.Release(third))])
            s.At(time, () => { step(); foreach (TabBar bar in bars) bar.Update(hand.Pointer); Draw(); });
        s.At(120, Draw);
        s.At(150, Draw);
        s.Through(Skewed, 180, Draw);
    }

    private static void Labels(CanvasRecordScene s) => s.At(0, () =>
    {
        int at = 0;
        foreach (TextAlign align in Enum.GetValues<TextAlign>())
        foreach (bool centred in (bool[])[true, false])
        foreach (bool wrap in (bool[])[true, false])
        {
            Rect box = new(20 + 150 * (at % 4), 20 + 90 * (at / 4), 130, 74);
            new Label(box, Text("Words of an old map"), s.Font)
                { StyleName = at % 2 == 0 ? "odd" : null, Align = align, VerticalCenter = centred, Wrap = wrap, Scale = at % 3 == 0 ? 1.25f : 1, Color = at % 5 == 0 ? Green : Vector4.One }.Draw(s.Batch);
            at++;
        }
        new Panel(new(20, 300, 60, 40)) { StyleName = "window" }.Draw(s.Batch, s.White);
        new Panel(new(100, 300, 60, 40)) { Color = Red }.Draw(s.Batch, s.White);
        new Panel(new(180, 300, 60, 40)) { StyleName = "glow.part", Color = Blue }.Draw(s.Batch, s.White);
    });

    private static void Numbers(CanvasRecordScene s)
    {
        NumberField[] fields =
        [
            new(new(20, 20, 120, 34), 12.345f) { StyleName = "odd", CaretStyleName = "odd.mark", SelectionStyleName = "odd.line", CaretColor = Gold, TextColor = Green },
            new(new(20, 70, 120, 34), -3.5f) { Decimals = 1, Opacity = .6f },
            new(new(20, 120, 120, 34), 7) { Enabled = false, DisabledTextColor = Lilac, TextColor = Red }, new(new(20, 170, 120, 34), 7) { Enabled = false, TextColor = Red },
            new(new(20, 220, 30, 34), 1234567) { StyleName = "odd" }, new(new(20, 260, 30, 34), 1) { Opacity = 0 }, new(new(160, 20, 90, 34), 5) { StyleName = "odd", Style = GuiStyle.Modern },
        ];
        var hand = new DetailHand(s);
        void Draw() { foreach (NumberField field in fields) field.Draw(s.Batch, s.White, s.Font); }
        void Step(double time, Action step) => s.At(time, () => { step(); foreach (NumberField field in fields) field.Update(hand.Input, .1f); Draw(); });
        s.At(0, Draw);
        Vector2 first = new(70, 36), second = new(70, 86);
        Step(20, () => hand.Move(first));
        Step(40, () => hand.Press(second));
        Step(60, () => hand.Move(second + new Vector2(25, 0), down: true));
        Step(80, () => hand.Release(second + new Vector2(25, 0)));
        Step(100, () => hand.Press(first));
        Step(120, () => hand.Release(first));
        Step(140, () => hand.Move(first, key: Key.D4));
        Step(160, () => hand.Move(first, key: Key.D2));
        fields[1].Decimals = 3;
        fields[3].SetValue(8.25f);
        for (int i = 0; i < 6; i++) Step(180 + 20 * i, () => hand.Move(first));
        s.At(310, Draw);
        s.At(330, Draw);
        s.Through(Skewed, 350, Draw);
    }

    private static void Inputs(CanvasRecordScene s)
    {
        var font = s.FontOf("plain.line");
        TextInput[] fields =
        [
            new(new(20, 20, 150, 34), font) { StyleName = "odd", CaretStyleName = "odd.mark", CursorColor = Red, TextColor = Green, Text = "Rope", PrefixContent = Text("Find: ") },
            new(new(20, 70, 150, 34), font) { PlaceholderContent = Text("Search the whole long list of things"), PrefixContent = Text("> ") },
            new(new(20, 120, 150, 34), font) { PlaceholderContent = Text("Name"), PlaceholderColor = Lilac, CursorColor = Blue, Opacity = .5f },
            new(new(20, 170, 60, 34), font) { Text = "A text that is longer than its field", TextScale = 1.25f, StyleName = "odd" },
            new(new(20, 220, 60, 34), font) { Text = "Gone", Opacity = 0 }, new(new(20, 260, 12, 34), font) { Text = "Narrow", StyleName = "odd" },
            new(new(200, 20, 150, 9), font) { Text = "Flat", StyleName = "odd" }, new(new(200, 70, 150, 34), font) { Text = "No size", TextScale = 0 },
        ];
        var hand = new DetailHand(s);
        void Draw() { foreach (TextInput field in fields) field.Draw(s.Batch, s.White); }
        void Step(double time, Action step) => s.At(time, () => { step(); foreach (TextInput field in fields) field.Update(hand.Pointer, hand.State, .2f); Draw(); });
        s.At(0, Draw);
        Step(20, () => hand.Move(new(60, 30)));
        foreach (TextInput field in fields) field.Focus();
        s.At(40, Draw);
        fields[1].PlaceholderContent = Text("Search this whole long list of stuff");
        s.At(50, Draw);
        fields[1].Bounds = fields[1].Bounds with { Width = 110 };
        s.At(60, Draw);
        for (int i = 0; i < 4; i++) Step(70 + 10 * i, () => hand.Move(new(60, 180)));
        s.At(120, Draw);
        s.At(140, Draw);
        s.Through(Skewed, 160, Draw);
    }

    private static void Areas(CanvasRecordScene s)
    {
        var font = s.FontOf("plain.line");
        TextArea[] areas =
        [
            new(new(20, 20, 150, 90), font, font) { StyleName = "odd", CaretStyleName = "odd.mark", CursorColor = Red, TextColor = Green },
            new(new(20, 130, 150, 60), font, font) { PlaceholderContent = Text("Write here") },
            new(new(200, 20, 150, 90), font, font) { PlaceholderContent = Text("Write here"), PlaceholderColor = Lilac, TextScale = 1.25f, StyleName = "bare" },
            new(new(200, 130, 150, 41), font) { StyleName = "odd" }, new(new(20, 210, 150, 60), font, font) { TextScale = 0 },
        ];
        areas[0].SetText("One line that wraps around the field\n\nand the last");
        areas[3].SetText("First\nSecond\nThird\nFourth");
        areas[4].SetText("Nothing");
        var hand = new DetailHand(s);
        void Draw() { foreach (TextArea area in areas) area.Draw(s.Batch, s.White); }
        void Step(double time, Action step) => s.At(time, () => { step(); foreach (TextArea area in areas) area.Update(hand.Pointer, hand.State, .2f); Draw(); });
        s.At(0, Draw);
        Step(20, () => hand.Move(new(60, 50)));
        foreach (TextArea area in areas) area.Focus();
        s.At(40, Draw);
        Step(60, () => hand.Move(new(60, 50), key: Key.Up));
        Step(80, () => hand.Move(new(60, 50), key: Key.Left));
        Step(100, () => hand.Move(new(240, 150), scroll: 1));
        s.At(120, Draw);
        s.At(140, Draw);
        s.Through(Skewed, 160, Draw);
    }

    private static void Bars(CanvasRecordScene s)
    {
        var bars = new List<ProgressBar>();
        foreach (FillDirection direction in Enum.GetValues<FillDirection>())
        {
            float x = 20 + 130 * (int)direction;
            bars.Add(new(new(x, 20, 110, 31), .6f) { FillDirection = direction, StyleName = "odd", FillStyleName = "odd.part", FrontStyleName = "odd.mark", FillColor = Green, LossFraction = .85f, OverlayText = Text("60"), OverlayTextColor = Red });
            bars.Add(new(new(x, 60, 110, 31), .35f) { FillDirection = direction, StyleName = "odd", SegmentCount = 5, SegmentSpacing = 3, MarkStyleName = "odd.line", LossFraction = 2, OverlayText = Text("35"), OverlayTextScale = .75f });
            bars.Add(new(new(x, 100, 110, 31), .5f) { FillDirection = direction, StyleName = "bare", SegmentCount = 4, SegmentFillMode = SegmentFillMode.Discrete, FrontStyleName = "sheet.handle", Opacity = .5f });
            bars.Add(new(new(x, 140, 110, 31), .5f) { FillDirection = direction, StyleName = "odd", FillStyleName = "sheet.handle", FrontStyleName = "sheet.handle", LossFraction = float.NaN });
            bars.Add(new(new(x, 180, 110, 31), .5f) { FillDirection = direction, StyleName = "odd", Style = GuiStyle.Default with { BorderThickness = 3 }, FrontStyleName = "bare", SegmentCount = 3, SegmentSpacing = -2, LossFraction = -1 });
            bars.Add(new(new(x, 220, 110, 31), (int)direction / 3f) { FillDirection = direction, StyleName = "odd", FollowLoss = true, FrontStyleName = "window.close" });
        }
        bars.Add(new(new(20, 260, 110, 31), .5f) { Opacity = 0 });
        bars.Add(new(new(150, 260, 110, 31), .5f) { SegmentCount = 1, FillStyleName = "glow.part" });
        void Draw() { foreach (ProgressBar bar in bars) bar.Draw(s.Batch, s.White, s.Font); }
        s.At(330, Draw);
        s.Through(Skewed, 360, Draw);
    }

    private static void Loss(CanvasRecordScene s)
    {
        var bar = new ProgressBar(new(20, 20, 200, 20), .9f) { StyleName = "bare", FollowLoss = true };
        void At(double time, float? value = null) => s.At(time, () =>
        {
            if (value is { } now) bar.Fraction = now;
            bar.Draw(s.Batch, s.White, s.Font);
        });
        At(0); At(10, .5f); At(40); At(75); At(100, .3f); At(140); At(230); At(231); At(240, .8f); At(250, .2f); At(300); At(260); At(290); At(420);
        bar.FollowLoss = false;
        bar.LossFraction = .6f;
        At(430);
        bar.FollowLoss = true;
        At(440); At(450, .1f); At(470);
    }

    internal static IEnumerable<DetailCase> All =>
    [
        new(Family, "sliders", Sliders), new(Family, "toggles", Toggles), new(Family, "buttons", Buttons), new(Family, "tabs", Tabs), new(Family, "labels and panels", Labels),
        new(Family, "number fields", Numbers), new(Family, "text fields", Inputs), new(Family, "text areas", Areas), new(Family, "bars in all directions", Bars),
        new(Family, "bars in a larger window", Bars, 1), new(Family, "a loss that follows", Loss), new(Family, "text fields in points", Inputs, 1, ThemePass.Points), new(Family, "text areas in points", Areas, 1, ThemePass.Points),
    ];
}
