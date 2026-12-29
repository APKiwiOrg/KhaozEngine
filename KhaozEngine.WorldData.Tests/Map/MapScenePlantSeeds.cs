using System.IO;
using System.Text.Json.Nodes;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapScenePlantSeeds
{
    internal static string WithFoliage(string fixtures, string scene, int seed)
    {
        var shore = JsonNode.Parse(File.ReadAllText(Path.Combine(fixtures, "maps", "shore", "whole.json")))!;
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(fixtures, "maps", scene, "whole.json")))!;
        var authored = shore["foliage"]!.DeepClone();
        var layer = authored["layers"]![0]!;
        var dice = new MapGroundRandom(0x504c414e5453UL, seed);
        var surface = scene == "rooms" ? "floor" : "outer";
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
        return root.ToJsonString();
    }
}
