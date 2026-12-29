using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc;
using Xunit;
using static KhaozEngine.Tests.WorldData.MapReading.MapPrefabInventoryTraceTests;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal sealed class MapPrefabInventoryCases(string fixture)
{
    readonly StringBuilder _rows = new();
    readonly Dictionary<string, MapAssetClosure> _closures = new(StringComparer.Ordinal);
    readonly MapPrefabExpansionLimits _normal = new();

    internal static string Build(string fixture)
    {
        var cases = new MapPrefabInventoryCases(fixture);
        cases.PublicScenes();
        cases.RetainedAndLimits();
        cases.RepeatedAndSeeded();
        cases.Attachments();
        cases.Products();
        return cases._rows.ToString();
    }

    static MapDocument Read(string input) => MapDocumentFile.ReadTextContents(input, new MapDocumentLoadOptions(), "inventory");
    static JsonObject Object(string input) => JsonNode.Parse(input)!.AsObject();
    static JsonObject Copy(JsonObject row) => row.DeepClone().AsObject();
    static JsonArray Array(params JsonNode?[] rows) => new(rows);
    static JsonArray Instances(JsonObject doc) => doc["prefabs"]!["instances"]!.AsArray();
    static JsonObject Instance(JsonObject doc) => Instances(doc)[0]!.AsObject();
    static JsonObject Placement(string id, string asset = "tree") =>
        Object($$"""{"id":"{{id}}","assetId":"{{asset}}","kind":"prop","x":0,"z":0,"y":0,"yaw":0,"scale":1,"tags":[]}""");

    JsonObject Scene(string name) => Object(File.ReadAllText(Path.Combine(fixture, "maps", name, "whole.json")));

    MapAssetClosure Closure(string source, MapDocument map)
    {
        if (!_closures.TryGetValue(source, out var assets))
        {
            assets = MapAssetClosure.Load(map.NativeAssets, new MapDirectoryAssetSource(Path.Combine(fixture, "maps", source)));
            _closures.Add(source, assets);
        }
        return assets;
    }

    void Row(string name, string source, JsonObject document, MapPrefabExpansionLimits? limits = null, MapAssetClosure? assets = null, string? expected = null)
    {
        string text = document.ToJsonString();
        var doc = Read(text);
        var maximum = limits ?? _normal;
        string result = expected ?? InventoryRow(doc, assets ?? Closure(source, doc), maximum);
        _rows.AppendJoin('\t', name, source, text, LimitText(maximum), result).Append('\n');
    }

    static string LimitText(MapPrefabExpansionLimits limits) => Counters(new(limits.MaxInstances, limits.MaxChildren,
        limits.MaxReferenceEdges, limits.MaxPatches, limits.MaxRecords, limits.MaxGeometryElements, limits.MaxBindings,
        limits.MaxOverrides, limits.MaxTransfers, limits.MaxPayloadBytes));

    void PublicScenes()
    {
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked" })
            Row("scene-" + scene, scene, Scene(scene));
        var legacy = Scene("rooms");
        var patch = legacy["surfacePatches"]!.AsArray().First()!;
        string surface = patch["key"]!["surfaceId"]!.GetValue<string>();
        legacy["surfaces"]!.AsArray().Single(row => (string?)row!["id"] == surface)!["presencePolicy"] = "LegacyTileWorld";
        byte[] cells = Convert.FromBase64String(patch["cells"]!.GetValue<string>());
        for (int at = 0; at < cells.Length; at += 8) cells[at + 6] |= (byte)MapCellFlags.NoDraw;
        patch["cells"] = Convert.ToBase64String(cells);
        Row("legacy-undrawn-faces", "rooms", legacy);
        var shuffled = Scene("rooms");
        shuffled["surfacePatches"] = Array(shuffled["surfacePatches"]!.AsArray().Reverse()
            .Select(patch => patch!.DeepClone()).ToArray());
        Row("authored-patch-key-before-competing-budgets", "rooms", shuffled,
            _normal with { MaxChildren = 2, MaxGeometryElements = 0 });
    }

    void RetainedAndLimits()
    {
        var rooms = Scene("rooms");
        var rich = File.ReadLines(Path.Combine(fixture, "prefab-roots.tsv"))
            .Select(line => line.Split('\t', 2)).ToDictionary(row => row[0], row => Object(row[1]), StringComparer.Ordinal);
        rooms["buildingIntent"] = rich["intent"]["buildingIntent"]!.DeepClone();
        var authored = Instance(rooms);
        var bindings = authored["bindings"]!["entries"]!.AsArray();
        rooms["prefabs"]!["transfers"] = Array(new JsonObject
        {
            ["instanceId"] = "retired-🧱",
            ["binding"] = bindings[0]!.DeepClone(),
            ["retired"] = true,
        });
        var add = rich["prefabs"]["prefabs"]!["instances"]![0]!["overrides"]!.AsArray();
        foreach (var entry in add)
            for (var row = entry; row is not null; row = row["previous"])
            {
                if ((string?)row["value"]?["type"] == "Placement")
                    row["value"]!["value"]!["assetId"] = "tree";
                if ((string?)row["type"] == "Placement" && row["assetId"] is not null)
                    row["assetId"] = "tree";
            }
        authored["overrides"] = add.DeepClone();
        var doc = Read(rooms.ToJsonString());
        var assets = Closure("rooms", doc);
        var totals = MapPrefabPreflight.Count(doc, assets, _normal);
        Row("full-retained-overrides", "rooms", rooms);
        var values = Counters(totals).Split(',').Select(text => long.Parse(text, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        for (int budget = 0; budget < values.Length; budget++)
        {
            Assert.True(values[budget] > 0);
            Row($"exact-{budget}", "rooms", rooms, SetLimit(budget, values[budget]));
            Row($"over-{budget}", "rooms", rooms, SetLimit(budget, values[budget] - 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => MapPrefabPreflight.Count(doc, assets, SetLimit(budget, -1)));
        }
        long firstEdges = assets.CapturedResources.TakeWhile(resource => resource.Dependencies.Count == 0)
            .Sum(resource => (long)assets.ResourceByteLength(resource.Reference.Id));
        Row("resource-edges-before-bytes", "rooms", rooms, _normal with { MaxReferenceEdges = 0, MaxPayloadBytes = firstEdges });
        Row("child-text-before-reference-edges", "rooms", rooms, _normal with { MaxChildren = 0, MaxReferenceEdges = 8 });
        Row("instances-before-transfers", "rooms", rooms, _normal with { MaxInstances = 0, MaxTransfers = 0 });
        Row("patches-before-geometry", "rooms", rooms, _normal with { MaxPatches = 0, MaxGeometryElements = 0 });
        Row("transfer-binding-before-text", "rooms", rooms, _normal with { MaxBindings = 0 });

        authored["removed"] = true;
        Row("removed-matching-pin", "rooms", rooms);
        authored["resourceSha256"] = new string('b', 64);
        Row("removed-stale-pin", "rooms", rooms);
        authored["unpacked"] = true;
        Row("unpacked-keeps-authored-only", "rooms", rooms);
        authored.Remove("unpacked");
        authored.Remove("removed");
        authored["resourceId"] = "mesh";
        Row("live-wrong-prefab-kind", "rooms", rooms);
        authored["resourceId"] = "absent";
        Row("live-missing-prefab", "rooms", rooms);
        rooms["placements"] = Array(Placement("missing", "absent-asset"));
        Row("authored-asset-before-prefab", "rooms", rooms);
        Row("resource-capacity-before-authored-asset", "rooms", rooms, _normal with { MaxPayloadBytes = 0 });
    }

    void RepeatedAndSeeded()
    {
        var rooms = Scene("rooms");
        var basis = Copy(Instance(rooms));
        basis["bindings"] = Object("""{"entries":[]}""");
        var instances = Instances(rooms);
        instances.Clear();
        var random = new Random(17721);
        for (int index = 0; index < 161; index++)
        {
            var item = Copy(basis);
            item["id"] = $"unit-{random.NextInt64():x}-🏠";
            instances.Add(item);
        }
        Row("shared-prefab-161", "rooms", rooms);
        Row("shared-prefab-first-crossing", "rooms", rooms, _normal with { MaxGeometryElements = 1771, MaxChildren = 97 });
        for (int index = 0; index < 16; index++)
        {
            var variant = Copy(rooms);
            var rows = Instances(variant);
            while (rows.Count > 3 + index % 5) rows.RemoveAt(rows.Count - 1);
            for (int damage = 0; damage <= index % 3; damage++)
            {
                var item = rows[random.Next(rows.Count)]!;
                switch (random.Next(3))
                {
                    case 0: item["removed"] = true; item["resourceSha256"] = new string('b', 64); break;
                    case 1: item["unpacked"] = true; break;
                    default: item["resourceId"] = "missing-🏠"; break;
                }
            }
            Row($"seed-{index:00}", "rooms", variant, _normal with { MaxChildren = random.Next(8, 100) });
        }
    }

    static MapPrefabExpansionLimits SetLimit(int position, long value) => position == 9
        ? new(MaxPayloadBytes: value) : SetCount(position, checked((int)value));

    static MapPrefabExpansionLimits SetCount(int position, int value) => position switch
    {
        0 => new(MaxInstances: value),
        1 => new(MaxChildren: value),
        2 => new(MaxReferenceEdges: value),
        3 => new(MaxPatches: value),
        4 => new(MaxRecords: value),
        5 => new(MaxGeometryElements: value),
        6 => new(MaxBindings: value),
        7 => new(MaxOverrides: value),
        8 => new(MaxTransfers: value),
        _ => throw new ArgumentOutOfRangeException(nameof(position)),
    };

    void Attachments()
    {
        string[] Payload(string kind, string name) => File.ReadLines(Path.Combine(fixture, "payload-cases.tsv"))
            .Select(line => line.Split('\t')).First(row => row[0] == "directed" && row[1] == kind && row[2] == name);
        var rooms = Scene("rooms");
        var source = new MapPrefabInventorySource(Path.Combine(fixture, "maps", "rooms", "assets"));
        var root = source.Object("assets/root-a");
        var support = Convert.FromHexString(Payload("Support", "floor")[6]);
        var light = Convert.FromHexString(Payload("Light", "lamp")[6]);
        var supports = new JsonArray();
        for (int index = 0; index < 17; index++)
        {
            string id = $"s-{index:00}";
            supports.Add(id);
            root["resources"]!.AsArray().Add(NativeAssetFixtures.Resource(source.Add(id, "support", support), "Surface"));
        }
        var lamp = source.Add("lamp", "lamp", light);
        var legacy = source.Add("legacy", "legacy", "legacy light"u8.ToArray());
        root["resources"]!.AsArray().Add(NativeAssetFixtures.Resource(lamp, "Light"));
        root["resources"]!.AsArray().Add(NativeAssetFixtures.Resource(legacy, "Light"));
        var leaf = root["assets"]![0]!.DeepClone();
        leaf["id"] = "attached";
        leaf["supportResourceIds"] = supports;
        leaf["lightResourceIds"] = Array(JsonValue.Create(lamp.Id));
        root["assets"]!.AsArray().Add(leaf);
        var opaque = leaf.DeepClone();
        opaque["id"] = "opaque";
        opaque["lightResourceIds"] = Array(JsonValue.Create(legacy.Id), JsonValue.Create(lamp.Id));
        root["assets"]!.AsArray().Add(opaque);
        var reference = source.Add("root-a", "assets/root-a", Encoding.UTF8.GetBytes(root.ToJsonString()));
        rooms["nativeAssets"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == reference.Id)!["sha256"] = reference.Sha256;
        var doc = Read(rooms.ToJsonString());
        var assets = MapAssetClosure.Load(doc.NativeAssets, source.Reader);
        var standalone = Copy(rooms);
        standalone["placements"] = Array(Placement("first", "attached"), Placement("second", "opaque"));
        Row("ordered-leaf-attachments", "packed", standalone, assets: assets);
        var shared = Copy(standalone);
        shared["placements"]![1]!["assetId"] = "attached";
        int firstPlacementPatches = doc.Surfaces.Patches.Count +
            supports.Count * MapSupportResourceFile.Read(support, "s-00").Surfaces.Patches.Count;
        Row("cached-range-replays-first-patch", "packed", shared, _normal with { MaxPatches = firstPlacementPatches }, assets);
        var placement = standalone["placements"]![0]!;
        placement["supportBinding"] = Object("""{"kind":"Surface","surfaceId":"floor"}""");
        var frame = Object("""{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1}""");
        var captured = Attachment("first", "Support", "s-00", support);
        captured["children"] = Array(Object("""
            {"localChild":{"kind":"Surface","key":"deck"},"worldId":"captured","anchor":null,
             "ownerLocalPose":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}
            """));
        standalone["prefabs"]!["attachments"] = Array(captured,
            Attachment("first", "Support", "s-09", support), Attachment("second", "Light", lamp.Id, light));
        Row("standalone-suppression-even-when-retired", "packed", standalone, assets: assets);
        Row("cached-leaf-crossing-with-suppression", "packed", standalone, _normal with { MaxPatches = 39 }, assets);

        var change = Object("""
            {"type":"Placement","child":{"kind":"Placement","key":"roof"},
             "assetId":"opaque","tags":["café","🧱"]}
            """);
        Instance(standalone)["overrides"] = Array(change);
        Row("opaque-light-wins-after-supports", "packed", standalone, assets: assets);
        Row("capacity-before-opaque-light", "packed", standalone, _normal with { MaxPatches = 2 }, assets);

        source.Snapshot();
        var strict = Copy(rooms);
        var strictSource = source.Fork();
        var strictRoot = strictSource.Object("assets/root-a");
        var opaqueFloor = strictSource.Add("opaque-floor", "opaque-floor", "legacy surface"u8.ToArray());
        strictRoot["resources"]!.AsArray().Add(NativeAssetFixtures.Resource(opaqueFloor, "Surface"));
        var strictLeaf = leaf.DeepClone();
        strictLeaf["id"] = "opaque-floor-owner";
        strictLeaf["supportResourceIds"] = Array(JsonValue.Create(opaqueFloor.Id));
        strictRoot["assets"]!.AsArray().Add(strictLeaf);
        var strictRef = strictSource.Add("root-a", "assets/root-a", Encoding.UTF8.GetBytes(strictRoot.ToJsonString()));
        strict["nativeAssets"]!.AsArray().Single(node => (string?)node!["id"] == strictRef.Id)!["sha256"] = strictRef.Sha256;
        Instance(strict)["overrides"] = Array(Object("""
            {"type":"Placement","child":{"kind":"Placement","key":"roof"},"assetId":"opaque-floor-owner"}
            """));
        Row("strict-opaque-support", "packed-strict", strict, assets: MapAssetClosure.Load(Read(strict.ToJsonString()).NativeAssets, strictSource.Reader));

        var local = Copy(rooms);
        var house = source.Object("assets/house");
        house["children"]![0]!["value"]!["assetId"] = "attached";
        var localAttachment = Attachment("roof", "Support", "s-00", support);
        localAttachment.Remove("placementId");
        localAttachment.Remove("retired");
        localAttachment["placement"] = Object("""{"id":"roof","kind":"Placement","scope":"Local"}""");
        localAttachment["placementFrame"] = frame;
        house["materializedAttachments"] = Array(localAttachment);
        var houseRef = source.Add("house", "assets/house", Encoding.UTF8.GetBytes(house.ToJsonString()));
        var scene = source.Object("assets/root-scene");
        var declaration = scene["resources"]!.AsArray().Single(node => node!["reference"]!["id"]!.GetValue<string>() == "house")!;
        declaration["reference"]!["sha256"] = houseRef.Sha256;
        var deps = declaration["dependencies"]!.AsArray();
        foreach (string id in Enumerable.Range(0, 17).Select(i => $"s-{i:00}").Append(lamp.Id))
            deps.Add(id);
        var sceneRef = source.Add("root-scene", "assets/root-scene", Encoding.UTF8.GetBytes(scene.ToJsonString()));
        local["nativeAssets"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == sceneRef.Id)!["sha256"] = sceneRef.Sha256;
        Instance(local)["resourceSha256"] = houseRef.Sha256;
        var localAssets = MapAssetClosure.Load(Read(local.ToJsonString()).NativeAssets, source.Reader);
        local["prefabs"]!["attachments"] = Array(Attachment("roof", "Support", "s-01", support));
        Row("local-materialization", "packed-local", local, assets: localAssets);
        Row("local-materialization-transfer-checkpoint", "packed-local", local, _normal with { MaxTransfers = 1 }, localAssets);
        var localFiles = source.Files;
        var damaged = Copy(standalone);
        damaged["placements"] = Array(Placement("direct", "attached"));
        Instance(damaged)["overrides"] = Array();
        var badSupport = Object(Encoding.UTF8.GetString(support));
        badSupport["payloadVersion"] = 2;
        var badLight = Object(Encoding.UTF8.GetString(light));
        badLight["payloadVersion"] = 2;
        byte[] corruptSupport = Encoding.UTF8.GetBytes(badSupport.ToJsonString());
        byte[] corruptLight = Encoding.UTF8.GetBytes(badLight.ToJsonString());
        var badRoot = source.Object("assets/root-a");
        foreach (var node in badRoot["resources"]!.AsArray())
        {
            var address = node!["reference"]!;
            byte[]? bytes = (string?)address["path"] switch { "support" => corruptSupport, "lamp" => corruptLight, _ => null };
            if (bytes is not null)
                address["sha256"] = source.Add((string)address["id"]!, (string)address["path"]!, bytes).Sha256;
        }
        var badRef = source.Add("root-a", "assets/root-a", Encoding.UTF8.GetBytes(badRoot.ToJsonString()));
        damaged["nativeAssets"]!.AsArray().Single(node => (string?)node!["id"] == badRef.Id)!["sha256"] = badRef.Sha256;
        damaged["nativeAssets"]!.AsArray().Single(node => (string?)node!["id"] == "root-scene")!["sha256"] = sceneRef.Sha256;
        var damagedDoc = Read(damaged.ToJsonString());
        var deferred = Assert.Throws<MapDocumentException>(() => MapAssetClosure.Load(damagedDoc.NativeAssets, source.Reader));
        Assert.Equal("s-00", deferred.ResourceId);
        Row("malformed-support-before-malformed-light", "packed-damaged", damaged, expected: Refusal(deferred));
        var limited = Copy(standalone);
        limited["placements"] = Array(Placement("direct", "attached"));
        Instance(limited)["overrides"] = Array();
        Row("edge-check-before-leaf-borrow", "packed", limited, _normal with { MaxChildren = 6 }, assets);
        Compare("prefab-inventory-files.json", JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["packed"] = source.Original,
            ["packed-strict"] = strictSource.Files,
            ["packed-local"] = localFiles,
            ["packed-damaged"] = source.Files,
        }) + "\n");
    }

    static JsonObject Attachment(string placement, string kind, string resource, byte[] bytes) => new()
    {
        ["placementId"] = placement,
        ["resourceId"] = resource,
        ["resourceSha256"] = MapPrefabInventorySource.Hash(bytes),
        ["kind"] = kind,
        ["children"] = Array(),
        ["retired"] = true,
    };

    void Products()
    {
        foreach (var (prior, items, copies) in new[]
        {
            (long.MaxValue - 4, 2L, 2L), (long.MaxValue, 1L, 1L), (0L, long.MaxValue, 2L), (long.MaxValue, long.MaxValue, 0L)
        })
        {
            string expected;
            try { expected = Number(MapPrefabPreflight.AddProduct(prior, items, copies)); }
            catch (MapDocumentException error) { expected = Refusal(error); }
            _rows.AppendJoin('\t', "product", "-", string.Join(',', Number(prior), Number(items), Number(copies)), "-", expected).Append('\n');
        }
    }
}
