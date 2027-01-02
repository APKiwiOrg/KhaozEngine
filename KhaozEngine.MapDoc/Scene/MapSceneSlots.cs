using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>The patches that the views of a scene ask for by their slots, where something is moved or where <paramref name="built"/>, the footprints of buildings, end at ground of the map.
/// Their ground may lie beside each window, so no search finds them.</summary>
internal sealed class MapSceneSlots(MapSceneData data, MapSceneWindows windows, IEnumerable<string> declared, IEnumerable<MapSpaceFootprint> built)
{
    readonly Queue<string> _floors = new(declared.Order(StringComparer.Ordinal));
    readonly Queue<MapSpaceFootprint> _built = new(built.OrderBy(f => f.Id, StringComparer.Ordinal));
    readonly Queue<MapSurfacePatch> _patches = new();
    readonly Queue<MapPatchKey> _asked = new();

    internal void Known(MapSurfaceRef surface) => _floors.Enqueue(surface.Id);
    internal void Known(MapSurfacePatch patch) => _patches.Enqueue(patch);

    /// <summary>The next patch that a view asks for and that the scene has never read, or null when nothing that the scene knows leads to another one.</summary>
    internal MapPatchKey? Next(Func<MapPatchKey, bool> read)
    {
        while (true)
        {
            while (_asked.TryDequeue(out MapPatchKey key))
                if (!read(key)) return key;
            if (_floors.TryDequeue(out string? floor)) Ask(Under(floor));
            else if (_built.TryDequeue(out MapSpaceFootprint? footprint)) Ask(Bounds(footprint, Lattice(footprint.Lattice.SurfaceId), OfTheMap));
            else if (_patches.TryDequeue(out MapSurfacePatch? patch)) Ask(patch.Records.OfType<MapSpaceFootprint>().SelectMany(Bounds));
            else return null;
        }

        void Ask(IEnumerable<MapPatchKey> keys)
        {
            foreach (MapPatchKey key in keys.Where(k => !read(k))) _asked.Enqueue(key);
        }
    }

    IEnumerable<MapPatchKey> Under(string floor) => data.NativeRefs[floor].Role == MapSurfaceRole.SupportFloor && Moved(floor) ? In(floor, windows.Places) : [];

    IEnumerable<MapPatchKey> Bounds(MapSpaceFootprint footprint)
    {
        var lattice = OnTheMap(footprint.Lattice.SurfaceId);
        // The search for the patch of a footprint has read its floor and its ceiling where nothing is moved.
        return Bounds(footprint, lattice, id => lattice.Pose is not null || Moved(id));
    }

    IEnumerable<MapPatchKey> Bounds(MapSpaceFootprint footprint, (MapLatticeFrame Frame, MapResourceTransform? Pose) lattice, Func<string, bool> counts)
    {
        string[] asked = [.. new[] { footprint.Lower.SurfaceId, footprint.Upper.SurfaceId }.OfType<string>().Where(counts)];
        if (asked.Length == 0 || !windows.Touch(MapEffectiveGeometry.Bounds(Corners(footprint.SlotCells).SelectMany(Cell)))) return [];
        MapExactRect[] places = [.. footprint.SlotCells.Select(c => MapEffectiveGeometry.Bounds(Cell(c))).Where(windows.Touch)];
        return asked.SelectMany(id => In(id, places));

        IReadOnlyList<MapExactXz> Cell(int cell) => MapEffectiveGeometry.CellPolygon(lattice.Frame, lattice.Pose, footprint.Lattice, cell);
    }

    bool OfTheMap(string surface) => data.NativeRefs.ContainsKey(surface);

    (MapLatticeFrame Frame, MapResourceTransform? Pose) OnTheMap(string surface) => (windows.Frame(surface), windows.Kernel(MapPrefabChildKind.Surface, surface));

    (MapLatticeFrame Frame, MapResourceTransform? Pose) Lattice(string surface)
    {
        if (OfTheMap(surface)) return OnTheMap(surface);
        var building = MapEffectiveResolutionKernel.Enumerate(data.Owners[data.Producing[new("Surface", surface)]].Input, data.Assets, metadataOnly: true);
        return (building.Children.OfType<MapPrefabSurfaceChild>().Single(s => s.Surface.Id == surface).Surface.Frame,
            new(building.Transforms[MapEffectiveContext.Key(MapPrefabChildKind.Surface, surface)]));
    }

    /// <summary>The corners of the smallest box around the cells. A corner of the slot itself can lie where no exact value does.</summary>
    static int[] Corners(IReadOnlyList<int> cells)
    {
        const int Side = MapPatchKey.SlotCells;
        int west = cells.Min(c => c % Side), east = cells.Max(c => c % Side), first = cells.Min(c => c / Side) * Side, last = cells.Max(c => c / Side) * Side;
        return [first + west, first + east, last + west, last + east];
    }

    bool Moved(string surface) => windows.Kernel(MapPrefabChildKind.Surface, surface) is not null;

    IEnumerable<MapPatchKey> In(string surface, IEnumerable<MapExactRect> places)
    {
        var (frame, pose) = (windows.Frame(surface), windows.Kernel(MapPrefabChildKind.Surface, surface));
        MapSlotRect[] slots = [.. places.Select(p => MapSurfaceRanges.Slots(MapEffectiveGeometry.CellRange(frame, pose, new(p.MinX, p.MinZ), new(p.MaxX, p.MaxZ)))).Distinct()];
        return data.NativeBySurface.GetValueOrDefault(surface, []).Select(p => p.Key).Where(key => Array.Exists(slots, s => s.Contains(key.SlotX, key.SlotZ)));
    }
}
