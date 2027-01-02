using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>Chooses the ground to compile for a window: all that it draws, and of the rest only what its soft paint edges are made from.</summary>
internal sealed class MapTerrainNeighbours
{
    readonly MapScopedSurfaces _view;
    readonly HashSet<ushort> _soft;
    readonly HashSet<MapPatchKey> _seamed;
    readonly HashSet<string> _overpainted;

    internal MapTerrainNeighbours(MapScopedScene scene, MapSurfaceSet held)
    {
        _view = scene.SurfaceView;
        _seamed = MapSpaceGeometry.Records(_view).OfType<MapSurfaceSeam>().SelectMany(s => new[] { s.First.Patch, s.Second.Patch }).ToHashSet();
        var overrides = held.Refs.Where(s => s.Role == MapSurfaceRole.PaintOverride).ToArray();
        _overpainted = overrides.Select(s => s.PaintTargetSurfaceId!).ToHashSet(StringComparer.Ordinal);
        var drawn = held.Patches.Values.Where(p => _view.Meets(p.Key) && !overrides.Any(s => s.Id == p.Key.SurfaceId)).ToArray();
        var surfaces = drawn.Select(p => p.Key.SurfaceId).ToHashSet(StringComparer.Ordinal);
        // A paint override that covers only part of a face arrives as paint regions of that face.
        var whole = overrides.Where(s => surfaces.Contains(s.PaintTargetSurfaceId!) && _view.EffectiveContext?.IsPartialPaint(s) != true).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var paints = _view.Witness.Present.Where(p => whole.Contains(p.Key.SurfaceId)).Select(p => _view.TryAcquiredPatch(p.Key, out var patch, out _) ? patch : null).OfType<MapSurfacePatch>();
        var regions = scene.PaintRegions.Values.SelectMany(p => p.Regions).Where(r => r.Face.Patch is { } patch && _view.Meets(patch) && MapTerrainMesh.IsFeather(r.Material));
        _soft = drawn.Concat(paints).SelectMany(Soft).Concat(regions.Select(r => r.Material.Overlay)).ToHashSet();
    }

    static IEnumerable<ushort> Soft(MapSurfacePatch patch) => patch.Cells.Where((cell, i) =>
        cell.Flags.HasFlag(MapCellFlags.FeatherOverlay) && cell.Overlay != 0 && cell.Underlay != 0 && cell.Underlay != cell.Overlay &&
        patch.IsPresent(i % patch.Width, i / patch.Width)).Select(c => c.Overlay);

    /// <summary>A soft edge is the outline of all ground that shows its paint, and the distance to an outline changes in its last
    /// bit with the length of the outline. The rim is what joins the patches of one surface. Null leaves the patch out.</summary>
    internal MapSlotCellMask? Cells(MapSurfacePatch patch) =>
        _view.Meets(patch.Key) ? MapSlotCellMask.All : _soft.Count == 0 ? null
        : _seamed.Contains(patch.Key) || _overpainted.Contains(patch.Key.SurfaceId) ? MapSlotCellMask.All : MapSlotCellMask.Of(
            from z in Enumerable.Range(0, patch.Depth)
            from x in Enumerable.Range(0, patch.Width)
            let cell = patch.Cells[z * patch.Width + x]
            where x == 0 || z == 0 || x == patch.Width - 1 || z == patch.Depth - 1 || _soft.Contains(cell.Overlay != 0 ? cell.Overlay : cell.Underlay)
            select (patch.CellMinZ + z) * MapPatchKey.SlotCells + patch.CellMinX + x);
}
