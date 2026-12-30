using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>The object ids and marker names that every region brought, and those of the regions that left.</summary>
internal sealed class TileWorldMemory
{
    internal readonly record struct Rows(long[] Ids, string[] Names)
    {
        internal static Rows Empty { get; } = new([], []);

        internal static Rows Of(TileRegion region)
        {
            long[] ids = region.Objects.Count == 0 ? [] : new long[region.Objects.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = region.Objects[i].Id;
            string[] names = region.Markers.Count == 0 ? [] : new string[region.Markers.Count];
            for (int i = 0; i < names.Length; i++) names[i] = TileFileText.Spelling(region.Markers[i].Name);
            return new(ids, names);
        }
    }

    internal enum Kind { Arrival, Departure, Delete }

    internal sealed record Change(Kind Kind, RegionCoord Region, Rows Rows);

    internal readonly record struct Mark(int Notes, ulong LastOrder);

    private readonly record struct Remembered(Rows Rows, ulong Order);

    // What a running step takes back: the remembered departure before and after, and the rows newly brought.
    private readonly record struct Note(RegionCoord Region, Remembered? Before, Remembered? After, Rows? Brought);

    private readonly HashSet<RegionCoord> _brought;
    private readonly Dictionary<long, int> _broughtIds;
    private readonly Dictionary<string, int> _broughtNames = [];
    private readonly Dictionary<RegionCoord, Remembered> _unloaded = [];
    private readonly Places<long> _unloadedIds = new();
    private readonly Places<string> _unloadedNames = new();
    // A departure that comes back to the order of the regions takes the place that a delete or an arrival left.
    private readonly Stack<ulong> _free = new();
    private readonly TileEditNotes<Note> _notes = new();
    private ulong _lastOrder;

    private TileWorldMemory(int regions, int objects)
    {
        _brought = new(regions);
        _broughtIds = new(objects);
    }

    internal static TileWorldMemory Begin(TileRegionTable.Loop regions)
    {
        int count = 0, objects = 0;
        foreach (var region in regions) (count, objects) = (count + 1, checked(objects + region.Objects.Count));
        var memory = new TileWorldMemory(count, objects);
        foreach (var region in regions)
        {
            memory._brought.Add(region.Coord);
            foreach (var item in region.Objects.Items) Add(memory._broughtIds, item.Id);
            foreach (var marker in region.Markers.Items) Add(memory._broughtNames, TileFileText.Spelling(marker.Name));
        }
        return memory;
    }

    internal Mark Capture()
    {
        _free.Clear();
        return new(_notes.Count, _lastOrder);
    }

    internal void Begin() => _notes.Begin();
    internal void End() => _notes.End();

    internal void PutBack(Mark mark)
    {
        var notes = _notes.Since(mark.Notes);
        for (int i = notes.Length - 1; i >= 0; i--)
        {
            var (region, before, after, brought) = notes[i];
            if (after is { } added) Forget(region, added);
            if (before is { } held) Remember(region, held);
            if (brought is not { } rows) continue;
            _brought.Remove(region);
            foreach (long id in rows.Ids) Remove(_broughtIds, id);
            foreach (string name in rows.Names) Remove(_broughtNames, name);
        }
        _notes.Discard(mark.Notes);
        _free.Clear();
        _lastOrder = mark.LastOrder;
    }

    internal Change PrepareArrival(TileRegion region, TileArrival arrival)
    {
        var rows = arrival == TileArrival.Made || _brought.Contains(region.Coord) ? Rows.Empty : Rows.Of(region);
        _notes.Reserve();
        _free.EnsureCapacity(checked(_free.Count + 1));
        _brought.EnsureCapacity(checked(_brought.Count + 1));
        _broughtIds.EnsureCapacity(checked(_broughtIds.Count + rows.Ids.Length));
        _broughtNames.EnsureCapacity(checked(_broughtNames.Count + rows.Names.Length));
        return new(Kind.Arrival, region.Coord, rows);
    }

    internal Change PrepareDeparture(TileRegion region)
    {
        var rows = Rows.Of(region);
        _notes.Reserve();
        _unloaded.EnsureCapacity(checked(_unloaded.Count + 1));
        _unloadedIds.Reserve(rows.Ids.Length);
        _unloadedNames.Reserve(rows.Names.Length);
        return new(Kind.Departure, region.Coord, rows);
    }

    internal Change PrepareDelete(RegionCoord region)
    {
        _notes.Reserve();
        _free.EnsureCapacity(checked(_free.Count + 1));
        return new(Kind.Delete, region, Rows.Empty);
    }

    internal void Apply(Change change)
    {
        var (kind, region, rows) = change;
        Remembered? before = _unloaded.TryGetValue(region, out var held) ? held : null;
        if (before is { } old) Forget(region, old);

        if (kind == Kind.Departure)
        {
            var after = new Remembered(rows, before?.Order ?? (_free.TryPop(out ulong freed) ? freed : ++_lastOrder));
            Remember(region, after);
            _notes.Add(new(region, before, after, null));
            return;
        }

        if (before is { } left) _free.Push(left.Order);
        Rows? brought = null;
        if (kind == Kind.Arrival && _brought.Add(region))
        {
            brought = rows;
            foreach (long id in rows.Ids) Add(_broughtIds, id);
            foreach (string name in rows.Names) Add(_broughtNames, name);
        }
        if (before is not null || brought is not null) _notes.Add(new(region, before, null, brought));
    }

    internal (int Count, RegionCoord Region) Unloaded(long id) => _unloadedIds.Find(id);

    internal void CountUnloaded(TileReplayKeys<long> ids, TileReplayKeys<string> names)
    {
        foreach (var id in ids.Keys)
        {
            var (count, region) = _unloadedIds.Find(id);
            ids.Remember(id, region, count);
        }
        foreach (var name in names.Keys)
        {
            var (count, region) = _unloadedNames.Find(name);
            names.Remember(name, region, count);
        }
    }

    internal void CountBrought(TileReplayKeys<long> ids, TileReplayKeys<string> names)
    {
        if (ids.NeedsBrought)
            foreach (var id in ids.Keys) ids.CountBrought(id, _broughtIds.GetValueOrDefault(id));
        if (names.NeedsBrought)
            foreach (var name in names.Keys) names.CountBrought(name, _broughtNames.GetValueOrDefault(name));
    }

    private void Remember(RegionCoord region, Remembered held)
    {
        _unloaded[region] = held;
        for (int i = 0; i < held.Rows.Ids.Length; i++) _unloadedIds.Add(held.Rows.Ids[i], new(held.Order, region, i));
        for (int i = 0; i < held.Rows.Names.Length; i++) _unloadedNames.Add(held.Rows.Names[i], new(held.Order, region, i));
    }

    private void Forget(RegionCoord region, Remembered held)
    {
        _unloaded.Remove(region);
        for (int i = 0; i < held.Rows.Ids.Length; i++) _unloadedIds.Remove(held.Rows.Ids[i], new(held.Order, region, i));
        for (int i = 0; i < held.Rows.Names.Length; i++) _unloadedNames.Remove(held.Rows.Names[i], new(held.Order, region, i));
    }

    private static void Add<T>(Dictionary<T, int> counts, T key) where T : notnull =>
        counts[key] = checked(counts.GetValueOrDefault(key) + 1);

    private static void Remove<T>(Dictionary<T, int> counts, T key) where T : notnull
    {
        if (counts[key] == 1) counts.Remove(key);
        else counts[key]--;
    }

    private readonly record struct Place(ulong Order, RegionCoord Region, int Row);

    /// <summary>Where each key stands among the departed regions. Only a key that stood twice has a list.</summary>
    private sealed class Places<T> where T : notnull
    {
        private readonly Dictionary<T, Place> _first = [];
        private readonly Dictionary<T, List<Place>> _more = [];

        internal void Reserve(int more) => _first.EnsureCapacity(checked(_first.Count + more));

        internal void Add(T key, Place place)
        {
            if (_first.TryAdd(key, place)) return;
            if (!_more.TryGetValue(key, out var list)) _more.Add(key, list = []);
            list.Add(place);
        }

        internal void Remove(T key, Place place)
        {
            // An empty list stays, so that taking a step back does not have to make it again.
            if (!_more.TryGetValue(key, out var list) || list.Count == 0)
            {
                _first.Remove(key);
                return;
            }
            if (list.Remove(place)) return;
            _first[key] = list[^1];
            list.RemoveAt(list.Count - 1);
        }

        /// <summary>The number of places and the region of the last one.</summary>
        internal (int Count, RegionCoord Region) Find(T key)
        {
            if (!_first.TryGetValue(key, out var last)) return default;
            if (!_more.TryGetValue(key, out var list)) return (1, last.Region);
            foreach (var place in list)
                if (place.Order > last.Order || (place.Order == last.Order && place.Row > last.Row)) last = place;
            return (list.Count + 1, last.Region);
        }
    }
}
