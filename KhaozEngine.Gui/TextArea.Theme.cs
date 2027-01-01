using System;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui;

public sealed partial class TextArea
{
    /// <summary>The field style name in the canvas theme, defaulting to field.</summary>
    public string? StyleName { get; set; }

    /// <summary>The caret style name in the canvas theme, defaulting to field.caret.</summary>
    public string? CaretStyleName { get; set; }

    private SpriteBatch? _themeBatch;
    private int _layoutFontRevision;
    private float _layoutInnerHeight;
    private WidgetPart _themeField, _themeCaret;
    private WidgetPointerState _themePointer;
    private StyleState FieldState => WidgetPaint.State(selected: IsFocused,
        hovered: _themePointer.Hovered && _themePointer.Frame.Current(WidgetPaint.FindTheme(Font, _themeBatch)));

    private void DrawThemed(WidgetPaint paint)
    {
        if (IsFocused) RevealIfNeeded();
        string style = StyleName ?? "field";
        var box = paint.Begin(Bounds, style, FieldState,
            ref _themeField, focus: IsFocused, padX: PadX, padY: PadY);
        paint.BeginClip(Inner);
        var sink = new ThemeAreaSink(paint, box, paint.Font(Font ?? _measurer as SpriteFont, style, state: FieldState),
            TextScale, CaretStyleName ?? "field.caret", _themeCaret);
        DrawContent(ref sink, snapText: false);
        _themeCaret = sink.Caret;
        paint.EndClip();
        paint.End(box);
    }

    private struct ThemeAreaSink(WidgetPaint paint, WidgetBox box, SpriteFont font, float scale, string caretStyle,
        WidgetPart caret) : ITextAreaSink
    {
        internal WidgetPart Caret = caret;

        public void DrawText(string text, Vector2 position, Vector4 color) =>
            Line(text, position, WidgetPaint.CallerColor(color, new(0.90f, 0.90f, 0.94f, 1)));

        public void DrawPlaceholder(string text, Vector2 position, Vector4 color) =>
            Line(text, position, WidgetPaint.CallerColor(color, new(0.39f, 0.39f, 0.47f, 1)) ?? paint.HintInk(box));

        private void Line(string text, Vector2 position, Vector4? ink)
        {
            if (scale > 0 && float.IsFinite(scale)) paint.Line(font, text, position, paint.Ink(box, ink), scale);
        }

        public void DrawCaret(Rect bounds, Vector4 color) =>
            paint.Box(bounds, caretStyle, StyleState.Rest, ref Caret,
                fill: WidgetPaint.CallerColor(color, new(0.70f, 0.78f, 1, 1)));
    }
}
