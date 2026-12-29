using System;
using System.Collections.Immutable;

namespace KhaozEngine.TileWorld;

internal sealed class TileWorldMemory
{
    internal readonly record struct Rows(long[] Ids, string[] Names)
    {
        internal static Rows Of(TileRegion region)
        {
            long[] ids = region.Objects.Count == 0 ? [] : new long[region.Objects.Count];
            string[] names = region.Markers.Count == 0 ? [] : new string[region.Markers.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = region.Objects[i].Id;
            for (int i = 0; i < names.Length; i++) names[i] = TileFileText.Spelling(region.Markers[i].Name);
            return new(ids, names);
        }
    }

    internal readonly record struct Place(ulong Order, RegionCoord Region, int Row) : IComparable<Place>
    {
        public int CompareTo(Place other)
        {
            int order = Order.CompareTo(other.Order);
            return order != 0 ? order : Row.CompareTo(other.Row);
        }
    }

    internal readonly record struct Remembered(Rows Rows, ulong Order);

    internal sealed record Mark(
        ImmutableHashSet<RegionCoord> Brought,
        ImmutableDictionary<long, int> BroughtIds,
        ImmutableDictionary<string, int> BroughtNames,
        ImmutableDictionary<RegionCoord, Remembered> Unloaded,
        ImmutableDictionary<long, ImmutableSortedSet<Place>> UnloadedIds,
        ImmutableDictionary<string, ImmutableSortedSet<Place>> UnloadedNames,
        ImmutableStack<ulong> Free, ulong LastOrder)
    {
        internal static Mark Empty { get; } = new([], [], [], [], [], [], ImmutableStack<ulong>.Empty, 0);
    }

    private Mark _current;
    private bool _shared;

    private TileWorldMemory(Mark current) => _current = current;

    internal static TileWorldMemory Begin(TileRegionTable.Loop regions)
    {
        var brought = ImmutableHashSet.CreateBuilder<RegionCoord>();
        var ids = ImmutableDictionary.CreateBuilder<long, int>();
        var names = ImmutableDictionary.CreateBuilder<string, int>();
        foreach (var region in regions)
        {
            brought.Add(region.Coord);
            foreach (var item in region.Objects.Items) Count(ids, item.Id);
            foreach (var marker in region.Markers.Items) Count(names, TileFileText.Spelling(marker.Name));
        }
        return new(Mark.Empty with { Brought = brought.ToImmutable(), BroughtIds = ids.ToImmutable(), BroughtNames = names.ToImmutable() });

        static void Count<T>(ImmutableDictionary<T, int>.Builder counts, T key) where T : notnull =>
            counts[key] = counts.TryGetValue(key, out int count) ? checked(count + 1) : 1;
    }

    internal Mark Capture()
    {
        _shared = true;
        return _current;
    }

    internal void PutBack(Mark mark)
    {
        _current = mark;
        _shared = true;
    }

    private Mark Writable() => _shared && !_current.Free.IsEmpty ? _current with { Free = ImmutableStack<ulong>.Empty } : _current;

    internal Mark PrepareArrival(TileRegion region, TileArrival arrival)
    {
        var mark = PrepareDelete(region.Coord);
        var brought = mark.Brought.Add(region.Coord);
        if (ReferenceEquals(brought, mark.Brought)) return mark;
        if (arrival == TileArrival.Made) return mark with { Brought = brought };
        var rows = Rows.Of(region);
        return mark with { Brought = brought, BroughtIds = Add(mark.BroughtIds, rows.Ids), BroughtNames = Add(mark.BroughtNames, rows.Names) };
    }

    internal Mark PrepareDeparture(TileRegion region)
    {
        var mark = Writable();
        var rows = Rows.Of(region);
        ulong order;
        if (mark.Unloaded.TryGetValue(region.Coord, out var previous))
        {
            order = previous.Order;
            mark = Remove(mark, region.Coord, previous);
        }
        else if (!mark.Free.IsEmpty)
        {
            order = mark.Free.Peek();
            mark = mark with { Free = mark.Free.Pop() };
        }
        else
        {
            order = checked(mark.LastOrder + 1);
            mark = mark with { LastOrder = order };
        }
        return mark with
        {
            Unloaded = mark.Unloaded.SetItem(region.Coord, new(rows, order)),
            UnloadedIds = Edit(mark.UnloadedIds, region.Coord, order, rows.Ids, add: true),
            UnloadedNames = Edit(mark.UnloadedNames, region.Coord, order, rows.Names, add: true),
        };
    }

    internal Mark PrepareDelete(RegionCoord region)
    {
        var mark = Writable();
        if (!mark.Unloaded.TryGetValue(region, out var rows)) return mark;
        return Remove(mark, region, rows) with { Free = mark.Free.Push(rows.Order) };
    }

    internal void Apply(Mark mark)
    {
        _current = mark;
        _shared = false;
    }

    internal (int Count, RegionCoord Region) Unloaded(long id) => Find(_current.UnloadedIds, id);

    internal void CountUnloaded(TileReplayKeys<long> ids, TileReplayKeys<string> names)
    {
        foreach (var id in ids.Keys)
        {
            var (count, region) = Find(_current.UnloadedIds, id);
            ids.Remember(id, region, count);
        }
        foreach (var name in names.Keys)
        {
            var (count, region) = Find(_current.UnloadedNames, name);
            names.Remember(name, region, count);
        }
    }

    internal void CountBrought(TileReplayKeys<long> ids, TileReplayKeys<string> names)
    {
        if (ids.NeedsBrought)
            foreach (var id in ids.Keys) ids.CountBrought(id, _current.BroughtIds.GetValueOrDefault(id));
        if (names.NeedsBrought)
            foreach (var name in names.Keys) names.CountBrought(name, _current.BroughtNames.GetValueOrDefault(name));
    }

    private static (int Count, RegionCoord Region) Find<T>(ImmutableDictionary<T, ImmutableSortedSet<Place>> index, T key)
        where T : notnull => index.TryGetValue(key, out var places) ? (places.Count, places.Max.Region) : default;

    private static Mark Remove(Mark mark, RegionCoord region, Remembered previous) => mark with
    {
        Unloaded = mark.Unloaded.Remove(region),
        UnloadedIds = Edit(mark.UnloadedIds, region, previous.Order, previous.Rows.Ids, add: false),
        UnloadedNames = Edit(mark.UnloadedNames, region, previous.Order, previous.Rows.Names, add: false),
    };

    private static ImmutableDictionary<T, ImmutableSortedSet<Place>> Edit<T>(
        ImmutableDictionary<T, ImmutableSortedSet<Place>> index, RegionCoord region, ulong order, T[] rows, bool add)
        where T : notnull
    {
        for (int i = 0; i < rows.Length; i++)
        {
            T key = rows[i];
            var place = new Place(order, region, i);
            var places = index.GetValueOrDefault(key, ImmutableSortedSet<Place>.Empty);
            places = add ? places.Add(place) : places.Remove(place);
            index = places.IsEmpty ? index.Remove(key) : index.SetItem(key, places);
        }
        return index;
    }

    private static ImmutableDictionary<T, int> Add<T>(ImmutableDictionary<T, int> counts, T[] rows) where T : notnull
    {
        foreach (var key in rows) counts = counts.SetItem(key, checked(counts.GetValueOrDefault(key) + 1));
        return counts;
    }
}
