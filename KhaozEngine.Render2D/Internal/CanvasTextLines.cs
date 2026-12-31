using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_text_break_options;
using static KhaozEngine.Native.Interop.khaoz_text_flags;

namespace KhaozEngine.Render2D.Internal;

internal readonly record struct CanvasTextFormat(float Size, float Spacing, float Thicken)
{
    internal const float CoordinateLimit = KHAOZ_TEXT_MAX_NUMBER;
    internal const float ThickenLimit = KHAOZ_TEXT_MAX_THICKEN;
    internal const float EmLimit = KHAOZ_CANVAS_MAX_TEXT_EM;
    internal const float EdgeLimit = KHAOZ_CANVAS_MAX_TEXT_EDGE;

    internal bool EqualFigures { get; init; }

    internal khaoz_text_style Native(uint flags = 0) =>
        new() { size = Size, spacing = Spacing, thicken = Thicken, flags = flags | (EqualFigures ? (uint)KHAOZ_TEXT_EQUAL_FIGURES : 0) };
}

/// <summary>Keeps break results in the native canvas format across recordings.</summary>
internal sealed class CanvasTextLines
{
    private khaoz_text_line[] _lines = [];

    internal int Count { get; private set; }
    internal float Widest { get; private set; }

    internal float Width(int line) => _lines[line].width;

    internal void Break(NativeFont face, CanvasTextFormat format, string text, float width, int maxLines,
        bool wraps, bool dots, bool keepSpaces = false)
    {
        Count = 0;
        Widest = 0;
        if (width <= 0 || text.Length == 0) return;
        maxLines = Math.Min(maxLines, text.Length + 1);
        khaoz_text_style style = format.Native();
        khaoz_text_break_options options = wraps ? KHAOZ_TEXT_BREAK_LONG_WORDS : KHAOZ_TEXT_BREAK_NO_WRAP;
        if (keepSpaces) options |= KHAOZ_TEXT_BREAK_KEEP_SPACES;
        uint next = 0;

        while (next != KHAOZ_TEXT_END && Count < maxLines)
        {
            if (_lines.Length == Count)
                Array.Resize(ref _lines, Math.Min(maxLines, Math.Max(4, _lines.Length * 2)));
            Span<khaoz_text_line> batch = _lines.AsSpan(Count, Math.Min(_lines.Length, maxLines) - Count);
            bool lastBatch = Count + batch.Length == maxLines;
            khaoz_text_break_options batchOptions = dots && lastBatch
                ? options | KHAOZ_TEXT_BREAK_ELLIPSIS : options;
            khaoz_text_break_result result = face.Break(text, style, width, batchOptions, 0, batch, next);
            for (int i = 0; i < result.line_count; i++)
            {
                if (dots && batch[i].width > width && (batch[i].flags & (uint)KHAOZ_TEXT_ELLIPSIS) == 0)
                    face.Break(text, style, width, options | KHAOZ_TEXT_BREAK_ELLIPSIS, 0, batch.Slice(i, 1), batch[i].start);
                Widest = Math.Max(Widest, batch[i].width);
            }

            Count += (int)result.line_count;
            next = result.next;
        }
    }

    internal void Record(CanvasRows rows, NativeFont face, CanvasTextFormat format, string text,
        int index, Vector2 place, Vector4 ink, CanvasTextOutline outline, CanvasTextShadows shadow)
    {
        ref readonly khaoz_text_line line = ref _lines[index];
        rows.Text(face, text.AsSpan((int)line.start, (int)line.unit_count), place, format.Native(line.flags), ink, outline, shadow);
    }
}
