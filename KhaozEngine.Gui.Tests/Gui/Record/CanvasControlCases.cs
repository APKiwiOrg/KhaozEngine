using System;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Gui;

internal static partial class CanvasWidgetCases
{
    private const string Style = "record.button";
    private static readonly Vector4 Full = new(0, 0, 1, 1);
    private static LocalizedText Text(string value) => LocalizedText.Raw(value);

    internal static void Button(CanvasRecordScene s)
    {
        var c = s.Case;
        Rect bounds = c.Box;
        if (c.Content is 4 or 5)
            bounds = bounds with { Width = s.Theme.PartFont(Style, ThemePass.Default).Measure(c.Text.Resolve()).X
                + 8 * s.Theme.Factor - (c.Content == 4 ? 0 : 1) };
        var button = new Button(bounds, c.Text, s.Font)
        { StyleName = c.Expanded ? "record.mix" : Style, Enabled = c.Enabled, Selected = c.Selected, Opacity = c.Opacity, LabelScale = c.TextScale };
        s.Draw(() => button.Draw(s.Batch, s.White), p => button.Update(p), bounds);
    }

    internal static void Label(CanvasRecordScene s)
    {
        var c = s.Case;
        var label = new Label(c.Box, c.Text, s.Font) { StyleName = Style,
            Color = c.Content == 3 ? new Vector4(.8f, .4f, .2f, .75f) : Vector4.One };
        s.Draw(() => label.Draw(s.Batch));
    }

    internal static void Panel(CanvasRecordScene s)
    {
        var panel = new Panel(s.Case.Focus ? s.Case.Box with { X = 31.75f } : s.Case.Box) { StyleName = Style };
        s.Draw(() => panel.Draw(s.Batch, s.White), panel.Update);
    }

    internal static void Toggle(CanvasRecordScene s)
    {
        var c = s.Case;
        var toggle = new Toggle(c.Box, c.Selected) { Enabled = c.Enabled, Opacity = c.Opacity };
        s.Draw(() => toggle.Draw(s.Batch, s.White), p => toggle.Update(p));
    }

    internal static void Slider(CanvasRecordScene s)
    {
        var c = s.Case;
        var slider = new Slider(c.Box, c.Selected ? .75f : .375f) { Enabled = c.Enabled, Opacity = c.Opacity };
        var input = new InputManager();
        s.Draw(() => slider.Draw(s.Batch, s.White), p =>
        {
            if (c.Expanded)
            {
                input.Update(s.FrameInput);
                slider.Update(input, c.Focus);
            }
            else slider.Update(p);
        });
    }

    internal static void ProgressBar(CanvasRecordScene s)
    {
        var c = s.Case;
        var bar = new ProgressBar(c.Box, c.Content == 2 ? 0 : c.Selected ? 1 : .375f) { StyleName = Style };
        void Draw() => bar.Draw(s.Batch, s.White, s.Font);
        if (!c.Expanded)
        {
            s.Draw(Draw);
            return;
        }
        bar.OverlayText = Text("Charge");
        if (c.Content == 1) bar.FrontStyleName = "bar.front.image";
        bar.FillDirection = (FillDirection)(c.Content % 4);
        bar.FollowLoss = true;
        bar.Fraction = .875f;
        s.Before(0, Draw);
        bar.Fraction = .375f;
        s.Before(100, Draw);
        s.At(145, Draw);
        s.At(205, Draw);
        bar.FollowLoss = false;
        bar.Fraction = (c.Content % 3) switch { 0 => 0f, 1 => 1f, _ => 1.25f };
        bar.SegmentCount = c.Content == 4 ? 4 : 0;
        s.At(250, Draw);
    }

    internal static void TextInput(CanvasRecordScene s)
    {
        var c = s.Case;
        var field = new TextInput(c.Box, s.Font)
        {
            StyleName = Style, PlaceholderContent = c.Text, TextScale = c.TextScale, Opacity = c.Opacity,
            Text = c.Expanded ? "Letter \U0001F642 beside the edge \U0001F642" : c.Focus ? "Edit me" : "",
            PrefixContent = c.Icon ? Text("Find ") : default,
        };
        if (c.Focus || c.Expanded) field.Focus();
        s.Draw(() => field.Draw(s.Batch, s.White), p => field.Update(p, s.FrameInput, 0));
    }

