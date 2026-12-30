using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapPrefabWalkCases
{
    internal static IEnumerable<(string Name, string Mode, string Input)> Directed(string fixture)
    {
        var basis = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (string row in File.ReadLines(Path.Combine(fixture, "prefab-roots.tsv")))
        {
            var cells = row.Split('\t', 2);
            using var json = JsonDocument.Parse(cells[1]);
            if (!json.RootElement.TryGetProperty("prefabs", out var prefabs)) continue;
            foreach (var instance in prefabs.GetProperty("instances").EnumerateArray())
            foreach (var entry in instance.GetProperty("overrides").EnumerateArray())
            {
                if (!entry.TryGetProperty("value", out var child)) continue;
                string name = cells[0] + "/" + child.GetProperty("key").GetProperty("key").GetString();
                var node = JsonNode.Parse(child.GetRawText())!;
                basis.Add(name, node);
                yield return (name, "child", node.ToJsonString());
            }
        }

        foreach (var name in new[] { "cave", "river", "rooms", "shore", "stacked" })
        {
            string text = File.ReadAllText(Path.Combine(fixture, "maps", name, "whole.json"));
            var map = MapDocumentFile.LoadText(text);
            foreach (var surface in map.Surfaces.Refs)
            {
                var patches = map.Surfaces.Patches.Values.Where(p => p.Key.SurfaceId == surface.Id).ToArray();
                var child = new MapPrefabSurfaceChild(new(MapPrefabChildKind.Surface, surface.Id), surface, patches);
                yield return (name + "/" + surface.Id, "child", System.Text.Encoding.UTF8.GetString(MapPrefabJson.Bytes(child)));
            }
        }
        using (var asset = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixture, "maps", "rooms", "assets", "house"))))
            foreach (var child in asset.RootElement.GetProperty("children").EnumerateArray())
                yield return ("house/" + child.GetProperty("key").GetProperty("key").GetString(), "child", JsonNode.Parse(child.GetRawText())!.ToJsonString());

        var rich = Rich(basis);
        yield return ("rich-surface", "child", rich.ToJsonString());
        var unknown = basis["record-space/m"].DeepClone();
        unknown["value"]!["type"] = "unknown";
        yield return ("unknown-record-type", "child", unknown.ToJsonString());
        foreach (string kind in new[] { "Space", "Surface" })
        {
            var prop = basis["prefabs/prop"].DeepClone();
            var marker = basis["prefabs/marker"].DeepClone();
            var binding = kind == "Space" ? marker["value"]!["supportBinding"]!.DeepClone()
                : JsonNode.Parse("""{"kind":"Surface","surfaceId":"floor"}""")!;
            var placementBinding = (JsonObject)binding.DeepClone();
            foreach (string field in new[] { "surfaceId", "spaceId", "referenceY", "searchBelow", "searchAbove" })
                placementBinding.TryAdd(field, null);
            prop["value"]!["supportBinding"] = placementBinding;
            marker["value"]!["supportBinding"] = binding;
            yield return ("placement-" + kind, "child", prop.ToJsonString());
            yield return ("marker-" + kind, "child", marker.ToJsonString());
        }
        var water = basis["prefabs/water"].DeepClone();
        water["value"]!["covers"] = new JsonArray(Reference("z", "Z", 3, 2), Reference("a", "A", -3, -2));
        yield return ("water-ordered-covers", "child", water.ToJsonString());

        var other = basis["surface/floor"].DeepClone();
        other["surface"]!["id"] = "A";
        other["surface"]!["paintTargetSurfaceId"] = "other-paint";
        foreach (var patch in other["patches"]!.AsArray()) patch!["key"]!["surfaceId"] = "A";
        yield return ("support-ordered-surfaces", "support", new JsonArray(rich.DeepClone(), other).ToJsonString());
        var duplicate = basis["surface/floor"].DeepClone();
        duplicate["patches"] = new JsonArray(duplicate["patches"]![0]!.DeepClone(), duplicate["patches"]![0]!.DeepClone());
        yield return ("support-duplicate-patch", "duplicate", new JsonArray(duplicate).ToJsonString());
    }

    internal static IEnumerable<(string Name, string Mode, string Input)> Seeded(
        IEnumerable<(string Name, string Mode, string Input)> scenes)
    {
        var rich = JsonNode.Parse(scenes.Single(scene => scene.Name == "rich-surface").Input)!;
        for (int index = 0; index < 36; ++index)
        {
            var roll = new Dice((uint)index + 0x5943aB71U);
            var child = rich.DeepClone();
            var patches = child["patches"]!.AsArray();
            Shuffle(patches, roll);
            foreach (var patch in patches)
            {
                Shuffle(patch!["records"]!.AsArray(), roll);
                Shuffle(patch["cornerDependencies"]!.AsArray(), roll);
            }
            int keep = 1 + roll.Below(8);
            var occupied = patches.Single(patch => patch!["records"]!.AsArray().Count > 0)!["records"]!.AsArray();
            while (occupied.Count > keep) occupied.RemoveAt(occupied.Count - 1);
            string flavor = (index % 3) switch { 0 => "valid", 1 => "member", _ => "byte" };
            int count = index / 3 % 3 + 1;
            if (flavor == "member")
            {
                var records = patches.SelectMany(patch => patch!["records"]!.AsArray()).ToArray();
                for (int edit = 0; edit < count; ++edit)
                {
                    var record = records[roll.Below(records.Length)]!;
                    if (index % 9 == 1 && edit == count - 1) record["type"] = "unknown";
                    else record["id"] = "renamed-" + edit.ToString(CultureInfo.InvariantCulture);
                }
            }
            string input = child.ToJsonString();
            if (flavor == "byte")
            {
                char[] bytes = input.ToCharArray();
                int start = input.IndexOf("z-target", StringComparison.Ordinal);
                for (int edit = 0; edit < count; ++edit) bytes[start + edit] = (char)('a' + roll.Below(26));
                input = new string(bytes);
            }
            yield return ($"{flavor}/{index}", "child", input);
        }
    }

    static void Shuffle(JsonArray array, Dice roll)
    {
        var entries = array.ToList();
        roll.Shuffle(entries);
        array.Clear();
        foreach (var entry in entries) array.Add(entry);
    }

    static JsonObject Reference(string id, string surface, long x, long z) => new()
    {
        ["id"] = id,
        ["anchor"] = new JsonObject { ["surfaceId"] = surface, ["slotX"] = x.ToString(CultureInfo.InvariantCulture),
            ["slotZ"] = z.ToString(CultureInfo.InvariantCulture) },
    };

    static JsonNode Rich(Dictionary<string, JsonNode> basis)
    {
        var child = basis["surface/floor"].DeepClone();
        child["surface"]!["paintTargetSurfaceId"] = "z-target";
        child["surface"]!["indoorSpan"] = new JsonObject { ["id"] = "volume", ["parentSpace"] = Reference("$parent", "$parent", 0, 0),
            ["lowerOffsetUnits"] = 1, ["upperOffsetUnits"] = 2, ["domainTags"] = new JsonArray("one") };
        var patches = child["patches"]!.AsArray();
        var patch = patches[0]!;
        var records = patch["records"]!.AsArray();
        foreach (var (name, row) in basis.Reverse())
            if (name.StartsWith("record-", StringComparison.Ordinal)) records.Add(row["value"]!.DeepClone());
        var seam = records.Single(row => (string?)row!["type"] == "seam")!;
        var pairs = seam["pairs"]!.AsArray();
        var shared = pairs[0]!["first"]!;
        pairs.Add(new JsonObject { ["first"] = shared.DeepClone(), ["second"] = pairs[1]!["second"]!.DeepClone() });
        var earlier = shared.DeepClone();
        earlier["address"]!["z"] = "-9223372036854775808";
        pairs.Add(new JsonObject { ["first"] = earlier, ["second"] = pairs[1]!["second"]!.DeepClone() });
        var portal = records.Single(row => (string?)row!["type"] == "portal")!;
        portal["bandTop"] = Reference("top", "other", 2, 1);
        var space = records.Single(row => (string?)row!["type"] == "space")!;
        space["aliasOf"] = Reference("alias", "other", 2, 1);
        space["links"] = new JsonArray(Reference("\uE000", "three", 0, 0), Reference("\U00010000", "two", 0, 0),
            Reference("same", "one", 2, 0), Reference("same", "one", 1, 1), Reference("same", "one", 1, 0));
        var link = records.Single(row => (string?)row!["type"] == "link")!;
        link["geometryOwners"] = new JsonArray(Reference("zzz", "owner-z", 0, 0), Reference("aaa", "owner-a", 0, 0));
        var corners = patch["cornerDependencies"]!.AsArray();
        foreach (var (x, z, id) in new[] { (0, 1, "last"), (1, 0, "middle"), (0, 0, "first") })
            corners.Add(new JsonObject { ["cornerX"] = x, ["cornerZ"] = z, ["owner"] = new JsonObject
                { ["patch"] = Reference("unused", id, 2, 0)["anchor"]!.DeepClone(),
                    ["address"] = new JsonObject { ["x"] = "0", ["z"] = "0", ["d"] = 1 } } });
        return child;
    }
}
