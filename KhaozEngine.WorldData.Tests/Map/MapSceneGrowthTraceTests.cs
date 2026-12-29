using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    [Fact]
    public void Scene_inventory_growth_matches_the_managed_reference()
    {
        var trace = new StringBuilder();
        string? output = Environment.GetEnvironmentVariable("KE_MAP_SCENE_OUTPUT");
        foreach (string kind in new[] { "generated", "standalone", "native-surfaces", "storeys", "indoor-tags",
            "effective-patches", "digest-parts", "attachments", "roof-links", "roof-groups", "lights", "markers", "water-bodies" })
        {
            foreach (int count in new[] { 8, 32 })
            {
                var setup = GrowthScene(kind, count);
                var assets = MapAssetClosure.Load(setup.Document.NativeAssets, new GrowthFiles(setup.Files));
                if (output is not null)
                {
                    string fixture = Path.Combine(output, "scene-growth", kind + "-" + count);
                    Directory.CreateDirectory(Path.Combine(fixture, "assets"));
                    foreach (var file in setup.Files)
                        File.WriteAllBytes(Path.Combine(fixture, file.Key), file.Value);
                    MapDocumentFile.Save(setup.Document, Path.Combine(fixture, "whole.json"));
                }
                using var documents = MapDocumentSource.FromDocument(setup.Document);
                var source = MapScenesWindow.Open(documents, assets);
                var admission = new MapSceneAdmission(source.Data.Limits);
                float maximumX = kind == "effective-patches" ? 1986 : 40;
                var scope = MapScenesWindow.Full with
                {
                    DrawBounds = new(-1, -64, -1, maximumX, 32, 8),
                    Surfaces = MapScenesWindow.Full.Surfaces with
                    {
                        LocalMin = new(-1, -1), LocalMax = new(maximumX, 8),
                        Limits = MapScenesWindow.Full.Surfaces.Limits with { MaxPageReads = 256 },
                    },
                };
                var result = MapSceneAcquisition.Run(source, scope, admission);
                var scene = MapScenesWindow.Require(kind, result);
                using var release = scene.PreparationOwnership;
                int acquired = kind switch
                {
                    "roof-links" => scene.CapturedBuildingIntent.RoofLinks.Count,
                    "roof-groups" => scene.CapturedBuildingIntent.RoofGroups.Count,
                    "lights" => scene.EffectiveLights.Count,
                    "markers" => scene.EffectiveMarkers.Count,
                    "water-bodies" => scene.Water?.Bodies.Count ?? 0,
                    _ => count,
                };
                Assert.Equal(count, acquired);
                Row(trace, kind, count, result.Status, admission.RetainedBytes, admission.PeakBytes);
            }
        }
        Compare("scene-growth.tsv", trace);
    }

    static (MapDocument Document, Dictionary<string, byte[]> Files) GrowthScene(string kind, int count)
    {
        var document = new MapDocument
        {
            Id = "inventory-growth",
            TileSize = 64,
            Bounds = new() { MinX = -64, MinZ = -64, MaxX = 2048, MaxZ = 64 },
            PlayableBounds = new() { MinX = -64, MinZ = -64, MaxX = 2048, MaxZ = 64 },
            ResolverIdentity = new(1, 2),
            SupportRecipe = MapSupportRecipe.AuthoredBindingsV2,
            NumericIdHighWaterMark = 32,
        };
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        AddGrowthResource("mesh", "Mesh", Encoding.UTF8.GetBytes("inventory-growth-mesh"), [], out var mesh);
        var resources = new JsonArray(mesh);
        MapPrefabAsset? prefab = null;
        if (kind is "generated" or "digest-parts")
        {
            int children = kind == "generated" ? count : 32;
            var placements = Enumerable.Range(0, children).Select(i => GrowthPlacement("leaf-" + i, i)).ToArray();
            foreach (var placement in placements) placement.NumericId = null;
            prefab = new(1, "prototype", placements.Select(p =>
                (MapPrefabChild)new MapPrefabPlacementChild(new(MapPrefabChildKind.Placement, p.Id), p)).ToArray());
            if (kind == "digest-parts")
                prefab = prefab with { Roofs = placements.Take(count).Select(p => new MapPrefabReference(
                    MapPrefabReferenceScope.Local, MapPrefabChildKind.Placement, p.Id)).ToArray() };
        }
        else if (kind == "effective-patches")
        {
            var patches = Enumerable.Range(0, count).Select(i => GrowthPatch("deck", i)).ToArray();
            prefab = new(1, "prototype", [new MapPrefabSurfaceChild(new(MapPrefabChildKind.Surface, "deck"),
                GrowthSurface("deck", patches), patches)
            {
                References = patches.Select((_, i) => new MapPrefabReferenceSlot($"/patches/{i}/key/surfaceId",
                    new(MapPrefabReferenceScope.Local, MapPrefabChildKind.Surface, "deck"))).ToArray(),
            }]);
        }
        else if (kind is "standalone" or "attachments")
        {
            int placements = kind == "standalone" ? count : 1;
            for (int i = 0; i < placements; i++)
                document.Placements.Add(GrowthPlacement("leaf-" + i, i));
            if (kind == "attachments")
                document.Prefabs = new(1, 1, [], [])
                {
                    Attachments = Enumerable.Range(0, count).Select(i => new MapPrefabAttachmentTransfer("leaf-0",
                        "capture-" + i, new string('a', 64), MapPrefabAttachmentKind.Light, [], false)).ToArray(),
                };
        }
        else if (kind == "native-surfaces")
        {
            for (int i = 0; i < count; i++)
            {
                var patch = GrowthPatch("floor-" + i);
                document.Surfaces.Refs.Add(GrowthSurface(patch.Key.SurfaceId, [patch]));
                document.Surfaces.Patches.Add(patch.Key, patch);
            }
        }
        else if (kind == "indoor-tags")
        {
            var patch = GrowthPatch("floor");
            patch.Records.Add(new MapSpaceDoc("outside", MapSpaceKind.Exterior, null, null, [], [], [], []));
            var span = new MapIndoorSpan("indoor", new("outside", patch.Key), 0, 100,
                Enumerable.Range(0, count).Select(i => "tag-" + i).ToArray());
            document.Surfaces.Refs.Add(GrowthSurface("floor", [patch], span));
            document.Surfaces.Patches.Add(patch.Key, patch);
        }
        else if (kind == "storeys")
            document.BuildingIntent = new(1, [], [], [], [])
            {
                Storeys = Enumerable.Range(0, count).Select(i => new MapStoreyDoc(1, "storey-" + i, "Storey " + i, null)).ToArray(),
            };

        if (kind is "roof-links" or "roof-groups" or "lights" or "markers" or "water-bodies")
        {
            if (kind == "water-bodies")
            {
                AddGrowthResource("water-material", "Material", Encoding.UTF8.GetBytes("inventory-water-material"), [], out var waterMaterial);
                resources.Add(waterMaterial);
            }
            PopulateGrowthAnnotations(document, kind, count);
        }

        if (prefab is not null)
        {
            byte[] payload = MapPrefabFile.Write(prefab);
            var reference = AddGrowthResource("prototype", "Prefab", payload, kind == "effective-patches" ? [] : ["mesh"], out var row);
            resources.Add(row);
            document.Prefabs = new(1, 1, [new("instance", reference.Id, reference.Sha256, new(Vector3.Zero, 0, 1), null,
                new(prefab.Children.Select((c, i) => new MapPrefabBinding(c.Key, "instance/" + c.Key.Key,
                    c.Key.Kind == MapPrefabChildKind.Placement ? i + 1 : null, false)).ToArray()), [])], []);
        }
        byte[] index = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["payloadVersion"] = 1,
            ["resources"] = resources,
            ["assets"] = new JsonArray(new JsonObject
            {
                ["id"] = "branch", ["meshResourceId"] = "mesh", ["supportResourceIds"] = new JsonArray(),
                ["materialResourceIds"] = new JsonArray(), ["lodResourceIds"] = new JsonArray(), ["lightResourceIds"] = new JsonArray(),
                ["sourceUnitsToMetres"] = 1, ["renderBounds"] = new JsonObject
                {
                    ["min"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = 0 },
                    ["max"] = new JsonObject { ["x"] = 1, ["y"] = 1, ["z"] = 1 },
                },
                ["lodBounds"] = new JsonObject
                {
                    ["min"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = 0 },
                    ["max"] = new JsonObject { ["x"] = 1, ["y"] = 1, ["z"] = 1 },
                },
                ["source"] = "fixture.blend", ["license"] = "CC0", ["textured"] = false,
            }),
        }.ToJsonString());
        files.Add("assets/root", index);
        document.NativeAssets = [new("root", "assets/root", GrowthDigest(index), 1)];
        return (document, files);

        MapAssetRef AddGrowthResource(string id, string storageKind, byte[] payload, string[] dependencies, out JsonObject row)
        {
            string path = "assets/" + id;
            files.Add(path, payload);
            var reference = new MapAssetRef(id, path, GrowthDigest(payload), 1);
            row = new JsonObject
            {
                ["reference"] = new JsonObject { ["id"] = id, ["path"] = path, ["sha256"] = reference.Sha256, ["payloadVersion"] = 1 },
                ["kind"] = storageKind,
                ["dependencies"] = new JsonArray(dependencies.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray()),
            };
            return reference;
        }
    }

    static MapPlacement GrowthPlacement(string id, int rank) => new()
    {
        Id = id, Kind = "cosmetic", AssetId = "branch", X = 1 + rank, Y = 1, Z = 1, NumericId = rank + 1,
    };

    static MapSurfacePatch GrowthPatch(string surface, int x = 0) => new()
    {
        Key = new(surface, x, 0), Width = 1, Depth = 1, Heights = new int[4], Cells = new MapSurfaceCell[1], Presence = [1],
    };

    static MapSurfaceRef GrowthSurface(string id, IEnumerable<MapSurfacePatch> patches, MapIndoorSpan? span = null)
    {
        var descriptor = new MapSurfaceRef(id, MapLatticeFrame.ImportedMetreCentimetre, MapSurfaceRole.SupportFloor,
            MapPresencePolicy.Native, null, span, "");
        return descriptor with { SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(descriptor,
            patches.Select(p => KeyValuePair.Create(p.Key, MapSurfaceSemantics.PatchDigest(p)))) };
    }

    static string GrowthDigest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    sealed class GrowthFiles(Dictionary<string, byte[]> files) : IMapAssetSource
    {
        public ReadOnlyMemory<byte> Read(MapAssetRef reference) => files[reference.Path];
    }
}
