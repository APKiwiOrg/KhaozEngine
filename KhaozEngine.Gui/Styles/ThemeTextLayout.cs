using System;
using System.Numerics;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

/// <summary>Reusable line layout for one text element.</summary>
internal sealed class ThemeTextLayout
{
    private ThemeTable? _table;
    private string? _text;
    private int _row, _maxLines;
    private float _width, _factor;
    private ThemeTextLayout? _bounded;

    internal CanvasTextLines Lines { get; } = new();
    internal CanvasTextFormat Style { get; private set; }
    internal int BreakCount { get; private set; }
    internal float Ascent { get; private set; }
    internal float Baseline { get; private set; }
    internal float LineHeight { get; private set; }
    internal float Height => Lines.Count * LineHeight;

    internal Vector2 Size => new(Lines.Count == 0 ? 0 :
        Math.Min(Lines.Widest, ThemeTextFormat.Pixels(_width, _factor)) / _factor, Height);

    internal ThemeTextLayout ForDrawing(ThemeAssets assets, int row, string text, float width, float height, int maxLines)
    {
        Prepare(assets, row, text, width, maxLines);
        int visible = (int)Math.Clamp(Math.Floor((double)height / LineHeight), 1, int.MaxValue);
        if (Lines.Count <= visible) return this;
        _bounded ??= new ThemeTextLayout();
        _bounded.Prepare(assets, row, text, width, visible);
        return _bounded;
    }

    internal void Prepare(ThemeAssets assets, int row, string text, float width, int maxLines)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxLines);
        ThemeTable table = assets.Styles.Table;
        float factor = assets.DrawingFactor;
        if (ReferenceEquals(table, _table) && row == _row && width == _width &&
            factor == _factor && maxLines == _maxLines && text == _text)
            return;

        ref readonly TextLook look = ref table.Text(row);
        NativeFont face = assets.Font(look.Font);
        Style = ThemeTextFormat.CanvasStyle(look, factor);
        Ascent = face.VerticalMetrics(Style.Size).X;
        Baseline = ThemeTextFormat.BaselineOffset(look, face);
        LineHeight = ThemeTextFormat.LineHeight(look);
        _table = null;
        BreakCount++;
        Lines.Break(face, Style, text, ThemeTextFormat.Pixels(width, factor), maxLines, look.Wraps, look.EndsWithDots);

        _table = table;
        _row = row;
        _width = width;
        _factor = factor;
        _maxLines = maxLines;
        _text = text;
    }
}
