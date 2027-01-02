using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapScenes;

internal static class MapScenesBuilder
{
    internal static IReadOnlyList<string> Names { get; } = ["cave", "ledge", "river", "rooms", "shore", "stacked", "yard"];
    internal static MapResolveOptions Options { get; } = new("public-map-scenes", 1, "map-scenes/1", 2);

    internal static (MapDocument Document, MapAssetClosure Assets, IMapAssetSource Source) Build(string name)
    {
        if (name == "yard") return MapScenesYard.Build();
        MapDocument document = name switch
        {
            "cave" => Cave(),
            "ledge" => MapScenesLedge.Extend(Shore(MapScenesLedge.FarMask)),
            "river" => River(),
            "rooms" => Rooms(),
            "shore" => Shore(),
            "stacked" => Stacked(),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
        Seal(document);
        document.Id = name;
        document.TileSize = 16;
        var (roots, source) = Assets(document.Prefabs is not null);
        var assets = MapAssetClosure.Load(roots, source);
        if (document.Prefabs is { } prefabs)
        {
            string digest = assets.GetResource("house").Reference.Sha256;
            document.Prefabs = new(1, 1, prefabs.Instances.Select(i => i with { ResourceSha256 = digest }).ToArray(), []);
        }
        document.NativeAssets = roots.ToList();
        return (document, assets, source);
    }

    internal static void Seal(MapDocument document)
    {
        for (int i = 0; i < document.Surfaces.Refs.Count; i++)
        {
            MapSurfaceRef surface = document.Surfaces.Refs[i];
            document.Surfaces.Refs[i] = surface with
            {
                SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface, document.Surfaces.Patches
                    .Where(p => p.Key.SurfaceId == surface.Id).Select(p => new KeyValuePair<MapPatchKey, string>(p.Key,
                        MapSurfaceSemantics.PatchDigest(p.Value)))),
            };
        }
    }

    static MapDocument Cave()
    {
        MapDocument document = CaveFixtures.RampChamberShaft();
        var parent = new MapRecordRef("outside", new("outer", 0, 0));
        AddRoom(document.Surfaces.Patches[parent.Anchor], parent, "loft", "loft-floor", new(3, -5, 6, -3), 10, 13);
        var roof = World(MapPrefabChildKind.Placement, "roof");
        document.Placements = [Placement("roof", 1, 4.5f, 13, 4)];
        document.NumericIdHighWaterMark = 1;
        document.BuildingIntent = new(1, [new("loft-roof", roof, [World(MapPrefabChildKind.Record, "loft")], [], 13)], [], [], [])
        {
            Roofs = [roof],
            Storeys = [new(1, "loft-floor", "Loft", null)],
        };
        return document;
    }

    static MapDocument River()
    {
        MapDocument document = Ground((x, _) => x switch { <= 0 => -125, 1 => -75, 2 => 25, _ => 100 });
        document.Water = new();
        document.Water.Media.Add(new("fresh", MapWaterMediumKind.Water, 1));
        document.Water.Bodies.Add(new("river", 0, "fresh", "water-material", Domain(new(-4, -4, 4, 4)),
            [new("outside", new("floor", 0, 0))]));
        return document;
    }

    static MapDocument Rooms()
    {
        MapDocument document = Ground((_, _) => 0, maxX: 5);
        var parent = new MapRecordRef("outside", new("floor", 0, 0));
        long numeric = 0;
        var first = Instance("west", new(-.5f, 0, 0), .375f, parent, ref numeric, []);
        var second = Instance("east", new(2.5f, 0, 1), -.25f, parent, ref numeric,
            [new MapPrefabPlacementOverride(new(MapPrefabChildKind.Placement, "roof"), null, null, ["second-copy"])]);
        document.Prefabs = new(1, 1, [first, second], []);
        document.NumericIdHighWaterMark = numeric;
        return document;
    }

    static MapDocument Shore(params MapFoliageMask[] masks)
    {
        MapDocument document = River();
        MapSurfaceSet surfaces = document.Surfaces;
        WaterFixtures.Surface(surfaces, "upper", MapSurfaceRole.SupportFloor, WaterFixtures.Frame, 1, -2, 4, 2, (_, _) => 350);
        var parent = new MapRecordRef("outside", new("floor", 0, 0));
        AddRoom(surfaces.Patches[parent.Anchor], parent, "shore-room", "lower-storey", new(1, -2, 4, 2), 1, 3.5f);
        var roof = World(MapPrefabChildKind.Placement, "roof");
        MapPlacement door = Placement("door", 2, 2, .25f, .5f);
        door.Kind = "door";
        door.Tags = ["door"];
        document.Placements = [Placement("roof", 1, 2, 3.5f, .5f), door];
        document.NumericIdHighWaterMark = 2;
        document.BuildingIntent = new(1, [new("shore-roof", roof, [World(MapPrefabChildKind.Record, "shore-room")], [], 3.5f)], [], [], [])
        {
            Roofs = [roof],
            Storeys = [new(1, "lower-storey", "Lower", null)],
        };
        document.Foliage = new(1, [PlantLayer("bank", "floor", true, masks), PlantLayer("deck", "upper", false)]);
        return document;
    }

