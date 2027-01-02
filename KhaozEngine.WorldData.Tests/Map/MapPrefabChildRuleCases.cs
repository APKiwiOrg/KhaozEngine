using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapPrefabChildRuleCases
{
    internal sealed record Row(string Name, string Mode, string Edit, string Input);

    internal static IEnumerable<Row> Directed(string fixture)
    {
        var basis = Basis(fixture);
        foreach (var (name, kind) in new[] { ("prop", "placement"), ("light", "light"), ("marker", "marker"),
            ("roof", "roof"), ("group", "group"), ("plus", "storey"), ("medium", "water-medium"), ("water", "water-body"),
            ("floor", "surface"), ("i", "record") })
        {
            yield return Make("valid-" + kind, basis[name]);
            if (name != "plus")
                yield return Make("payload-id-" + kind, basis[name], change: child => child["key"]!["key"] = "other");
        }
        yield return Make("payload-kind", basis["plus"], change: c => c["key"]!["kind"] = "Light");
        yield return Make("key-before-pose", basis["prop"], change: c =>
        {
            c["key"]!["key"] = "\u2003";
            c["localTransform"] = Pose(0);
        });
        yield return Make("invalid-typed-key", basis["prop"], edit: "key-enum");
        yield return Make("pose-before-payload", basis["prop"], change: c =>
        {
            c["key"]!["key"] = "other";
            c["localTransform"] = Pose(0);
        });
        yield return Make("local-position-before-yaw", basis["prop"], edit: "local-position");
        yield return Make("local-yaw-before-scale", basis["prop"], edit: "local-yaw");
        yield return Make("placement-number-before-duplicate-pose", basis["prop"], edit: "numeric-id", change: c =>
            c["localTransform"] = Pose(2));
        yield return Make("placement-duplicate-pose-before-value", basis["prop"], change: c =>
        {
            c["localTransform"] = Pose(2);
            c["value"]!["scale"] = 0;
        });
        yield return Make("placement-value-pose-before-asset", basis["prop"], change: c =>
        {
            c["value"]!["scale"] = -1;
            c["value"]!["assetId"] = " ";
        });
        yield return Make("placement-value-position-before-scale", basis["prop"], edit: "placement-position");
        yield return Make("placement-asset-before-kind", basis["prop"], change: c =>
        {
            c["value"]!["assetId"] = " ";
            c["value"]!["kind"] = "";
        });
        yield return Make("placement-kind-before-tags", basis["prop"], edit: "null-tag", change: c => c["value"]!["kind"] = "");
        yield return Make("placement-null-tag", basis["prop"], edit: "null-tag");
        yield return Make("storey-name", basis["plus"], change: c => c["name"] = " ");

        yield return Make("surface-duplicates-before-ownership", basis["floor"], change: c =>
        {
            var patches = c["patches"]!.AsArray();
            patches[0]!["key"]!["surfaceId"] = "z-foreign";
            patches.Add(patches[1]!.DeepClone());
            patches.Add(patches[0]!.DeepClone());
        });
        yield return Make("surface-ownership-authored-order", basis["floor"], change: c =>
        {
            c["patches"]![0]!["key"]!["surfaceId"] = "z-foreign";
            c["patches"]![1]!["key"]!["surfaceId"] = "a-foreign";
        });
        yield return Make("surface-records", basis["floor"], change: c =>
            c["patches"]![0]!["records"]!.AsArray().Add(basis["m"]["value"]!.DeepClone()));
        yield return Make("surface-ownership-before-records", basis["floor"], change: c =>
        {
            c["patches"]![0]!["key"]!["surfaceId"] = "foreign";
            c["patches"]![0]!["records"]!.AsArray().Add(basis["m"]["value"]!.DeepClone());
        });
        yield return Make("local-prism-owner", basis["i"], change: c => c["value"]!["instanceId"] = "assigned");
        foreach (var row in AssetSlots(fixture, basis)) yield return row;
        yield return Make("water-required-value", basis["water"], edit: "missing-water", change: c => c["key"]!["key"] = "other");

        yield return Make("light-version-before-name", basis["light"], "light", change: c =>
        {
            c["value"]!["payloadVersion"] = 2;
            c["value"]!["id"] = " ";
        });
        yield return Make("light-blank-id", basis["light"], "light", change: c => c["value"]!["id"] = " ");
        yield return Make("light-position-before-colour", basis["light"], "light", "light-position");
        yield return Make("light-colour-before-intensity", basis["light"], "light", "light-colour", c => c["value"]!["intensity"] = -1);
        yield return Make("light-intensity-before-radius", basis["light"], change: c =>
        {
            c["value"]!["intensity"] = -1;
            c["value"]!["radius"] = 0;
        });
        yield return Make("light-radius-before-colour-range", basis["light"], change: c =>
        {
            c["value"]!["radius"] = 0;
            c["value"]!["colour"]!["x"] = -1;
        });
        yield return Make("light-colour-first-channel", basis["light"], change: c =>
        {
            c["value"]!["colour"]!["z"] = -1;
            c["value"]!["colour"]!["y"] = -2;
        });
        yield return Make("light-owner-before-exclusion", basis["light"], change: c =>
        {
            c["value"]!["owner"]!["kind"] = "Surface";
            c["value"]!["shadowExclusion"]!["margin"] = -1;
        });
        yield return Make("light-owner-scope-before-kind", basis["light"], edit: "owner-enums");
        yield return Make("light-owner-id", basis["light"], change: c => c["value"]!["owner"]!["id"] = " ");
        yield return Make("shadow-none", basis["light"], "shadow", change: c => Shadow(c, """{"kind":"None"}"""));
        yield return Make("shadow-none-fields", basis["light"], change: c => Shadow(c, """{"kind":"None","radius":0}"""));
        yield return Make("shadow-sphere-zero", basis["light"], "shadow", change: c => Shadow(c, """{"kind":"NearSphere","radius":0}"""));
        yield return Make("shadow-sphere-missing", basis["light"], change: c => Shadow(c, """{"kind":"NearSphere","margin":0}"""));
        yield return Make("shadow-sphere-range", basis["light"], change: c => Shadow(c, """{"kind":"NearSphere","radius":-1}"""));
        yield return Make("shadow-sphere-fields", basis["light"], change: c => Shadow(c, """{"kind":"NearSphere","radius":1,"margin":0}"""));
        yield return Make("shadow-sphere-nonfinite", basis["light"], "shadow", "sphere-infinite", c =>
            Shadow(c, """{"kind":"NearSphere","radius":0,"margin":0}"""));
        yield return Make("shadow-box-owner-before-bounds", basis["light"], "shadow", change: c =>
        {
            c["value"]!["owner"] = null;
            c["value"]!["shadowExclusion"]!["margin"] = -1;
        });
        yield return Make("shadow-box-strict-bounds", basis["light"], "shadow", change: c =>
            c["value"]!["shadowExclusion"]!["min"]!["z"] = 1);
        yield return Make("shadow-box-equal-x", basis["light"], "shadow", change: c =>
            c["value"]!["shadowExclusion"]!["min"]!["x"] = c["value"]!["shadowExclusion"]!["max"]!["x"]!.DeepClone());
        yield return Make("shadow-box-margin", basis["light"], change: c => c["value"]!["shadowExclusion"]!["margin"] = -1);
        yield return Make("shadow-enum", basis["light"], "shadow", "shadow-enum");

        yield return Make("marker-ordered-findings", basis["marker"], "marker", "marker-findings", c =>
        {
            c["value"]!["name"] = " ";
            c["value"]!["role"] = "";
            c["value"]!["archetypeId"] = "";
            c["value"]!["supportBinding"]!["spaceId"] = " ";
            c["value"]!["supportBinding"]!["searchBelow"] = -1;
            c["value"]!["supportBinding"]!["searchAbove"] = -2;
        });
        yield return Make("marker-id-before-name", basis["marker"], "marker", change: c =>
        {
            c["value"]!["id"] = "";
            c["value"]!["name"] = "";
        });
        yield return Make("marker-empty-role", basis["marker"], change: c => c["value"]!["role"] = "");
        yield return Make("marker-payload-one-forbids-height", basis["marker"], change: c => c["value"]!["payloadVersion"] = 1);
        yield return Make("marker-payload-one-forbids-binding", basis["marker"], change: c =>
        {
            c["value"]!["payloadVersion"] = 1;
            ((JsonObject)c["value"]!).Remove("heightMode");
        });
        yield return Make("marker-payload-one-forbids-archetype", basis["marker"], change: c =>
        {
            c["value"]!["payloadVersion"] = 1;
            ((JsonObject)c["value"]!).Remove("heightMode");
            ((JsonObject)c["value"]!).Remove("supportBinding");
        });
        yield return Make("marker-version", basis["marker"], change: c => c["value"]!["payloadVersion"] = 3);
        yield return Make("marker-height-required", basis["marker"], change: c => ((JsonObject)c["value"]!).Remove("heightMode"));
        yield return Make("marker-height-enum", basis["marker"], "marker", "height-enum");
        yield return Make("marker-explicit-forbids-binding", basis["marker"], edit: "marker-y", change: c => c["value"]!["heightMode"] = "Explicit");
        yield return Make("marker-support-requires-binding", basis["marker"], edit: "marker-y",
            change: c => ((JsonObject)c["value"]!).Remove("supportBinding"));
        yield return Make("marker-support-positive-height", basis["marker"], change: c => c["value"]!["position"]!["y"] = 2);
        yield return Make("marker-support-negative-zero", basis["marker"], edit: "negative-zero");
        yield return Make("marker-support-surface-name", basis["marker"], change: c =>
            c["value"]!["supportBinding"] = JsonNode.Parse("""{"kind":"Surface","surfaceId":" "}"""));
        yield return Make("marker-support-reference-height", basis["marker"], edit: "binding-height");
        yield return Make("marker-support-upper-extent", basis["marker"], change: c =>
            c["value"]!["supportBinding"]!["searchAbove"] = -1);
        yield return Make("marker-support-kind-enum", basis["marker"], "marker", "binding-enum");

        yield return Make("roof-placement-before-rooms", basis["roof"], change: c =>
        {
            c["value"]!["roof"]!["kind"] = "Surface";
            c["value"]!["rooms"]![0]!["kind"] = "Placement";
        });
        yield return Make("roof-room-encounter-order", basis["roof"], change: c =>
        {
            c["value"]!["rooms"]![0]!["kind"] = "Placement";
            c["value"]!["rooms"]![1]!["kind"] = "Surface";
            c["value"]!["groups"]![0]!["kind"] = "Marker";
        });
        yield return Make("roof-group-before-height", basis["roof"], edit: "roof-height",
            change: c => c["value"]!["groups"]![0]!["kind"] = "Record");
        yield return Make("roof-height", basis["roof"], edit: "roof-height");
        yield return Make("roof-group-room-order", basis["group"], change: c =>
        {
            c["value"]!["rooms"]![0]!["kind"] = "Surface";
            c["value"]!["rooms"]![1]!["kind"] = "Placement";
        });
        yield return Make("roof-group-blank-id", basis["group"], change: c =>
        {
            c["key"]!["key"] = " ";
            c["value"]!["id"] = " ";
        });
        yield return Make("target-syntax-before-slots", basis["storey"], change: c => c["references"]![0]!["target"]!["id"] = " ");
        yield return Make("slot-count", basis["storey"]);
        foreach (var row in PublicScenes(fixture))
            yield return row;
    }

    internal static IEnumerable<Row> Seeded(string fixture)
    {
        var basis = Basis(fixture);
        for (int index = 0; index < 36; index++)
        {
            var roll = new Dice((uint)index + 0xF7930F41U);
            string name = index.ToString(CultureInfo.InvariantCulture);
            JsonObject child = (JsonObject)basis[(index % 4) switch { 0 => "light", 1 => "roof", 2 => "marker", _ => "prop" }].DeepClone();
            var value = child["value"]!;
            value["id"] = "zed-" + name;
            child["key"]!["key"] = "zed-" + name;
            if (index % 4 == 1)
            {
                var rooms = value["rooms"]!.AsArray();
                var ids = new[] { "\uE000", "\U00010000", "aaa", "zzz" };
                roll.Shuffle(ids);
                for (int i = 0; i < rooms.Count; i++) rooms[i]!["id"] = ids[i];
            }
            if (index % 4 is 2 or 3)
            {
                var tags = new[] { "zeta", "alpha", "Alpha", "\U00010000", "\uE000" };
                roll.Shuffle(tags);
                value["tags"] = new JsonArray(tags.Take(roll.Below(tags.Length + 1)).Select(tag => (JsonNode?)JsonValue.Create(tag)).ToArray());
            }
            if (index % 4 == 2)
            {
                value["heightMode"] = "Explicit";
                ((JsonObject)value).Remove("supportBinding");
            }
            if (index % 3 == 1)
            {
                for (int hit = 0; hit < index % 5 % 3 + 1; hit++)
                    switch (index % 4)
                    {
                        case 0: value[roll.Below(2) == 0 ? "intensity" : "radius"] = -1 - hit; break;
                        case 1: value["rooms"]![roll.Below(3)]!["kind"] = "Placement"; break;
                        case 2: value[roll.Below(2) == 0 ? "archetypeId" : "role"] = " "; break;
                        default: value[roll.Below(2) == 0 ? "assetId" : "kind"] = " "; break;
                    }
            }
            string input = child.ToJsonString();
            if (index % 3 == 2)
            {
                int at = input.IndexOf("zed-", StringComparison.Ordinal);
                char[] bytes = input.ToCharArray();
                for (int hit = 0; hit < 1 + roll.Below(3); hit++) bytes[at + hit] = (char)('A' + roll.Below(26));
                input = new string(bytes);
            }
            yield return new Row("seed/" + name, "child", "-", input);
        }
    }

    static Row Make(string name, JsonObject source, string mode = "child", string edit = "-", Action<JsonObject>? change = null)
    {
        var child = (JsonObject)source.DeepClone();
        change?.Invoke(child);
        return new Row(name, mode, edit, child.ToJsonString());
    }

    static Dictionary<string, JsonObject> Basis(string fixture)
    {
        var rows = File.ReadLines(Path.Combine(fixture, "prefab-walk.tsv")).Select(line => line.Split('\t', 4))
            .Where(cell => cell[0].StartsWith("prefabs/", StringComparison.Ordinal) || cell[0] is "surface/floor" or "record-prism/i" or "record-space/m")
            .ToDictionary(cell => cell[0].Split('/')[1], cell => JsonNode.Parse(cell[2])!.AsObject(), StringComparer.Ordinal);
        var patches = rows["floor"]["patches"]!.AsArray();
        patches.RemoveAt(2);
        rows["i"]["value"]!["instanceId"] = "";
        var roof = rows["roof"]["value"]!;
        roof["roof"]!["kind"] = "Placement";
        roof["rooms"]![1]!["scope"] = "World";
        return rows;
    }

    static JsonNode Pose(float scale) => new JsonObject
    {
        ["position"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = 0 },
        ["yawRadians"] = 0,
        ["scale"] = scale
    };

    static IEnumerable<Row> AssetSlots(string fixture, IReadOnlyDictionary<string, JsonObject> basis)
    {
        const string owner = "owner";
        const string resource = "resource";
        const string implicitSurface = owner + "/" + resource + "/floor";
        var placement = basis["prop"].DeepClone().AsObject();
        placement["key"]!["key"] = owner;
        var value = placement["value"]!;
        value["id"] = owner;
        value["x"] = 0;
        value["y"] = 0;
        value["z"] = 0;
        value["yaw"] = 0;
        value["scale"] = 1;
        placement.Remove("localTransform");

        var reference = MapPrefabWalkCases.Directed(fixture).Single(row => row.Name == "record-link/l");
        var link = JsonNode.Parse(reference.Input)!.AsObject();
        link["value"]!["openings"] = JsonNode.Parse("""
            [{"id":"$parent","anchor":{"surfaceId":"$parent","slotX":"0","slotZ":"0"}}]
            """);
        yield return Asset("parent-placeholder-in-opening", link);
        yield return Asset("implicit-owner-empty-component", basis["m"], surface: owner + "/" + resource + "//floor");
        yield return Asset("implicit-owner-suppressed", basis["m"], suppressed: true);
        var outdoors = basis["m"].DeepClone().AsObject();
        outdoors["value"]!["kind"] = (int)MapSpaceKind.Exterior;
        yield return Asset("implicit-owner-record-pose", outdoors);

        Row Asset(string name, JsonObject record, string surface = implicitSurface, bool suppressed = false)
        {
            var child = record.DeepClone().AsObject();
            child["anchor"]!["surfaceId"] = surface;
            child.Remove("localTransform");
            var (_, occurrences) = MapPrefabReferenceWalker.Child(MapPrefabJson.ReadChild(child.ToJsonString()),
                MapPrefabReferenceMap.Identity);
            child["references"] = new JsonArray(occurrences.Select(slot => (JsonNode)new JsonObject
            {
                ["path"] = slot.Path,
                ["target"] = new JsonObject
                {
                    ["scope"] = slot.Path == "/anchor/surfaceId" || slot.Id == "$parent" ? "Local" : "World",
                    ["kind"] = slot.Kind.ToString(),
                    ["id"] = slot.Id,
                }
            }).ToArray());
            var asset = new JsonObject
            {
                ["payloadVersion"] = 1,
                ["id"] = "trace",
                ["children"] = new JsonArray(placement.DeepClone(), child),
                ["roofs"] = new JsonArray(),
            };
            if (suppressed)
                asset["materializedAttachments"] = JsonNode.Parse("""
                    [{"placement":{"scope":"Local","kind":"Placement","id":"owner"},
                      "resourceId":"resource","resourceSha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                      "kind":"Support","placementFrame":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"children":[]}]
                    """);
            return new(name, "asset", "-", asset.ToJsonString());
        }
    }

    static void Shadow(JsonObject child, string value) => child["value"]!["shadowExclusion"] = JsonNode.Parse(value);

    static IEnumerable<Row> PublicScenes(string fixture)
    {
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked" })
        {
            string prefix = scene + "/";
            var publicSurface = File.ReadLines(Path.Combine(fixture, "prefab-walk.tsv")).Select(line => line.Split('\t', 4))
                .First(parts => parts[0].StartsWith(prefix, StringComparison.Ordinal));
            var child = JsonNode.Parse(publicSurface[2])!.AsObject();
            foreach (var patch in child["patches"]!.AsArray())
                patch!["records"]!.AsArray().Clear();
            yield return Make("scene/" + publicSurface[0], child);
        }
        var house = JsonNode.Parse(File.ReadAllText(Path.Combine(fixture, "maps", "rooms", "assets", "house")))!;
        foreach (var node in house["children"]!.AsArray())
        {
            var child = node!.AsObject();
            if ((string?)child["type"] is "Placement" or "Storey")
                yield return Make("scene/rooms/" + (string?)child["key"]!["key"], child);
        }
        house["id"] = "trace";
        var deck = house["children"]!.AsArray().Single(c => (string?)c!["type"] == "Surface")!;
        foreach (string slot in new[] { "-1", "1" })
        {
            var patches = deck["patches"]!.AsArray();
            var (patch, reference) = (patches[0]!.DeepClone(), deck["references"]![0]!.DeepClone());
            patch["key"]!["slotX"] = slot;
            reference["path"] = $"/patches/{patches.Count}/key/surfaceId";
            patches.Add(patch);
            deck["references"]!.AsArray().Add(reference);
        }
        var children = house["children"]!.AsArray();
        var twin = children.Single(c => (string?)c!["key"]!["key"] == "lower")!.DeepClone();
        twin["key"]!["key"] = "lower-twin";
        twin["value"]!["id"] = "lower-twin";
        twin["value"]!["aliasOf"] = new JsonObject { ["id"] = "lower", ["anchor"] = twin["anchor"]!.DeepClone() };
        foreach (var (at, path, kind, id) in new[] { (1, "anchor/surfaceId", "Surface", "deck"), (2, "id", "Record", "lower") })
            twin["references"]!.AsArray().Insert(at, new JsonObject { ["path"] = "/value/aliasOf/" + path, ["target"] = new JsonObject { ["scope"] = "Local", ["kind"] = kind, ["id"] = id } });
        children.Insert(children.IndexOf(Ring(house)) + 1, twin);
        yield return new("building/rooms-with-their-rings", "asset", "-", house.ToJsonString());
        JsonNode Ring(JsonNode building) => building["children"]!.AsArray().Single(c => (string?)c!["key"]!["key"] == "lower-domain")!;
        foreach (string slot in new[] { "-1", "1" })
        {
            var parted = house.DeepClone();
            Ring(parted)["anchor"]!["slotX"] = slot;
            yield return new("building/ring-in-patch" + slot, "asset", "-", parted.ToJsonString());
        }
        var ringless = house.DeepClone();
        ringless["children"]!.AsArray().Remove(Ring(ringless));
        yield return new("building/room-without-ring", "asset", "-", ringless.ToJsonString());
    }
}
