using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Markers;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.MapDoc.Prefabs;
using KhaozEngine.Tests.WorldData.MapScenes;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>An invented map in which one thing of each kind reaches over x = 0, where two regions meet.</summary>
internal static class MapFolderBorderMap
{
    internal const string OddName = "mill/\u00e4 %1";
    /// <summary>The floors that the models of two objects bring. They have no rows of their own, and only a wall names the second one.</summary>
    internal const string StageFloor = "stage/deck-support/floor", DockFloor = "dock/deck-support/floor";

    internal static (MapDocument Document, MapAssetClosure Assets) Build()
    {
        MapAssetClosure assets = PrefabFixtures.Village().Assets;
        MapDocument document = MapDocumentFile.LoadText(PrefabFixtures.FormatSixJson(false));
        document.Id = "border";
        document.TileSize = 64;
        document.Bounds = new() { MinX = -64, MinZ = -64, MaxX = 64, MaxZ = 0 };
        document.PlayableBounds = document.Bounds;
        document.NativeAssets = assets.Roots.ToList();
        document.NumericIdHighWaterMark = 100;
        document.Prefabs = new(1, 1, [], []);

        MapRecordRef outside = Ground(document);
        Quay(document);
        Hall(document, outside);
        Raft(document);
        document.Water = new();
        document.Water.Media.Add(new("brine", MapWaterMediumKind.Water, 1));
        document.Water.Bodies.Add(new("pond", 0, "brine", "pool-material", new(MapLatticeFrame.ImportedMetreCentimetre, [new(30, 27, 32, 29)], []), [outside]));
        document.Placements.AddRange([Post("post", 3.5f, -30), Post("far-post", 40, -12), Post("shed", 1, -50),
            Deck("stage", -56), Deck("dock", -47)]);
        document.BuildingIntent = new(1, [], [], [Lantern("lantern", "far-post", new(0, 0, 0))],
            [Sign("sign", 1), Sign("near-sign", -1)])
        { Storeys = [new MapStoreyDoc(1, "ground", "Ground", null)] };
        document.NativeResourceTransforms =
        [
            new(MapPrefabChildKind.Light, "lantern", new(2, 3, -12, 0, 1), new string('a', 64)),
            new(MapPrefabChildKind.Surface, "raft", new(10.1, 0, -40.3, .3, 1.2), new string('a', 64)),
        ];
        MapScenesBuilder.Seal(document);
        document = Buildings(document, assets, outside);
        document.Foliage = new(1, [Moss()]);
        return (document, assets);
    }

    static MapRecordRef Ground(MapDocument document)
    {
        var patch = PrefabFixtures.Patch("exterior", 10, 8, -600);
        var space = new MapRecordRef("exterior", patch.Key);
        patch.Records.Add(new MapSpaceDoc(space.Id, MapSpaceKind.Exterior, null, null, [], [], [], []));
        patch.Records.Add(new MapSpaceFootprint("exterior-domain", space, patch.Key,
            Enumerable.Range(0, 8).SelectMany(z => Enumerable.Range(0, 10).Select(x => z * 64 + x)).ToArray(),
            new(MapBoundKind.SupportFloor, patch.Key.SurfaceId, null), new(MapBoundKind.OpenTop, null, null)));
        Add(document, patch, MapSurfaceRole.SupportFloor, 4);
        return space;
    }

    // The seam lies on x = 0. The hole is in the western floor, and its record stands beside the seam in the eastern one.
    static void Quay(MapDocument document)
    {
        var pier = PrefabFixtures.Patch("pier", 4, 4, 0);
        pier.Key = new(pier.Key.SurfaceId, -1, 0);
        pier.CellMinX = 60;
        pier.Presence[0] &= ~(1UL << 5);
        Add(document, pier, MapSurfaceRole.SupportFloor);
        var quay = PrefabFixtures.Patch("quay", 4, 4, 0);
        MapLatticeVertex At(MapSurfacePatch patch, long z) => new(patch.Key.SurfaceId, MapLatticeAddress.Corner(0, z));
        quay.Records.Add(new MapSurfaceSeam("quay-seam", new(quay.Key, At(quay, 0), At(quay, 4)),
            new(pier.Key, At(pier, 0), At(pier, 4)), [(At(quay, 0), At(pier, 0)), (At(quay, 4), At(pier, 4))]));
        quay.Records.Add(new MapHorizontalOpening("quay-hatch", pier.Key, [1 * 64 + 61]));
        Add(document, quay, MapSurfaceRole.SupportFloor);
    }

