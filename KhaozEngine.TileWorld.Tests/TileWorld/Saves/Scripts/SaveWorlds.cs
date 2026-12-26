using System;
using System.Linq;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>The worlds that the scripts save, the same bytes on every machine and every engine.</summary>
internal static class SaveWorlds
{
    /// <summary>Shapes with every footprint and collision that an edit can meet. They are never saved.</summary>
    public static TileWorldCatalogs Catalogs() => TileWorldCatalogs.LoadJson("""
        {
          "materials": [
            { "id": 1, "name": "grass", "color": "#40a040" }, { "id": 2, "name": "stone", "color": "#808080" },
            { "id": 3, "name": "sand", "color": "#e0d080" }, { "id": 4, "name": "water", "color": "#2040c0", "kind": "Water" },
            { "id": 5, "name": "wood", "color": "#805020" }
          ],
          "archetypes": [
            { "id": "crate", "name": "crate", "meshRef": "crate.glb", "collisionKind": "Solid" },
            { "id": "hall", "name": "hall", "meshRef": "hall.glb", "sizeX": 2, "sizeZ": 3, "collisionKind": "Solid" },
            { "id": "beam", "name": "beam", "meshRef": "beam.glb", "sizeX": 3, "sizeZ": 1 },
            { "id": "wall", "name": "wall", "meshRef": "wall.glb", "collisionKind": "Wall" },
            { "id": "corner", "name": "corner", "meshRef": "corner.glb", "collisionKind": "WallCorner" },
            { "id": "fence", "name": "fence", "meshRef": "fence.glb", "collisionKind": "Diagonal" }
          ]
        }
        """, "saves");

    public static readonly string[] Shapes = ["beam", "corner", "crate", "fence", "hall", "wall"];

    /// <summary>One region that a person can read, with a row of every kind the format has.</summary>
    public static TileWorldDocument Small()
    {
        var doc = new TileWorldDocument { Id = "small", DisplayName = "A small world", PlaneCount = 2, PlaneHeight = 2.5f };
        doc.CatalogPaths.Add("catalogs/ground.json");
        TileRegion region = doc.GetOrCreateRegion(new RegionCoord(0, -1));
        doc.SetSettings(3, -64, 0, TileSettings.Blocked);
        doc.SetSettings(4, -64, 0, TileSettings.Indoors | TileSettings.NoDraw);
        doc.AddObject("crate", 5, -60, 0, 1, ["loot", "tier \"2\""]);
        doc.AddObject("wall", 4, -60, 0, 0);
        doc.SetMarker("spawn", 8, -8, 0, ["start"]);
        doc.SetMarker("bell tower", 9, -8, 1);
        doc.SetFoliageLayer(Foliage("grass"));
        doc.SetClearance(Clearance());
        region.Trim();
        return doc;
    }

    public static TilePrefab SmallPrefab() => TilePrefabs.Extract(Small(), Catalogs(), new TileRect(3, -61, 4, 3), 0, 1, name: "corner");

    /// <summary>Regions with random tiles, objects and markers. Each call with the same seed gives the same world.</summary>
    public static TileWorldDocument Generated(ulong seed, int planes, params RegionCoord[] regions)
    {
        var dice = new SaveDice(seed);
        var doc = new TileWorldDocument { Id = "generated", DisplayName = "Generated", PlaneCount = planes, TileSize = 1.5f, PlaneHeight = 3.25f };
        doc.CatalogPaths.Add("catalogs/ground.json");
        doc.CatalogPaths.Add("catalogs/things.json");
        foreach (RegionCoord coord in regions)
        {
            TileRegion region = doc.GetOrCreateRegion(coord);
            for (int plane = 0; plane < planes; plane++) FillPlane(region.Plane(plane), plane, dice);
            for (int i = 0; i < 6; i++)
                doc.AddObject(Shapes[dice.Next(Shapes.Length)], coord.OriginX + dice.Next(64), coord.OriginZ + dice.Next(64), dice.Next(planes), dice.Next(4),
                    dice.OneIn(2) ? [$"tag {dice.Next(9)}"] : null);
            for (int i = 0; i < 2; i++)
                doc.SetMarker($"marker {coord.Rx} {coord.Rz} {i}", coord.OriginX + dice.Next(64), coord.OriginZ + dice.Next(64), dice.Next(planes), dice.OneIn(2) ? ["spot"] : null);
        }
        doc.SetFoliageLayer(Foliage("grass"));
        doc.SetClearance(Clearance());
        return doc;
    }

    static void FillPlane(TilePlaneData plane, int index, SaveDice dice)
    {
        int[] tiles = [.. Enumerable.Range(0, TileRegion.TileCount)];
        if (index == 0 || dice.OneIn(2)) plane.Heights = [.. tiles.Select(_ => (short)dice.Next(-300, 300))];
        if (index == 0 || dice.OneIn(2)) plane.Underlay = [.. tiles.Select(_ => (ushort)dice.Next(6))];
        if (dice.OneIn(2)) plane.Overlay = [.. tiles.Select(_ => (ushort)(dice.OneIn(8) ? dice.Next(1, 6) : 0))];
        if (dice.OneIn(2)) plane.OverlayShape = [.. tiles.Select(_ => (byte)dice.Next(4))];
        if (dice.OneIn(2)) plane.OverlayRotation = [.. tiles.Select(_ => (byte)dice.Next(4))];
        if (dice.OneIn(2)) plane.Settings = [.. tiles.Select(_ => (byte)dice.Next(32))];
    }

    public static TileFoliageLayer Foliage(string id, int plane = 0, byte first = 7) => new(id, plane, -3.5f, 2f, 0.5f, 4, 3,
        [first, 0, 255, 128, 1, 2, 3, 4, 5, 6, 7, 8], 42, 0.75f, 0.8f, 1.25f, -0.05f,
        [new TileFoliageArchetype("tuft", 1f), new TileFoliageArchetype("fern", 0.1f)], [3, 1, 3], doorClearance: 1.5f, edgeFade: 0.25f);

    public static TileClearanceSettings Clearance() => new("meshes/world", 0.05f, "waived",
        [new TileClearanceRule("doors stay free", ["door"], ["wall", "crate"], 0.02f), new TileClearanceRule("paths", ["path"], ["tree"])]);
}
