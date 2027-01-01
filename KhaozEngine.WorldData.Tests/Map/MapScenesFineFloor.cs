using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>What tells the borders of a patch apart: a float, or only a double.</summary>
public enum FineCells { Float, Double }

/// <summary>The shore with a floor of very small cells to the east. Its one patch stores the space around the outdoor space and two rooms, one over the shore and one where no ground lies.</summary>
internal static class MapScenesFineFloor
{
    internal static MapSceneScope Window => MapScenesWindow.Create(.25f, -1.75f, 82, -.1f);

    internal static (MapDocument Document, MapAssetClosure Assets) Build(FineCells cells)
    {
        int cellsPerMetre = cells == FineCells.Float ? 2_000_000 : 200_000_000;
        var (document, assets, _) = MapScenesBuilder.Build("shore");
        MapSurfaceSet set = document.Surfaces;
        long first = 96L * cellsPerMetre + 64;
        WaterFixtures.Surface(set, "fine", MapSurfaceRole.SupportFloor, WaterFixtures.Frame with { CellUnitMetres = new(1, cellsPerMetre) },
            first, 0, first + 1, 1, (_, _) => 0);
        MapSurfacePatch store = set.Patches[new("fine", first / 64, 0)], near = set.Patches[new("floor", 0, 0)];
        var world = new MapRecordRef("world", store.Key);
        int outside = near.Records.FindIndex(r => r.Id == "outside");
        near.Records[outside] = (MapSpaceDoc)near.Records[outside] with { Parent = world };
        store.Records.Add(MapScenesFarPatch.Exterior(world.Id));
        MapScenesBuilder.AddRoom(store, world, "loft", "lower-storey", new(2, 0, 3, 1), 5, 7);
        MapScenesBuilder.AddRoom(store, world, "high", "lower-storey", new(80, 0, 84, 2), 5, 7);
        MapScenesBuilder.Seal(document);
        return (document, assets);
    }
}
