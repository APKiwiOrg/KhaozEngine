using System;
using System.Numerics;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;

namespace KhaozEngine.Render2D.Internal;

internal sealed partial class CanvasRows
{
    internal void Box(Vector4 bounds, Vector4 color, Vector4 radii = default, float width = 0,
        Vector4 border = default, uint flags = 0, uint fill = 0)
    {
        ref var row = ref Append(KHAOZ_CANVAS_BOX);
        Write(row.bounds, bounds);
        Write(row.color, color);
        Write(row.radii, radii);
        row.parameters[0] = width;
        Write(row.extra, border);
        row.flags = flags;
        row.fill = fill;
    }

    internal void BoxMix(Vector4 bounds, Vector4 radii, Vector4 first, Vector4 second, uint fill, uint secondFill, float share)
    {
        Box(bounds, first, radii, flags: Snap | (uint)KhaozEngine.Native.Interop.khaoz_canvas_flags.KHAOZ_CANVAS_BOX_MIX, fill: fill);
        ref var row = ref _rows[_count - 1];
        row.data = secondFill;
        row.parameters[1] = share;
        Write(row.extra[4..], second);
    }

    internal void Picture(Vector4 bounds, Vector4 uv, Vector4 tint, uint picture, Vector4 radii = default, uint flags = 0)
    {
        ref var row = ref Append(KHAOZ_CANVAS_PICTURE);
        Write(row.bounds, bounds);
        Write(row.color, tint);
        Write(row.radii, radii);
        Write(row.parameters, uv);
        row.flags = flags;
        row.data = picture;
    }

    internal void Picture(Vector4 bounds, Vector4 uv, Vector4 tint, uint picture, CanvasPicturePaint paint,
        Vector4 radii = default, uint flags = 0)
    {
        Picture(bounds, uv, tint, picture, radii, flags);
        paint.Write(ref _rows[_count - 1]);
    }

    internal void Frame(Vector4 bounds, Vector4 uv, Vector4 tint, uint picture, Vector4 source,
        Vector4 destination, Vector2 tile, uint flags)
    {
        ref var row = ref Append(KHAOZ_CANVAS_FRAME);
        Write(row.bounds, bounds);
        Write(row.color, tint);
        Write(row.parameters, uv);
        Span<float> extra = row.extra;
        Write(extra, source);
        Write(extra[4..], destination);
        row.extra[8] = tile.X;
        row.extra[9] = tile.Y;
        row.flags = flags;
        row.data = picture;
    }

    internal void Frame(Vector4 bounds, Vector4 uv, Vector4 tint, uint picture, Vector4 source,
        Vector4 destination, Vector2 tile, uint flags, CanvasPicturePaint paint)
    {
        Frame(bounds, uv, tint, picture, source, destination, tile, flags);
        paint.Write(ref _rows[_count - 1]);
    }

    internal void Arc(Vector2 center, Vector4 shape, Vector4 color, uint fill = 0, uint flags = 0)
    {
        ref var row = ref Append(KHAOZ_CANVAS_ARC);
        row.bounds[0] = center.X;
        row.bounds[1] = center.Y;
        Write(row.color, color);
        Write(row.parameters, shape);
        row.flags = flags;
        row.fill = fill;
    }

    internal void Triangle(CanvasVertex a, CanvasVertex b, CanvasVertex c, uint picture = 0, uint flags = 0)
    {
        ref var row = ref Append(KHAOZ_CANVAS_TRIANGLES);
        Write(row.bounds, Pair(a.Position, b.Position));
        Write(row.radii, Pair(c.Position, a.Uv));
        Write(row.color, a.Color);
        Write(row.parameters, Pair(b.Uv, c.Uv));
        Span<float> colors = row.extra;
        Write(colors, b.Color);
        Write(colors[4..], c.Color);
        row.flags = flags;
        row.data = picture;
    }

    static Vector4 Pair(Vector2 first, Vector2 second) => new(first.X, first.Y, second.X, second.Y);
}
