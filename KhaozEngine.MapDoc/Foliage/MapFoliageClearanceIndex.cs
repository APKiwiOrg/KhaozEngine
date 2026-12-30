using System;
using System.Collections.Generic;
using System.Linq;
using Bounds = KhaozEngine.MapDoc.Foliage.MapFoliageGenerationContext.Bounds;
using Entry = KhaozEngine.MapDoc.Foliage.MapPreparedFoliageClearance.Entry;
using SpatialIndex = KhaozEngine.MapDoc.Foliage.MapFoliageGenerationContext.SpatialIndex;

namespace KhaozEngine.MapDoc.Foliage;

internal sealed class MapFoliageClearanceIndex
{
    const int MinDenseHits = 16;
    readonly SpatialIndex _doors;
    readonly int[] _doorRows;
    readonly Bounds[] _doorBounds;
    readonly SpatialIndex _masks;
    readonly int[] _maskRows;
    readonly int[]? _doorRanks;
    readonly int[] _orderedDoors = [];
    readonly Bounds? _commonDoorBounds;

    internal MapFoliageClearanceIndex(Entry[] entries, bool exact)
    {
        _maskRows = Enumerable.Range(0, entries.Length).Where(i => entries[i].Kind != MapFoliageClearanceKind.Door).ToArray();
        _masks = new(_maskRows.Select(i => entries[i].Bounds).ToArray());
        _doorRows = Enumerable.Range(0, entries.Length).Where(i => entries[i].Kind == MapFoliageClearanceKind.Door).ToArray();
        _doorBounds = new Bounds[_doorRows.Length];
        var bounds = exact ? new Bounds[_doorRows.Length] : _doorBounds;
        for (int i = 0; i < _doorRows.Length; i++)
        {
            Entry entry = entries[_doorRows[i]];
            if (entry.Target is not null) TargetDoorSearchCost = MapFoliageClearanceWork.SearchCost(_doorRows.Length);
            _doorBounds[i] = entry.Target is null ? RuleDoor(entry) : entry.Bounds;
            bounds[i] = exact ? entry.Bounds : _doorBounds[i];
            _commonDoorBounds = _commonDoorBounds is { } common ? Intersection(common, bounds[i]) : bounds[i];
        }

        if (!exact)
        {
            // Narrowed doors can change buckets. Their original level and input rank govern refusals.
            _orderedDoors = Enumerable.Range(0, _doorRows.Length)
                .OrderBy(i => SpatialIndex.Level(entries[_doorRows[i]].Bounds)).ToArray();
            _doorRanks = new int[_doorRows.Length];
            for (int rank = 0; rank < _orderedDoors.Length; rank++) _doorRanks[_orderedDoors[rank]] = rank;
        }
        _doors = new(bounds);
    }

    internal int DoorRow(int index) => _doorRows[index];
    internal bool DoorMeets(int index, Bounds point) => _doorBounds[index].Meets(point);
    internal int TargetDoorSearchCost { get; }
    internal int MaskCount => _maskRows.Length;

    internal List<int> Masks(float x, float z)
    {
        var hits = _masks.Query(new(x, z, x, z), out _);
        for (int i = 0; i < hits.Count; i++) hits[i] = _maskRows[hits[i]];
        return hits;
    }

    internal IReadOnlyList<int> Doors(float x, float z, out long inspected)
    {
        var point = new Bounds(x, z, x, z);
        if (_doorRanks is null) return _doors.Query(point, out inspected);
        inspected = 0;
        if (_orderedDoors.Length == 0) return _orderedDoors;
        if (_orderedDoors.Length >= MinDenseHits && _commonDoorBounds is { } common && common.Meets(point))
        {
            inspected = _orderedDoors.Length;
            return _orderedDoors;
        }

        var hits = _doors.DoorHits(point, _doorRanks, Math.Max(MinDenseHits, _orderedDoors.Length / 4), out inspected);
        if (hits is null)
        {
            inspected += _orderedDoors.Length;
            return _orderedDoors;
        }
        for (int i = 1; i < hits.Count; i++)
            if (VisitOrder(hits[i - 1], hits[i]) > 0)
            {
                hits.Sort(VisitOrder);
                break;
            }
        return hits;
    }

    int VisitOrder(int a, int b) => _doorRanks![a].CompareTo(_doorRanks[b]);

    static Bounds RuleDoor(Entry entry)
    {
        // Include float subtraction and distance rounding before clipping to the original proxy.
        double radius = entry.DoorRadius;
        double reach = radius + Math.Max(1e-3, radius * 1e-6);
        var diskBounds = new Bounds(entry.Centre.X - reach, entry.Centre.Y - reach, entry.Centre.X + reach, entry.Centre.Y + reach);
        var bounds = Intersection(entry.Bounds, diskBounds);
        return bounds.MinX <= bounds.MaxX && bounds.MinZ <= bounds.MaxZ ? bounds : entry.Bounds;
    }

    static Bounds Intersection(Bounds a, Bounds b) => new(Math.Max(a.MinX, b.MinX), Math.Max(a.MinZ, b.MinZ),
        Math.Min(a.MaxX, b.MaxX), Math.Min(a.MaxZ, b.MaxZ));
}
