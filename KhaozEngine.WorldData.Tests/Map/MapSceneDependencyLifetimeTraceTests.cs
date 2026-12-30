using System;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSceneDependencyLifetimeTraceTests
{
    [Fact]
    public void Water_cells_share_the_resolution_of_a_roof_bound_to_a_native_surface()
    {
        string folder = Path.Combine(MapScenesStorage.Fixtures, "rooms");
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "whole.json")))!;
        root["placements"] = JsonNode.Parse("""
            [{"id":"external-roof","kind":"roof","x":2,"z":0.5,"y":null,"yaw":0,"scale":1,"tags":[],
              "numericId":"3","assetId":"tree","supportBinding":{"kind":"Surface","surfaceId":"floor"}}]
            """);
        root["numericIdHighWaterMark"] = "3";
        var roof = new MapPrefabReference(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, "external-roof");
        var room = new MapPrefabReference(MapPrefabReferenceScope.World, MapPrefabChildKind.Record, "east/upper");
        root["buildingIntent"] = JsonNode.Parse(MapPrefabJson.Bytes(new MapBuildingIntent(1,
            [new MapRoofLinkDoc("external-link", roof, [room], [], 3.5f)], [], [], []) { Roofs = [roof] }));
        var water = new MapWaterSet();
        water.Media.Add(new("fresh", MapWaterMediumKind.Water, 1));
        water.Bodies.Add(new("river", 1, "fresh", "water-material",
            new(MapLatticeFrame.ImportedMetreCentimetre, [new(-4, -4, 4, 4)], []),
            [new("outside", new("floor", 0, 0))]));
        var options = MapScenesStorage.Verify();
        var document = MapDocumentFile.ReadTextContents(root.ToJsonString(), options, "shared water dependency trace");
        document.Water = water;
        var assets = MapScenesStorage.ReadAssets(folder, document);
        using var documents = MapDocumentSource.FromDocument(document);
        var source = MapScenesWindow.Open(documents, assets);
        var scope = MapScenesWindow.Full with
        {
            Channels = MapSceneChannels.Water,
            DrawBounds = new(0.25, -128, 0.25, 3.75, 128, 1.75),
            Surfaces = MapScenesWindow.Full.Surfaces with { LocalMin = new(0.25f, 0.25f), LocalMax = new(3.75f, 1.75f) },
        };
        var scene = MapScenesWindow.Require("roof and water", MapSceneAcquisition.Run(source, scope));
        using var ownership = scene.PreparationOwnership;
        using var result = MapWaterScopedCompiler.Compile(scene, 2);
        Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
        Assert.Equal(2, result.AcquiredCells.Count);

        string trace = JsonNode.Parse(MapDocumentFile.SaveText(document))!.ToJsonString() + "\n" +
            result.AcquiredCells.Count.ToString(CultureInfo.InvariantCulture) + "\n";
        const string file = "scene-water-dependency-lifetime.tsv";
        if (Environment.GetEnvironmentVariable("KE_MAP_SCENE_OUTPUT") is { } output)
            File.WriteAllText(Path.Combine(output, file), trace);
        else
            Assert.Equal(File.ReadAllText(MapPageTrace.Fixture(file)).ReplaceLineEndings("\n"), trace);
    }
}
