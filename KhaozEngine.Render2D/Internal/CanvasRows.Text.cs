using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;

namespace KhaozEngine.Render2D.Internal;

internal sealed partial class CanvasRows
{
    internal void Icon(NativeFont font, ReadOnlySpan<char> letter, Vector2 place, float size, Vector4 color) =>
        Text(font, letter, place, new khaoz_text_style { size = size, flags = (uint)khaoz_text_flags.KHAOZ_TEXT_NO_HEIGHT_FIT }, color);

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
