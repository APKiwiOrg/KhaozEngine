using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace KhaozEngine.TileWorld;

/// <summary>The loaded regions of a world in arrival order.</summary>
internal sealed class TileRegionTable : IReadOnlyDictionary<RegionCoord, TileRegion>
{
    [ThreadStatic]
    private static bool _failNextReserve;

    internal sealed class Entry
    {
        internal TileRegion Region = null!;
        internal Entry? Previous, Next;
        internal bool Loaded;
    }

    private readonly record struct Note(Entry Entry, Entry? Previous, bool Loaded);

    private readonly TileEditNotes<Note> _notes = new();
    private TileRegion?[] _table = new TileRegion?[8];
    private Entry? _first, _last, _spare;
    private int _version;

    internal int Capture() => _notes.Count;
    internal void Begin() => _notes.Begin();
    internal void End() => _notes.End();

    internal void PutBack(int mark)
    {
        var notes = _notes.Since(mark);
        for (int i = notes.Length - 1; i >= 0; i--)
        {
            var (entry, previous, loaded) = notes[i];
            if (loaded) Insert(entry, previous);
            else
            {
                Erase(entry, FindSlot(_table, entry.Region.Coord));
                _version--;
            }
        }
        _notes.Discard(mark);
    }

    internal TileRegionTable() => Values = InOrder;

    public int Count { get; private set; }
    public TileRegion this[RegionCoord key] => Find(key) ?? throw new KeyNotFoundException();
    public bool ContainsKey(RegionCoord key) => Find(key) is not null;
    public bool TryGetValue(RegionCoord key, [MaybeNullWhen(false)] out TileRegion value) => (value = Find(key)) is not null;

    internal TileRegion? Find(RegionCoord key)
    {
        var table = _table;
        return table[FindSlot(table, key)];
    }

    internal void Reserve()
    {
        if (_failNextReserve)
        {
            _failNextReserve = false;
            throw new OutOfMemoryException();
        }
        _notes.Reserve();
        _spare ??= new();
        if (Count != _table.Length / 2) return;
        var expanded = new TileRegion?[checked(_table.Length * 2)];
        foreach (var region in InOrder) expanded[FindSlot(expanded, region.Coord)] = region;
        _table = expanded;
    }

    internal static void FailNextReserveForTests(bool fail = true) => _failNextReserve = fail;

    internal void Add(TileRegion region)
    {
        if (ContainsKey(region.Coord)) throw new ArgumentException("A region already occupies that coordinate.", nameof(region));
        Reserve();
        AddReserved(region);
    }

    internal void AddReserved(TileRegion region)
    {
        var entry = _spare!;
        _spare = null;
        entry.Region = region;
        _notes.Add(new(entry, null, false));
        Insert(entry, _last);
        _version++;
    }

    private void Insert(Entry entry, Entry? previous)
    {
        var next = previous is null ? _first : previous.Next;
        if (previous is null) _first = entry;
        else previous.Next = entry;
        if (next is null) _last = entry;
        else next.Previous = entry;

        (entry.Previous, entry.Next, entry.Loaded) = (previous, next, true);
        var region = entry.Region;
        region.OrderEntry = entry;
        _table[FindSlot(_table, region.Coord)] = region;
        Count++;
    }

    internal bool Remove(RegionCoord key, [MaybeNullWhen(false)] out TileRegion region)
    {
        int slot = FindSlot(_table, key);
        region = _table[slot];
        if (region is null) return false;
        var entry = region.OrderEntry!;
        _notes.Reserve();
        _notes.Add(new(entry, entry.Previous, true));
        Erase(entry, slot);
        return true;
    }

    private void Erase(Entry entry, int hole)
    {
        var (previous, next) = (entry.Previous, entry.Next);
        if (previous is null) _first = next;
        else previous.Next = next;
        if (next is null) _last = previous;
        else next.Previous = previous;

        entry.Loaded = false;
        if (ReferenceEquals(entry.Region.OrderEntry, entry)) entry.Region.OrderEntry = null;
        Count--;

        // A probe may cross the hole. Shift its entry back before ending the chain.
        int mask = _table.Length - 1;
        for (int following = (hole + 1) & mask; _table[following] is { } candidate; following = (following + 1) & mask)
        {
            int home = Hash(candidate.Coord) & mask;
            if (((following - home) & mask) <= ((hole - home) & mask)) continue;
            _table[hole] = candidate;
            hole = following;
        }
        _table[hole] = null;
    }

    private static int FindSlot(TileRegion?[] table, RegionCoord key)
    {
        int mask = table.Length - 1;
        int at = Hash(key) & mask;
        while (table[at] is { } region && region.Coord != key) at = (at + 1) & mask;
        return at;
    }

    private static int Hash(RegionCoord key) =>
        (int)(unchecked((((ulong)(uint)key.Rx << 32) | (uint)key.Rz) * 0x9E3779B97F4A7C15UL) >> 40);

    internal Loop InOrder => new(this);
    public IEnumerable<TileRegion> Values { get; }
    public IEnumerable<RegionCoord> Keys
    {
        get
        {
            foreach (var region in InOrder) yield return region.Coord;
        }
    }

    public IEnumerator<KeyValuePair<RegionCoord, TileRegion>> GetEnumerator() => Entries(InOrder.GetEnumerator());
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static IEnumerator<KeyValuePair<RegionCoord, TileRegion>> Entries(Enumerator entries)
    {
        while (entries.MoveNext())
        {
            var region = entries.Current;
            yield return new(region.Coord, region);
        }
    }

    internal readonly struct Loop(TileRegionTable table) : IEnumerable<TileRegion>
    {
        public Enumerator GetEnumerator() => new(table);
        IEnumerator<TileRegion> IEnumerable<TileRegion>.GetEnumerator() => GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal struct Enumerator : IEnumerator<TileRegion>
    {
        private readonly TileRegionTable _table;
        private readonly int _version;
        private Entry? _next;
        private TileRegion? _current;

        internal Enumerator(TileRegionTable table) => (_table, _version, _next) = (table, table._version, table._first);
        public readonly TileRegion Current => _current ?? throw new InvalidOperationException();
        readonly object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            ThrowIfAdded();
            while (_next is { } entry)
            {
                _next = entry.Next;
                if (!entry.Loaded) continue;
                _current = entry.Region;
                return true;
            }
            _current = null;
            return false;
        }

        void IEnumerator.Reset()
        {
            ThrowIfAdded();
            _next = _table._first;
            _current = null;
        }

        public readonly void Dispose() { }

        private readonly void ThrowIfAdded()
        {
            if (_version != _table._version) throw new InvalidOperationException("A region was added during the walk.");
        }
    }
}
