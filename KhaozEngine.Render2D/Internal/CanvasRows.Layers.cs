using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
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
        ref var row = ref Rows[index];
        row.kind = (uint)KHAOZ_CANVAS_LAYER_BEGIN;
        row.flags = (uint)KHAOZ_CANVAS_AT_REST;
        row.parameters[0] = 1;
        Write(row.bounds, bounds);
        WriteTransform(row.extra, motion);
        if (rasterScale == Vector2.One) return;

        BeginTransform(Matrix3x2.CreateScale(rasterScale));
        Span<khaoz_canvas_row> content = Rows[(index + 1)..];
        var transform = content[^1];
        content[..^1].CopyTo(content[1..]);
        content[0] = transform;
        EndTransform();
    }

    internal void EndLayer() => Append(KHAOZ_CANVAS_LAYER_END);
}
