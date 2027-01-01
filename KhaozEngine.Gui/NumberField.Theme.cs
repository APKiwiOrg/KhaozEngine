using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gui;

public sealed partial class NumberField
{
    /// <summary>The field style name in the canvas theme, defaulting to field.</summary>
    public string? StyleName { get; set; }

    /// <summary>The caret style name in the canvas theme, defaulting to field.caret.</summary>
    public string? CaretStyleName { get; set; }

    /// <summary>The selection style name in the canvas theme, defaulting to field.selection.</summary>
    public string? SelectionStyleName { get; set; }

    private WidgetPart _themeField, _themeCaret, _themeSelection;
    private readonly Vector4 _defaultInk = GuiTheme.Default.Text, _defaultDisabledInk = GuiTheme.Default.TextDisabled;
    private WidgetPointerState _themePointer;
    private SpriteBatch? _themeBatch;
    private readonly Vector4 _defaultCaret = GuiTheme.Default.AccentBright;
    private string? _themeValueText;
    private float _themeValue;
    private int _themeDigits;

    private void DrawThemed(WidgetPaint paint, SpriteFont font)
    {
        if (Opacity <= 0) return;
        string style = StyleName ?? "field";
        var box = paint.Begin(Bounds, style, WidgetPaint.State(Enabled, IsScrubbing, IsEditing, paint.Hovered(_themePointer)),
            ref _themeField, focus: IsEditing, opacity: Opacity, padX: PadX);
        SpriteFont text = paint.Font(font, style, equalFigures: true, state: box.Draw.Blend.Current);
        string shown = IsEditing ? _editBuffer : DisplayValue();
        paint.FieldText(text, box, shown, "", IsEditing, IsEditing && _caretVisible, IsEditing && _selectAll,
            1, ref _themeCaret, ref _themeSelection, CaretStyleName ?? "field.caret", SelectionStyleName ?? "field.selection",
            Enabled ? WidgetPaint.CallerColor(TextColor, _defaultInk) : WidgetPaint.CallerColor(DisabledTextColor, _defaultDisabledInk),
            caretInk: WidgetPaint.CallerColor(CaretColor, _defaultCaret));
        paint.End(box);
    }

    private string DisplayValue()
    {
        if (_themeValueText is null || _themeValue != Value || _themeDigits != RoundDigits)
        {
            _themeValue = Value;
            _themeDigits = RoundDigits;
            _themeValueText = FormatValue(Value);
        }
        return _themeValueText;
    }
}
