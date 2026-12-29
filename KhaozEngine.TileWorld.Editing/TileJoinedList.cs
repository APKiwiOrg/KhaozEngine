using System.Collections;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Two lists read as one, so a growing undo step shares its earlier part and leaves it unchanged.</summary>
sealed class TileJoinedList<T>(IReadOnlyList<T> earlier, IReadOnlyList<T> added) : IReadOnlyList<T>
{
    IReadOnlyList<T>? _earlier = earlier;
    IReadOnlyList<T>? _added = added;
    T[]? _items;

    public int Count { get; } = checked(earlier.Count + added.Count);

    public T this[int index] => Items()[index];

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)Items()).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    T[] Items()
    {
        if (_items is not null) return _items;

        var items = new T[Count];
        IReadOnlyList<T> rest = this;
        while (rest is TileJoinedList<T> { _items: null } joined)
        {
            CopyTo(items, joined._earlier!.Count, joined._added!);
            rest = joined._earlier;
        }
        CopyTo(items, 0, rest);
        _earlier = _added = null;
        return _items = items;
    }

    static void CopyTo(T[] items, int at, IReadOnlyList<T> from)
    {
        for (int i = 0; i < from.Count; i++) items[at + i] = from[i];
    }
}
