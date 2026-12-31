using System;
using System.Numerics;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;

namespace KhaozEngine.Render2D.Internal;

internal sealed partial class CanvasRows
{
    internal void BeginLayer(Vector4 bounds, float opacity, Matrix3x2? motion = null, uint mask = 0)
    {
        ref var row = ref Append(KHAOZ_CANVAS_LAYER_BEGIN);
        Write(row.bounds, bounds);
        row.parameters[0] = opacity;
        row.data = mask;
        Matrix3x2 matrix = motion ?? Matrix3x2.Identity;
        Span<float> transform = row.extra;
        Write(transform, new Vector4(matrix.M11, matrix.M21, matrix.M31, 0));
        Write(transform[4..], new Vector4(matrix.M12, matrix.M22, matrix.M32, 0));
    }

    internal void EndLayer() => Append(KHAOZ_CANVAS_LAYER_END);
}
