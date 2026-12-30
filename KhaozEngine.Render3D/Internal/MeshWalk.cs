using System;

namespace KhaozEngine.Render3D.Internal;

/// <summary>One entry for each mesh slot, which is empty again at the start of every walk over the draw queue.</summary>
internal sealed class MeshWalk<T> where T : struct
{
    (int Walk, T Value)[] _entries = [];
    int _walk;

    internal void Begin(int slots)
    {
        if (_entries.Length < slots) _entries = new (int, T)[Math.Max(slots, _entries.Length * 2)];
        _walk = _walk == int.MaxValue ? 1 : _walk + 1;
        if (_walk == 1) Array.Clear(_entries);
    }

    internal ref T this[int slot]
    {
        get
        {
            ref var entry = ref _entries[slot];
            if (entry.Walk != _walk) entry = (_walk, default);
            return ref entry.Value;
        }
    }
}
