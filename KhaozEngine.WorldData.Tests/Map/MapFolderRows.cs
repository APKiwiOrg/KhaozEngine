using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>The rows that a small map of format 9 has in a map folder, as tab separated lines.</summary>
internal static class MapFolderRows
{
    internal const int Square = 64;

    /// <summary>The settings and all rows. Everything of a west name stands in the square to the west of the others.</summary>
    internal static IReadOnlyList<string> Of(MapDocument document, int z, Func<string, bool> west)
    {
        // The writer of a file refuses some of the maps that a test needs.
        var root = JsonSerializer.SerializeToNode(document, MapDocumentFile.CreateOptions(MapDocRegistry.CreateDefault(), write: true))!.AsObject();
        var rows = new List<string> { "settings\t" + Settings(root).ToJsonString() };
        foreach (var (list, things) in Lists(root))
            foreach (var row in things.OrderBy(r => list == "transform" ? (string?)r["kind"] : null, StringComparer.Ordinal).ThenBy(Name, StringComparer.Ordinal))
                rows.Add(FormattableString.Invariant($"thing\t{(west(Name(row)) ? -1 : 0)}\t{(Rests(document, list, row) ? 0 : z)}\t{list}\t") + row.ToJsonString());
        foreach (var patch in document.Surfaces.Patches.OrderBy(p => p.Key))
            rows.Add($"patch\t{Corner(document, patch.Key)}\t{Encoding.UTF8.GetString(MapSurfacePatchCodec.Encode(patch.Value))}");
        return rows;
    }

    static string Name(JsonObject row) => (string)(row["id"] ?? row["ownerId"] ?? row["instanceId"] ?? row["owner"]!["id"])!;

    // A transfer without its building has no place of its own.
    static bool Rests(MapDocument document, string list, JsonObject row) =>
        list == "transfer" && document.Prefabs!.Instances.All(i => i.Id != (string)row["instanceId"]!);

    static JsonObject Settings(JsonObject root)
    {
        JsonNode? Part(string name, params string[] members) => root[name] is { } part
            ? new JsonObject(members.Select(m => new KeyValuePair<string, JsonNode?>(m, part[m]!.DeepClone()))) : null;
        var settings = new JsonObject { ["formatVersion"] = 10, ["id"] = root["id"]!.DeepClone(), ["squareMetres"] = Square, ["regionSquares"] = 8 };
        void Add(string name, JsonNode? value) { if (value is not null) settings[name] = value; }
        foreach (string name in new[] { "bounds", "playableBounds", "supportRecipe" }) Add(name, root[name]?.DeepClone());
        settings["surfaces"] = new JsonArray(Floors(root, inSquare: false));
        Add("water", Part("water", "media"));
        foreach (string name in new[] { "nativeAssets", "numericIdHighWaterMark", "resolverIdentity" }) Add(name, root[name]?.DeepClone());
        Add("prefabs", Part("prefabs", "payloadVersion", "expansionVersion"));
        Add("buildingIntent", Part("buildingIntent", "payloadVersion"));
        Add("foliage", Part("foliage", "payloadVersion"));
        if (settings["foliage"] is not { } foliage) return settings;
        foliage["layers"] = new JsonArray(root["foliage"]!["layers"]!.AsArray().Select((layer, at) =>
        {
            var row = new JsonObject { ["number"] = at + 1 };
            foreach (var (name, value) in layer!.AsObject())
            {
                if (name is "exceptionMasks" or "ownerSupports" or "chunks") continue;
                row[name] = value?.DeepClone();
                if (name == "cellSize") (row["firstX"], row["firstZ"]) = (0, 0);
            }
            return (JsonNode?)row;
        }).ToArray());
        return settings;
    }

    static IEnumerable<(string List, IEnumerable<JsonObject> Rows)> Lists(JsonObject root)
    {
        IEnumerable<JsonObject> Rows(JsonNode? list) => list?.AsArray().Select(r => r!.AsObject()) ?? [];
        var intent = root["buildingIntent"];
        return
        [
            ("placement", Rows(root["placements"])), ("instance", Rows(root["prefabs"]?["instances"])),
            ("transfer", Rows(root["prefabs"]?["transfers"])),
            ("transform", Rows(root["nativeResourceTransforms"])), ("light", Rows(intent?["lights"])), ("marker", Rows(intent?["markers"])),
            ("roofLink", Rows(intent?["roofLinks"])), ("roofGroup", Rows(intent?["roofGroups"])), ("roof", Rows(intent?["roofs"])),
            ("storey", Rows(intent?["storeys"])), ("surface", Floors(root, inSquare: true).Select(f => f!.AsObject())),
            ("water", Rows(root["water"]?["bodies"])), ("plantOwner", Plants(root, "ownerSupports")), ("plantMask", Plants(root, "exceptionMasks")),
        ];
    }

    static IEnumerable<JsonObject> Plants(JsonObject root, string list) => (root["foliage"]?["layers"]?.AsArray() ?? []).SelectMany((layer, at) =>
        layer![list]!.AsArray().Select(row =>
        {
            var numbered = new JsonObject { ["layer"] = at + 1 };
            foreach (var (name, value) in row!.AsObject()) numbered[name] = value?.DeepClone();
            return numbered;
        }));

    static JsonNode?[] Floors(JsonObject root, bool inSquare)
    {
        var moved = (root["nativeResourceTransforms"]?.AsArray() ?? []).Where(t => (string)t!["kind"]! == "Surface").Select(t => (string)t!["ownerId"]!).ToHashSet();
        return root["surfaces"]!.AsArray().Where(s => (moved.Contains((string)s!["id"]!) || s["indoorSpan"] is not null) == inSquare).Select(s =>
        {
            var floor = s!.DeepClone().AsObject();
            floor.Remove("semanticSha256");
            return (JsonNode?)floor;
        }).ToArray();
    }

    /// <summary>The square of the lower corner of a slot, or of the transform that moves the floor.</summary>
    static string Corner(MapDocument document, MapPatchKey key)
    {
        var pose = document.NativeResourceTransforms?.SingleOrDefault(t => t.Kind == MapPrefabChildKind.Surface && t.OwnerId == key.SurfaceId);
        if (pose is not null) return At(pose.Transform.X, pose.Transform.Z);
        var frame = document.Surfaces.Refs.Single(s => s.Id == key.SurfaceId).Frame;
        var a = frame.WorldXz(MapLatticeAddress.Corner(key.SlotX * 64, key.SlotZ * 64));
        var b = frame.WorldXz(MapLatticeAddress.Corner(key.SlotX * 64 + 64, key.SlotZ * 64 + 64));
        return At(Math.Min(a.X.ToDouble(), b.X.ToDouble()), Math.Min(a.Z.ToDouble(), b.Z.ToDouble()));
        static string At(double x, double z) => FormattableString.Invariant($"{Math.Floor(x / Square)}\t{Math.Floor(z / Square)}");
    }
}
