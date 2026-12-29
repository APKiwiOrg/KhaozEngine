using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>What one step changed, each thing as it was and as the step left it. It works in both directions and never changes.</summary>
internal sealed class TileWorldChange
{
    internal required TileWorldDocument Document { get; init; }
    internal required TileRegionChange[] Regions { get; init; }
    /// <summary>Objects and markers of the whole world. One that moved to another region is one row.</summary>
    internal TileItemChange<TileObjectValues>[] Objects { get; init; } = [];
    internal TileItemChange<TileMarkerValues>[] Markers { get; init; } = [];
    internal TileItemGroup<TileObjectValues>[] ObjectGroups { get; init; } = [];
    internal TileItemGroup<TileMarkerValues>[] MarkerGroups { get; init; } = [];
    /// <summary>Null when the step left everything beside the regions alone.</summary>
    internal TilePartsChange? Parts { get; init; }
    /// <summary>Where collision and drawing can have changed. An object counts with its whole region, because only a catalog knows its size.</summary>
    internal required IReadOnlyList<TileChangedArea> RecordedAreas { get; init; }
    internal bool HasChanges => Regions.Length != 0 || Objects.Length != 0 || Markers.Length != 0 ||
        ObjectGroups.Length != 0 || MarkerGroups.Length != 0 || Parts is not null;

    /// <summary>Includes floors that followed the ground at recording or follow it now.</summary>
    internal IReadOnlyList<TileChangedArea> Areas(TileWorldDocument document)
    {
        List<TileChangedArea>? areas = null;
        if (Parts is { } parts && TileChangeParts.AffectsAreas(parts))
            foreach (var loaded in document.LoadedRegions)
                for (int plane = 0; plane < loaded.Planes.Length; plane++)
                {
                    var area = new TileChangedArea(TileChangeRecorder.RegionArea(loaded.Coord), plane, false);
                    if (!HasRecordedArea(area)) (areas ??= new(RecordedAreas)).Add(area);
                }
        foreach (var region in Regions)
        {
            var current = document.GetRegion(region.Coord);
            if (current is null || current.Planes.Length <= 1) continue;
            foreach (var layer in region.Layers)
            {
                if (layer.Plane != 0 || layer.Layer != 0) continue;
                var rect = TileChangeRecorder.HeightArea(TileLayerRecorder.Area(region.Coord, layer.Tiles));
                for (int plane = 1; plane < current.Planes.Length; plane++)
                {
                    var area = new TileChangedArea(rect, plane, false);
                    if (current.Plane(plane).Heights is not null || HasRecordedArea(area)) continue;
                    (areas ??= new(RecordedAreas)).Add(area);
                }
            }
        }
        return areas ?? RecordedAreas;
    }

    private bool HasRecordedArea(TileChangedArea area)
    {
        for (int i = 0; i < RecordedAreas.Count; i++)
            if (RecordedAreas[i] == area) return true;
        return false;
    }

    /// <summary>Checks that each thing stands as the step left it, and then puts each back as it was before. Runs inside a step.</summary>
    internal void Undo(TileWorldDocument document) => TileChangeReplay.Run(this, document, forward: false);

    /// <summary>The same the other way: from before the step to what it left, with the same ids.</summary>
    internal void Redo(TileWorldDocument document) => TileChangeReplay.Run(this, document, forward: true);

    internal bool MatchesAfter(TileWorldDocument document)
    {
        try
        {
            TileChangeReplay.CheckAfter(this, document);
            return true;
        }
        catch (TileWorldException error) when (error.Reason == TileWorldRefusal.EditConflict)
        {
            return false;
        }
    }
}

/// <summary>One changed area. With <c>Objects</c> the reader adds the largest footprint of its catalogs on every side.</summary>
internal readonly record struct TileChangedArea(TileRect Rect, int Plane, bool Objects);

/// <summary>One region. One that came or went is held as a whole, one that changed by its tiles.</summary>
internal sealed class TileRegionChange
{
    internal required RegionCoord Coord { get; init; }
    /// <summary>The whole region before a step that deleted it, and the instance, which comes back itself.</summary>
    internal (TileRegion Region, TileRegionMark Content)? Gone { get; init; }
    /// <summary>The whole region after a step that made it.</summary>
    internal TileRegionMark? Made { get; init; }
    internal TileLayerChange[] Layers { get; init; } = [];
}

/// <summary>The tiles of one layer whose value changed. A layer that is absent counts with what the world reads there.</summary>
internal sealed record TileLayerChange(int Plane, int Layer, ushort[] Tiles, ushort[] Before, ushort[] After)
{
    /// <summary>For heights above the ground: whether the floor was fixed before the step and after it. It has to stand so when the row is replayed.</summary>
    internal (bool Before, bool After) Fixed { get; init; }
    /// <summary>The whole layer after a step that made it. While the layer has these values, only this step stands in it.</summary>
    internal TileNativeBlock? Made { get; init; }
    /// <summary>For heights above the ground: the whole layer before a step that removed it. A fixed floor that follows the ground again
    /// changed at every corner.</summary>
    internal TileNativeBlock? Removed { get; init; }
}

/// <summary>One object or marker in regions that stay, with the region whose list it stood in and stands in. Without <c>Before</c> it came, without <c>After</c> it went.</summary>
internal sealed record TileItemChange<TValues>(TValues? Before, RegionCoord? RegionBefore, int IndexBefore, TValues? After, RegionCoord? RegionAfter,
    int IndexAfter) where TValues : class;

internal sealed record TileItemGroup<TValue>(RegionCoord Region, TValue[] Before, TValue[] After) where TValue : class;

/// <summary>The header, the foliage layers and the clearance, each as before and as the step left it.</summary>
internal sealed record TilePartsChange(TileHeaderValues Before, TileHeaderValues After, TileFoliageLayer[] FoliageBefore, TileFoliageLayer[] FoliageAfter,
    TileClearanceSettings? ClearanceBefore, TileClearanceSettings? ClearanceAfter);

/// <summary>The header without the next object id, which never goes back.</summary>
internal sealed record TileHeaderValues(string Id, string DisplayName, float TileSize, int PlaneCount, float PlaneHeight, string[] CatalogPaths);
