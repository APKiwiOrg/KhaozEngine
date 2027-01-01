using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>Chooses the cells of read but undrawn ground that the soft paint edges in the window are made from.</summary>
internal sealed class MapTerrainNeighbours
{
    readonly HashSet<ushort> _soft;
    readonly HashSet<MapPatchKey> _seamed;
    readonly HashSet<string> _overpainted;

    MapTerrainNeighbours(HashSet<ushort> soft, MapScopedSurfaces view, MapSurfaceSet held)
    {
        _soft = soft;
        _seamed = MapSpaceGeometry.Records(view).OfType<MapSurfaceSeam>().SelectMany(s => new[] { s.First.Patch, s.Second.Patch }).ToHashSet();
        _overpainted = held.Refs.Where(s => s.Role == MapSurfaceRole.PaintOverride).Select(s => s.PaintTargetSurfaceId!).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Null when no drawn face can have a soft edge.</summary>
    internal static MapTerrainNeighbours? Of(MapScopedScene scene, MapSurfaceSet held, IEnumerable<MapTerrainCanonicalFace> drawn)
    {
        var soft = drawn.Select(f => f.Paint).Concat(scene.PaintRegions.Values.SelectMany(p => p.Regions).Select(r => r.Material))
            .Where(MapTerrainMesh.IsFeather).Select(p => p.Overlay).ToHashSet();
        return soft.Count == 0 ? null : new(soft, scene.SurfaceView, held);
    }

    /// <summary>A soft edge is the outline of all ground that shows its paint, and the distance to an outline changes in its last
    /// bit with the length of the outline. The rim is what joins the patches of one surface.</summary>
    internal MapSlotCellMask Cells(MapSurfacePatch patch) =>
        _seamed.Contains(patch.Key) || _overpainted.Contains(patch.Key.SurfaceId) ? MapSlotCellMask.All : MapSlotCellMask.Of(
            from z in Enumerable.Range(0, patch.Depth)
            from x in Enumerable.Range(0, patch.Width)
            let cell = patch.Cells[z * patch.Width + x]
            where x == 0 || z == 0 || x == patch.Width - 1 || z == patch.Depth - 1 || _soft.Contains(cell.Overlay != 0 ? cell.Overlay : cell.Underlay)
            select (patch.CellMinZ + z) * MapPatchKey.SlotCells + patch.CellMinX + x);
}
