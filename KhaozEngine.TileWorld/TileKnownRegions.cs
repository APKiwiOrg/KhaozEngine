using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace KhaozEngine.TileWorld;

/// <summary>A changed region's current source entry or its departure from the document.</summary>
internal readonly record struct TileDeparture(ulong At, bool Known, string? FileHash);

/// <summary>The known region hashes in arrival order and the history of regions that left.</summary>
internal sealed class TileKnownRegions(TileWorldDocument world) : IReadOnlyDictionary<RegionCoord, string>
{
    // A world that loads takes these out from the front, for which an OrderedDictionary moves all the others each time.
    private readonly LinkedList<KeyValuePair<RegionCoord, TileDeparture>> _order = [];
    private readonly Dictionary<RegionCoord, LinkedListNode<KeyValuePair<RegionCoord, TileDeparture>>> _known = [];
    private LinkedListNode<KeyValuePair<RegionCoord, TileDeparture>>? _spare;
    private readonly Dictionary<RegionCoord, ulong> _departed = [];
    private readonly Dictionary<RegionCoord, ulong> _edits = [];
    private ulong _forgottenThrough;

    public int Count => _known.Count;
    public IEnumerable<RegionCoord> Keys
    {
        get
        {
            foreach (var entry in _order) yield return entry.Key;
        }
    }
    public IEnumerable<string> Values
    {
        get
        {
            foreach (var entry in _order) yield return entry.Value.FileHash!;
        }
    }

    public string this[RegionCoord key]
    {
        get => _known[key].Value.Value.FileHash!;
        set => WriteKnown(key, value);
    }

    public bool ContainsKey(RegionCoord key) => _known.ContainsKey(key);

    public bool TryGetValue(RegionCoord key, [MaybeNullWhen(false)] out string value)
    {
        bool found = _known.TryGetValue(key, out var row);
        value = row?.Value.Value.FileHash!;
        return found;
    }

    public Enumerator GetEnumerator() => new(_order.GetEnumerator());

    IEnumerator<KeyValuePair<RegionCoord, string>> IEnumerable<KeyValuePair<RegionCoord, string>>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal struct Enumerator(LinkedList<KeyValuePair<RegionCoord, TileDeparture>>.Enumerator rows) :
        IEnumerator<KeyValuePair<RegionCoord, string>>
    {
        private LinkedList<KeyValuePair<RegionCoord, TileDeparture>>.Enumerator _rows = rows;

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
        if (_known.ContainsKey(key)) throw new ArgumentException("The region is known already.", nameof(key));
        WriteKnown(key, hash);
    }

    internal bool Remove(RegionCoord key)
    {
        if (!_known.ContainsKey(key)) return false;
        _departed.EnsureCapacity(checked(_departed.Count + 1));
        TakeOut(key);
        _departed[key] = world.Tick();
        world.RegionMembershipChanged();
        return true;
    }

    internal void Clear()
    {
        if (Count == 0) return;
        _departed.EnsureCapacity(checked(_departed.Count + Count));
        ulong at = world.Tick();
        foreach (var entry in _order) _departed[entry.Key] = at;
        _known.Clear();
        _order.Clear();
        world.RegionMembershipChanged();
    }

    internal void ReserveKnown()
    {
        _known.EnsureCapacity(checked(Count + 1));
        _spare ??= new(default);
    }

    internal void ReserveDeparture()
    {
        _departed.EnsureCapacity(checked(_departed.Count + 1));
        _edits.EnsureCapacity(checked(_edits.Count + 1));
    }

    internal void Arrived(RegionCoord key)
    {
        _departed.Remove(key);
        if (TakeOut(key)) world.Tick();
        world.RegionMembershipChanged();
    }

    internal void Left(TileRegion region, bool edited)
    {
        ReserveDeparture();
        RegionCoord key = region.Coord;
        ulong at = edited ? world.TickAuthored() : world.Tick();
        if (_known.TryGetValue(key, out var known)) known.Value = new(key, known.Value.Value with { At = at });
        else _departed[key] = at;
        ulong edit = edited ? at : region.EditedAt;
        if (edit > _forgottenThrough && edit > _edits.GetValueOrDefault(key)) _edits[key] = edit;
        world.RegionMembershipChanged();
    }

    internal void Deleted(RegionCoord key)
    {
        ReserveDeparture();
        TakeOut(key);
        ulong at = world.TickAuthored();
        _departed[key] = at;
        _edits[key] = at;
        world.RegionMembershipChanged();
    }

    internal IReadOnlyDictionary<RegionCoord, TileDeparture> Since(ulong? time)
    {
        Dictionary<RegionCoord, TileDeparture>? result = null;
        foreach (var (key, row) in _order)
            if (time is null || row.At > time) (result ??= []).Add(key, row);
        if (time is ulong after)
            foreach (var (key, at) in _departed)
                if (at > after && world.GetRegion(key) is null)
                    (result ??= []).Add(key, new(at, false, null));
        return result is null ? ReadOnlyDictionary<RegionCoord, TileDeparture>.Empty : result;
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
        if (!_known.TryGetValue(key, out var node))
        {
            ReserveKnown();
            (node, _spare) = (_spare!, null);
            _known.Add(key, node);
            _order.AddLast(node);
            world.RegionMembershipChanged();
        }
        node.Value = new(key, new(world.Tick(), true, hash));
        _departed.Remove(key);
    }

    private bool TakeOut(RegionCoord key)
    {
        if (!_known.Remove(key, out var node)) return false;
        _order.Remove(node);
        return true;
    }
}
