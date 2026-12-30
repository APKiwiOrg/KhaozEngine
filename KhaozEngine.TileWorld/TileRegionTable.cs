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

    private TileRegion?[] _table = new TileRegion?[8];
    private TileRegion?[] _order = [];
    private int _used, _version;
    private bool _shared;

    internal readonly record struct Mark(TileRegion?[] Table, TileRegion?[] Order, int Used, int Version, int Count);

    internal Mark Capture()
    {
        _shared = true;
        return new(_table, _order, _used, _version, Count);
    }

    internal void PutBack(Mark mark)
    {
        if (ReferenceEquals(mark.Order, _order)) return;
        (_table, _order, _used, _version, Count) = (mark.Table, mark.Order, mark.Used, mark.Version, mark.Count);
        _shared = true;
        for (int i = 0; i < _used; i++)
            if (_order[i] is { } region) region.Slot = i;
    }

    private void MakeWritable()
    {
        if (!_shared) return;
        var table = (TileRegion?[])_table.Clone();
        _order = (TileRegion?[])_order.Clone();
        _table = table;
        _shared = false;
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
        MakeWritable();
        if (Count == _table.Length / 2)
        {
            var expanded = new TileRegion?[checked(_table.Length * 2)];
            foreach (var region in InOrder)
                expanded[FindSlot(expanded, region.Coord)] = region;
            _table = expanded;
        }
        if (Count == _order.Length)
            Array.Resize(ref _order, _order.Length == 0 ? 4 : checked(_order.Length * 2));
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
        if (Count < _used) CompactOrder();
        _table[FindSlot(_table, region.Coord)] = region;
        region.Slot = _used;
        _order[_used++] = region;
        Count++;
        _version++;
    }

    internal bool Remove(RegionCoord key, [MaybeNullWhen(false)] out TileRegion region)
    {
        int hole = FindSlot(_table, key);
        region = _table[hole];
        if (region is null) return false;
        MakeWritable();

        _order[region.Slot] = null;
        region.Slot = -1;
        Count--;

        // A probe may cross the hole. Shift its entry back before ending the chain.
        int mask = _table.Length - 1;
        for (int next = (hole + 1) & mask; _table[next] is { } candidate; next = (next + 1) & mask)
        {
            int home = Hash(candidate.Coord) & mask;
            if (((next - home) & mask) <= ((hole - home) & mask)) continue;
            _table[hole] = candidate;
            hole = next;
        }
        _table[hole] = null;
        return true;
    }

    private void CompactOrder()
    {
        int next = 0;
        for (int i = 0; i < _used; i++)
        {
            if (_order[i] is not { } region) continue;
            region.Slot = next;
            _order[next++] = region;
        }
        Array.Clear(_order, next, _used - next);
        _used = next;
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
        private int _next;
        private TileRegion? _current;

        internal Enumerator(TileRegionTable table) => (_table, _version) = (table, table._version);
        public readonly TileRegion Current => _current ?? throw new InvalidOperationException();
        readonly object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            ThrowIfAdded();
            while (_next < _table._used)
                if ((_current = _table._order[_next++]) is not null) return true;
            _current = null;
            return false;
        }

        void IEnumerator.Reset()
        {
            ThrowIfAdded();
            _next = 0;
            _current = null;
        }

        public readonly void Dispose() { }

        private readonly void ThrowIfAdded()
        {
            if (_version != _table._version) throw new InvalidOperationException("A region was added during the walk.");
        }
    }
}
