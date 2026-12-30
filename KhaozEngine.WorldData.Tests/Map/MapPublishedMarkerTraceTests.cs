using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Markers;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPublishedMarkerTraceTests
{
    [Fact]
    public void Published_marker_rows_match_in_products_expansions_and_scenes()
    {
        string folder = Path.Combine(MapScenesStorage.Fixtures, "rooms");
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "whole.json")))!;
        var instance = root["prefabs"]!["instances"]!.AsArray()[0]!;
        var local = new MapLocalMarkerDoc(2, "local", "Prefab entrance", new(0, 1, 0), 0.25f, "Spawn", true,
            ["first tag", "second"])
        {
            HeightMode = MapMarkerHeightMode.Explicit,
            ArchetypeId = "prefab-guide",
        };
        var key = new MapPrefabChildKey(MapPrefabChildKind.Marker, local.Id);
        instance["bindings"]!["entries"]!.AsArray().Add(JsonNode.Parse(MapPrefabJson.Bytes(
            new MapPrefabBinding(key, "east/marker", null, false))));
        instance["overrides"]!.AsArray().Add(JsonNode.Parse(MapPrefabJson.Bytes<MapPrefabOverride>(
            new MapPrefabAddOverride(key, new MapPrefabMarkerChild(key, local)))));

        var authored = local with
        {
            Id = "authored-marker", Name = "Standalone entrance", Position = new(0, 2, 0),
            Role = "Landmark", Enabled = false, ArchetypeId = "authored-guide",
        };
        root["buildingIntent"] ??= JsonNode.Parse(MapPrefabJson.Bytes(new MapBuildingIntent(1, [], [], [], [])));
        root["buildingIntent"]!["markers"] = JsonNode.Parse(MapPrefabJson.Bytes(new[] { authored }));
        string input = root.ToJsonString();
        var document = MapDocumentFile.ReadTextContents(input, MapScenesStorage.Verify(), "published marker trace");
        var assets = MapScenesStorage.ReadAssets(folder, document);
        var product = MapEffectiveResolutionKernel.Resolve(MapEffectiveResolutionInput.FromDocument(document, "markers"), assets);
        var expanded = MapPrefabResolver.Expand(document, assets);
        using var documents = MapDocumentSource.FromDocument(document);
        var scope = MapScenesWindow.Full with { Channels = MapSceneChannels.Annotations };
        var source = MapScenesWindow.Open(documents, assets);
        var acquired = MapSceneAcquisition.Run(source, scope);
        var scene = MapScenesWindow.Require("markers", acquired);
        using var ownership = scene.PreparationOwnership;
        string trace = string.Join('\n', input, product.AnnotationDigest, expanded.AnnotationDigest,
            Rows(product.EffectiveMarkers), Rows(MapEffectiveAnnotations.Markers(expanded)), Rows(scene.EffectiveMarkers)) + "\n";
        const string name = "published-markers.tsv";
        if (Environment.GetEnvironmentVariable("KE_MAP_EFFECTIVE_PRODUCT_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, name), trace);
        else
            Assert.Equal(File.ReadAllText(MapPageTrace.Fixture(name)).ReplaceLineEndings("\n"), trace);
    }

    static string Rows(IReadOnlyList<MapEffectiveMarker> markers) => string.Join(';', markers.Select(marker =>
        FormattableString.Invariant($"{marker.PayloadVersion}|{marker.Id}|{marker.Name}|{marker.Position.X},{marker.Position.Y},{marker.Position.Z}|{Bits(marker.YawRadians)}|{marker.Role}|{(marker.Enabled ? 1 : 0)}|{string.Join(',', marker.Tags)}|{marker.InstanceId}|{marker.HeightProvenance?.Mode}|{marker.ArchetypeId}")));

    static string Bits(float value) => BitConverter.SingleToUInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture);
}
