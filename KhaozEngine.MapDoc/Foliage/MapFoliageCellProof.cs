using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Foliage;

internal enum MapFoliageCellCheck : byte
{
    Unchecked, Constant, Room, OtherLattice, Footprint, Faces, Height, Scope, ExactResult,
}

/// <summary>Proves that a successful exact selection has the same foliage projection throughout a unit cell.</summary>
internal sealed class MapFoliageCellProof
{
    readonly MapPreparedSupport _support;
    readonly MapBoundFaceContext _context;
    readonly MapFoliageSupportGrid _grid;
    readonly MapSupportBindingKind _kind;
    readonly MapExactRect _window;
    readonly MapExactValue _reference, _low, _high;
    readonly MapExactRect[] _rooms, _otherReads;
    readonly MapSurfaceRef[] _alignedFloors;
    readonly MapSpaceFootprint[] _alignedFootprints;

    MapFoliageCellProof(MapPreparedSupport support, MapBoundFaceContext context, MapFoliageSupportGrid grid, MapSupportBinding binding,
        MapExactRect window, MapSurfaceRef[] latticeSurfaces)
    {
        _support = support;
        _context = context;
        _grid = grid;
        _kind = binding.Kind;
        var scope = support.View.Scope.WorldRectangle();
        // The shared context has already prepared every possible cell demand inside the preparation window.
        _window = new(MapSpaceGeometry.Max(scope.MinX, window.MinX), MapSpaceGeometry.Max(scope.MinZ, window.MinZ),
            MapSpaceGeometry.Min(scope.MaxX, window.MaxX), MapSpaceGeometry.Min(scope.MaxZ, window.MaxZ));
        _reference = MapExactValue.FromSingle(binding.ReferenceY ?? 0);
        if (binding.Kind == MapSupportBindingKind.Space)
        {
            _low = _reference.Subtract(MapExactValue.FromSingle(binding.SearchBelow ?? 0));
            _high = _reference.Add(MapExactValue.FromSingle(binding.SearchAbove ?? 0));
        }
        _rooms = support.Records.OfType<MapPrismDomain>().Select(r => MapFoliageCellGeometry.RoomBounds(support.View, r)).ToArray();

        var floors = new List<MapSurfaceRef>();
        var footprints = new List<MapSpaceFootprint>();
        var otherReads = new List<MapExactRect>();
        var view = support.View;
        foreach (var surface in latticeSurfaces)
        {
            var pose = view.EffectiveContext?.Transform(MapPrefabChildKind.Surface, surface.Id);
            var onSurface = support.Footprints.Where(f => f.Lattice.SurfaceId == surface.Id);
            bool aligned = pose is null && surface.Frame.CellUnitMetres == grid.Surface.Frame.CellUnitMetres &&
                surface.Frame.RowDirection == grid.Surface.Frame.RowDirection;
            if (aligned)
            {
                if (surface.Role == MapSurfaceRole.SupportFloor) floors.Add(surface);
                footprints.AddRange(onSurface);
                continue;
            }

            MapCellRect possible = MapEffectiveGeometry.CellRange(view, surface.Id,
                new(_window.MinX, _window.MinZ), new(_window.MaxX, _window.MaxZ));
            MapFoliageCellGeometry.CheckPose(surface.Frame, pose!, possible);
            if (surface.Role == MapSurfaceRole.SupportFloor)
                foreach (var row in view.Witness.Present)
                    if (row.Key.SurfaceId == surface.Id &&
                        MapFoliageCellGeometry.SlotBounds(surface.Frame, pose!, row.Key, context.PhysicalCells(row.Key)) is { } patchBounds)
                        otherReads.Add(patchBounds);
            foreach (var footprint in onSurface)
                if (MapFoliageCellGeometry.SlotBounds(surface.Frame, pose!, footprint.Lattice, footprint.SlotCells) is { } footprintBounds)
                    otherReads.Add(footprintBounds);
        }
        _alignedFloors = floors.ToArray();
        _alignedFootprints = footprints.ToArray();
        _otherReads = otherReads.ToArray();
    }

