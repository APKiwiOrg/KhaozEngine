using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal sealed class MapPrefabDocumentCases(string fixture)
{
    JsonObject Scene(string name) => Parse(File.ReadAllText(Path.Combine(fixture, "maps", name, "whole.json")));

    JsonObject Basis(string name) => Parse(File.ReadLines(Path.Combine(fixture, "prefab-roots.tsv"))
        .First(row => row.StartsWith(name + "\t", StringComparison.Ordinal)).Split('\t', 2)[1]);

    static JsonObject Parse(string value) => JsonNode.Parse(value)!.AsObject();
    static JsonObject Copy(JsonObject value) => value.DeepClone().AsObject();
    static JsonArray Array(params JsonNode?[] items) => new(items);
    static JsonNode Set(JsonObject root) => root["prefabs"]!;
    static JsonNode Instance(JsonObject root) => Set(root)["instances"]![0]!;
    static JsonArray Bindings(JsonObject root) => Instance(root)["bindings"]!["entries"]!.AsArray();
    static JsonNode Intent(JsonObject root) => root["buildingIntent"]!;

    internal IEnumerable<(string, JsonObject)> Directed()
    {
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked" })
            yield return ("public-" + scene, Scene(scene));
        var rooms = Scene("rooms");
        yield return Edit("resolver-missing", rooms, root => root.Remove("resolverIdentity"));
        yield return Edit("resolver-payload-before-set", rooms, root =>
        {
            root["resolverIdentity"]!["payloadVersion"] = 3;
            Set(root)["payloadVersion"] = 4;
        });
        yield return Edit("resolver-version", rooms, root => root["resolverIdentity"]!["resolverVersion"] = 1);
        yield return Edit("resolver-recipe", rooms, root => root["supportRecipe"] = "LegacyXzCallbackV1");
        yield return Edit("set-payload-before-expansion", rooms, root =>
        {
            Set(root)["payloadVersion"] = 2;
            Set(root)["expansionVersion"] = 3;
        });
        yield return Edit("set-expansion", rooms, root => Set(root)["expansionVersion"] = 3);
        yield return Edit("instance-duplicate-before-fields", rooms, root =>
        {
            Instance(root)["resourceSha256"] = "bad";
            Set(root)["instances"]!.AsArray().Add(Instance(root).DeepClone());
        });
        yield return Edit("transfer-duplicate-before-instances", rooms, root =>
        {
            Instance(root)["resourceSha256"] = "bad";
            var row = Transfer(Instance(root)["id"]!.GetValue<string>(), Bindings(root)[0]!);
            Set(root)["transfers"] = Array(row, row.DeepClone());
        });
        yield return Edit("resource-before-pin", rooms, root => { Instance(root)["resourceId"] = " "; Instance(root)["resourceSha256"] = "bad"; });
        yield return Edit("pin-before-scale", rooms, root => { Instance(root)["resourceSha256"] = "bad"; Instance(root)["transform"]!["scale"] = 0; });
        yield return Edit("instance-scale", rooms, root => Instance(root)["transform"]!["scale"] = 0);
        yield return Edit("binding-duplicate-before-id", rooms, root =>
        {
            Bindings(root)[0]!["worldId"] = " ";
            Bindings(root).Add(Bindings(root)[0]!.DeepClone());
        });
        yield return Edit("binding-number-kind", rooms, root => Bindings(root)[1]!["numericId"] = "5");
        yield return Edit("unpacked-live", rooms, root => Instance(root)["unpacked"] = true);
        yield return Edit("packed-transfers", rooms, root =>
        {
            Instance(root)["removed"] = true;
            Set(root)["transfers"] = Array(Transfer(Instance(root)["id"]!.GetValue<string>(), Bindings(root)[0]!));
        });
        var unpack = Copy(rooms);
        var binding = Bindings(unpack)[0]!.DeepClone();
        Bindings(unpack).Clear();
        Bindings(unpack).Add(binding);
        Instance(unpack)["removed"] = true;
        Instance(unpack)["unpacked"] = true;
        string source = Instance(unpack)["id"]!.GetValue<string>();
        yield return ("unpacked-missing-transfer", Copy(unpack));
        Set(unpack)["transfers"] = Array(Transfer(source, binding));
        yield return ("unpacked-exact-transfer", Copy(unpack));
        yield return Edit("unpacked-different-transfer", unpack, root => Set(root)["transfers"]![0]!["binding"]!["worldId"] = "mismatch");
        yield return Edit("unpacked-dormant-transfer", unpack, root => Bindings(root)[0]!["removed"] = true);
        yield return Edit("unpacked-unknown-transfer", unpack, root =>
        {
            var extra = Bindings(root)[0]!.DeepClone();
            extra["child"]!["key"] = "unknown";
            Set(root)["transfers"]!.AsArray().Add(Transfer(source, extra));
        });

        var authored = Basis("prefabs");
        var overrides = Instance(authored)["overrides"]!.AsArray();
        var accepted = Copy(rooms);
        Instance(accepted)["overrides"] = Array(overrides[0]!.DeepClone());
        foreach (var row in overrides.Where(row => row!["type"]!.GetValue<string>() is "Remove" or "Add" or "Placement" or "Transform"))
            yield return Edit("override-" + row!["type"]!.GetValue<string>(), rooms,
                root => Instance(root)["overrides"] = Array(row.DeepClone()));
        yield return Edit("override-duplicate", accepted, root => Instance(root)["overrides"]!.AsArray().Add(overrides[0]!.DeepClone()));
        yield return Edit("override-replacement-key", accepted, root => Instance(root)["overrides"]![0]!["child"]!["key"] = "different");
        var remove = Parse("""{"type":"Remove","child":{"kind":"Storey","key":"storey"}}""");
        yield return Edit("previous-nested-removal", rooms, root =>
        {
            var outer = Copy(remove);
            outer["previous"] = remove.DeepClone();
            Instance(root)["overrides"] = Array(outer);
        });
        yield return Edit("previous-different-key", rooms, root =>
        {
            var outer = Copy(remove);
            outer["child"]!["key"] = "other";
            outer["previous"] = overrides[0]!.DeepClone();
            Instance(root)["overrides"] = Array(outer);
        });
        yield return Edit("placement-override-key-kind", rooms, root =>
        {
            var row = overrides.First(value => value!["type"]!.GetValue<string>() == "Placement")!.DeepClone();
            row["child"]!["kind"] = "Storey";
            Instance(root)["overrides"] = Array(row);
        });

        var capture = Parse("""
            {"placementId":"roof","resourceId":"floor","resourceSha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
             "kind":"Support","children":[{"localChild":{"kind":"Surface","key":"surface"},"worldId":"ww",
             "anchor":null,"ownerLocalPose":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},
             "sourceDigest":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"}]}
            """);
        var withCapture = Copy(rooms);
        Set(withCapture)["attachments"] = Array(capture.DeepClone());
        yield return ("captured-shape", Copy(withCapture));
        yield return Edit("captured-duplicate", withCapture, root => Set(root)["attachments"]!.AsArray().Add(capture.DeepClone()));
        yield return Edit("captured-kind", withCapture, root => Set(root)["attachments"]![0]!["kind"] = "Light");
        yield return Edit("captured-pose-before-digest", withCapture, root =>
        {
            var row = Set(root)["attachments"]![0]!["children"]![0]!;
            row["ownerLocalPose"]!["scale"] = 0;
            row["sourceDigest"] = "bad";
        });

        var intent = ValidIntent();
        yield return ("intent-structure", Copy(intent));
        yield return Edit("intent-version", intent, root => Intent(root)["payloadVersion"] = 2);
        yield return Edit("light-shadow", intent, root => Intent(root)["lights"]![0]!["owner"] = null);
        yield return Edit("marker-collected", intent, root =>
        {
            var marker = Intent(root)["markers"]![0]!;
            marker["role"] = " ";
            marker["name"] = " ";
        });
        yield return Edit("roof-owner-kind", intent, root => Intent(root)["roofLinks"]![0]!["roof"]!["kind"] = "Record");
        yield return Edit("roof-group-room-kind", intent, root => Intent(root)["roofGroups"]![1]!["rooms"]![0]!["kind"] = "Light");
        yield return Edit("roof-inventory-duplicate", intent, root => Intent(root)["roofs"]!.AsArray().Add(Intent(root)["roofs"]![0]!.DeepClone()));
        yield return Edit("storey-owner", intent, root => Intent(root)["storeys"]![0]!["instanceId"] = "absent");
        yield return Edit("storey-version", intent, root => Intent(root)["storeys"]![0]!["payloadVersion"] = 2);

        var native = Basis("transforms");
        yield return ("native-poses", Copy(native));
        yield return Edit("native-pose-duplicate", native, root => root["nativeResourceTransforms"]!.AsArray().Add(root["nativeResourceTransforms"]![0]!.DeepClone()));
        yield return Edit("native-pose-scale-before-pin", native, root =>
        {
            root["nativeResourceTransforms"]![0]!["transform"]!["scale"] = 0;
            root["nativeResourceTransforms"]![0]!["sourceDigest"] = "bad";
        });

        var prismScene = Scene("rooms");
        var prism = Instance(Basis("record-prism"))["overrides"]![0]!["value"]!["value"]!.DeepClone();
        prism["instanceId"] = "";
        prism["storeyId"] = "s";
        prismScene["surfacePatches"]![0]!["records"]!.AsArray().Add(prism);
        var standalone = Parse("""
            {"payloadVersion":1,"roofLinks":[],"roofGroups":[],"roofs":[],"lights":[],"markers":[],
             "storeys":[{"payloadVersion":1,"id":"s","name":"Ground","instanceId":null}]}
            """);
        yield return ("prism-missing-storey", Copy(prismScene));
        yield return ("tiled-prism-missing-storey", Copy(prismScene));
        prismScene["buildingIntent"] = standalone;
        yield return ("prism-standalone-storey", Copy(prismScene));
        yield return Edit("prism-has-instance", prismScene,
            root => root["surfacePatches"]![0]!["records"]!.AsArray().Last()!["instanceId"] = "x");
        yield return Edit("prism-transfer-no-live-storey", prismScene, root =>
        {
            var record = Parse("""{"child":{"kind":"Record","key":"prism"},"worldId":"p","numericId":null,"removed":false}""");
            record["worldId"] = (string?)prism["id"];
            Set(root)["transfers"] = Array(Transfer("standalone", record));
        });
        yield return Edit("prism-transferred-twice", prismScene, root =>
        {
            var record = Parse("""{"child":{"kind":"Record","key":"prism"},"worldId":"p","numericId":null,"removed":false}""");
            record["worldId"] = (string?)prism["id"];
            Set(root)["transfers"] = Array(Transfer("standalone", record), Transfer("second", Copy(record)));
        });
    }

    internal JsonObject CanonicalSize()
    {
        var root = Scene("rooms");
        Set(root)["instances"]!.AsArray().RemoveAt(1);
        Instance(root).AsObject().Remove("parentSpace");
        Bindings(root).Clear();
        Instance(root)["overrides"] = ListForSize();
        return root;

        static JsonArray ListForSize() => Array(Parse("""
            {"type":"Add","child":{"kind":"Storey","key":"new"},"value":{"type":"Storey",
             "key":{"kind":"Storey","key":"new"},"name":"Another floor"}}
            """));
    }

    JsonObject ValidIntent()
    {
        var intent = Basis("intent");
        foreach (var row in Intent(intent)["roofLinks"]!.AsArray())
            row!["roof"]!["kind"] = "Placement";
        foreach (var row in Intent(intent)["roofs"]!.AsArray())
            row!["kind"] = "Placement";
        foreach (var row in Intent(intent)["storeys"]!.AsArray())
            row!["instanceId"] = null;
        return intent;
    }

    internal IEnumerable<(string, JsonObject)> Seeded()
    {
        var rich = Scene("rooms");
        rich["buildingIntent"] = Intent(ValidIntent()).DeepClone();
        var random = new Random(1672);
        for (int i = 0; i < 18; ++i)
        {
            var root = Copy(rich);
            var instances = Set(root)["instances"]!.AsArray();
            int target = random.Next(instances.Count);
            for (int edit = 0; edit <= i % 3; ++edit)
            {
                var row = instances[(target + edit) % instances.Count]!;
                switch (random.Next(11))
                {
                    case 0: row["id"] = " "; break;
                    case 1: row["resourceSha256"] = "bad"; break;
                    case 2: row["unpacked"] = true; break;
                    case 3: row["transform"]!["scale"] = 0; break;
                    case 4: row["bindings"]!["entries"]![0]!["worldId"] = ""; break;
                    case 5: Intent(root)["payloadVersion"] = 3; break;
                    case 6: Intent(root)["lights"]![0]!["radius"] = 0; break;
                    case 7: Intent(root)["markers"]![1]!["name"] = ""; break;
                    case 8: Intent(root)["roofLinks"]![0]!["groups"]![0]!["kind"] = "Surface"; break;
                    case 9: Intent(root)["roofGroups"]![1]!["rooms"]![0]!["kind"] = "Light"; break;
                    default: Intent(root)["storeys"]![0]!["instanceId"] = "unknown"; break;
                }
            }
            yield return ($"seed-{i:00}", root);
        }
    }

    static JsonObject Transfer(string source, JsonNode binding) => new()
    {
        ["instanceId"] = source,
        ["binding"] = binding.DeepClone(),
    };

    static (string, JsonObject) Edit(string name, JsonObject root, Action<JsonObject> change)
    {
        var copy = Copy(root);
        change(copy);
        return (name, copy);
    }
}