    // Of the portal only its upper chain crosses the border.
    static void Hall(MapDocument document, MapRecordRef outside)
    {
        var ceiling = PrefabFixtures.Patch("hall-ceiling", 4, 4, 300);
        ceiling.CellMinZ = 8;
        Add(document, ceiling, MapSurfaceRole.Ceiling);
        var floor = PrefabFixtures.Patch("hall-floor", 4, 4, 0);
        floor.CellMinZ = 8;
        var room = new MapRecordRef("hall", floor.Key);
        MapRecordRef Chain(string id, string surface, long x, int height)
        {
            floor.Records.Add(new MapBoundaryChain(id, MapChainKind.Authored, null,
                [new(new(surface, MapLatticeAddress.Corner(x, 12)), height), new(new(surface, MapLatticeAddress.Corner(3, 12)), height)]));
            return new(id, floor.Key);
        }
        floor.Records.Add(new MapSpaceDoc(room.Id, MapSpaceKind.Room, outside, null, [], [], [], []));
        floor.Records.Add(new MapPrismDomain("hall-domain", 1, room, outside, "", "ground",
            new(MapLatticeFrame.ImportedMetreCentimetre, [new MapWaterRect(0, 8, 4, 12)], []), 0, 3));
        floor.Records.Add(new MapCavePortal("hall-door", room, outside,
            [new("hall-floor", MapLatticeAddress.Corner(1, 12)), new("hall-floor", MapLatticeAddress.Corner(3, 12))],
            Chain("door-bottom", "hall-floor", 1, 0), Chain("door-top", "hall-ceiling", -2, 300)));
        Add(document, floor, MapSurfaceRole.SupportFloor);
    }

    static void Raft(MapDocument document) => Add(document, PrefabFixtures.Patch("raft", 4, 4, 0), MapSurfaceRole.SupportFloor);

