using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileWorldMemory
{
    internal readonly record struct Rows(long[] Ids, string[] Names)
    {
        internal static Rows Empty => new([], []);

        internal static Rows Of(TileRegion region)
        {
            long[] ids = region.Objects.Count == 0 ? [] : new long[region.Objects.Count];
            string[] names = region.Markers.Count == 0 ? [] : new string[region.Markers.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = region.Objects[i].Id;
            for (int i = 0; i < names.Length; i++) names[i] = TileFileText.Spelling(region.Markers[i].Name);
            return new(ids, names);
        }
    }

    internal readonly record struct Mark(Dictionary<RegionCoord, Rows> Brought, Dictionary<RegionCoord, Rows> Unloaded);

    private Dictionary<RegionCoord, Rows> _brought = [];
    private Dictionary<RegionCoord, Rows> _unloaded = [];
    private bool _shared;

    internal static TileWorldMemory Begin(TileRegionTable.Loop regions)
    {
        var memory = new TileWorldMemory();
        foreach (var region in regions) memory._brought.Add(region.Coord, Rows.Of(region));
        return memory;
    }

    internal Mark Capture()
    {
        _shared = true;
        return new(_brought, _unloaded);
    }

    internal void PutBack(Mark mark)
    {
        (_brought, _unloaded) = (mark.Brought, mark.Unloaded);
        _shared = true;
    }

    internal Rows? PrepareArrival(TileRegion region, TileArrival arrival)
    {
        MakeWritable();
        if (_brought.ContainsKey(region.Coord)) return null;
        _brought.EnsureCapacity(checked(_brought.Count + 1));
        return arrival == TileArrival.Loaded ? Rows.Of(region) : Rows.Empty;
    }

    internal void Arrived(RegionCoord region, Rows? brought)
    {
        if (brought is { } rows) _brought.Add(region, rows);
        _unloaded.Remove(region);
    }

    internal Rows PrepareDeparture(TileRegion region)
    {
        MakeWritable();
        _unloaded.EnsureCapacity(checked(_unloaded.Count + 1));
        return Rows.Of(region);
    }

    internal void Left(RegionCoord region, Rows rows) => _unloaded[region] = rows;

    internal void PrepareDelete() => MakeWritable();

    internal void Deleted(RegionCoord region) => _unloaded.Remove(region);

    private void MakeWritable()
    {
        if (!_shared) return;
        var brought = new Dictionary<RegionCoord, Rows>(_brought);
        var unloaded = new Dictionary<RegionCoord, Rows>(_unloaded);
        (_brought, _unloaded) = (brought, unloaded);
        _shared = false;
    }

    internal (int Count, RegionCoord Region) Unloaded(long id) => Count(_unloaded, static rows => rows.Ids, id);
    internal (int Count, RegionCoord Region) Unloaded(string name) => Count(_unloaded, static rows => rows.Names, name);
    internal void CountUnloaded(TileReplayKeys<long> ids, TileReplayKeys<string> names)
    {
        foreach (var (region, rows) in _unloaded)
        {
            if (ids.Any)
                foreach (long id in rows.Ids) ids.Remember(id, region);
            if (names.Any)
                foreach (string name in rows.Names) names.Remember(name, region);
        }
    }
    internal void CountBrought(TileReplayKeys<long> ids, TileReplayKeys<string> names)
    {
        bool objects = ids.NeedsBrought, markers = names.NeedsBrought;
        if (!objects && !markers) return;
        foreach (var (_, rows) in _brought)
        {
            if (objects)
                foreach (long id in rows.Ids) ids.CountBrought(id);
            if (markers)
                foreach (string name in rows.Names) names.CountBrought(name);
        }
    }

    private static (int Count, RegionCoord Region) Count<T>(Dictionary<RegionCoord, Rows> regions, Func<Rows, T[]> select, T key)
    {
        int count = 0;
        RegionCoord found = default;
        var comparer = EqualityComparer<T>.Default;
        foreach (var (region, rows) in regions)
            foreach (T candidate in select(rows))
                if (comparer.Equals(candidate, key))
                {
                    count++;
                    found = region;
                }
        return (count, found);
    }
}
