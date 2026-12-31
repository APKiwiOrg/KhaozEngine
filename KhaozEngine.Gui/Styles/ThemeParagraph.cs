using System;
using System.Numerics;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct ThemeParagraphPiece(
    string? Value, TextNumber Style, Color? Color, IconNumber? Symbol, IGpuTexture? Texture, Vector2 Size, Vector4 Uv)
{
    internal static ThemeParagraphPiece Text(string value, TextNumber style, Color? color = null) =>
        new(value, style, color, null, null, default, default);

    internal static ThemeParagraphPiece Icon(IconNumber symbol, float size) =>
        new(null, default, null, symbol, null, new(size), default);

    internal static ThemeParagraphPiece Picture(IGpuTexture texture, Vector2 size, Vector4 uv) =>
        new(null, default, null, null, texture, size, uv);
}

/// <summary>Immutable pieces with a layout reused until the theme, factor or width changes.</summary>
internal sealed class ThemeParagraph
{
    private readonly ThemeParagraphPiece[] _pieces;
    private readonly CanvasParagraphPart[] _parts;
    private ThemeTable? _table;
    private float _width, _factor;
    private int _maxLines;
    private bool _dots;

    internal ThemeParagraph(ReadOnlySpan<ThemeParagraphPiece> pieces)
    {
        var text = new StringBuilder();
        var kept = new ThemeParagraphPiece[pieces.Length];
        int count = 0;
        foreach (ref readonly ThemeParagraphPiece piece in pieces)
        {
            if (piece.Value is { Length: 0 }) continue;
            if (piece.Value is { } value) text.Append(value);
            else text.Append(NativeParagraph.GapCharacter);
            kept[count++] = piece;
        }
        Value = text.ToString();
        _pieces = kept[..count];
        _parts = new CanvasParagraphPart[count];
    }

    internal string Value { get; }
    internal CanvasParagraphLines Lines { get; } = new();
    internal ref readonly ThemeParagraphPiece Piece(int index) => ref _pieces[index];
    internal ref readonly CanvasParagraphPart Part(int index) => ref _parts[index];

    internal Vector2 Measure(ThemeAssets assets, float width, int maxLines = int.MaxValue, bool dots = false)
    {
        Prepare(assets, width, maxLines, dots);
        return Lines.Size / assets.Factor;
    }

    private void Prepare(ThemeAssets assets, float width, int maxLines, bool dots)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxLines);
        ThemeTable table = assets.Styles.Table;
        float factor = assets.Factor;
        if (ReferenceEquals(_table, table) && _factor == factor && _width == width && maxLines == _maxLines && dots == _dots)
            return;

        for (int i = 0; i < _pieces.Length; i++)
        {
            ref readonly ThemeParagraphPiece piece = ref _pieces[i];
            if (piece.Value is { } text)
            {
                ref readonly TextLook look = ref assets.Styles.Look(piece.Style);
                _parts[i] = new(assets.Font(look.Font), ThemeTextFormat.CanvasStyle(look, factor),
                    ThemeTextFormat.Pixels(ThemeTextFormat.LineHeight(look), factor), 0, text.Length);
            }
            else
            {
                _parts[i] = new(null, default, ThemeTextFormat.Pixels(piece.Size.Y, factor),
                    ThemeTextFormat.Pixels(piece.Size.X, factor), 1);
            }
        }
        _table = null;
        Lines.Break(Value, _parts, ThemeTextFormat.Pixels(width, factor), maxLines, dots);
        _table = table;
        _factor = factor;
        _width = width;
        _maxLines = maxLines;
        _dots = dots;
    }
}
