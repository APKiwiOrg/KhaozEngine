using System.Numerics;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;

namespace KhaozEngine.Render2D.Internal;

internal sealed partial class CanvasRows
{
    internal void Shadow(Vector4 bounds, Vector4 radii, Vector4 color, Vector2 offset, float spread, float sigma, uint flags)
    {
        ref var row = ref Append(KHAOZ_CANVAS_SHADOW);
        Write(row.bounds, bounds);
        Write(row.radii, radii);
        Write(row.color, color);
        Write(row.parameters, new Vector4(offset.X, offset.Y, spread, sigma));
        row.flags = flags;
    }
}
