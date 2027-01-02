using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>Where the patches lie that lead a window to a wall over it, and what else the window needs of them.</summary>
public enum LineWay { FarPatch, FarPatchAndCeiling, SlotsBeside, LineThenCeiling }

/// <summary>A window whose ground names a space in another patch. A wall there stands on lines of a floor that a pose moves, and that floor stores a second wall.
/// The second wall stands over the window, on lines of a third floor with a pose of its own. The index of a map does not know that.</summary>
internal static class MapScenesThroughLine
{
    internal const string Over = "wall-over-the-window";
    const int West = 512;

    internal static MapSceneScope Window { get; } = MapScenesWindow.Create(West, -1, West + 1, 0);

    internal static (MapDocument Document, MapAssetClosure Assets) Build(LineWay way)
    {
        var (document, assets, _) = MapScenesBuilder.Build("shore");
        MapSurfaceSet set = document.Surfaces;
        bool beside = way == LineWay.SlotsBeside, late = way == LineWay.LineThenCeiling;
        MapSurfacePatch near = Ground(set, "way-near", West, 2), first = Ground(set, "way-first", West + (beside ? 40 : 200), 2),
            second = Ground(set, "way-second", -112, 2, MapSurfaceRole.Ceiling, 400), third = Ground(set, "way-third", late ? 5000 : -232, 2);
        List<MapStandaloneResourceTransform> moved = [Shifted(second, beside ? 704 : 640), Shifted(third, beside ? 774 : 768)];
        MapBoundRef top = way == LineWay.FarPatchAndCeiling ? new(MapBoundKind.Ceiling, second.Key.SurfaceId, null) : new(MapBoundKind.OpenTop, null, null);
        Cells(near, Space(first, "way-space", way == LineWay.FarPatchAndCeiling ? MapSpaceKind.Cave : MapSpaceKind.Exterior), near, top);
        first.Records.Add(Wall("wall-of-the-way", first, second));
        if (late)
        {
            // A window over the floors alone finds this patch only through the line of another wall, and the line lies beside the window. By then it has read the second floor for a line, and now it
            // needs that floor as a ceiling. Each floor is stored in a slot of its own, or the index would name the wall.
            MapSurfacePatch under = Ground(set, "way-under", -368, 2, MapSurfaceRole.Ceiling, 50);
            moved.Add(Shifted(under, 880));
            Lines(under, -348);
            first.Records.Add(Wall("wall-beside-the-window", first, under));
            Cells(under, Space(under, "way-cave", MapSpaceKind.Cave), near, new(MapBoundKind.Ceiling, second.Key.SurfaceId, null));
        }
        Lines(second, -112);
        second.Records.Add(Wall(Over, second, third));
        // These lines do not lie over their own ground.
        Lines(third, beside ? -262 : -256);
        document.NativeResourceTransforms = moved;
        MapScenesBuilder.Seal(document);
        return (document, assets);
    }

    /// <summary>A row of houses eight metres apart. Each house has a wall on the lines of the house before it and one on the lines of the next.</summary>
    internal static (MapDocument Document, MapAssetClosure Assets) Row(int houses, bool posed = true) => Houses(houses, 1, posed);

    /// <summary>A block with so many houses on each side, eight metres apart. Each house shares walls with the houses on all four sides.</summary>
    internal static (MapDocument Document, MapAssetClosure Assets) Block(int side) => Houses(side, side);

    static (MapDocument Document, MapAssetClosure Assets) Houses(int east, int south, bool posed = true)
    {
        var (document, assets, _) = MapScenesBuilder.Build("shore");
        (int X, int Z)[] places = [.. from z in Enumerable.Range(0, south) from x in Enumerable.Range(0, east) select (x, z)];
        var floors = places.ToDictionary(p => p, p => Ground(document.Surfaces, $"house-{p.X}-{p.Z}",
            posed ? 128 * (p.X + east * p.Z + 20) : West + 8 * p.X, 2));
        foreach (var ((x, z), floor) in floors)
        {
            Lines(floor, 64 * floor.Key.SlotX + floor.CellMinX);
            foreach (var next in new[] { (x + 1, z), (x - 1, z), (x, z + 1), (x, z - 1) })
                if (floors.TryGetValue(next, out MapSurfacePatch? other)) floor.Records.Add(Wall($"{floor.Key.SurfaceId}-to-{other.Key.SurfaceId}", floor, other));
        }
        if (posed)
            document.NativeResourceTransforms = [.. floors.Select(f => Shifted(f.Value, West + 8 * f.Key.X - 64 * f.Value.Key.SlotX, -8 * f.Key.Z))];
        MapScenesBuilder.Seal(document);
        return (document, assets);
    }

    /// <summary>A window over one house, with a limit of its own for page reads.</summary>
    internal static MapSceneScope House(int x, int z, int pages)
    {
        MapSceneScope window = MapScenesWindow.Create(West + 8 * x + .5f, -8 * z - 1.5f, West + 8 * x + 1.5f, -8 * z - .5f);
        return window with { Surfaces = window.Surfaces with { Limits = new() { MaxPageReads = pages } } };
    }

    static MapSurfacePatch Ground(MapSurfaceSet set, string id, long x, int size, MapSurfaceRole role = MapSurfaceRole.SupportFloor, int height = 0)
    {
        ushort material = set.Patches.Values.First(p => p.Key.SurfaceId == "floor").Cells[0].Underlay;
        WaterFixtures.Surface(set, id, role, WaterFixtures.Frame, x, 0, x + size, size, (_, _) => height);
        MapSurfacePatch patch = set.Patches.Values.Single(p => p.Key.SurfaceId == id);
        for (int cell = 0; cell < patch.Cells.Length; cell++) patch.Cells[cell] = patch.Cells[cell] with { Underlay = material };
        return patch;
    }

    static MapRecordRef Space(MapSurfacePatch store, string id, MapSpaceKind kind)
    {
        store.Records.Add(new MapSpaceDoc(id, kind, null, null, [], [], [], []));
        return new(id, store.Key);
    }

    static void Cells(MapSurfacePatch patch, MapRecordRef space, MapSurfacePatch floor, MapBoundRef top)
    {
        int corner = patch.CellMinZ * 64 + patch.CellMinX;
        patch.Records.Add(new MapSpaceFootprint(space.Id + "-cells", space, patch.Key, [corner, corner + 1, corner + 64, corner + 65], new(MapBoundKind.SupportFloor, floor.Key.SurfaceId, null), top));
    }

    /// <summary>A lower and an upper line, two metres long and one metre inside the slot.</summary>
    static void Lines(MapSurfacePatch patch, long x)
    {
        foreach (var (level, height) in new[] { ("low", 100), ("high", 300) })
            patch.Records.Add(new MapBoundaryChain($"{patch.Key.SurfaceId}-{level}", MapChainKind.Authored, null,
                [.. new[] { x, x + 2 }.Select(at => new MapChainVertex(new(patch.Key.SurfaceId, MapLatticeAddress.Corner(at, 1)), height))]));
    }

    static MapWallStrip Wall(string id, MapSurfacePatch store, MapSurfacePatch on) =>
        new(id, new(on.Key.SurfaceId + "-low", on.Key), new(on.Key.SurfaceId + "-high", on.Key), MapStripFacing.TwoSided, store.Cells[0].Underlay);

    static MapStandaloneResourceTransform Shifted(MapSurfacePatch floor, double east, double south = 0) =>
        new(MapPrefabChildKind.Surface, floor.Key.SurfaceId, new(east, 0, south, 0, 1), new string('a', 64));
}
