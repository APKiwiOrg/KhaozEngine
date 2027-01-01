using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gui;

public sealed partial class TextInput
{
    /// <summary>The field style name in the canvas theme, defaulting to field.</summary>
    public string? StyleName { get; set; }

    /// <summary>The caret style name in the canvas theme, defaulting to field.caret.</summary>
    public string? CaretStyleName { get; set; }

    internal Vector4? ThemeDefaultTextColor { get; set; }

    private WidgetPart _themeField, _themeCaret, _themeSelection;
    private WidgetPointerState _themePointer;
    private SpriteBatch? _themeBatch;

    private void DrawThemed(WidgetPaint paint)
    {
        if (Opacity <= 0) return;
        string style = StyleName ?? "field";
        var box = paint.Begin(Bounds, style, WidgetPaint.State(selected: IsFocused, hovered: paint.Hovered(_themePointer)),
            ref _themeField, focus: IsFocused, opacity: Opacity, padX: PadX);
        SpriteFont font = paint.Font(Font, style, state: box.Draw.Blend.Current);
        bool empty = Text.Length == 0;
        Vector4? normal = WidgetPaint.CallerColor(TextColor, ThemeDefaultTextColor ?? new Vector4(0.90f, 0.90f, 0.94f, 1));
        Vector4? ink = empty ? WidgetPaint.CallerColor(PlaceholderColor, new(0.39f, 0.39f, 0.47f, 1)) : normal;
        if (empty && ink is null) ink = paint.Ink(box) with { W = 0.65f };
        string prefix = PrefixContent.Resolve();
        string shown = empty ? Hint(font, box.Content.Width / TextScale - font.Measure(prefix).X) : Text;
        paint.FieldText(font, box, shown, prefix,
            IsFocused, IsFocused && CursorVisible, false, TextScale,
            ref _themeCaret, ref _themeSelection, CaretStyleName ?? "field.caret", "field.selection", ink, normal,
            empty ? "" : Text, WidgetPaint.CallerColor(CursorColor, new(0.70f, 0.78f, 1, 1)));
        paint.End(box);
    }

    private (string Text, string Shown, SpriteFont? Font, int Revision, float Width) _hint;

    private string Hint(SpriteFont font, float width)
    {
        string text = PlaceholderContent.Resolve();
        int revision = WidgetPaint.FontRevision(font);
        if (_hint.Text != text || !ReferenceEquals(_hint.Font, font) || _hint.Revision != revision || _hint.Width != width)
            _hint = (text, WithDots(text, font, width), font, revision, width);
        return _hint.Shown;
    }

    private static string WithDots(string text, SpriteFont font, float width) =>
        GuiDraw.TruncateWithEllipsis(text, width, part => font.Measure(part).X);
}
