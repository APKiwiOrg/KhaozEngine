using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;

namespace KhaozEngine.Render2D.Internal;

/// <summary>The rows of one group. They lie in memory of C++, so no span of them outlives the next row.</summary>
internal sealed unsafe partial class CanvasRows : IDisposable
{
    internal const uint Snap = (uint)KHAOZ_CANVAS_SNAP;
    internal const uint Additive = (uint)KHAOZ_CANVAS_ADDITIVE;
    internal const uint RepeatFrame = (uint)(KHAOZ_CANVAS_REPEAT_EDGES | KHAOZ_CANVAS_REPEAT_CENTER);
    internal ReadOnlySpan<khaoz_canvas_row> Written => Rows;

    internal CanvasTables Tables { get; private set; } = new();

    private Span<khaoz_canvas_row> Rows => new(Tables.List->rows, (int)Tables.List->row_count);

    private ref khaoz_canvas_row Last => ref Tables.List->rows[Tables.List->row_count - 1];

    internal void Exchange(CanvasRows other) => (Tables, other.Tables) = (other.Tables, Tables);

    internal void Clear() => Tables.Clear();

    public void Dispose() => Tables.Dispose();

    internal static void Write(Span<float> destination, Vector4 value)
    {
        destination[0] = value.X;
        destination[1] = value.Y;
        destination[2] = value.Z;
        destination[3] = value.W;
    }

    internal ref khaoz_canvas_row Append(khaoz_canvas_kind kind)
    {
        khaoz_canvas_list* list = Tables.List;
        if (list->row_count == list->row_room)
            Tables.Reserve(rows: 1);
        ref var row = ref list->rows[list->row_count++];
        row = default;
        row.kind = (uint)kind;
        return ref row;
    }
}
