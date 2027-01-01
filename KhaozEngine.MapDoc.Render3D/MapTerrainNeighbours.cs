using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>Chooses the cells of read but undrawn ground that can still change a soft paint edge in the window.</summary>
internal sealed class MapTerrainNeighbours
{
    readonly record struct Box(double MinX, double MinZ, double MaxX, double MaxZ);
    readonly MapScopedSurfaces _view;
    readonly HashSet<MapPatchKey> _seamed = [];
    readonly HashSet<string> _joined = new(StringComparer.Ordinal), _overpainted;
    readonly (string Surface, Box Box)[] _drawn;

    internal MapTerrainNeighbours(MapScopedSurfaces view, MapSurfaceSet held)
    {
        _view = view;
        _overpainted = held.Refs.Where(s => s.Role == MapSurfaceRole.PaintOverride).Select(s => s.PaintTargetSurfaceId!).ToHashSet(StringComparer.Ordinal);
        foreach (var seam in MapSpaceGeometry.Records(_view).OfType<MapSurfaceSeam>())
            foreach (var patch in new[] { seam.First.Patch, seam.Second.Patch })
            { _seamed.Add(patch); _joined.Add(patch.SurfaceId); }
        _drawn = held.Patches.Values.Where(p => _joined.Contains(p.Key.SurfaceId) && _view.Meets(p.Key))
            .Select(p => (p.Key.SurfaceId, Bounds(p))).ToArray();
    }

    /// <summary>Patches of one surface meet only at their rims. A seam also lets surfaces above each other share an edge.</summary>
    internal MapSlotCellMask Cells(MapSurfaceRef surface, MapSurfacePatch patch)
    {
        if (_seamed.Contains(patch.Key)) return MapSlotCellMask.All;
        if (_joined.Contains(surface.Id) && Bounds(patch) is var box && _drawn.Any(d => d.Surface != surface.Id && Near(d.Box, box)))
            return MapSlotCellMask.All;
        // The distance to a slanted edge changes in its last bit with the length of that edge. A slanted edge lies in cut
        // cells, in an override, or anywhere on a turned surface.
        var pose = _view.EffectiveContext?.Transform(MapPrefabChildKind.Surface, surface.Id)?.Transform;
        if (_overpainted.Contains(surface.Id) || pose is { YawRadians: not 0 }) return MapSlotCellMask.All;
        double cell = surface.Frame.CellUnitMetres.Exact().ToDouble() * (pose?.Scale ?? 1);
        return RimAndCuts(patch, Math.Max(1, (int)Math.Min(MapPatchKey.SlotCells, Math.Ceiling(MapTerrainFeatherIndex.Reach / cell))));
    }

    static MapSlotCellMask RimAndCuts(MapSurfacePatch patch, int depth) => MapSlotCellMask.Of(
        from z in Enumerable.Range(0, patch.Depth)
        from x in Enumerable.Range(0, patch.Width)
        where x < depth || z < depth || x >= patch.Width - depth || z >= patch.Depth - depth ||
            patch.Cells[z * patch.Width + x] is { Overlay: not 0, Cut: not MapOverlayCut.Full }
        select (patch.CellMinZ + z) * MapPatchKey.SlotCells + patch.CellMinX + x);

    static bool Near(Box a, Box b) =>
        a.MinX - MapTerrainFeatherIndex.Reach <= b.MaxX && b.MinX - MapTerrainFeatherIndex.Reach <= a.MaxX &&
        a.MinZ - MapTerrainFeatherIndex.Reach <= b.MaxZ && b.MinZ - MapTerrainFeatherIndex.Reach <= a.MaxZ;

    Box Bounds(MapSurfacePatch patch)
    {
        var corners = new[] { (0, 0), (patch.Width, 0), (0, patch.Depth), (patch.Width, patch.Depth) }
            .Select(c => MapEffectiveGeometry.Vertex(_view, new(patch.Key.SurfaceId, patch.CornerAddress(c.Item1, c.Item2)))).ToArray();
        return new(corners.Min(c => c.X.ToDouble()), corners.Min(c => c.Z.ToDouble()), corners.Max(c => c.X.ToDouble()), corners.Max(c => c.Z.ToDouble()));
    }
}
