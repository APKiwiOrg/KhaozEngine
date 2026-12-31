using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render2D.Internal;

internal sealed partial class CanvasRows
{
    khaoz_canvas_row[] _rows = [];
    int _count;

    internal ReadOnlySpan<khaoz_canvas_row> Written => _rows.AsSpan(0, _count);

    internal CanvasTables Tables { get; } = new();

    internal void Clear()
    {
        _count = 0;
        Tables.Clear();
    }

    internal static void Write(Span<float> destination, Vector4 value)
    {
        destination[0] = value.X;
        destination[1] = value.Y;
        destination[2] = value.Z;
        destination[3] = value.W;
    }

    internal ref khaoz_canvas_row Append(khaoz_canvas_kind kind)
    {
        if (_count == _rows.Length)
            Array.Resize(ref _rows, Math.Max(32, checked(_rows.Length * 2)));
        ref var row = ref _rows[_count++];
        row = default;
        row.kind = (uint)kind;
        return ref row;
    }
}
