using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapScenePlantSeeds
{
    internal static string WithFoliage(string fixtures, string scene, int seed, bool painted = false)
    {
        var shore = JsonNode.Parse(File.ReadAllText(Path.Combine(fixtures, "maps", "shore", "whole.json")))!;
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(fixtures, "maps", scene, "whole.json")))!;
        var authored = shore["foliage"]!.DeepClone();
        var layer = authored["layers"]![0]!;
        var dice = new MapGroundRandom(0x504c414e5453UL, seed);
        var surface = scene switch { "rooms" or "river" => "floor", "stacked" => "seabed", _ => "outer" };
        layer["seed"] = dice.Below(int.MaxValue);
        layer["edgeFade"] = 0.5f + 0.125f * dice.Below(4);
        layer["excludeSolidObjects"] = true;
        layer["support"]!["surfaceId"] = surface;
        layer["compatibilityOrdinals"] = new JsonArray(new JsonObject { ["surfaceId"] = surface, ["ordinal"] = 0 });
        authored["layers"]!.AsArray().RemoveAt(1);
        root["foliage"] = authored;
        if (scene == "rooms")
        {
            root["prefabs"]!["instances"]![1]!["transform"]!["scale"] = 1.25;
            layer["scaleMin"] = 0.00005f;
            layer["scaleMax"] = 0.00008f;
        }

        var masks = layer["exceptionMasks"]!.AsArray();
        var model = masks[0]!.DeepClone();
        var binding = model["support"]!;
        binding["surfaceId"] = surface;
        var owner = model["owner"]!;
        owner["kind"] = "Surface";
        owner["id"] = surface;
        masks.Clear();
        foreach (string kind in new[] { "Solid", "RoofAbove", "Door" })
        {
            var mask = model.DeepClone();
            mask["id"] = "surface-" + kind;
            mask["kind"] = kind;
            masks.Add(mask);
        }
        var owners = new JsonArray(new JsonObject
        {
            ["owner"] = owner.DeepClone(),
            ["support"] = binding.DeepClone(),
        });
        layer["ownerSupports"] = owners;
        if (scene == "cave")
        {
            var rules = layer["clearanceRules"]!.AsArray();
            foreach (string kind in new[] { "Solid", "RoofAbove" })
            {
                var rule = rules[0]!.DeepClone();
                rule["id"] = "tree-" + kind;
                rule["kind"] = kind;
                rule.AsObject().Remove("placementTag");
                rule["footprint"] = model["footprint"]!.DeepClone();
                rules.Add(rule);
            }
            owners.Add(new JsonObject
            {
                ["owner"] = new JsonObject { ["scope"] = "World", ["kind"] = "Placement", ["id"] = "roof" },
                ["support"] = binding.DeepClone(),
            });
        }
        if (painted) PaintCave(root, layer, dice, seed);
        return root.ToJsonString();
    }

    internal static string ClearanceAllowance(string shore, bool door)
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(shore, "whole.json")))!;
        var layers = root["foliage"]!["layers"]!.AsArray();
        layers.RemoveAt(1);
        var bank = layers[0]!;
        var mask = bank["exceptionMasks"]![0]!;
        if (door)
        {
            mask["id"] = "door-mask";
            mask["kind"] = "Door";
            mask["owner"]!["id"] = "door";
            mask["footprint"] = bank["clearanceRules"]![0]!["footprint"]!.DeepClone();
        }
        bank["clearanceRules"]!.AsArray().Clear();
        return root.ToJsonString();
    }

    internal static string ClearanceSwap(string shore, bool swapped, bool unrelatedTag)
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(shore, "whole.json")))!;
        var foliage = root["foliage"]!;
        foliage["layers"]!.AsArray().RemoveAt(1);
        var layer = foliage["layers"]![0]!;
        layer["excludeSolidObjects"] = true;
        layer["clearanceRules"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "wide", ["assetId"] = "tree", ["placementTag"] = "big", ["kind"] = "Solid",
            ["footprint"] = new JsonObject { ["minX"] = -1.5, ["minZ"] = -1.5, ["maxX"] = 1.5, ["maxZ"] = 1.5 },
        });
        var roof = root["placements"]![0]!;
        var door = root["placements"]![1]!;
        roof["x"] = .5;
        roof["y"] = .25;
        roof["tags"] = new JsonArray(swapped ? "door" : "big");
        if (unrelatedTag) roof["tags"]!.AsArray().Add("unused");
        door["x"] = 2.5;
        door["tags"] = new JsonArray(swapped ? "big" : "door");
        layer["ownerSupports"] = new JsonArray(Seat("roof"), Seat("door"));
        return root.ToJsonString();

        static JsonObject Seat(string id) => new()
        {
            ["owner"] = new JsonObject { ["kind"] = "Placement", ["scope"] = "World", ["id"] = id },
            ["support"] = new JsonObject { ["kind"] = "Surface", ["surfaceId"] = "floor" },
        };
    }

    static void PaintCave(JsonNode root, JsonNode layer, MapGroundRandom dice, int seed)
    {
        layer["originZ"] = 0;
        layer["spacing"] = .5f + .25f * dice.Below(3);
        if (seed % 3 != 0)
            layer["support"] = new JsonObject
            {
                ["kind"] = "Space", ["spaceId"] = "outside", ["referenceY"] = 10,
                ["searchBelow"] = .25f, ["searchAbove"] = .5f,
            };
        layer["compatibilityOrdinals"] = new JsonArray(
            new JsonObject { ["surfaceId"] = "outer", ["ordinal"] = 0 },
            new JsonObject { ["surfaceId"] = "cave-floor", ["ordinal"] = 1 },
            new JsonObject { ["surfaceId"] = "deep-floor", ["ordinal"] = 2 },
            new JsonObject { ["surfaceId"] = "above-band", ["ordinal"] = 3 });

        var surfaces = root["surfaces"]!.AsArray();
        var patches = root["surfacePatches"]!.AsArray();
        var floor = surfaces.Single(s => (string?)s!["id"] == "outer")!;
        var patch = patches.Single(p => (string?)p!["key"]!["surfaceId"] == "outer")!;
        var upper = floor.DeepClone();
        upper["id"] = "above-band";
        surfaces.Add(upper);
        var upperPatch = patch.DeepClone();
        upperPatch["key"]!["surfaceId"] = "above-band";
        upperPatch["records"] = new JsonArray();
        upperPatch["cornerDependencies"] = new JsonArray();
        var heights = Convert.FromBase64String((string)upperPatch["heights"]!);
        for (int i = 0; i < heights.Length; i += sizeof(int))
            BinaryPrimitives.WriteInt32LittleEndian(heights.AsSpan(i), 1500);
        upperPatch["heights"] = Convert.ToBase64String(heights);
        patches.Add(upperPatch);
        AddPaint("world-colour", 1);
        AddPaint("posed-colour", 2);
        root["nativeResourceTransforms"] = new JsonArray(new JsonObject
        {
            ["kind"] = "Surface", ["ownerId"] = "posed-colour", ["sourceDigest"] = new string('a', 64),
            ["transform"] = new JsonObject
            {
                ["x"] = .25 * dice.Below(3), ["y"] = 0, ["z"] = .25 * dice.Below(3),
                ["yawRadians"] = 0, ["scale"] = .5,
            },
        });

        void AddPaint(string id, int priority)
        {
            var source = floor.DeepClone();
            source["id"] = id;
            source["role"] = "PaintOverride";
            source["paintTargetSurfaceId"] = "outer";
            source["paintPriority"] = priority;
            surfaces.Add(source);

            var paint = patch.DeepClone();
            paint["key"]!["surfaceId"] = id;
            paint["records"] = new JsonArray();
            paint["cornerDependencies"] = new JsonArray();
            var cells = Convert.FromBase64String((string)paint["cells"]!);
            for (int i = 0; i < cells.Length; i += 8)
                cells[i] = (byte)(1 + dice.Below(2));
            paint["cells"] = Convert.ToBase64String(cells);
            patches.Add(paint);
        }
    }
}
