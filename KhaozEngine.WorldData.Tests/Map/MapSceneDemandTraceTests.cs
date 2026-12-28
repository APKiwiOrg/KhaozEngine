using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Markers;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSceneDemandTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Discovery_matches_draw_bounds_physical_bounds_and_key_admission()
    {
        var output = new StringBuilder();
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked" })
        foreach (string form in new[] { "whole", "tiled" })
        {
            string folder = Path.Combine(Fixture, "maps", scene);
            using var document = form == "whole"
                ? MapDocumentSource.FromDocument(MapDocumentFile.ReadTextContents(
                    File.ReadAllText(Path.Combine(folder, "whole.json")), new(), "scene demand"))
                : MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"));
            var assets = MapAssetClosure.Load(document.Manifest.NativeAssets, new MapDirectoryAssetSource(folder));
            var ready = MapSceneSource.Capture(document, assets).Source!;
            foreach (var query in new[]
            {
                new Query("near", -2, -2, 2, 2, -2, -2, 2, 2, 0, MapSceneChannels.Terrain | MapSceneChannels.Placements, 4096),
                new Query("motion", -1, 0, 1, 1, 3, 3, 4, 4, 4, MapSceneChannels.Placements | MapSceneChannels.Annotations, 4096),
                new Query("physical", -3, -3, 3, 3, 40, 40, 41, 41, 0, MapSceneChannels.Placements, 4096),
                new Query("none", 40, 40, 41, 41, 40, 40, 41, 41, 0, 0, 4096),
            })
                Append(output, scene, form, ready, query);
            if (scene == "shore")
            {
                foreach (int limit in new[] { 0, 1, 5, 12 })
                {
                    var capped = MapSceneSource.Capture(document, assets, new(MaxSelectedResources: limit)).Source!;
                    Append(output, scene, form, capped, new("limit", -4, -4, 4, 4, -4, -4, 4, 4, 0,
                        MapSceneChannels.Terrain | MapSceneChannels.Placements, limit));
                }
                Append(output, scene, form, ready, new("foliage-owner", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
                Append(output, scene, form, ready, new("foliage-seat", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
                Append(output, scene, form, ready, new("foliage-unavailable", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
                Append(output, scene, form, ready, new("foliage-bytes-equal", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
                Append(output, scene, form, ready, new("foliage-bytes-below", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
                Append(output, scene, form, ready, new("foliage-placement-limit", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
            }
        }
        MarkerSeats(output);
        DependencyIds(output);
        if (Environment.GetEnvironmentVariable("KE_MAP_SCENE_DEMAND_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, "scene-demand.tsv"), output.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, "scene-demand.tsv")).ReplaceLineEndings("\n"), output.ToString());
    }

    static JsonObject Root(string scene) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Fixture, "maps", scene, "whole.json")))!.AsObject();

    static (MapSceneSourceResult Ready, MapAssetClosure Assets) Capture(string scene, string text, MapSceneLimits? limits = null)
    {
        var document = MapDocumentFile.ReadTextContents(text, new(), "scene demand");
        using var source = MapDocumentSource.FromDocument(document);
        var assets = MapAssetClosure.Load(source.Manifest.NativeAssets, new MapDirectoryAssetSource(Path.Combine(Fixture, "maps", scene)));
        return (MapSceneSource.Capture(source, assets, limits), assets);
    }

    static MapLocalMarkerDoc Marker(string id) => new(2, id, id, new(1e-20f, 0, 0), 0, "entrance", true, [])
    {
        HeightMode = MapMarkerHeightMode.Support,
        SupportBinding = new(MapSupportBindingKind.Surface, "floor", null, null, null, null),
    };

    static void MarkerSeats(StringBuilder output)
    {
        var shore = Root("shore");
        shore["buildingIntent"]!["markers"] = JsonNode.Parse(MapPrefabJson.Bytes(new[] { Marker("shoal-seat") }));
        string withFoliage = shore.ToJsonString();
        var rejected = Capture("shore", withFoliage).Ready;
        Assert.Equal(MapSceneSourceStatus.NotRepresentable, rejected.Status);
        output.AppendJoin('\t', "shore", "marker-foliage", "capture", "-", "-", "-", rejected.Status.ToString(),
            "-", "-", "-", "-", "-", "-", "-", withFoliage).Append('\n');
        shore.Remove("foliage");
        string withoutFoliage = shore.ToJsonString();
        var admitted = Capture("shore", withoutFoliage).Ready;
        Assert.True(admitted.Source is not null, string.Join(" | ", admitted.Findings));
        var scene = admitted.Source!;
        Append(output, "shore", "marker-alone", scene, new("marker-near", 40, 40, 41, 41, -1, -1, 1, 1, 0,
            MapSceneChannels.Annotations, 4096), withoutFoliage);
        Append(output, "shore", "marker-alone", scene, new("marker-far", 40, 40, 41, 41, 40, 40, 41, 41, 0,
            MapSceneChannels.Annotations, 4096));

        var rooms = Root("rooms");
        var instance = rooms["prefabs"]!["instances"]![0]!;
        var markerKey = new MapPrefabChildKey(MapPrefabChildKind.Marker, "tiny-seat");
        var marker = Slots(new MapPrefabMarkerChild(markerKey, Marker(markerKey.Key)));
        AddChild(instance, marker, "east/tiny-seat", null);
        var placementKey = new MapPrefabChildKey(MapPrefabChildKind.Placement, "new-seat");
        var placement = Slots(new MapPrefabPlacementChild(placementKey, new MapPlacement
        {
            Id = placementKey.Key, Kind = "roof", AssetId = "tree", X = -2.5f, Z = -1, Y = null, Tags = [],
            SupportBinding = new(MapSupportBindingKind.Surface, "floor", null, null, null, null),
        }));
        AddChild(instance, placement, "east/new-seat", "3");
        rooms["numericIdHighWaterMark"] = "3";
        string together = rooms.ToJsonString();
        var combined = Capture("rooms", together, new(MaxSelectedResources: 15)).Ready;
        Assert.True(combined.Source is not null, string.Join(" | ", combined.Findings));
        var capped = combined.Source!;
        Append(output, "rooms", "marker-and-placement", capped, new("placement-before-marker", 40, 40, 41, 41, 2, 0, 5, 3, 0,
            MapSceneChannels.Placements, 15), together);
    }

    static MapPrefabChild Slots(MapPrefabChild child)
    {
        var (_, occurrences) = MapPrefabReferenceWalker.Child(child, MapPrefabReferenceMap.Identity);
        return child with { References = occurrences.Select(o => new MapPrefabReferenceSlot(o.Path,
            new(o.Id == "deck" ? MapPrefabReferenceScope.Local : MapPrefabReferenceScope.World, o.Kind, o.Id)))
            .OrderBy(slot => slot.Path, StringComparer.Ordinal).ToArray() };
    }

    static void AddChild(JsonNode instance, MapPrefabChild value, string world, string? number)
    {
        instance["overrides"]!.AsArray().Add(JsonNode.Parse(MapPrefabJson.Bytes<MapPrefabOverride>(new MapPrefabAddOverride(value.Key, value))));
        var key = JsonNode.Parse(MapPrefabJson.Bytes(value.Key));
        instance["bindings"]!["entries"]!.AsArray().Add(new JsonObject
            { ["child"] = key, ["worldId"] = world, ["numericId"] = number, ["removed"] = false });
    }

    static void DependencyIds(StringBuilder output)
    {
        var rooms = Root("rooms");
        var clean = Capture("rooms", rooms.ToJsonString());
        var surface = rooms["surfaces"]![0]!.DeepClone();
        surface["id"] = "outside";
        rooms["surfaces"]!.AsArray().Add(surface);
        var patch = rooms["surfacePatches"]!.AsArray().Single(item =>
            (string?)item!["key"]!["slotX"] == "0" && (string?)item["key"]!["slotZ"] == "-1")!.DeepClone();
        patch["key"]!["surfaceId"] = "outside";
        patch["records"] = new JsonArray();
        patch["cornerDependencies"] = new JsonArray();
        rooms["surfacePatches"]!.AsArray().Add(patch);

        var deck = clean.Assets.BorrowPrefab("house").Children.OfType<MapPrefabSurfaceChild>().Single();
        var indoor = new MapIndoorSpan("indoor-deck", new("outside", new("floor", 0, 0)), 0, 100, []);
        var amended = Slots(deck with { Surface = deck.Surface with { IndoorSpan = indoor } });
        rooms["prefabs"]!["instances"]![0]!["overrides"]!.AsArray().Add(
            JsonNode.Parse(MapPrefabJson.Bytes<MapPrefabOverride>(new MapPrefabReplaceOverride(deck.Key, amended))));
        string raw = rooms.ToJsonString();
        var admitted = Capture("rooms", raw).Ready;
        Assert.True(admitted.Source is not null, string.Join(" | ", admitted.Findings));
        var scene = admitted.Source!;
        Append(output, "rooms", "mixed-dependency-ids", scene, new("mixed-dependency-ids", 40, 40, 41, 41, 2, 0, 5, 3, 0,
            MapSceneChannels.Placements, 4096), raw);
    }

    static void Append(StringBuilder output, string scene, string form, MapSceneSource source, Query q, string payload = "-")
    {
        var scope = new MapSceneScope(new(WorldFrame.Origin, new(q.MinX, q.MinZ), new(q.MaxX, q.MaxZ), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new()), new(q.DrawMinX, -20, q.DrawMinZ, q.DrawMaxX, 20, q.DrawMaxZ),
            q.Channels, q.Padding);
        long bytes = q.Name switch
        {
            "foliage-bytes-equal" => 652,
            "foliage-bytes-below" => 651,
            _ => source.Data.Limits.MaxPreparedBytes,
        };
        var limits = source.Data.Limits with { MaxPreparedBytes = bytes };
        var admission = new MapSceneAdmission(limits,
            foliageLimits: q.Name == "foliage-placement-limit" ? new(MaxPlacements: 0) : null);
        string? discovered = null;
        admission.ObserveAcquisition().Boundary = boundary =>
        {
            if (boundary is { Entering: true, Stage: MapAcquisitionStage.NativeInput })
                discovered = Keys(admission.AdmittedResources);
        };
        bool missingOwner = q.Name is "foliage-unavailable" or "foliage-bytes-equal" or "foliage-bytes-below";
        var answer = q.Name.StartsWith("foliage-", StringComparison.Ordinal)
            ? MapSceneAcquisition.Run(source, scope, admission,
                new([], new HashSet<MapSceneResourceKey> { new("Placement", missingOwner ? "absent" : "roof") },
                    q.Name == "foliage-seat" ? [scope.Surfaces] : []))
            : MapSceneAcquisition.Run(source, scope, admission);
        string required = discovered ?? Keys(answer.Witness.Required);
        string unavailable = discovered is null
            ? string.Join(',', answer.Witness.Unavailable.Select(key => key.Kind + ":" + key.Id)) : "";
        string status = discovered is null ? answer.Status.ToString() : "CompleteForScope";
        var capacity = discovered is null ? answer.Capacity : null;
        var shape = new[] { q.MinX, q.MinZ, q.MaxX, q.MaxZ, q.DrawMinX, q.DrawMinZ, q.DrawMaxX, q.DrawMaxZ, q.Padding };
        output.AppendJoin('\t', scene, form, q.Name, string.Join(',', shape.Select(v => v.ToString(CultureInfo.InvariantCulture))),
            ((int)q.Channels).ToString(CultureInfo.InvariantCulture), q.Limit.ToString(CultureInfo.InvariantCulture),
            status, answer.Witness.ScopeDigest, required, unavailable,
            answer.Work.Memberships.ToString(CultureInfo.InvariantCulture), answer.Work.IndexNodesVisited.ToString(CultureInfo.InvariantCulture),
            capacity?.LimitName ?? "-", capacity?.Requested.ToString(CultureInfo.InvariantCulture) ?? "-");
        if (payload != "-")
            output.Append('\t').Append(payload);
        output.Append('\n');
    }

    static string Keys(IEnumerable<MapSceneResourceKey> keys) =>
        string.Join(',', keys.OrderBy(key => key.Kind, StringComparer.Ordinal)
            .ThenBy(key => key.Id, StringComparer.Ordinal).Select(key => key.Kind + ":" + key.Id));

    sealed record Query(string Name, int MinX, int MinZ, int MaxX, int MaxZ,
        int DrawMinX, int DrawMinZ, int DrawMaxX, int DrawMaxZ, int Padding, MapSceneChannels Channels, int Limit);
}