    // Every building stands around x = 21, so only the one part that its name says can cross the border.
    static MapDocument Buildings(MapDocument document, MapAssetClosure assets, MapRecordRef outside)
    {
        const string sill = "sill", ownSill = "prefab/wall-own/Surface/sill", farSill = "prefab/wall-far/Surface/sill", farEdge = "prefab/wall-far/Record/edge";
        var canopy = assets.GetPrefab("canopy");
        var lamp = canopy.Children.OfType<MapPrefabLightChild>().Single();
        var entry = canopy.Children.OfType<MapPrefabMarkerChild>().Single();
        MapPrefabOverride Name(string id) => PrefabFixtures.MarkerNames(canopy, id).Single();
        MapPrefabOverride floor = Added(PrefabFixtures.SurfaceChild(sill, MapSurfaceRole.SupportFloor, PrefabFixtures.Patch(sill, 1, 1, 0)));
        Place("wall-dock", -14, Name("dock"), floor, Edge(DockFloor, MapPrefabReferenceScope.World, 0, 1));
        Place("wall-far", -8, Name("far"), floor, Edge(sill, MapPrefabReferenceScope.Local, -90, 0));
        // Its strip goes from its own chain to the one of the building before, with a square between them.
        MapRecordRef own = new("edge", new(sill, 0, 0)), far = new(farEdge, new(farSill, 0, 0));
        MapPrefabOverride ownEdge = Edge(sill, MapPrefabReferenceScope.Local, 0, 0);
        Place("wall-long", -5, Name("long"), floor, ownEdge, Record(new MapWallStrip("strip", own, far, MapStripFacing.Front, 1),
            PrefabFixtures.Ref("/value/lowerChain", "edge", sill), PrefabFixtures.Ref("/value/upperChain", farEdge, farSill, MapPrefabReferenceScope.World)));
        // The other places that can name a chain outside: the lower one of a strip and the two bands of a portal.
        Place("wall-low", -53, Name("low"), floor, ownEdge, Record(new MapWallStrip("strip", far, own, MapStripFacing.Front, 1),
            PrefabFixtures.Ref("/value/lowerChain", farEdge, farSill, MapPrefabReferenceScope.World), PrefabFixtures.Ref("/value/upperChain", "edge", sill)));
        Place("gate-low", -56, Name("gate"), floor, ownEdge, Gate(far, own,
            PrefabFixtures.Ref("/value/bandBottom", farEdge, farSill, MapPrefabReferenceScope.World), PrefabFixtures.Ref("/value/bandTop", "edge", sill)));
        Place("gate-top", -11, Name("top"), floor, ownEdge, Gate(own, new("door-top", new("hall-floor", 0, 0)),
            PrefabFixtures.Ref("/value/bandBottom", "edge", sill), PrefabFixtures.Ref("/value/bandTop", "door-top", "hall-floor", MapPrefabReferenceScope.World)));
        MapPrefabOverride Gate(MapRecordRef bottom, MapRecordRef top, params object[] bands)
        {
            var hall = new MapRecordRef("hall", new("hall-floor", 0, 0));
            MapLatticeVertex At(long x) => new(sill, MapLatticeAddress.Corner(x, 0));
            return Record(new MapCavePortal("gate", hall, outside, [At(0), At(1)], bottom, top),
                [PrefabFixtures.Ref("/value/fromSpace", hall.Id, hall.Anchor.SurfaceId, MapPrefabReferenceScope.World),
                    PrefabFixtures.Ref("/value/toSpace", outside.Id, outside.Anchor.SurfaceId, MapPrefabReferenceScope.World),
                    PrefabFixtures.Surf("/value/interval/0/surfaceId", sill), PrefabFixtures.Surf("/value/interval/1/surfaceId", sill), .. bands]);
        }
        void Place(string id, float z, params MapPrefabOverride[] changes) => document = MapPrefabEdits.Prepare(document, assets,
            new MapPlacePrefab(id, "canopy", new(new(20, .25f, z), 0, 1)) { InitialOverrides = changes, ParentSpace = id == "pool" ? outside : null }).After;

        Place("wall-own", -20, Name("own"), floor, Edge(sill, MapPrefabReferenceScope.Local, -25, 0),
            Added(new MapPrefabPlacementChild(new(MapPrefabChildKind.Placement, "gate"),
                new() { Id = "gate", Kind = "gate", AssetId = "doorway", X = 1, Y = 0, Z = 1, Scale = 1 })));
        Place("wall-pier", -26, Name("pier"), floor, Edge("pier", MapPrefabReferenceScope.World, -4, 3));
        Place("wall-raft", -32, Name("raft"), floor, Edge("raft", MapPrefabReferenceScope.World, -20, 2));
        Place("wall-other", -38, Name("other"), floor, Edge(ownSill, MapPrefabReferenceScope.World, -26, 1));
        Place("lamp-post", -44, new MapPrefabReplaceOverride(lamp.Key, lamp with
        { Value = lamp.Value with { Owner = World(MapPrefabChildKind.Placement, "post"), Position = new(0, 2, 0) } }),
            new MapPrefabReplaceOverride(entry.Key, entry with
            {
                Value = entry.Value with
                { PayloadVersion = 2, HeightMode = MapMarkerHeightMode.Explicit, Name = "Guard", ArchetypeId = "guard", Position = new(-23, 1, .125f) }
            }));
        Place("pool", -29, Name("pool"), Added(new MapPrefabWaterChild(new(MapPrefabChildKind.WaterBody, "basin"),
            new("basin", 0, "brine", "pool-material", new(MapLatticeFrame.ImportedMetreCentimetre, [new(4, 1, 5, 2)], []), [outside]))
        {
            References = PrefabFixtures.Slots(new MapPrefabReferenceSlot("/value/medium", World(MapPrefabChildKind.WaterMedium, "brine")),
                PrefabFixtures.Ref("/value/covers/0", outside.Id, outside.Anchor.SurfaceId, MapPrefabReferenceScope.World))
        }));
        Place(OddName, -50, Name("odd"));
        return document;
    }

