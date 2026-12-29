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
    readonly SpatialIndex _index;
    readonly int[]? _doorRanks;
    readonly int[] _orderedDoors = [];
    readonly Bounds? _commonDoorBounds;

    internal MapFoliageClearanceIndex(Entry[] entries, bool exact)
    {
        HasMasks = exact;
        var bounds = new Bounds[entries.Length];
        var doors = new List<(int Index, int Level)>();
        for (int i = 0; i < entries.Length; i++)
        {
            Entry entry = entries[i];
            bounds[i] = entry.Bounds;
            if (entry.Kind != MapFoliageClearanceKind.Door)
            {
                HasMasks = true;
                continue;
            }
            if (exact) continue;
            doors.Add((i, SpatialIndex.Level(entry.Bounds)));
            if (entry.Target is null) bounds[i] = RuleDoor(entry);
            _commonDoorBounds = _commonDoorBounds is { } common ? Intersection(common, bounds[i]) : bounds[i];
        }

        if (!exact)
        {
            // Narrowed doors can change buckets. Their original level and input rank govern refusals.
            _orderedDoors = doors.OrderBy(door => door.Level).ThenBy(door => door.Index).Select(door => door.Index).ToArray();
            _doorRanks = new int[entries.Length];
            Array.Fill(_doorRanks, -1);
            for (int rank = 0; rank < _orderedDoors.Length; rank++) _doorRanks[_orderedDoors[rank]] = rank;
        }
        _index = new(bounds);
    }

    internal bool HasMasks { get; }
    internal List<int> Masks(float x, float z) => _index.Query(new(x, z, x, z), out _);

    internal IReadOnlyList<int> Doors(float x, float z, out long inspected)
    {
        var point = new Bounds(x, z, x, z);
        if (_doorRanks is null) return _index.Query(point, out inspected);
        inspected = 0;
        if (_orderedDoors.Length == 0) return _orderedDoors;
        if (_orderedDoors.Length >= MinDenseHits && _commonDoorBounds is { } common && common.Meets(point))
        {
            inspected = _orderedDoors.Length;
            return _orderedDoors;
        }

        var hits = _index.DoorHits(point, _doorRanks, Math.Max(MinDenseHits, _orderedDoors.Length / 4), out inspected);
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
