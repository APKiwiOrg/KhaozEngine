using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>Small maps whose floors have cells of a size with many digits. An edge or a place divided by such a size gives a fraction that does not fit, although its whole cell does.</summary>
internal static class MapScenesUnevenCells
{
    /// <summary>The cell size of a far floor and the slot of its one patch, with the sizes of whole and of plain fractions beside them.</summary>
    internal static (MapRational Cell, long Slot)[] FarFloors { get; } =
    [
        (new(1, 200000000), 1200000000), (new(33333333, 100000000), 5), (new(10000001, 10000000), 1), (new(50000001, 100000000), 3), (new(3333333, 10000000), 42),
        (new(1, 3), 5), (new(1, 1), 1), (new(1, 2), 3), (new(1, 1000), 2000), (new(1, 8), 48), (new(1, 2), 12), (new(1, 1), 6),
        (new(1, 200000000), 1575000000), (new(1, 200000000), 1600000000), (new(10000001, 10000000), -300),
    ];

    internal static MapSceneScope UnderTheLoft { get; } = MapScenesWindow.Create(2.25f, -.75f, 2.75f, -.25f);
    internal static MapSceneScope UpToJustBesideAMetre { get; } = MapScenesWindow.Create(-.5f, -.75f, 1e-7f, -.25f);
    internal static MapSceneScope InTheCave { get; } = MapScenesWindow.Create(-.5f, -.75f, .5f, -.25f);

    /// <summary>A floor of whole metres. The patch of the far one stores the room over it, so a window under that room opens the far patch too.</summary>
    internal static (MapDocument Document, MapAssetClosure Assets) Far(MapRational cell, long slot)
    {
        var (document, assets) = Empty();
        MapSurfaceSet set = document.Surfaces;
        document.BuildingIntent = new(1, [], [], [], []) { Storeys = [new(1, "storey", "Storey", null)] };
        Floor(set, "outside", MapSpaceKind.Exterior, new(1, 1), CaveFixtures.OpenTop);
        WaterFixtures.Surface(set, "far", MapSurfaceRole.SupportFloor, WaterFixtures.Frame with { CellUnitMetres = cell }, slot * 64, 0, slot * 64 + 1, 1, (_, _) => 0);
        MapSurfacePatch store = set.Patches[new("far", slot, 0)];
        MapScenesBuilder.AddRoom(store, MapScenesFarPatch.StoreWorld(set.Patches[new("floor", 0, 0)], store), "loft", "storey", new(2, 0, 3, 1), 5, 7);
        MapScenesBuilder.Seal(document);
        return (document, assets);
    }

    /// <summary>A cave whose floor and ceiling have cells of two such sizes.</summary>
    internal static (MapDocument Document, MapAssetClosure Assets) Cave()
    {
        var (document, assets) = Empty();
        WaterFixtures.Surface(document.Surfaces, "roof", MapSurfaceRole.Ceiling, WaterFixtures.Frame with { CellUnitMetres = new(2147483587, 2147483579) }, 0, 0, 8, 8, (_, _) => 300);
        Floor(document.Surfaces, "cave", MapSpaceKind.Cave, new(2147483647, 2147483629), CaveFixtures.Ceiling("roof"));
        MapScenesBuilder.Seal(document);
        return (document, assets);
    }

    static void Floor(MapSurfaceSet set, string space, MapSpaceKind kind, MapRational cell, MapBoundRef above)
    {
        MapLatticeFrame frame = WaterFixtures.Frame with { CellUnitMetres = cell };
        WaterFixtures.Surface(set, "floor", MapSurfaceRole.SupportFloor, frame, 0, 0, 4, 4, (_, _) => 0);
        WaterFixtures.Footprints(set, space, kind, frame, 0, 0, 4, 4, CaveFixtures.Floor("floor"), above, new("floor", 0, 0));
    }

    static (MapDocument Document, MapAssetClosure Assets) Empty()
    {
        var (document, assets, _) = MapScenesBuilder.Build("shore");
        (document.Surfaces, document.Water, document.Foliage, document.BuildingIntent, document.Placements) = (new(), null, null, null, []);
        return (document, assets);
    }
}
