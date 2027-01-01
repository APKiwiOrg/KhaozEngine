using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.MapDoc.Prefabs;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>Small maps with one building each, in which something has no box of its own and borrows the one of the building.</summary>
internal static class MapScenesBuildings
{
    const string Floor = "ground", Sill = "sill";

    internal static IReadOnlyList<string> Names { get; } = ["fence", "lamp", "wing"];

    internal static (MapDocument Document, MapAssetClosure Assets, IMapAssetSource Source) Build(string name)
    {
        var (assets, source) = Models();
        MapDocument document = MapDocumentFile.LoadText(PrefabFixtures.FormatSixJson(false));
        document.Id = name;
        document.TileSize = 64;
        document.Bounds = new() { MinX = -64, MinZ = -64, MaxX = 192, MaxZ = 64 };
        document.PlayableBounds = document.Bounds;
        document.NativeAssets = assets.Roots.ToList();
        document.NumericIdHighWaterMark = 100;
        document.Prefabs = new(1, 1, [], []);
        Ground(document);
        MapScenesBuilder.Seal(document);
        document = name switch
        {
            "fence" => Fence(document, assets),
            "lamp" => Lamp(document, assets),
            "wing" => Wing(document, assets),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
        return (document, assets, source);
    }

    // The models of the village without its three large buildings.
    static (MapAssetClosure Assets, Captured Source) Models()
    {
        var village = PrefabFixtures.Village().Assets;
        var bytes = village.CapturedResources.ToDictionary(r => r.Reference.Id, r => r.Bytes.ToArray(), StringComparer.Ordinal);
        var manifest = JsonNode.Parse(bytes["manifest"])!;
        var resources = manifest["resources"]!.AsArray();
        foreach (var row in resources.Where(r => r!["reference"]!["id"]!.GetValue<string>() is "hut" or "tower" or "bath").ToArray())
            resources.Remove(row);
        bytes["manifest"] = Encoding.UTF8.GetBytes(manifest.ToJsonString());
        var source = new Captured(bytes);
        return (MapAssetClosure.Load(village.Roots.Select(r => r with { Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes[r.Id])) }).ToArray(), source), source);
    }

    static void Ground(MapDocument document)
    {
        var patch = PrefabFixtures.Patch(Floor, 24, 8, 0);
        var space = new MapRecordRef("outside", patch.Key);
        patch.Records.Add(new MapSpaceDoc(space.Id, MapSpaceKind.Exterior, null, null, [], [], [], []));
        document.Surfaces.Patches.Add(patch.Key, patch);
        document.Surfaces.Refs.Add(PrefabFixtures.Surface(Floor, MapSurfaceRole.SupportFloor) with
        { Frame = MapLatticeFrame.ImportedMetreCentimetre with { CellUnitMetres = new(8, 1) } });
    }

    // Nothing in this building has a box: a floor without ground, a storey and a kind of water. A wall is not among them,
    // because the save wants a piece of the building's own ground beside each wall, and that has a box.
    static MapDocument Fence(MapDocument document, MapAssetClosure assets)
    {
        var canopy = assets.GetPrefab("canopy");
        return Place(document, assets, "fence", new(new(20, 0, -20), 0, 1),
            [.. canopy.Children.Select(c => new MapPrefabRemoveOverride(c.Key)), EmptyFloor(),
                Added(new MapPrefabStoreyChild(new(MapPrefabChildKind.Storey, "loft"), "Loft")),
                Added(new MapPrefabMediumChild(new(MapPrefabChildKind.WaterMedium, "brine"), new("brine", MapWaterMediumKind.Water, 1)))]);
    }

    // The lamp hangs on a post in another square.
    static MapDocument Lamp(MapDocument document, MapAssetClosure assets)
    {
        document.Placements.Add(new() { Id = "post", Kind = "post", AssetId = "roof", X = 100, Y = 0, Z = -20, Scale = 1, NumericId = ++document.NumericIdHighWaterMark });
        var lamp = assets.GetPrefab("canopy").Children.OfType<MapPrefabLightChild>().Single();
        return Place(document, assets, "lamp", new(new(20, 0, -20), 0, 1),
            [new MapPrefabReplaceOverride(lamp.Key, lamp with
            {
                Value = lamp.Value with
                { Owner = new(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, "post"), Position = new(0, 2, 0), Radius = 30 }
            }), SillFloor(), .. Wall((Sill, 0, 0), (Sill, 1, 0))]);
    }

    // The wall goes from the floor of the turned and larger building to the floor of the map, two squares away.
    static MapDocument Wing(MapDocument document, MapAssetClosure assets) =>
        Place(document, assets, "wing", new(new(20, 0, -20), .3f, 1.5f), [SillFloor(), .. Wall((Sill, 0, 0), (Sill, 1, 0), (Floor, 18, 2))]);

    static MapPrefabOverride[] Wall(params (string Floor, long X, long Z)[] points) =>
    [
        Chain("low", 0, points), Chain("high", 300, points),
        Record(new MapWallStrip("wall", new("low", new(Sill, 0, 0)), new("high", new(Sill, 0, 0)), MapStripFacing.TwoSided, 1),
            PrefabFixtures.Ref("/value/lowerChain", "low", Sill), PrefabFixtures.Ref("/value/upperChain", "high", Sill)),
    ];

    static MapPrefabOverride SillFloor() => Added(PrefabFixtures.SurfaceChild(Sill, MapSurfaceRole.SupportFloor, PrefabFixtures.Patch(Sill, 1, 1, 0)));
    static MapPrefabOverride EmptyFloor() => Added(new MapPrefabSurfaceChild(new(MapPrefabChildKind.Surface, Sill), PrefabFixtures.Surface(Sill, MapSurfaceRole.SupportFloor), []));

    static MapPrefabOverride Chain(string id, int height, params (string Floor, long X, long Z)[] points) => Record(
        new MapBoundaryChain(id, MapChainKind.Authored, null,
            points.Select(p => new MapChainVertex(new(p.Floor, MapLatticeAddress.Corner(p.X, p.Z)), height)).ToArray()),
        [.. points.Select((p, i) => PrefabFixtures.Surf($"/value/vertices/{i}/vertex/surfaceId", p.Floor,
            p.Floor == Floor ? MapPrefabReferenceScope.World : MapPrefabReferenceScope.Local))]);

    static MapPrefabOverride Record(MapTopologyRecord record, params object[] slots) =>
        Added(new MapPrefabRecordChild(new(MapPrefabChildKind.Record, record.Id), record, new(Sill, 0, 0))
        { References = PrefabFixtures.Slots([PrefabFixtures.Anchor(Sill), .. slots]) });

    static MapPrefabOverride Added(MapPrefabChild child) => new MapPrefabAddOverride(child.Key, child);

    static MapDocument Place(MapDocument document, MapAssetClosure assets, string id, MapTransform at, MapPrefabOverride[] changes) =>
        MapPrefabEdits.Prepare(document, assets, new MapPlacePrefab(id, "canopy", at) { InitialOverrides = changes }).After;

    sealed class Captured(Dictionary<string, byte[]> bytes) : IMapAssetSource
    {
        public ReadOnlyMemory<byte> Read(MapAssetRef reference) => bytes[reference.Id];
    }
}
