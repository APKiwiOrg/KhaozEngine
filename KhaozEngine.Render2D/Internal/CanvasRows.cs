using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;

namespace KhaozEngine.Render2D.Internal;

internal sealed partial class CanvasRows
{
    internal const uint Snap = (uint)KHAOZ_CANVAS_SNAP;
    internal const uint Additive = (uint)KHAOZ_CANVAS_ADDITIVE;
    internal const uint RepeatFrame = (uint)(KHAOZ_CANVAS_REPEAT_EDGES | KHAOZ_CANVAS_REPEAT_CENTER);
    khaoz_canvas_row[] _rows = [];
    int _count;

    internal ReadOnlySpan<khaoz_canvas_row> Written => _rows.AsSpan(0, _count);

    internal CanvasTables Tables { get; private set; } = new();

    internal void Exchange(CanvasRows other)
    {
        (_rows, other._rows) = (other._rows, _rows);
        (_count, other._count) = (other._count, _count);
        (Tables, other.Tables) = (other.Tables, Tables);
    }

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
