using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPrefabInstanceTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Verified_instances_match_reconciliation_and_document_findings()
    {
        var rows = new StringBuilder();
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked" })
        {
            var root = Scene(scene);
            var source = new MapDirectoryAssetSource(Path.Combine(Fixture, "maps", scene));
            var assets = MapAssetClosure.Load(Read(root.ToJsonString()).NativeAssets, source);
            Append(rows, "public-" + scene, scene, root, assets);
            if (scene == "rooms")
                Rooms(rows, root, assets);
        }
        var packed = new Dictionary<string, object>();
        Captured(rows, packed);
        Implicit(rows, packed);
        Compare("prefab-instance-files.json", JsonSerializer.Serialize(packed) + "\n");
        Compare("prefab-instance.tsv", rows.ToString());
    }

    static void Rooms(StringBuilder rows, JsonObject rooms, MapAssetClosure assets)
    {
        void Case(string name, Action<JsonObject> edit)
        {
            var copy = Copy(rooms);
            edit(copy);
            Append(rows, name, "rooms", copy, assets);
        }
        Case("resource-kind-before-pin", r => First(r)["resourceId"] = "mesh");
        Case("resource-pin", r => First(r)["resourceSha256"] = new string('a', 64));
        Case("resource-missing", r => First(r)["resourceId"] = "missing");
        Case("second-instance-resource-missing", r => Instances(r)[1]!["resourceId"] = "missing");
        Case("retained-add-collision-before-target", r =>
        {
            var row = Storey("lower-storey");
            First(r)["overrides"] = List(Override("Add", row), Parse("""{"type":"Remove","child":{"kind":"Storey","key":"unknown"}}"""));
        });
        Case("unknown-override-target", r =>
            First(r)["overrides"] = List(Override("Replace", Storey("missing"))));
        Case("missing-before-binding-liveness", r =>
        {
            var bindings = Bindings(First(r));
            bindings[0]!["removed"] = true;
            bindings.RemoveAt(1);
        });
        Case("binding-liveness", r => Bindings(First(r))[0]!["removed"] = true);
        Case("replacement-asset-before-parent", r =>
        {
            First(r).AsObject().Remove("parentSpace");
            First(r)["overrides"] = List(Parse("""
                {"type":"Placement","child":{"kind":"Placement","key":"roof"},"tags":["retag"],"assetId":"missing"}
                """));
        });
        Case("parent-required", r => First(r).AsObject().Remove("parentSpace"));
        Case("retained-removed-add", r =>
        {
            var row = Storey("dormant");
            var remove = Override("Remove", row);
            remove.Remove("value");
            remove["previous"] = Override("Add", row);
            First(r)["overrides"] = List(remove);
            AddBinding(First(r), row, "retired", removed: true);
        });
        Case("retained-placement-missing-asset", r => First(r)["overrides"] = List(Parse("""
            {"type":"Placement","child":{"kind":"Placement","key":"roof"},"tags":["retag"],"assetId":"missing"}
            """)));
        Case("transform-override", r => First(r)["overrides"] = List(Parse("""
            {"type":"Transform","child":{"kind":"Placement","key":"roof"},
             "transform":{"position":{"x":4,"y":-2,"z":6},"yawRadians":-0.5,"scale":1.25}}
            """)));
        Case("storey-replacement", r => First(r)["overrides"] = List(Override("Replace", Storey("lower-storey"))));
        Case("valid-retained-add", r =>
        {
            var row = Storey("new");
            First(r)["overrides"] = List(Override("Add", row));
            AddBinding(First(r), row, "new-storey");
        });
        Case("effective-marker-collisions", r =>
        {
            Globals(r, Marker("world", "Repeated"), Marker("B", "Other"));
            foreach (var instance in Instances(r))
            {
                string id = instance!["id"]!.GetValue<string>();
                var marker = Marker("local", id == "east" ? "Repeated" : "Other");
                instance["overrides"] = List(Override("Add", marker));
                AddBinding(instance, marker, id == "east" ? "B" : "world");
            }
        });
        Case("disabled-effective-names", r =>
        {
            Globals(r, Marker("world", "Repeated"));
            var marker = Marker("local", "Repeated");
            marker["value"]!["enabled"] = false;
            First(r)["overrides"] = List(Override("Add", marker));
            AddBinding(First(r), marker, "unique-id");
        });
        Case("removed-marker-not-in-candidates", r =>
        {
            Globals(r, Marker("world", "Repeated"));
            var marker = Marker("local", "Repeated");
            var remove = Override("Remove", marker);
            remove.Remove("value");
            remove["previous"] = Override("Add", marker);
            First(r)["overrides"] = List(remove);
            AddBinding(First(r), marker, "world", removed: true);
        });
        var repeated = Copy(rooms);
        var prototype = First(rooms);
        Instances(repeated).Clear();
        for (int i = 0; i < 48; i++)
        {
            var instance = prototype.DeepClone();
            instance["id"] = $"unit-{i:00}";
            instance["overrides"] = List();
            Instances(repeated).Add(instance);
        }
        Append(rows, "repeated-base", "rooms", repeated, assets);
        var invalid = Instances(repeated)[43]!;
        Bindings(invalid)[1]!["removed"] = true;
        Instances(repeated)[45]!["resourceId"] = "later-fault";
        Append(rows, "repeated-base-opposite-faults", "rooms", repeated, assets);
    }

    static void Captured(StringBuilder rows, Dictionary<string, object> packed)
    {
        var root = Scene("rooms");
        var source = new MapPrefabInventorySource(Path.Combine(Fixture, "maps", "rooms", "assets"));
        string[] lamp = File.ReadLines(Path.Combine(Fixture, "payload-cases.tsv"))
            .Select(line => line.Split('\t')).First(row => row[0] == "directed" && row[1] == "Light" && row[2] == "lamp");
        byte[] bytes = Convert.FromHexString(lamp[6]);
        const string lampId = "captured-lamp";
        var lampRef = source.Add(lampId, "assets/captured-lamp", bytes);
        var rootA = source.Object("assets/root-a");
        var withoutLamp = rootA["assets"]![0]!.DeepClone();
        withoutLamp["id"] = "replacement";
        rootA["assets"]!.AsArray().Add(withoutLamp);
        rootA["assets"]![0]!["lightResourceIds"] = List(JsonValue.Create(lampId));
        rootA["resources"]!.AsArray().Add(NativeAssetFixtures.Resource(lampRef, "Light"));
        WriteRoot(root, source, "root-a", rootA);

        var light = JsonNode.Parse(bytes)!.AsObject();
        light.Remove("resourceSchema");
        const string childId = "roof/captured-lamp/glow";
        light["id"] = childId;
        light["owner"]!["id"] = "roof";
        var child = new JsonObject
        {
            ["type"] = "Light",
            ["key"] = Key("Light", childId),
            ["value"] = light,
        };
        var house = source.Object("assets/house");
        house["children"]!.AsArray().Add(child);
        var captured = Parse("""
            {"placement":{"scope":"Local","kind":"Placement","id":"roof"},"kind":"Light",
             "placementFrame":{"x":1,"y":4,"z":1,"yawRadians":0,"scale":1},
             "children":[{"child":{"scope":"Local","kind":"Light","id":"roof/captured-lamp/glow"},
               "ownerLocalPose":{"x":7,"y":0,"z":0,"yawRadians":0,"scale":1}}]}
            """);
        captured["resourceId"] = lampId;
        captured["resourceSha256"] = lampRef.Sha256;
        captured["children"]![0]!["sourceDigest"] = MapPrefabIdentity.ChildDigest(MapPrefabJson.ReadChild(child.ToJsonString()));
        house["materializedAttachments"] = List(captured);
        var houseRef = source.Add("house", "assets/house", Encoding.UTF8.GetBytes(house.ToJsonString()));
        var rootScene = source.Object("assets/root-scene");
        var houseRow = rootScene["resources"]!.AsArray().Single(row => row!["reference"]!["id"]!.GetValue<string>() == "house")!;
        houseRow["reference"]!["sha256"] = houseRef.Sha256;
        houseRow["dependencies"]!.AsArray().Add(lampId);
        WriteRoot(root, source, "root-scene", rootScene);
        foreach (var row in Instances(root))
        {
            row!["resourceSha256"] = houseRef.Sha256;
            AddBinding(row, child, row["id"]!.GetValue<string>() + "/lamp");
        }

        var assets = MapAssetClosure.Load(Read(root.ToJsonString()).NativeAssets, source.Reader);
        Append(rows, "captured-base", "packed-structure", root, assets);
        var owner = Copy(root);
        First(owner)["overrides"] = List(Parse("""
            {"type":"Placement","child":{"kind":"Placement","key":"roof"},
             "transform":{"position":{"x":11,"y":-2,"z":6},"yawRadians":0.5,"scale":1.25}}
            """));
        Append(rows, "captured-owner-frame", "packed-structure", owner, assets);
        var attached = Copy(root);
        var replacement = child.DeepClone();
        replacement["value"]!["intensity"] = 55;
        replacement["localTransform"] = Parse("""{"position":{"x":3,"y":1,"z":-1},"yawRadians":0.25,"scale":2}""");
        First(attached)["overrides"] = List(Override("Replace", replacement));
        Append(rows, "captured-replacement-frame", "packed-structure", attached, assets);
        var changed = Copy(root);
        First(changed)["overrides"] = List(Parse("""
            {"type":"Placement","child":{"kind":"Placement","key":"roof"},"assetId":"replacement"}
            """));
        Append(rows, "captured-leaf-edge-mismatch", "packed-structure", changed, assets);
        var removed = Copy(root);
        First(removed)["overrides"] = List(Parse("""{"type":"Remove","child":{"kind":"Placement","key":"roof"}}"""));
        Bindings(First(removed))[0]!["removed"] = true;
        Append(rows, "captured-owner-removal", "packed-structure", removed, assets);
        First(removed)["overrides"]!.AsArray().Add(Parse("""{"type":"Remove","child":{"kind":"RoofLink","key":"main-roof"}}"""));
        Bindings(First(removed)).Single(binding => (string?)binding!["child"]!["key"] == "main-roof")!["removed"] = true;
        Append(rows, "captured-owner-cascade", "packed-structure", removed, assets);
        packed.Add("packed-structure", source.Files);
    }

    static void Implicit(StringBuilder rows, Dictionary<string, object> packed)
    {
        var root = Scene("rooms");
        var source = new MapPrefabInventorySource(Path.Combine(Fixture, "maps", "rooms", "assets"));
        var records = File.ReadLines(Path.Combine(Fixture, "payload-cases.tsv")).Select(line => line.Split('\t')).ToArray();
        var support = source.Add("implicit-floor", "assets/implicit-floor", Payload("Support", "floor"));
        var light = source.Add("implicit-light", "assets/implicit-light", Payload("Light", "lamp"));
        var rootA = source.Object("assets/root-a");
        rootA["assets"]![0]!["supportResourceIds"] = List(JsonValue.Create(support.Id));
        rootA["assets"]![0]!["lightResourceIds"] = List(JsonValue.Create(light.Id));
        rootA["resources"]!.AsArray().Add(NativeAssetFixtures.Resource(support, "Surface"));
        rootA["resources"]!.AsArray().Add(NativeAssetFixtures.Resource(light, "Light"));
        WriteRoot(root, source, "root-a", rootA);
        var rootScene = source.Object("assets/root-scene");
        var house = rootScene["resources"]!.AsArray().Single(row => (string?)row!["reference"]!["id"] == "house")!;
        house["dependencies"]!.AsArray().Add(support.Id);
        house["dependencies"]!.AsArray().Add(light.Id);
        WriteRoot(root, source, "root-scene", rootScene);
        var assets = MapAssetClosure.Load(Read(root.ToJsonString()).NativeAssets, source.Reader);
        Append(rows, "implicit-first-support-binding", "packed-implicit", root, assets);
        var model = assets.GetPrefab("house");
        foreach (var instance in Instances(root))
        {
            var target = MapPrefabChildSet.Compute(model, assets, []);
            foreach (var child in target.Live.Values.Where(child => !target.Known.Contains(child.Key)))
            {
                var node = JsonNode.Parse(MapPrefabJson.Bytes(child))!;
                AddBinding(instance!, node, (string)instance!["id"]! + "/" + child.Key.Key);
            }
        }
        Append(rows, "implicit-support-record-light-binding", "packed-implicit", root, assets);
        packed.Add("packed-implicit", source.Files);

        byte[] Payload(string kind, string name) =>
            Convert.FromHexString(records.First(row => row[0] == "directed" && row[1] == kind && row[2] == name)[6]);
    }

    static void Append(StringBuilder rows, string name, string source, JsonObject root, MapAssetClosure assets)
    {
        string text = root.ToJsonString();
        var document = Read(text);
        var findings = MapPrefabValidation.ValidateFindings(document, assets);
        string result = findings.Count == 0 ? "ok" : string.Join('!', findings.Select(MapPrefabDocumentTraceTests.Fields));
        string detail = "-";
        if (findings.Count == 0 && document.Prefabs is { } set)
            detail = string.Join('/', set.Instances.Where(row => !row.Removed).Select(row =>
            {
                var asset = assets.GetPrefab(row.ResourceId);
                var reconciled = MapPrefabMaterializationOverrides.Reconcile(asset, row.Overrides);
                return string.Join(',', reconciled.EffectiveAsset.Children.Select(child =>
                    string.Join("~", child.Key.Kind, child.Key.Key, reconciled.Removed.Contains(child.Key) ? "1" : "0",
                        reconciled.EffectiveDigests[child.Key])));
            }));
        rows.AppendJoin('\t', name, source, text, result, detail).Append('\n');
    }

    static void Compare(string name, string rows)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_DOCUMENT_UPDATE") is { } folder)
            File.WriteAllText(Path.Combine(folder, name), rows);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, name)).ReplaceLineEndings("\n"), rows);
    }

    static void WriteRoot(JsonObject root, MapPrefabInventorySource source, string id, JsonObject manifest)
    {
        var address = source.Add(id, "assets/" + id, Encoding.UTF8.GetBytes(manifest.ToJsonString()));
        root["nativeAssets"]!.AsArray().Single(row => row!["id"]!.GetValue<string>() == id)!["sha256"] = address.Sha256;
    }

    static JsonObject Scene(string name) => Parse(File.ReadAllText(Path.Combine(Fixture, "maps", name, "whole.json")));
    static MapDocument Read(string text) => MapDocumentFile.ReadTextContents(text, new MapDocumentLoadOptions(), "prefab instance trace");
    static JsonObject Parse(string text) => JsonNode.Parse(text)!.AsObject();
    static JsonObject Copy(JsonObject row) => row.DeepClone().AsObject();
    static JsonArray List(params JsonNode?[] rows) => new(rows);
    static JsonArray Instances(JsonObject root) => root["prefabs"]!["instances"]!.AsArray();
    static JsonNode First(JsonObject root) => Instances(root)[0]!;
    static JsonArray Bindings(JsonNode instance) => instance["bindings"]!["entries"]!.AsArray();
    static JsonObject Key(string kind, string key) => new() { ["kind"] = kind, ["key"] = key };
    static JsonObject Storey(string id) => new() { ["type"] = "Storey", ["key"] = Key("Storey", id), ["name"] = "Attic" };
    static JsonObject Override(string kind, JsonNode child) => new()
    {
        ["type"] = kind, ["child"] = child["key"]!.DeepClone(), ["value"] = child.DeepClone(),
    };

    static JsonObject Marker(string id, string name) => new()
    {
        ["type"] = "Marker", ["key"] = Key("Marker", id),
        ["value"] = Parse($$"""
            {"payloadVersion":1,"id":"{{id}}","name":"{{name}}","position":{"x":0,"y":0,"z":0},
             "yawRadians":0,"role":"sample","enabled":true,"tags":[]}
            """),
    };

    static void Globals(JsonObject root, params JsonObject[] markers) => root["buildingIntent"] = new JsonObject
    {
        ["payloadVersion"] = 1, ["markers"] = List(markers.Select(row => row["value"]!.DeepClone()).ToArray()),
        ["lights"] = List(), ["roofLinks"] = List(), ["roofGroups"] = List(), ["roofs"] = List(), ["storeys"] = List(),
    };

    static void AddBinding(JsonNode instance, JsonNode child, string world, bool removed = false) =>
        Bindings(instance).Add(new JsonObject
        { ["child"] = child["key"]!.DeepClone(), ["worldId"] = world, ["removed"] = removed, ["numericId"] = null });
}