    internal static MapFoliageCellProof? Create(MapPreparedSupport support, MapBoundFaceContext context,
        MapFoliageSupportGrid grid, MapSupportBinding binding, MapExactRect window)
    {
        if (grid.Kernel is not null || grid.Surface.Frame.CellUnitMetres != new MapRational(1, 1) ||
            support.View.Surfaces.Any(s => s.IndoorSpan is not null) ||
            support.Records.Any(r => r is MapHorizontalOpening or MapCavePortal or MapVerticalLink) ||
            binding.Kind == MapSupportBindingKind.Space && support.Seams.Length != 0 ||
            support.View.Witness.Unavailable.Count != 0)
            return null;

        try
        {
            var surfaces = support.SupportFloors.Concat(support.Footprints
                .Select(f => MapSpaceGeometry.Surface(support.View, f.Lattice.SurfaceId))).Distinct().ToArray();
            // Dividing a binary32 point by a different unposed unit can itself refuse.
            if (surfaces.Any(s => (s.Frame.CellUnitMetres != grid.Surface.Frame.CellUnitMetres ||
                s.Frame.RowDirection != grid.Surface.Frame.RowDirection) &&
                support.View.EffectiveContext?.Transform(MapPrefabChildKind.Surface, s.Id) is null))
                return null;
            return new(support, context, grid, binding, window, surfaces);
        }
        catch (Exception error) when (error is MapExactOverflowException or OverflowException or MapDocumentException or ArgumentException)
        { return null; }
    }

    internal MapFoliageCellCheck Check(long x, long z, MapFoliageSupportCell cell)
    {
        if (cell.Fallback) return MapFoliageCellCheck.Faces;
        var area = MapFoliageCellGeometry.UnitCell(_grid.Surface.Frame.RowDirection, x, z);
        if (area.MinX.CompareTo(_window.MinX) < 0 || area.MaxX.CompareTo(_window.MaxX) > 0 ||
            area.MinZ.CompareTo(_window.MinZ) < 0 || area.MaxZ.CompareTo(_window.MaxZ) > 0)
            return MapFoliageCellCheck.Scope;
        foreach (var room in _rooms)
            if (room.Touches(area)) return MapFoliageCellCheck.Room;
        foreach (var read in _otherReads)
            if (read.Touches(area)) return MapFoliageCellCheck.OtherLattice;

        MapSpaceFootprint? footprint = null;
        foreach (var f in _alignedFootprints)
        {
            if (MapPatchKey.ForCell(f.Lattice.SurfaceId, x, z) != f.Lattice || !f.SlotCells.Contains(cell.SlotCell)) continue;
            if (footprint is not null || f.Lower.Kind is not (MapBoundKind.SupportFloor or MapBoundKind.LegacyExteriorV1) ||
                f.Lower.SurfaceId != _grid.Surface.Id || f.Lower.Opening is not null || f.Upper.Kind != MapBoundKind.OpenTop)
                return MapFoliageCellCheck.Footprint;
            footprint = f;
        }
        if (footprint is null && _kind == MapSupportBindingKind.Space) return MapFoliageCellCheck.Footprint;

        foreach (var floor in _alignedFloors)
        {
            if (floor == _grid.Surface) continue;
            MapPatchKey patch = MapPatchKey.ForCell(floor.Id, x, z);
            if (_support.View.TryAcquiredPatch(patch, out var acquired, out _) && acquired is not null &&
                _context.Faces(new(patch, cell.SlotCell)).Count != 0)
                return MapFoliageCellCheck.Faces;
        }
        var faces = _context.Faces(new(cell.Key, cell.SlotCell));
        if (!MapFoliageCellGeometry.TryHeightRange(faces, area, _grid.Surface.Frame.HeightUnitMetres.Denominator, out var min, out var max))
            return MapFoliageCellCheck.Faces;
        if (footprint is not null && min != max && _reference.CompareTo(min) >= 0 && _reference.CompareTo(max) <= 0)
            return MapFoliageCellCheck.Height;
        if (_kind == MapSupportBindingKind.Space && (min.CompareTo(_low) <= 0 || max.CompareTo(_high) >= 0 ||
            faces.Any(f => _context.CompiledFace(f.Key).Normal.Y <= 0)))
            return MapFoliageCellCheck.Height;
        if (_rooms.Length != 0 && (_support.View.Scope.MinY is { } low && min.CompareTo(MapExactValue.FromSingle(low)) < 0 ||
            _support.View.Scope.MaxY is { } high && max.CompareTo(MapExactValue.FromSingle(high)) > 0))
            return MapFoliageCellCheck.Scope;
        return MapFoliageCellCheck.Constant;
    }
}
