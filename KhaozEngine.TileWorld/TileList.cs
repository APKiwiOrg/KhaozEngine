using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.TileWorld;

/// <summary>An ordered list of a tile world. A change of it happens as a whole or not at all, and the world sees it.</summary>
[CollectionBuilder(typeof(TileList), nameof(TileList.Create))]
public sealed class TileList<T> : IList<T>, IReadOnlyList<T> where T : class
{
    // A call that takes no item in or out and changes no order ends before these steps, so it does not count.
    // Every change takes these steps, and only the first two can fail: room in the array, Keeper.Take of the new items, the array and the
    // count, Keeper.Release of the old items, _version, Keeper.Changed.
    private T[] _items = [];
    private int _count;
    // Goes up when items come, go or change places. A write to a field of an item leaves it alone.
    private int _version;
    // True while RemoveAll, Sort or AddRange runs code of the caller. A change of the list is refused then. Reads never set it, because two
    // threads may read at once.
    private bool _calling;

    /// <summary>Makes an empty list that belongs to nothing yet.</summary>
    public TileList() { }

    /// <summary>Makes a list that belongs to nothing yet, with these items.</summary>
    public TileList(IEnumerable<T> items) => AddRange(items);

    /// <summary>How many items the list holds.</summary>
    public int Count => _count;

    /// <summary>One item. A write puts another item at its place, and the same item again changes nothing.</summary>
    public T this[int index]
    {
        get => (uint)index < (uint)_count ? _items[index] : throw new ArgumentOutOfRangeException(nameof(index));
        set
        {
            T old = this[index];
            if (ReferenceEquals(old, value)) return;
            ThrowIfCalling();
            Keeper?.BeforeWrite();
            Keeper?.BeforeRelease(old);
            Keeper?.Take(new ReadOnlySpan<T>(in value));
            _items[index] = value;
            Keeper?.Release(old);
            Commit(index, index + 1);
        }
    }

    /// <summary>Adds one item at the end.</summary>
    public void Add(T item) => Insert(_count, item);

    /// <summary>Adds all of the items at the end, or none of them. It reads them all before it adds the first.</summary>
    public void AddRange(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        AddItems(Collect(items));
    }

    internal void AddItems(ReadOnlySpan<T> added) => Append(added, fresh: false);

    internal void AddFreshRows(ReadOnlySpan<T> added) => Append(added, fresh: true);

    private void Append(ReadOnlySpan<T> added, bool fresh)
    {
        if (added.Length == 0) return;
        ThrowIfCalling();
        MakeRoom(added.Length);
        Keeper?.BeforeWrite();
        if (fresh) Keeper?.TakeFresh(added);
        else Keeper?.Take(added);
        added.CopyTo(_items.AsSpan(_count));
        int first = _count;
        _count += added.Length;
        Commit(first, _count);
    }

