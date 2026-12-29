using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld;

internal static class TileEditRows
{
    internal static bool Same(TileObjectValues a, TileObjectValues b) =>
        ReferenceEquals(a, b) || (a.Id == b.Id && TileFileText.Same(a.ArchetypeId, b.ArchetypeId) &&
            a.X == b.X && a.Z == b.Z && a.Plane == b.Plane && (a.Rotation & 3) == (b.Rotation & 3) && Same(a.Tags, b.Tags));

    internal static bool Same(TileMarkerValues a, TileMarkerValues b) =>
        ReferenceEquals(a, b) || (TileFileText.Same(a.Name, b.Name) && a.X == b.X && a.Z == b.Z && a.Plane == b.Plane && Same(a.Tags, b.Tags));

    private static bool Same(TileTagValues? a, TileTagValues? b) =>
        TileFileText.SameSequence(a?.Items ?? [], b?.Items ?? []);

    internal static TileObject Create(TileObjectValues values) => new()
    {
        Id = values.Id, ArchetypeId = values.ArchetypeId, X = values.X, Z = values.Z,
        Plane = values.Plane, Rotation = values.Rotation, Tags = values.Tags?.Items,
    };

    internal static TileMarker Create(TileMarkerValues values) => new()
    {
        Name = values.Name, X = values.X, Z = values.Z, Plane = values.Plane, Tags = values.Tags?.Items,
    };

    internal static void Apply(TileObject item, TileObjectValues value)
    {
        if (item.Id != value.Id) item.Id = value.Id;
        if (item.ArchetypeId != value.ArchetypeId) item.ArchetypeId = value.ArchetypeId;
        if (item.X != value.X) item.X = value.X;
        if (item.Z != value.Z) item.Z = value.Z;
        if (item.Plane != value.Plane) item.Plane = value.Plane;
        if (item.Rotation != value.Rotation) item.Rotation = value.Rotation;
        if (!SameRawTags(item.Tags, value.Tags)) item.Tags = value.Tags?.Items;
    }

    internal static void Apply(TileMarker item, TileMarkerValues value)
    {
        if (item.Name != value.Name) item.Name = value.Name;
        if (item.X != value.X) item.X = value.X;
        if (item.Z != value.Z) item.Z = value.Z;
        if (item.Plane != value.Plane) item.Plane = value.Plane;
        if (!SameRawTags(item.Tags, value.Tags)) item.Tags = value.Tags?.Items;
    }

    private static bool SameRawTags(TileList<string>? tags, TileTagValues? values) =>
        tags is null ? values is null : values is not null && tags.Items.SequenceEqual(values.Items);

    internal static (int Plane, int Z, int X, long Id) ObjectKey(TileObject row) => (row.Plane, row.Z, row.X, row.Id);
    internal static (int Plane, int Z, int X, long Id) ObjectKey(TileObjectValues row) => (row.Plane, row.Z, row.X, row.Id);
    internal static (int Plane, int Z, int X) MarkerPosition(TileMarker row) => (row.Plane, row.Z, row.X);
    internal static (int Plane, int Z, int X) MarkerPosition(TileMarkerValues row) => (row.Plane, row.Z, row.X);
    internal static (int Plane, int Z, int X, string Name) MarkerKey(TileMarkerValues row) =>
        (row.Plane, row.Z, row.X, TileFileText.Spelling(row.Name));

    internal static TileWorldException? CompareRegion(RegionCoord key, TileRegionMark expected, TileRegionMark actual)
    {
        if (expected.Planes.Length != actual.Planes.Length) return TileEditConflicts.Region(key);
        for (int plane = 0; plane < expected.Planes.Length; plane++)
        {
            var before = expected.Planes[plane].Blocks;
            var after = actual.Planes[plane].Blocks;
            for (int layer = 0; layer < before.Length; layer++)
            {
                if (plane > 0 && layer == 0 && (before[layer] is null) != (after[layer] is null))
                    return TileEditConflicts.Layer(key, plane, layer, 0);
                if (TileLayerValues.Same(before[layer], after[layer], layer)) continue;
                for (int tile = 0; tile < TileRegion.TileCount; tile++)
                    if (TileLayerValues.Read(before[layer], layer, tile) != TileLayerValues.Read(after[layer], layer, tile))
                        return TileEditConflicts.Layer(key, plane, layer, tile);
            }
        }

        var oldObjects = expected.Objects.Values.OrderBy(ObjectKey).ToArray();
        var newObjects = actual.Objects.Values.OrderBy(ObjectKey).ToArray();
        for (int i = 0; i < Math.Max(oldObjects.Length, newObjects.Length); i++)
        {
            if (i == oldObjects.Length) return TileEditConflicts.Object(key, newObjects[i].Id);
            if (i == newObjects.Length || !Same(oldObjects[i], newObjects[i])) return TileEditConflicts.Object(key, oldObjects[i].Id);
        }

        var oldMarkers = InReplayOrder(expected.Markers.Values);
        var newMarkers = InReplayOrder(actual.Markers.Values);
        for (int i = 0; i < Math.Max(oldMarkers.Length, newMarkers.Length); i++)
        {
            if (i == oldMarkers.Length) return TileEditConflicts.Marker(key, newMarkers[i].Name);
            if (i == newMarkers.Length || !Same(oldMarkers[i], newMarkers[i])) return TileEditConflicts.Marker(key, oldMarkers[i].Name);
        }
        return null;
    }

    private static TileMarkerValues[] InReplayOrder(IEnumerable<TileMarkerValues> rows) => rows.OrderBy(MarkerPosition)
        .ThenBy(row => MarkerKey(row).Name, StringComparer.Ordinal).ThenBy(row => row.Name, StringComparer.Ordinal).ToArray();
}