    static MapDocument Stacked()
    {
        MapDocument document = WaterFixtures.OceanOverCaves();
        document.Surfaces.Refs.RemoveAll(s => s.Id is "dry-floor" or "dry-roof" or "lake-floor" or "lake-roof");
        foreach (var key in document.Surfaces.Patches.Keys.Where(k =>
            k.SurfaceId is "dry-floor" or "dry-roof" or "lake-floor" or "lake-roof").ToArray())
            document.Surfaces.Patches.Remove(key);
        document.Water!.Bodies.RemoveAll(body => body.Id == "cave-lake");
        var river = document.Water.Bodies.Single(body => body.Id == "ocean");
        document.Water.Bodies[document.Water.Bodies.IndexOf(river)] = river with { Id = "river" };
        return document;
    }

    static MapDocument Ground(Func<long, long, int> height, int maxX = 4)
    {
        const string floor = "floor";
        var surfaces = new MapSurfaceSet();
        WaterFixtures.Surface(surfaces, floor, MapSurfaceRole.SupportFloor, WaterFixtures.Frame, -4, -4, maxX, 4, height);
        WaterFixtures.Footprints(surfaces, "outside", MapSpaceKind.Exterior, WaterFixtures.Frame, -4, -4, maxX, 4,
            CaveFixtures.Floor(floor), CaveFixtures.OpenTop, new(floor, 0, 0));
        return MixedResolutionFixtures.Document(surfaces);
    }

    internal static void AddRoom(MapSurfacePatch patch, MapRecordRef parent, string id, string storey, MapWaterRect rect, float lower, float upper)
    {
        patch.Records.Add(new MapSpaceDoc(id, MapSpaceKind.Room, parent, null, [], [], [], []));
        patch.Records.Add(new MapPrismDomain(id + "-domain", 1, new(id, patch.Key), parent, "", storey, Domain(rect), lower, upper));
    }

    static MapFoliageLayer PlantLayer(string id, string surface, bool mask, params MapFoliageMask[] more)
    {
        var support = new MapSupportBinding(MapSupportBindingKind.Surface, surface, null, null, null, null);
        MapFoliageChunk[] chunks = [Density(0, 32), Density(1, 8)];
        var roof = World(MapPrefabChildKind.Placement, "roof");
        var door = World(MapPrefabChildKind.Placement, "door");
        var upper = new MapSupportBinding(MapSupportBindingKind.Surface, "upper", null, null, null, null);
        return new(1, id, support, -6, -2, .25f, 40, 16, MapRowDirection.PositiveZ, 17, .5f, .8f, 1.4f, -.01f,
            [new("tree", 1)], [1], [new(1, "water-material", MapFoliageMaterialKind.Ordinary)], new("legacy-tile", 1, 0),
            mask, false, mask ? .75f : 0, 0, mask ? [new(surface, 0), new("upper", 1)] : [new(surface, 0)],
            mask ? [new("door", "tree", "door", MapFoliageClearanceKind.Door, new(-.25f, -.5f, .25f, .5f))] : [],
            mask ? [new("roof-mask", roof, support, MapFoliageClearanceKind.RoofAbove, new(-1.875f, -.5f, -1.125f, .5f)), .. more] : [],
            mask ? [new(roof, upper), new(door, support)] : [], chunks);

        static MapFoliageChunk Density(int chunk, int width)
        {
            var bytes = new byte[MapFoliageChunk.ByteLength];
            for (int z = 0; z < 16; z++)
                Array.Fill(bytes, (byte)255, z * MapFoliageChunk.Size, width);
            return new(new(chunk, 0), bytes);
        }
    }

    static (IReadOnlyList<MapAssetRef>, NativeMemoryAssetSource) Assets(bool house)
    {
        var (roots, source) = NativeAssetFixtures.Change(root =>
        {
            JsonNode asset = root["assets"]![0]!;
            asset["supportResourceIds"] = new JsonArray();
            asset["lightResourceIds"] = new JsonArray();
        });
        MapAssetRef water = source.Add("water-material",
            """{"schema":"kemap/render-material","payloadVersion":1,"baseColour":[0.25,0.5,0.75,1],"""
            + "\n \""
            + """roughness":0.7,"metallic":0.1,"alphaCutoff":0,"albedo":null,"normal":null,"roughnessMap":null}""");
        var extra = new JsonArray(NativeAssetFixtures.Resource(water, "Material"));
        if (house) extra.Add(NativeAssetFixtures.Resource(House(source), "Prefab", "mesh", "collider", "selection", "material", "lod"));
        var manifest = source.Add("root-scene", new JsonObject
        {
            ["payloadVersion"] = 1,
            ["assets"] = new JsonArray(),
            ["resources"] = extra,
        }.ToJsonString());
        return ([.. roots, manifest], source);
    }

