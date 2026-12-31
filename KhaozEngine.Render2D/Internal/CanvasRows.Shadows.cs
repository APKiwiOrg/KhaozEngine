using System.Numerics;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;

namespace KhaozEngine.Render2D.Internal;

internal sealed partial class CanvasRows
{
    internal const uint InsetShadow = (uint)KHAOZ_CANVAS_SHADOW_INSIDE;
    internal const uint KnockoutShadow = (uint)KHAOZ_CANVAS_SHADOW_KNOCKOUT;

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