    /// <summary>Puts one item before the one at the index.</summary>
    public void Insert(int index, T item)
    {
        if ((uint)index > (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
        ThrowIfCalling();
        MakeRoom(1);
        Keeper?.BeforeWrite();
        Keeper?.Take(new ReadOnlySpan<T>(in item));
        Array.Copy(_items, index, _items, index + 1, _count - index);
        _items[index] = item;
        _count++;
        Commit(index, _count);
    }

    /// <summary>Removes the first item that equals this one. False when there is none.</summary>
    public bool Remove(T item)
    {
        int index = IndexOf(item);
        if (index < 0) return false;
        RemoveAt(index);
        return true;
    }

    /// <summary>Removes the item at the index.</summary>
    public void RemoveAt(int index)
    {
        T old = this[index];
        ThrowIfCalling();
        Keeper?.BeforeWrite();
        Keeper?.BeforeRelease(old);
        _count--;
        Array.Copy(_items, index + 1, _items, index, _count - index);
        _items[_count] = null!;
        Keeper?.Release(old);
        Commit(index, _count);
    }

    /// <summary>Removes every item that matches, after the last one was asked. Gives their number.</summary>
    public int RemoveAll(Predicate<T> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        List<int>? hits = null;
        bool nested = EnterCall();
        try
        {
            for (int i = 0; i < _count; i++)
                if (match(_items[i])) (hits ??= []).Add(i);
        }
        finally { LeaveCall(nested); }
        if (hits is null) return 0;
        ThrowIfCalling();

        T[] gone = new T[hits.Count];
        Keeper?.BeforeWrite();
        for (int i = 0; i < hits.Count; i++)
        {
            gone[i] = _items[hits[i]];
            Keeper?.BeforeRelease(gone[i]);
        }
        int kept = hits[0], next = 0;
        for (int i = kept; i < _count; i++)
        {
            if (next < hits.Count && hits[next] == i) next++;
            else _items[kept++] = _items[i];
        }
        Array.Clear(_items, kept, _count - kept);
        _count = kept;
        foreach (T old in gone) Keeper?.Release(old);
        Commit(hits[0], _count);
        return gone.Length;
    }

    /// <summary>Removes every item.</summary>
    public void Clear()
    {
        int count = _count;
        if (count == 0) return;
        ThrowIfCalling();
        if (Keeper is { } keeper)
        {
            keeper.BeforeWrite();
            foreach (T item in Items) keeper.BeforeRelease(item);
        }
        _count = 0;
        for (int i = 0; i < count; i++)
        {
            T old = _items[i];
            _items[i] = null!;
            Keeper?.Release(old);
        }
        Commit(0, 0);
    }

    /// <summary>Whether an item equals this one.</summary>
    public bool Contains(T item) => IndexOf(item) >= 0;

    /// <summary>The place of the first item that equals this one, or -1.</summary>
    public int IndexOf(T item) => Array.IndexOf(_items, item, 0, _count);

    /// <summary>The first item that matches, or null.</summary>
    public T? Find(Predicate<T> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        for (int i = 0; i < _count; i++)
        {
            T item = _items[i];
            if (match(item)) return item;
        }
        return null;
    }

    /// <summary>The place of the first item that matches, or -1.</summary>
    public int FindIndex(Predicate<T> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        // As in List<T>, an item that the predicate adds is not asked.
        for (int i = 0, end = _count; i < end && i < _count; i++)
            if (match(_items[i])) return i;
        return -1;
    }

    /// <summary>Whether an item matches.</summary>
    public bool Exists(Predicate<T> match) => FindIndex(match) >= 0;

    /// <summary>Copies the items to the array, from its index on.</summary>
    public void CopyTo(T[] array, int arrayIndex) => Array.Copy(_items, 0, array, arrayIndex, _count);

    /// <summary>Copies the items into a new array.</summary>
    public T[] ToArray() => Items.ToArray();

    /// <summary>Sorts the items by their own order.</summary>
    public void Sort() => Sort((IComparer<T>?)null);

    /// <summary>Sorts the items. Equal ones can change places, as in <see cref="List{T}"/>.</summary>
    public void Sort(Comparison<T> comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        Sort(Comparer<T>.Create(comparison));
    }

    /// <summary>Sorts the items. Equal ones can change places, as in <see cref="List{T}"/>.</summary>
    public void Sort(IComparer<T>? comparer)
    {
        if (_count < 2) return;
        T[] order = ToArray();
        bool nested = EnterCall();
        try { Array.Sort(order, comparer); }
        finally { LeaveCall(nested); }
        Reorder(order);
    }

    /// <summary>Turns the order of the items around, in this list.</summary>
    public void Reverse()
    {
        T[] order = ToArray();
        Array.Reverse(order);
        Reorder(order);
    }

    /// <summary>Makes room for this many items, so that adding them allocates once. Gives the room there is.</summary>
    public int EnsureCapacity(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        if (capacity > _items.Length) Grow(capacity);
        return _items.Length;
    }

    /// <summary>Walks the items. A <c>foreach</c> over the list itself allocates nothing.</summary>
    public Enumerator GetEnumerator() => new(this);

    bool ICollection<T>.IsReadOnly => false;
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>A list that belongs to nothing yet, with a copy of the items.</summary>
    [return: NotNullIfNotNull(nameof(items))]
    public static implicit operator TileList<T>?(List<T>? items) => items is null ? null : Of(CollectionsMarshal.AsSpan(items));

    /// <summary>A list that belongs to nothing yet, with a copy of the items.</summary>
    [return: NotNullIfNotNull(nameof(items))]
    public static implicit operator TileList<T>?(T[]? items) => items is null ? null : Of(items);

    /// <summary>What the list belongs to, or null for a free one.</summary>
    internal ITileListKeeper<T>? Keeper { get; private set; }

    /// <summary>Gives an empty new list its keeper for good.</summary>
    internal TileList(ITileListKeeper<T> keeper) => Keeper = keeper;

    /// <summary>The items as they stand, for a loop of the engine that calls nobody.</summary>
    internal ReadOnlySpan<T> Items => _items.AsSpan(0, _count);

    internal void PutBack(ReadOnlySpan<T> items)
    {
        items.CopyTo(_items);
        if (_count > items.Length) Array.Clear(_items, items.Length, _count - items.Length);
        _count = items.Length;
        _version++;
    }

    internal void SetKeeper(ITileListKeeper<T>? keeper) => Keeper = keeper;

    internal void AddForRollback(T item) => _items[_count++] = item;

    internal void ReserveForAdd()
    {
        ThrowIfCalling();
        MakeRoom(1);
    }

    /// <summary>A free list with a copy of the items.</summary>
    internal static TileList<T> Of(ReadOnlySpan<T> items) => new() { _items = items.ToArray(), _count = items.Length };

    /// <summary>Puts a list into a property of its owner. False when it stood there already.</summary>
    // One that stands elsewhere is copied. The one from before is free and stays readable. Only the copy can fail, and it comes first.
    internal static bool Exchange(ref TileList<T>? place, TileList<T>? value, ITileListKeeper<T> keeper)
    {
        if (ReferenceEquals(place, value)) return false;
        if (value is not null)
        {
            if (value.Keeper is not null) value = Of(value.Items);
            value.Keeper = keeper;
        }
        if (place is not null) place.Keeper = null;
        place = value;
        return true;
    }

    // What the caller hands to AddRange, read to its end before anything changes.
    private T[] Collect(IEnumerable<T> items)
    {
        bool nested = EnterCall();
        int version = _version;
        try
        {
            if (items is ICollection<T> collection)
            {
                T[] copy = new T[collection.Count];
                if (copy.Length > 0) collection.CopyTo(copy, 0);
                return copy;
            }
            List<T> walked = [];
            foreach (T item in items)
            {
                // List<T> adds while it walks, so a sequence that walks this list ends there. The raised version ends it here too.
                _version++;
                walked.Add(item);
            }
            return walked.ToArray();
        }
        finally
        {
            LeaveCall(nested);
            _version = version;
        }
    }

    private void Reorder(T[] order)
    {
        int first = 0;
        while (first < order.Length && ReferenceEquals(order[first], _items[first])) first++;
        if (first == order.Length) return;
        ThrowIfCalling();
        Keeper?.BeforeWrite();
        order.CopyTo(_items, 0);
        Commit(first, _count);
    }

    private void Commit(int first, int end)
    {
        _version++;
        Keeper?.Changed(first, end);
    }

    internal bool IsCalling => _calling;

    private bool EnterCall()
    {
        bool nested = _calling;
        _calling = true;
        if (!nested) Keeper?.Calling(true);
        return nested;
    }

    private void LeaveCall(bool nested)
    {
        _calling = nested;
        if (!nested) Keeper?.Calling(false);
    }

    internal void ThrowIfCalling()
    {
        if (_calling) throw new InvalidOperationException("The list cannot change while one of its calls runs code of the caller.");
    }

    private void MakeRoom(int more)
    {
        int needed = checked(_count + more);
        if (needed > _items.Length) Grow(needed);
    }

    // The growth of List<T>.
    private void Grow(int needed)
    {
        int doubled = _items.Length == 0 ? 4 : (int)Math.Min(2L * _items.Length, Array.MaxLength);
        Array.Resize(ref _items, Math.Max(doubled, needed));
    }

    /// <summary>Walks a list. Items that come, go or change places end the walk with an exception, a write to a field does not.</summary>
    public struct Enumerator : IEnumerator<T>
    {
        private readonly TileList<T> _list;
        private readonly int _version;
        // Behind the last item it is one more than the count, which the Current of IEnumerator refuses.
        private int _next;
        private T? _current;

        internal Enumerator(TileList<T> list) => (_list, _version) = (list, list._version);

        /// <summary>The item of the last step.</summary>
        public readonly T Current => _current!;

        readonly object IEnumerator.Current => _next > 0 && _next <= _list._count ? Current : throw new InvalidOperationException();

        /// <summary>Goes to the next item, or returns false behind the last one.</summary>
        public bool MoveNext()
        {
            ThrowIfChanged();
            if (_next < _list._count)
            {
                _current = _list._items[_next++];
                return true;
            }
            _next = _list._count + 1;
            _current = null;
            return false;
        }

        void IEnumerator.Reset()
        {
            ThrowIfChanged();
            _next = 0;
            _current = null;
        }

        /// <summary>Does nothing.</summary>
        public readonly void Dispose() { }

        private readonly void ThrowIfChanged()
        {
            if (_version != _list._version) throw new InvalidOperationException("The list changed during the walk.");
        }
    }
}

/// <summary>Builds a list from a collection expression.</summary>
public static class TileList
{
    /// <summary>A list that belongs to nothing yet, with these items.</summary>
    public static TileList<T> Create<T>(ReadOnlySpan<T> items) where T : class => TileList<T>.Of(items);
}

/// <summary>What a list belongs to. It hears of each change of the list.</summary>
internal interface ITileListKeeper<T> where T : class
{
    /// <summary>Gives these items their place here, all of them or none. It refuses a null and one that has a place already.</summary>
    void Take(ReadOnlySpan<T> items) { }

    void TakeFresh(ReadOnlySpan<T> items) => Take(items);

    void BeforeWrite() { }

    /// <summary>The list starts or ends running code of the caller.</summary>
    void Calling(bool entered) { }

    /// <summary>Reserves what a running step needs before an item can leave.</summary>
    void BeforeRelease(T item) { }

    /// <summary>Takes the place of one item away, which is free then. Never fails.</summary>
    void Release(T item) { }

    /// <summary>The list has other items or another order now. Never fails.</summary>
    void Changed();

    void Changed(int first, int end) => Changed();
}
