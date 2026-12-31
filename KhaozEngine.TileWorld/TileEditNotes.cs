using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KhaozEngine.TileWorld;

internal sealed class TileEditNotes<T> where T : struct
{
    private readonly List<T> _notes = [];
    private int _depth;

    internal int Count => _notes.Count;
    internal bool Recording => _depth != 0;

    internal void Begin() => _depth++;

    internal void Reserve(int count = 1)
    {
        if (Recording) _notes.EnsureCapacity(checked(Count + count));
    }

    internal void Add(T note)
    {
        if (Recording) _notes.Add(note);
    }

    internal ReadOnlySpan<T> Since(int mark) => CollectionsMarshal.AsSpan(_notes)[mark..];

    internal void Discard(int mark) => _notes.RemoveRange(mark, Count - mark);

    internal void End()
    {
        if (--_depth == 0) _notes.Clear();
    }
}
