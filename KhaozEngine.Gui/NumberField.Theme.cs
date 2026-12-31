using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D;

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
    private bool _themeHover;
    private string? _themeValueText;
    private float _themeValue;
    private int _themeDigits;

    private void DrawThemed(WidgetPaint paint, SpriteFont font)
    {
        if (Opacity <= 0) return;
        string style = StyleName ?? "field";
        SpriteFont text = paint.Font(font, style, equalFigures: true);
        var box = paint.Begin(Bounds, style, WidgetPaint.State(Enabled, IsScrubbing, IsEditing, _themeHover),
            ref _themeField, focus: IsEditing, opacity: Opacity, padX: PadX);
        string shown = IsEditing ? _editBuffer : DisplayValue();
        paint.FieldText(text, box, shown, "", IsEditing, IsEditing && _caretVisible, IsEditing && _selectAll,
            1, ref _themeCaret, ref _themeSelection, CaretStyleName ?? "field.caret", SelectionStyleName ?? "field.selection",
            Enabled ? WidgetPaint.CallerColor(TextColor, _defaultInk) : WidgetPaint.CallerColor(DisabledTextColor, _defaultDisabledInk));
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
