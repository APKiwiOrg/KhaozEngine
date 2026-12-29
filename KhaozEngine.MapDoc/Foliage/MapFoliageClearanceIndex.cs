using System;
using System.Collections.Generic;
using Bounds = KhaozEngine.MapDoc.Foliage.MapFoliageGenerationContext.Bounds;
using Entry = KhaozEngine.MapDoc.Foliage.MapPreparedFoliageClearance.Entry;
using SpatialIndex = KhaozEngine.MapDoc.Foliage.MapFoliageGenerationContext.SpatialIndex;

namespace KhaozEngine.MapDoc.Foliage;

internal sealed class MapFoliageClearanceIndex
{
    readonly SpatialIndex _index;
    readonly int[]? _legacyLevels;

    internal MapFoliageClearanceIndex(Entry[] entries, bool exact)
    {
        HasMasks = exact;
        var bounds = new Bounds[entries.Length];
        if (!exact) _legacyLevels = new int[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            Entry entry = entries[i];
            bounds[i] = entry.Bounds;
            if (entry.Kind != MapFoliageClearanceKind.Door) HasMasks = true;
            if (_legacyLevels is null) continue;
            _legacyLevels[i] = SpatialIndex.Level(entry.Bounds);
            if (entry.Kind == MapFoliageClearanceKind.Door && entry.Target is null)
                bounds[i] = RuleDoor(entry);
        }
        _index = new(bounds);
    }

    internal bool HasMasks { get; }
    internal List<int> Masks(float x, float z) => _index.Query(new(x, z, x, z), out _);

    internal List<int> Doors(float x, float z, out long inspected)
    {
        var hits = _index.Query(new(x, z, x, z), out inspected);
        if (_legacyLevels is null) return hits;

        // A narrower door crosses fewer buckets. Overlapping doors still use the original bucket level and input rank.
        for (int i = 1; i < hits.Count; i++)
            if (VisitOrder(hits[i - 1], hits[i]) > 0)
            {
                hits.Sort(VisitOrder);
                break;
            }
        return hits;
    }

    int VisitOrder(int a, int b)
    {
        int level = _legacyLevels![a].CompareTo(_legacyLevels[b]);
        return level == 0 ? a.CompareTo(b) : level;
    }

    static Bounds RuleDoor(Entry entry)
    {
        // Include float subtraction and distance rounding before clipping to the original proxy.
        double radius = entry.DoorRadius;
        double reach = radius + Math.Max(1e-3, radius * 1e-6);
        var original = entry.Bounds;
        var bounds = new Bounds(Math.Max(original.MinX, entry.Centre.X - reach),
            Math.Max(original.MinZ, entry.Centre.Y - reach), Math.Min(original.MaxX, entry.Centre.X + reach),
            Math.Min(original.MaxZ, entry.Centre.Y + reach));
        return bounds.MinX <= bounds.MaxX && bounds.MinZ <= bounds.MaxZ ? bounds : original;
    }
}
