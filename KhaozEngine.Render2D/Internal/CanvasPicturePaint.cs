using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;

namespace KhaozEngine.Render2D.Internal;

internal readonly record struct CanvasPicturePaint(float Grey, float Bright, uint Mix = 0, bool Premultiplied = false)
{
    internal void Write(ref khaoz_canvas_row row)
    {
        if (Premultiplied)
            row.flags |= (uint)KHAOZ_CANVAS_PICTURE_PREMULTIPLIED;
        if (Grey == 0 && Bright == 0 && Mix == 0)
            return;
        row.flags |= (uint)KHAOZ_CANVAS_PICTURE_PAINT;
        row.extra[10] = Grey;
        row.extra[11] = Bright;
        row.fill = Mix;
    }
}