    internal static void TextArea(CanvasRecordScene s)
    {
        var c = s.Case;
        var area = new TextArea(c.Box, s.Font, s.Font)
        { StyleName = Style, PlaceholderContent = c.Text, TextScale = c.TextScale };
        if (c.Expanded)
        {
            area.SetText("First\nA\U0001F642B beside the edge \U0001F642\nLast");
            area.Focus();
            var point = new Vector2(c.Box.X + 33, c.Box.Y + 32);
            var pointer = new Pointer();
            s.Before(0, () => area.Draw(s.Batch, s.White));
            s.At(100, () => Advance(true));
            s.At(130, () => Advance(false));
            return;

            void Advance(bool pressed)
            {
                var state = s.Input(point, down: pressed, edge: pressed, release: !pressed);
                pointer.Update(state);
                area.Update(pointer, state, 0);
                area.Draw(s.Batch, s.White);
            }
        }
        if (c.Focus) { area.SetText("First\nSecond"); area.Focus(); }
        s.Draw(() => area.Draw(s.Batch, s.White), p => area.Update(p, s.FrameInput, 0));
    }

    internal static void NumberField(CanvasRecordScene s)
    {
        var c = s.Case;
        var field = new NumberField(c.Box, c.Selected ? -18.375f : 12.25f)
        { StyleName = Style, Enabled = c.Expanded || c.Enabled, Opacity = c.Opacity };
        var input = new InputManager();
        if (c.Expanded)
        {
            var point = new Vector2(c.Box.X + 24, c.Box.Y + 19);
            s.Before(0, () => Advance(s.Input(point)));
            s.Before(60, () => Advance(s.Input(point, down: true, edge: true)));
            s.At(90, () => Advance(s.Input(point, release: true)));
            Assert.True(field.IsEditing);
            s.At(150, () => Advance(s.Input(point, key: Key.D7)));
            return;

            void Advance(InputState state)
            {
                input.Update(state);
                field.Update(input, 0);
                field.Draw(s.Batch, s.White, s.Font);
            }
        }
        s.Draw(() => field.Draw(s.Batch, s.White, s.Font), _ =>
        {
            input.Update(s.FrameInput);
            field.Update(input, 0);
        });
    }

    internal static void ListRow(CanvasRecordScene s)
    {
        var c = s.Case;
        var row = new ListRow { Bounds = c.Box, Name = c.Text, Detail = c.Icon ? Text("Detail") : default,
            Value = c.Content == 2 ? default : Text("12"),
            Picture = c.Icon ? s.White : null, Selected = c.Selected, Disabled = !c.Enabled,
            StyleName = Style, Theme = s.Theme, ControlWidth = c.Content == 3 ? 15 : 0 };
        s.Draw(() => row.Draw(s.Batch, s.White, s.Font), p => row.Update(p));
    }

    internal static void SlotGrid(CanvasRecordScene s)
    {
        var c = s.Case;
        var grid = new SlotGrid(c.Box, 2, 2) { Theme = s.Theme, AmountStyleName = "slot.amount",
            SlotWidth = c.Content switch { 3 => 66, 4 => 58, 5 => 45, _ => 84 },
            SlotHeight = 60, Spacing = 3, CountPad = 4, CountScale = 1, Opacity = c.Opacity,
            CountFormatter = (_, data) => data.Count == 48210 ? "48,210" : "",
            KeybindLabels = c.Icon ? ["K", "L"] : null };
        if (c.Content != 2)
        {
            if (!c.Expanded)
            {
                grid.IconAtlas = new IconAtlas();
                grid.IconAtlas.Register("gear", s.White, Full);
            }
            else grid.DrawSlotContent = (_, bounds, batch) =>
                batch.Draw(s.White, bounds with { Width = 2, Height = 2 }, Color.White);
            grid.SetContent(0, new SlotContent(c.Icon ? c.Expanded ? "mark" : "gear" : null, Vector4.One, .5f, 48210, !c.Enabled)
                { CooldownSeconds = c.Content == 1 ? 2 : 0 });
        }
        s.Draw(() => grid.Draw(s.Batch, s.White, s.Font), p => grid.Update(p), grid.SlotRect(0));
    }

    internal static void TabBar(CanvasRecordScene s)
    {
        var c = s.Case;
        var font = s.Theme.PartFont(Style, ThemePass.Default);
        var rect = c.Box;
        if (c.Content is 4 or 5)
        {
            float em = font.Ascent * c.TextScale;
            rect = rect with { Width = font.Measure(c.Text.Resolve()).X * c.TextScale +
                (c.Icon ? em + 5 * s.Theme.Factor : 0) + 8 * s.Theme.Factor - (c.Content == 4 ? 0 : 1) };
        }
        var tabs = new TabBar([new TabBarItem(c.Text) { Icon = c.Icon ? "mark" : null, Enabled = c.Enabled }], font, rect)
        { StyleName = Style, DrawMode = TabBarDrawMode.Flat, TextScale = c.TextScale, Opacity = c.Opacity };
        s.Draw(() => tabs.Draw(s.Batch, s.White), p => tabs.Update(p), tabs.TabRect(0));
    }
}
