using System;
using System.Numerics;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;

namespace KhaozEngine.Render2D.Internal;

internal sealed partial class CanvasRows
{
    /// <summary>A group that is drawn as one picture when it fades, scales or turns. <paramref name="atRest"/> draws the
    /// picture without its motion and moves it afterwards, which text needs under a scale or a turn.</summary>
    internal void BeginLayer(Vector4 bounds, float opacity, Matrix3x2? motion = null, uint mask = 0, bool atRest = false)
    {
        ref var row = ref Append(KHAOZ_CANVAS_LAYER_BEGIN);
        Write(row.bounds, bounds);
        row.parameters[0] = opacity;
        row.data = mask;
        row.flags = atRest ? (uint)KHAOZ_CANVAS_AT_REST : 0;
        Matrix3x2 matrix = motion ?? Matrix3x2.Identity;
        Span<float> transform = row.extra;
        Write(transform, new Vector4(matrix.M11, matrix.M21, matrix.M31, 0));
        Write(transform[4..], new Vector4(matrix.M12, matrix.M22, matrix.M32, 0));
    }

    internal void ReplaceTransformWithRestLayer(int index, Vector4 bounds, Matrix3x2 motion, Vector2 rasterScale)
    {
        ref var row = ref _rows[index];
        row.kind = (uint)KHAOZ_CANVAS_LAYER_BEGIN;
        row.flags = (uint)KHAOZ_CANVAS_AT_REST;
        row.parameters[0] = 1;
        Write(row.bounds, bounds);
        WriteTransform(row.extra, motion);
        if (rasterScale == Vector2.One) return;

        int first = index + 1;
        int end = _count;
        BeginTransform(Matrix3x2.CreateScale(rasterScale));
        var transform = _rows[end];
        Array.Copy(_rows, first, _rows, first + 1, end - first);
        _rows[first] = transform;
        EndTransform();
    }

    internal void EndLayer() => Append(KHAOZ_CANVAS_LAYER_END);
}
