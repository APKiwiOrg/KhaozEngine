using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapPrefabOwnershipCases
{
    static readonly string Digest = new('a', 64);
    static readonly string OtherDigest = new('b', 64);

    internal static IEnumerable<(string Name, JsonObject Root, string Numbers)> Directed(string fixture)
    {
        foreach (string name in new[] { "cave", "river", "rooms", "shore", "stacked" })
            yield return (name, JsonNode.Parse(File.ReadAllText(Path.Combine(fixture, "maps", name, "whole.json")))!.AsObject(), "-");

        var inactive = Root();
        inactive.Remove("prefabs");
        yield return ("registry-inactive", inactive, "-");

        var reserved = Root([Instance("\uE000", Binding("Placement", "second", "shared", 3)),
                             Instance("\U00010000", Binding("Placement", "first", "shared", 2))]);
        yield return ("binding-ordinal", reserved, "-");
        var longId = string.Concat(Enumerable.Repeat("\U00010000λ", 45));
        yield return ("long-bound-owner", Root([Instance("gone", Binding("Placement", "child", longId, 4, true))],
            placements: [Placement(longId, 4)]), "-");

        var binding = Binding("Placement", "local", "shared", 5);
        yield return ("live-reservation", Root([Instance("source", binding.DeepClone())], placements: [Placement("shared", 5)]), "-");
        var removed = Instance("source", binding.DeepClone());
        removed["removed"] = true;
        removed["unpacked"] = true;
        var transfer = Transfer("source", binding.DeepClone());

        yield return ("exact-transfer", Root([removed.DeepClone()], [transfer.DeepClone()], placements: [Placement("shared", 5)]), "-");
        yield return ("transfer-numeric", Root([removed.DeepClone()], [transfer.DeepClone()], placements: [Placement("shared", 6)]), "-");
        yield return ("transfer-numeric-absent", Root([removed.DeepClone()], [transfer.DeepClone()], placements: [Placement("shared", null)]), "-");
        yield return ("transfer-two-owners", Root([removed.DeepClone()], [transfer.DeepClone()], placements: [Placement("shared", 5), Placement("shared", 5)]), "-");
        yield return ("transfer-duplicate", Root([removed.DeepClone()], [transfer.DeepClone(), transfer.DeepClone()]), "-");
        var wrongTransfer = Transfer("source", Binding("Placement", "other-child", "shared", 5));
        yield return ("transfer-mismatch-before-duplicate", Root([removed.DeepClone()], [transfer.DeepClone(), wrongTransfer]), "-");
        var unpacked = removed.DeepClone();
        unpacked["unpacked"] = false;
        yield return ("transfer-requires-unpacked", Root([unpacked], [transfer.DeepClone()]), "-");
        yield return ("retired-identifier", Root([removed.DeepClone()], [Transfer("source", binding.DeepClone(), true)], placements: [Placement("shared", 5)]), "-");
        yield return ("missing-owner-order", Root(transfers: [Transfer("source", Binding("Placement", "z", "\uE000", 6)),
            Transfer("source", Binding("Placement", "a", "\U00010000", 5)), Transfer("other", Binding("Record", "r", "\U00010000", null))]), "-");

        var intentRows = File.ReadLines(Path.Combine(fixture, "prefab-roots.tsv")).Single(line => line.StartsWith("intent\t", StringComparison.Ordinal));
        var intent = JsonNode.Parse(intentRows.Split('\t', 2)[1])!["buildingIntent"]!;
        foreach (var (list, kind) in new[] { ("lights", "Light"), ("markers", "Marker"), ("roofLinks", "RoofLink"), ("roofGroups", "RoofGroup"), ("storeys", "Storey") })
        {
            var copy = intent.DeepClone();
            var rows = copy[list]!.AsArray();
            var first = rows[0]!;
            if (kind == "Storey") first["instanceId"] = null;
            string id = (string)first["id"]!;
            var root = Root([Instance("source", Binding(kind, "child", id, null))]);
            root["buildingIntent"] = copy;
            yield return ("global-" + kind, root, "-");
            if (kind == "Storey")
            {
                var owned = root.DeepClone().AsObject();
                owned["buildingIntent"]!["storeys"]![0]!["instanceId"] = "source";
                yield return ("owned-storey", owned, "-");
            }
        }

        var water = JsonNode.Parse(File.ReadAllText(Path.Combine(fixture, "maps", "river", "whole.json")))!["water"]!;
        foreach (var (list, kind, member) in new[] { ("media", "WaterMedium", "key"), ("bodies", "WaterBody", "id") })
        {
            string id = (string)water[list]![0]![member]!;
            var root = Root([Instance("source", Binding(kind, "child", id, null))]);
            root["water"] = water.DeepClone();
            yield return ("global-" + kind, root, "-");
        }

        foreach (var kind in new[] { "Surface", "Record" })
        {
            var root = AttachmentRoot();
            root["prefabs"]!["instances"] = new JsonArray(Instance("source", Binding(kind, "collision", kind == "Surface" ? "floor" : "room", null)));
            root["prefabs"]!["transfers"] = new JsonArray();
            root["prefabs"]!["attachments"] = new JsonArray();
            yield return ("standalone-" + kind, root, "-");
        }

        yield return ("attachment-accepted", AttachmentRoot(), "-");
        var indexed = AttachmentRoot();
        indexed["surfacePatches"] = new JsonArray();
        yield return ("attachment-indexed-anchor", indexed, "indexed");
        var absentOwner = AttachmentRoot();
        absentOwner["placements"] = new JsonArray();
        yield return ("attachment-owner", absentOwner, "-");
        var duplicateProducer = AttachmentRoot();
        var attachments = duplicateProducer["prefabs"]!["attachments"]!.AsArray();
        attachments.Add(attachments[0]!.DeepClone());
        yield return ("attachment-producer", duplicateProducer, "-");
        var noTransfer = AttachmentRoot();
        noTransfer["prefabs"]!["transfers"] = new JsonArray();
        yield return ("attachment-transfer-missing", noTransfer, "-");
        var wrongChild = AttachmentRoot();
        Attached(wrongChild)["localChild"]!["key"] = "different";
        yield return ("attachment-transfer-child", wrongChild, "-");
        var retiredRow = AttachmentRoot();
        retiredRow["prefabs"]!["attachments"]![0]!["retired"] = true;
        yield return ("attachment-transfer-retirement", retiredRow, "-");
        var noAnchor = AttachmentRoot();
        Attached(noAnchor)["anchor"] = null;
        yield return ("attachment-anchor-missing", noAnchor, "-");
        var wrongAnchor = AttachmentRoot();
        Attached(wrongAnchor)["anchor"]!["slotZ"] = "3";
        yield return ("attachment-anchor-wrong", wrongAnchor, "-");
        var noPin = AttachmentRoot();
        noPin["nativeResourceTransforms"] = new JsonArray();
        yield return ("attachment-pin-missing", noPin, "-");
        var wrongPin = AttachmentRoot();
        Attached(wrongPin)["sourceDigest"] = OtherDigest;
        yield return ("attachment-pin-digest", wrongPin, "-");
        var fullyRetired = AttachmentRoot();
        fullyRetired["prefabs"]!["attachments"]![0]!["retired"] = true;
        fullyRetired["prefabs"]!["transfers"]![0]!["retired"] = true;
        fullyRetired["surfacePatches"] = new JsonArray();
        fullyRetired["placements"] = new JsonArray();
        fullyRetired["nativeResourceTransforms"] = new JsonArray();
        yield return ("attachment-retired", fullyRetired, "-");

        var numbers = Root([Instance("z", Binding("Placement", "z", "z", 9)), Instance("a", Binding("Placement", "a", "a", 9)), removed.DeepClone()],
            [transfer.DeepClone(), Transfer("other", Binding("Placement", "retired", "retired", 9), true)],
            placements: [Placement("shared", 5), Placement("second", 5), Placement("maximum", long.MaxValue)]);
        yield return ("numeric-order", numbers, "-");
        yield return ("numeric-legacy-high-water", numbers.DeepClone().AsObject(), "{\"mark\":4,\"require\":false}");
        yield return ("numeric-negative-and-zero", numbers.DeepClone().AsObject(), "{\"mark\":-4,\"placements\":[0,0,-1]}");
    }

    internal static IEnumerable<(string Name, JsonObject Root, string Numbers)> Seeded()
    {
        for (int index = 0; index < 32; ++index)
        {
            var roll = new Dice((uint)index + 0x47df8a91U);
            var instances = new List<JsonNode>();
            var transfers = new List<JsonNode>();
            var placements = new List<JsonNode>();
            int count = 3 + roll.Below(5);
            for (int i = 0; i < count; ++i)
            {
                string id = "id-" + i.ToString(CultureInfo.InvariantCulture);
                int number = 1 + i;
                var binding = Binding("Placement", id, id, number);
                var instance = Instance(id, binding.DeepClone());
                if (roll.Below(2) == 0)
                {
                    instance["removed"] = true;
                    instance["unpacked"] = true;
                    bool retired = roll.Below(3) == 0;
                    transfers.Add(Transfer(id, binding, retired));
                    if (!retired) placements.Add(Placement(id, number));
                }
                instances.Add(instance);
            }
            roll.Shuffle(instances);
            roll.Shuffle(transfers);
            roll.Shuffle(placements);
            for (int edit = 0; index % 4 != 0 && edit < 1 + index % 3; ++edit)
            {
                if (placements.Count > 0 && roll.Below(2) == 0)
                    placements[roll.Below(placements.Count)]["numericId"] = (1 + roll.Below(12)).ToString(CultureInfo.InvariantCulture);
                else
                    instances[roll.Below(instances.Count)]["bindings"]!["entries"]![0]!["worldId"] = "id-" + roll.Below(instances.Count);
            }
            var root = Root(instances.ToArray(), transfers.ToArray(), placements: placements.ToArray());
            root["numericIdHighWaterMark"] = (4 + roll.Below(10)).ToString(CultureInfo.InvariantCulture);
            yield return ($"seed/{index}", root, "-");
        }
    }

    static JsonNode Attached(JsonNode root) => root["prefabs"]!["attachments"]![0]!["children"]![0]!;

    static JsonObject AttachmentRoot()
    {
        var binding = Binding("Record", "local-record", "room", null);
        var attached = new JsonObject { ["localChild"] = binding["child"]!.DeepClone(), ["worldId"] = "room", ["anchor"] = Key(),
            ["ownerLocalPose"] = Pose(), ["sourceDigest"] = Digest };
        var row = new JsonObject { ["placementId"] = "placement", ["resourceId"] = "support", ["resourceSha256"] = Digest,
            ["kind"] = "Support", ["children"] = new JsonArray(attached) };
        var root = Root(transfers: [Transfer("source", binding)], attachments: [row], placements: [Placement("placement", null)]);
        root["surfaces"] = JsonNode.Parse("""[{"id":"floor","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":1},"rowDirection":"PositiveZ","datum":"WorldY0"},"role":"SupportFloor","presencePolicy":"Native","paintTargetSurfaceId":null,"indoorSpan":null,"semanticSha256":""}]""");
        root["surfacePatches"] = JsonNode.Parse("""[{"key":{"surfaceId":"floor","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AAAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[{"type":"space","id":"room","kind":2,"parent":null,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]}]}]""");
        root["nativeResourceTransforms"] = new JsonArray(new JsonObject { ["kind"] = "Record", ["ownerId"] = "room",
            ["transform"] = Pose(), ["sourceDigest"] = Digest });
        return root;
    }

    static JsonObject Root(JsonNode[]? instances = null, JsonNode[]? transfers = null, JsonNode[]? attachments = null,
        JsonNode[]? placements = null)
    {
        var root = JsonNode.Parse("""{"formatVersion":9,"id":"ownership","bounds":{"minX":0,"minZ":0,"maxX":64,"maxZ":64},"terrain":{},"supportRecipe":"AuthoredBindingsV2","resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"numericIdHighWaterMark":"5"}""")!.AsObject();
        root["placements"] = new JsonArray(placements ?? []);
        root["prefabs"] = new JsonObject { ["payloadVersion"] = 1, ["expansionVersion"] = 1, ["instances"] = new JsonArray(instances ?? []),
            ["transfers"] = new JsonArray(transfers ?? []), ["attachments"] = new JsonArray(attachments ?? []) };
        return root;
    }

    static JsonObject Key() => new() { ["surfaceId"] = "floor", ["slotX"] = "0", ["slotZ"] = "0" };

    static JsonObject Pose() => new() { ["x"] = 0, ["y"] = 0, ["z"] = 0, ["yawRadians"] = 0, ["scale"] = 1 };

    static JsonObject Binding(string kind, string local, string world, long? number, bool removed = false) => new()
    {
        ["child"] = new JsonObject { ["kind"] = kind, ["key"] = local }, ["worldId"] = world,
        ["numericId"] = number?.ToString(CultureInfo.InvariantCulture), ["removed"] = removed,
    };

    static JsonObject Instance(string id, JsonNode binding) => new()
    {
        ["id"] = id, ["resourceId"] = "model", ["resourceSha256"] = Digest,
        ["transform"] = JsonNode.Parse("""{"position":{"x":0,"y":0,"z":0},"yawRadians":0,"scale":1}"""),
        ["bindings"] = new JsonObject { ["entries"] = new JsonArray(binding) }, ["overrides"] = new JsonArray(),
    };

    static JsonObject Transfer(string instance, JsonNode binding, bool retired = false) => new()
        { ["instanceId"] = instance, ["binding"] = binding, ["retired"] = retired };

    static JsonObject Placement(string id, long? number) => new()
    {
        ["id"] = id, ["kind"] = "crate", ["x"] = 0, ["z"] = 0, ["yaw"] = 0, ["scale"] = 1, ["tags"] = new JsonArray(),
        ["assetId"] = null, ["numericId"] = number?.ToString(CultureInfo.InvariantCulture),
    };
}
