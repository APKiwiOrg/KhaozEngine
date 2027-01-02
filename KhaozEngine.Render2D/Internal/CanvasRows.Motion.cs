using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;

namespace KhaozEngine.Render2D.Internal;

internal sealed unsafe partial class CanvasRows
{
    internal void DropLayerStart(int start)
    {
        Rows[(start + 1)..].CopyTo(Rows[start..]);
        Tables.List->row_count--;
    }

    internal void FitMotionLayer(int start, Vector2 target)
    {
        ref khaoz_canvas_row layer = ref Rows[start];
        Vector2 low = new(layer.bounds[0], layer.bounds[1]), high = low + new Vector2(layer.bounds[2], layer.bounds[3]);
        foreach (ref readonly var row in Written[(start + 1)..])
        {
            Vector2 point = new(row.bounds[0], row.bounds[1]), size = new(row.bounds[2], row.bounds[3]);
            float fringe = 1;
            switch ((khaoz_canvas_kind)row.kind)
            {
                case KHAOZ_CANVAS_TRANSFORM_BEGIN:
                    Write(layer.bounds, new(-layer.extra[2], -layer.extra[6], target.X, target.Y));
                    return;
                case KHAOZ_CANVAS_BOX:
                case KHAOZ_CANVAS_PICTURE:
                case KHAOZ_CANVAS_FRAME:
                    break;
                case KHAOZ_CANVAS_SHADOW:
                    point += new Vector2(row.parameters[0], row.parameters[1]);
                    fringe += Math.Max(0, row.parameters[2]) + 4 * row.parameters[3];
                    break;
                case KHAOZ_CANVAS_TEXT:
                    var text = Tables.Texts[(int)row.data - 1];
                    size = new((1.25f * text.style.size + Math.Max(0, text.style.spacing)) * text.unit_count, text.style.size);
                    fringe += text.style.size + row.parameters[0] + 4 * row.parameters[1];
                    break;
                case KHAOZ_CANVAS_ARC:
                    fringe += Math.Abs(row.parameters[0]) + Math.Abs(row.parameters[1]);
                    break;
                case KHAOZ_CANVAS_TRIANGLES:
                    Vector2 third = new(row.radii[0], row.radii[1]);
                    Vector2 last = Vector2.Max(point, Vector2.Max(size, third));
                    point = Vector2.Min(point, Vector2.Min(size, third));
                    size = last - point;
                    break;
                default: continue;
            }
            low = Vector2.Min(low, point - new Vector2(fringe));
            high = Vector2.Max(high, point + size + new Vector2(fringe));
        }
        Vector2 extent = high - low;
        Write(layer.bounds, new(low.X, low.Y, extent.X, extent.Y));
    }
}
