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
    private float _width, _factor, _scale;
    private bool _wrap, _keepSpaces, _dots;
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

    internal ThemeTextLayout ForDrawing(ThemeAssets assets, int row, string text, float width, float height, int maxLines,
        bool? wrap = null, float scale = 1, bool keepSpaces = false, bool endsWithDots = false)
    {
        Prepare(assets, row, text, width, maxLines, wrap, scale, keepSpaces, endsWithDots);
        int visible = (int)Math.Clamp(Math.Floor((double)height / LineHeight), 1, int.MaxValue);
        if (Lines.Count <= visible) return this;
        _bounded ??= new ThemeTextLayout();
        _bounded.Prepare(assets, row, text, width, visible, wrap, scale, keepSpaces, endsWithDots);
        return _bounded;
    }

    internal void Prepare(ThemeAssets assets, int row, string text, float width, int maxLines, bool? wrap = null, float scale = 1, bool keepSpaces = false, bool endsWithDots = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxLines);
        ThemeTable table = assets.Styles.Table;
        float factor = assets.DrawingFactor;
        ref readonly TextLook look = ref table.Text(row);
        bool wraps = wrap ?? look.Wraps;
        bool dots = endsWithDots || look.EndsWithDots;
        if (ReferenceEquals(table, _table) && row == _row && width == _width &&
            factor == _factor && maxLines == _maxLines && text == _text && wraps == _wrap && scale == _scale && keepSpaces == _keepSpaces && dots == _dots)
            return;

        NativeFont face = assets.Font(look.Font);
        Style = ThemeTextFormat.CanvasStyle(look, factor * scale);
        Ascent = face.VerticalMetrics(Style.Size).X;
        Baseline = ThemeTextFormat.BaselineOffset(look, face, scale);
        LineHeight = ThemeTextFormat.LineHeight(look) * scale;
        _table = null;
        BreakCount++;
        Lines.Break(face, Style, text, ThemeTextFormat.Pixels(width, factor), maxLines, wraps, dots, keepSpaces);

        _table = table;
        _row = row;
        _width = width;
        _factor = factor;
        _scale = scale;
        _wrap = wraps;
        _keepSpaces = keepSpaces;
        _dots = dots;
        _maxLines = maxLines;
        _text = text;
    }
}
