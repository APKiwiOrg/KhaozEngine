using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;

namespace KhaozEngine.Render2D.Internal;

internal sealed partial class CanvasRows
{
    /// <summary>One line of text. <paramref name="place"/> is its left end at the height of the ascent.</summary>
    internal void Text(NativeFont font, ReadOnlySpan<char> text, Vector2 place, khaoz_text_style style, Vector4 color,
        uint flags = 0)
    {
        ref var row = ref Append(KHAOZ_CANVAS_TEXT);
        row.bounds[0] = place.X;
        row.bounds[1] = place.Y;
        Write(row.color, color);
        row.flags = flags;
        row.data = Tables.Text(font, text, style);
    }
}
