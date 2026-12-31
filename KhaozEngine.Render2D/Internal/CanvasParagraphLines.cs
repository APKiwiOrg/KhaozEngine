using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;
using static KhaozEngine.Native.Interop.khaoz_text_break_options;

namespace KhaozEngine.Render2D.Internal;

internal readonly record struct CanvasParagraphPart(NativeFont? Font, CanvasTextFormat Format, float Height, float Width, int Length);

internal sealed class CanvasParagraphLines
{
    private khaoz_text_piece[] _pieces = [];
    private khaoz_text_paragraph_line[] _lines = [];
    private khaoz_text_run[] _runs = [];

    internal int Count { get; private set; }
    internal int LineCount { get; private set; }
    internal bool HasMoreText { get; private set; }
    internal Vector2 Size { get; private set; }

    internal void Break(string text, ReadOnlySpan<CanvasParagraphPart> parts, float width, int maxLines, bool dots)
    {
        Count = 0;
        LineCount = 0;
        HasMoreText = false;
        Size = default;
        if (text.Length == 0 || maxLines == 0 || width <= 0) return;
        if (_pieces.Length < parts.Length) Array.Resize(ref _pieces, parts.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            ref readonly CanvasParagraphPart part = ref parts[i];
            _pieces[i] = part.Font is { } font
                ? NativeParagraph.Text(font, part.Format.Native(), part.Height, part.Length)
                : NativeParagraph.Gap(part.Width, part.Height);
        }

        int ceiling = Math.Min(maxLines, text.Length + 1);
        int capacity = Math.Min(ceiling, 4);
        var options = KHAOZ_TEXT_BREAK_LONG_WORDS;
        while (true)
        {
            if (_lines.Length < capacity) Array.Resize(ref _lines, capacity);
            int runs = checked(parts.Length + 2 * capacity);
            if (_runs.Length < runs) Array.Resize(ref _runs, runs);
            var result = NativeParagraph.Break(text, _pieces.AsSpan(0, parts.Length), width, options, 0,
                _lines.AsSpan(0, capacity), _runs.AsSpan(0, runs));
            bool more = result.next != KHAOZ_TEXT_END;
            if (more && capacity < ceiling)
            {
                capacity = Math.Min(ceiling, capacity * 2);
                continue;
            }
            if (dots && (options & KHAOZ_TEXT_BREAK_ELLIPSIS) == 0 && (more || result.width > width))
            {
                options |= KHAOZ_TEXT_BREAK_ELLIPSIS;
                continue;
            }
            Count = (int)result.run_count;
            LineCount = (int)result.line_count;
            HasMoreText = more;
            Size = new(Math.Min(width, result.width), result.height);
            return;
        }
    }

    internal int VisibleLines(float height)
    {
        if (LineCount == 0) return 0;
        float bottom = _lines[0].height;
        int visible = 1;
        while (visible < LineCount && bottom + _lines[visible].height <= height)
            bottom += _lines[visible++].height;
        return visible;
    }

    internal bool HasOverwideLine(float width)
    {
        foreach (ref readonly khaoz_text_paragraph_line line in _lines.AsSpan(0, LineCount))
            if (line.width > width) return true;
        return false;
    }

    internal int Line(int run) => (int)_runs[run].line;
    internal int Piece(int run) => (int)_runs[run].piece;
    internal float LineWidth(int run) => _lines[_runs[run].line].width;
    internal Vector2 Position(int run) => new(_runs[run].x, _runs[run].y);

    internal void Record(CanvasRows rows, NativeFont font, CanvasTextFormat format, string text,
        int index, Vector2 baseline, Vector4 ink, CanvasTextOutline outline, CanvasTextShadows shadow)
    {
        ref readonly khaoz_text_run run = ref _runs[index];
        rows.Text(font, text.AsSpan((int)run.start, (int)run.unit_count), baseline,
            format.Native(run.flags), ink, outline, shadow, (uint)KHAOZ_CANVAS_BASELINE);
    }
}
