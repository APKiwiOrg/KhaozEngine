using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace KhaozEngine.TileWorld;

/// <summary>A changed region's current source entry or its departure from the document.</summary>
internal readonly record struct TileDeparture(ulong At, bool Known, string? FileHash);

/// <summary>The known region hashes in arrival order and the history of regions that left.</summary>
internal sealed class TileKnownRegions(TileWorldDocument world) : IReadOnlyDictionary<RegionCoord, string>
{
    private readonly OrderedDictionary<RegionCoord, TileDeparture> _known = [];
    private readonly Dictionary<RegionCoord, ulong> _departed = [];
    private readonly Dictionary<RegionCoord, ulong> _edits = [];
    private ulong _forgottenThrough;

    public int Count => _known.Count;
    public IEnumerable<RegionCoord> Keys
    {
        get
        {
            foreach (var entry in _known) yield return entry.Key;
        }
    }
    public IEnumerable<string> Values
    {
        get
        {
            foreach (var entry in _known) yield return entry.Value.FileHash!;
        }
    }

    public string this[RegionCoord key]
    {
        get => _known[key].FileHash!;
        set
        {
            if (!_known.ContainsKey(key)) ReserveKnown();
            WriteKnown(key, value);
        }
    }

    public bool ContainsKey(RegionCoord key) => _known.ContainsKey(key);

    public bool TryGetValue(RegionCoord key, [MaybeNullWhen(false)] out string value)
    {
        bool found = _known.TryGetValue(key, out var row);
        value = row.FileHash!;
        return found;
    }

    public Enumerator GetEnumerator() => new(_known.GetEnumerator());

    IEnumerator<KeyValuePair<RegionCoord, string>> IEnumerable<KeyValuePair<RegionCoord, string>>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal struct Enumerator(OrderedDictionary<RegionCoord, TileDeparture>.Enumerator rows) :
        IEnumerator<KeyValuePair<RegionCoord, string>>
    {
        private OrderedDictionary<RegionCoord, TileDeparture>.Enumerator _rows = rows;

        public KeyValuePair<RegionCoord, string> Current
        {
            get
            {
                var row = _rows.Current;
                return new(row.Key, row.Value.FileHash!);
            }
        }

        object IEnumerator.Current => Current;
        public bool MoveNext() => _rows.MoveNext();
        void IEnumerator.Reset() => throw new NotSupportedException();
        public readonly void Dispose() { }
    }

    internal void Add(RegionCoord key, string hash)
    {
        _known.Add(key, default);
        WriteKnown(key, hash);
    }

    internal bool Remove(RegionCoord key)
    {
        if (!_known.ContainsKey(key)) return false;
        _departed.EnsureCapacity(checked(_departed.Count + 1));
        _known.Remove(key);
        _departed[key] = world.Tick();
        return true;
    }

    internal void Clear()
    {
        if (Count == 0) return;
        _departed.EnsureCapacity(checked(_departed.Count + Count));
        ulong at = world.Tick();
        foreach (var entry in _known) _departed[entry.Key] = at;
        _known.Clear();
    }

    internal void ReserveKnown() => _known.EnsureCapacity(checked(Count + 1));

    internal void ReserveDeparture()
    {
        _departed.EnsureCapacity(checked(_departed.Count + 1));
        _edits.EnsureCapacity(checked(_edits.Count + 1));
    }

    internal void Arrived(RegionCoord key)
    {
        _departed.Remove(key);
        if (_known.Remove(key)) world.Tick();
    }

    internal void Left(TileRegion region)
    {
        ReserveDeparture();
        RegionCoord key = region.Coord;
        ulong at = world.Tick();
        if (_known.TryGetValue(key, out var known)) _known[key] = known with { At = at };
        else _departed[key] = at;
        if (region.EditedAt > _forgottenThrough && region.EditedAt > _edits.GetValueOrDefault(key))
            _edits[key] = region.EditedAt;
    }

    internal void Deleted(RegionCoord key)
    {
        ReserveDeparture();
        _known.Remove(key);
        ulong at = world.Tick();
        _departed[key] = at;
        _edits[key] = at;
    }

    internal IReadOnlyDictionary<RegionCoord, TileDeparture> Since(ulong time)
    {
        var result = new Dictionary<RegionCoord, TileDeparture>();
        foreach (var (key, row) in _known)
            if (row.At > time) result.Add(key, row);
        foreach (var (key, at) in _departed)
            if (at > time && world.GetRegion(key) is null)
                result.Add(key, new(at, false, null));
        return result;
    }

    internal bool EditedSince(RegionCoord key, ulong time) =>
        world.GetRegion(key)?.EditedAt > time || _edits.GetValueOrDefault(key) > time;

    internal void Forget(ulong upTo)
    {
        _forgottenThrough = Math.Max(_forgottenThrough, upTo);
        foreach (var (key, at) in _departed)
            if (at <= upTo) _departed.Remove(key);
        foreach (var (key, at) in _edits)
            if (at <= upTo) _edits.Remove(key);
    }

    private void WriteKnown(RegionCoord key, string? hash)
    {
        _known[key] = new(world.Tick(), true, hash);
        _departed.Remove(key);
    }
}