    static MapAssetRef House(NativeMemoryAssetSource source) => source.Add("house", MapPrefabFile.Write(new(1, "house", HouseChildren())
    {
        Roofs = [Local(MapPrefabChildKind.Placement, "roof")],
    }));

    static IReadOnlyList<MapPrefabChild> HouseChildren()
    {
        var key = new MapPatchKey("deck", 0, 0);
        var parent = new MapRecordRef("$parent", new("$parent", 0, 0));
        var deck = MixedResolutionFixtures.Patch(key, 2, 2, (_, _) => 0);
        var roof = Local(MapPrefabChildKind.Placement, "roof");
        var lower = Local(MapPrefabChildKind.Record, "lower");
        var upper = Local(MapPrefabChildKind.Record, "upper");
        return [
            new MapPrefabSurfaceChild(new(MapPrefabChildKind.Surface, "deck"),
                MixedResolutionFixtures.Surface("deck", 1, MapSurfaceRole.SupportFloor) with
                {
                    SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(
                        MixedResolutionFixtures.Surface("deck", 1, MapSurfaceRole.SupportFloor),
                        [new(key, MapSurfaceSemantics.PatchDigest(deck))]),
                }, [deck])
            { References = [Slot("/patches/0/key/surfaceId", MapPrefabChildKind.Surface, "deck")] },
            new MapPrefabPlacementChild(new(MapPrefabChildKind.Placement, "roof"), Placement("roof", null, 1, 4, 1)),
            new MapPrefabRoofGroupChild(new(MapPrefabChildKind.RoofGroup, "living"), new("living", [lower, upper])),
            new MapPrefabRoofChild(new(MapPrefabChildKind.RoofLink, "main-roof"), new("main-roof", roof, [],
                [Local(MapPrefabChildKind.RoofGroup, "living")], 4)),
            new MapPrefabStoreyChild(new(MapPrefabChildKind.Storey, "lower-storey"), "Lower"),
            new MapPrefabStoreyChild(new(MapPrefabChildKind.Storey, "upper-storey"), "Upper"),
            Room("lower"), Prism("lower", "lower-storey", 0, 2),
            Room("upper"), Prism("upper", "upper-storey", 2, 4),
        ];

        MapPrefabRecordChild Room(string id) => new(new(MapPrefabChildKind.Record, id),
            new MapSpaceDoc(id, MapSpaceKind.Room, parent, null, [], [], [], []), key)
        {
            References = [Slot("/anchor/surfaceId", MapPrefabChildKind.Surface, key.SurfaceId),
                .. Reference("/value/parent", parent)],
        };

        MapPrefabRecordChild Prism(string id, string storey, float floor, float ceiling) => new(new(MapPrefabChildKind.Record, id + "-domain"),
            new MapPrismDomain(id + "-domain", 1, new(id, key), parent, "", storey, Domain(new(0, -2, 2, 0)), floor, ceiling), key)
        {
            References = [Slot("/anchor/surfaceId", MapPrefabChildKind.Surface, key.SurfaceId), .. Reference("/value/space", new(id, key)),
                .. Reference("/value/parent", parent), Slot("/value/storeyId", MapPrefabChildKind.Storey, storey)],
        };
    }

    static MapPrefabInstance Instance(string id, Vector3 position, float yaw, MapRecordRef parent, ref long numeric, MapPrefabOverride[] overrides)
    {
        var bindings = new List<MapPrefabBinding>();
        foreach (MapPrefabChild child in HouseChildren())
            bindings.Add(new(child.Key, id + "/" + child.Key.Key, child.Key.Kind == MapPrefabChildKind.Placement ? ++numeric : null, false));
        return new(id, "house", "", new(position, yaw, 1), parent, new(bindings), overrides);
    }

    static MapWaterDomainDoc Domain(MapWaterRect rect) => new(WaterFixtures.Frame, [rect], []);
    static MapPrefabReference Local(MapPrefabChildKind kind, string id) => new(MapPrefabReferenceScope.Local, kind, id);
    static MapPrefabReference World(MapPrefabChildKind kind, string id) => new(MapPrefabReferenceScope.World, kind, id);
    static MapPrefabReferenceSlot Slot(string path, MapPrefabChildKind kind, string id) => new(path, Local(kind, id));

    static MapPrefabReferenceSlot[] Reference(string path, MapRecordRef target) =>
        [Slot(path + "/id", MapPrefabChildKind.Record, target.Id), Slot(path + "/anchor/surfaceId", MapPrefabChildKind.Surface, target.Anchor.SurfaceId)];

    static MapPlacement Placement(string id, long? numeric, float x, float y, float z) => new()
    {
        Id = id, AssetId = "tree", Kind = "roof", X = x, Y = y, Z = z, Scale = 1, NumericId = numeric,
    };
}
