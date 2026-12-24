using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Native.Interop;

/// <summary>The graphics bindings a native recording holds, so binding the same resource again makes no call.</summary>
internal sealed class NativeGpuBindings
{
    const int Slots = 32;
    readonly (ulong Set, uint Offset)[] _sets = new (ulong, uint)[Slots];
    readonly (ulong Buffer, uint Offset)[] _vertices = new (ulong, uint)[Slots];
    (ulong Buffer, GpuIndexFormat Format) _index;
    ulong _pipeline;

    internal bool HasPipeline(ulong pipeline) => _pipeline == pipeline;
    internal bool HasSet(uint slot, ulong set, uint offset) => Has(_sets, slot, (set, offset));
    internal bool HasVertices(uint slot, ulong buffer, uint offset) => Has(_vertices, slot, (buffer, offset));
    internal bool HasIndices(ulong buffer, GpuIndexFormat format) => _index == (buffer, format);

    internal void NotePipeline(ulong pipeline) => _pipeline = pipeline;
    internal void NoteSet(uint slot, ulong set, uint offset) => Note(_sets, slot, (set, offset));
    internal void NoteVertices(uint slot, ulong buffer, uint offset) => Note(_vertices, slot, (buffer, offset));
    internal void NoteIndices(ulong buffer, GpuIndexFormat format) => _index = (buffer, format);

    internal void Reset()
    {
        _sets.AsSpan().Clear();
        _vertices.AsSpan().Clear();
        _index = default;
        _pipeline = 0;
    }

    // An empty slot is not a bind the native recording accepted, so its call still checks the slot.
    static bool Has((ulong Resource, uint Offset)[] bound, uint slot, (ulong Resource, uint Offset) next)
        => next.Resource != 0 && slot < (uint)bound.Length && bound[slot].Resource == next.Resource && bound[slot].Offset == next.Offset;

    static void Note((ulong Resource, uint Offset)[] bound, uint slot, (ulong Resource, uint Offset) next)
    {
        if (slot < (uint)bound.Length) bound[slot] = next;
    }
}