    static MapPrefabOverride Added(MapPrefabChild child) => new MapPrefabAddOverride(child.Key, child);

    static MapPrefabOverride Record(MapTopologyRecord record, params object[] slots) => Added(new MapPrefabRecordChild(
        new(MapPrefabChildKind.Record, record.Id), record, new("sill", 0, 0))
    { References = PrefabFixtures.Slots([PrefabFixtures.Anchor("sill"), .. slots]) });

    static MapPrefabOverride Edge(string surface, MapPrefabReferenceScope scope, long x, long z) => Record(
        new MapBoundaryChain("edge", MapChainKind.Authored, null,
            [new(new(surface, MapLatticeAddress.Corner(x, z)), 0), new(new(surface, MapLatticeAddress.Corner(x + 1, z)), 0)]),
        PrefabFixtures.Surf("/value/vertices/0/vertex/surfaceId", surface, scope), PrefabFixtures.Surf("/value/vertices/1/vertex/surfaceId", surface, scope));

    static void Add(MapDocument document, MapSurfacePatch patch, MapSurfaceRole role, int metres = 1)
    {
        document.Surfaces.Patches.Add(patch.Key, patch);
        document.Surfaces.Refs.Add(PrefabFixtures.Surface(patch.Key.SurfaceId, role) with
        { Frame = MapLatticeFrame.ImportedMetreCentimetre with { CellUnitMetres = new(metres, 1) } });
    }

    static MapPlacement Post(string id, float x, float z) =>
        new() { Id = id, Kind = "post", AssetId = "lantern", X = x, Y = 0, Z = z, Scale = 1 };

    static MapPlacement Deck(string id, float z) => new() { Id = id, Kind = "deck", AssetId = "deck", X = -2, Y = 0, Z = z, Scale = 1 };

    static MapLocalMarkerDoc Sign(string id, float x) => new(2, id, "Sign of " + id, new(x, 0, -58), 0, "landmark", true, [])
    { HeightMode = MapMarkerHeightMode.Support, SupportBinding = new(MapSupportBindingKind.Surface, StageFloor, null, null, null, null) };

    // Both masks belong to the floor of the stage, and one of them stands beyond the border.
    static MapFoliageLayer Moss()
    {
        MapSupportBinding ground = new(MapSupportBindingKind.Surface, "exterior", null, null, null, null);
        var area = new MapFoliageRect(0, 0, 1, 1);
        return new(1, "moss", ground, 8, -30, .25f, 32, 32, MapRowDirection.PositiveZ, 23, .5f, .8f, 1.4f, -.01f, [new("item", 1)], [1],
            [new(1, "material", MapFoliageMaterialKind.Ordinary)], new("legacy-tile", 1, 0), true, false, 0, 0, [], [],
            [new("far-mask", World(MapPrefabChildKind.Surface, StageFloor), ground, MapFoliageClearanceKind.Solid, area),
             new("near-mask", World(MapPrefabChildKind.Surface, StageFloor), ground, MapFoliageClearanceKind.Solid, area)],
            [new(World(MapPrefabChildKind.Placement, "post"), ground)], []);
    }

    static MapLocalLightDoc Lantern(string id, string owner, Vector3 position) =>
        new(1, id, World(MapPrefabChildKind.Placement, owner), position, Vector3.One, 1, 4, false);

    static MapPrefabReference World(MapPrefabChildKind kind, string id) => new(MapPrefabReferenceScope.World, kind, id);
}
