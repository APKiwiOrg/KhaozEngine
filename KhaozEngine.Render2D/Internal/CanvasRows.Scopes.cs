using System;
using System.Numerics;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;

namespace KhaozEngine.Render2D.Internal;

internal sealed partial class CanvasRows
{
    internal const float HairlineWidth = 0.0001f;

    internal void BeginClip(Vector4 bounds, Vector4 radii = default, uint flags = 0)
    {
        ref var row = ref Append(KHAOZ_CANVAS_CLIP_BEGIN);
        Write(row.bounds, bounds);
        Write(row.radii, radii);
        row.flags = flags;
    }

    internal void EndClip() => Append(KHAOZ_CANVAS_CLIP_END);

    internal void BeginTransform(Matrix3x2 matrix)
    {
        ref var row = ref Append(KHAOZ_CANVAS_TRANSFORM_BEGIN);
        WriteTransform(row.extra, matrix);
    }

    private static void WriteTransform(Span<float> transform, Matrix3x2 matrix)
    {
        Write(transform, new Vector4(matrix.M11, matrix.M21, matrix.M31, 0));
        Write(transform[4..], new Vector4(matrix.M12, matrix.M22, matrix.M32, 0));
    }

    internal void EndTransform() => Append(KHAOZ_CANVAS_TRANSFORM_END);
}
