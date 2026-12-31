using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Prefabs;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Writes the rows of the border map by square, and what format 9 finds in each square of it.</summary>
public sealed class MapFolderBorderTraceTests
{
    const string TraceFile = "folder-border.tsv";
    const int Square = 64;
    static readonly string[] Guests = ["guest", "near-guest"];

    [Fact]
    public void Things_that_reach_over_the_border_of_two_regions()
    {
        var (document, assets) = MapFolderBorderMap.Build();
        Assert.Empty(MapDocumentValidator.Validate(document, MapDocRegistry.CreateDefault()));
        Assert.Empty(MapPrefabValidation.Validate(document, assets));
        Assert.Empty(MapTopologyReferenceValidator.Validate(document.Surfaces.Refs, document.Surfaces.Patches.Values));

        var trace = new StringBuilder();
        var effective = MapNativeResolution.Resolve(document, assets, PrefabFixtures.Options()).EffectiveResources!;
        var root = JsonNode.Parse(MapDocumentFile.SaveText(document))!.AsObject();
        Seat(document, root);
        Settings(trace, root);
        Things(trace, root);
        foreach (var patch in document.Surfaces.Patches.OrderBy(p => p.Key))
            Row(trace, "patch", Corner(document, patch.Key), Encoding.UTF8.GetString(MapSurfacePatchCodec.Encode(patch.Value)));

        using var source = MapDocumentSource.FromDocument(document);
        MapSceneSource scene = MapScenesWindow.Open(source, assets);
        foreach (string asset in scene.Data.RequiredAssets.Order(StringComparer.Ordinal)) Row(trace, "asset", asset);
        for (int z = -2; z <= 0; z++)
            for (int x = -2; x <= 1; x++)
                Window(trace, scene, x, z);
        foreach (var marker in effective.EffectiveMarkers.OrderBy(m => m.Id, StringComparer.Ordinal)) Marker(trace, marker);
        Points(trace, document, effective.Product.CapturedContext);
        Stage(trace, document, assets);
        Assert.All(Guests, guest => Assert.Contains("Placement:stage", scene.Data.Dependencies["Placement:" + guest]));
        Assert.Equal(MapFolderBorderMap.StageFloor, effective.MarkerSupports.Single(s => s.MarkerId == "sign").Support.Face?.Patch?.SurfaceId);
        MapPrefabInventoryTraceTests.Compare(TraceFile, trace.ToString());
    }

    // Format 9 neither writes nor resolves an object whose floor comes out of a model, but its scene seats one there.
    static void Seat(MapDocument document, JsonObject root)
    {
        var onStage = root["buildingIntent"]!["markers"]!.AsArray().Single(m => (string?)m!["id"] == "sign")!["supportBinding"]!;
        foreach (var guest in document.Placements.Where(p => Guests.Contains(p.Id)))
        {
            (guest.Y, guest.SupportBinding) = (null, MapFolderBorderMap.OnStage);
            var row = root["placements"]!.AsArray().Single(p => (string?)p!["id"] == guest.Id)!.AsObject();
            row.Remove("y");
            row.Remove("assetId", out var asset);
            row["supportBinding"] = onStage.DeepClone();
            row["assetId"] = asset;
        }
        Assert.Equal(Guests, MapDocumentValidator.ValidateFindings(document, MapDocRegistry.CreateDefault()).Select(f => f.PlacementId));
    }

    static void Settings(StringBuilder trace, JsonObject root)
    {
        JsonNode Part(string name, params string[] members) => new JsonObject(members.Select(m => new KeyValuePair<string, JsonNode?>(m, root[name]![m]!.DeepClone())));
        var settings = new JsonObject { ["formatVersion"] = 10, ["id"] = root["id"]!.DeepClone(), ["squareMetres"] = Square, ["regionSquares"] = 8 };
        foreach (string name in new[] { "bounds", "playableBounds", "supportRecipe" }) settings[name] = root[name]!.DeepClone();
        settings["surfaces"] = new JsonArray(Floors(root, moved: false));
        settings["water"] = Part("water", "media");
        foreach (string name in new[] { "nativeAssets", "numericIdHighWaterMark", "resolverIdentity" }) settings[name] = root[name]!.DeepClone();
        settings["prefabs"] = Part("prefabs", "payloadVersion", "expansionVersion");
        settings["buildingIntent"] = Part("buildingIntent", "payloadVersion");
        settings["foliage"] = Part("foliage", "payloadVersion");
        settings["foliage"]!["layers"] = new JsonArray(root["foliage"]!["layers"]!.AsArray().Select((layer, at) =>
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
        Row(trace, "settings", settings.ToJsonString());
    }

    // Only the stage and what stands on its western half are in the square (-1, -1).
    static void Things(StringBuilder trace, JsonObject root)
    {
        var lists = new (string List, IEnumerable<JsonNode?> Rows)[]
        {
            ("placement", root["placements"]!.AsArray()), ("instance", root["prefabs"]!["instances"]!.AsArray()),
            ("transform", root["nativeResourceTransforms"]!.AsArray()), ("light", root["buildingIntent"]!["lights"]!.AsArray()), ("marker", root["buildingIntent"]!["markers"]!.AsArray()),
            ("storey", root["buildingIntent"]!["storeys"]!.AsArray()), ("surface", Floors(root, moved: true)),
            ("water", root["water"]!["bodies"]!.AsArray()), ("plantOwner", Plants(root, "ownerSupports")), ("plantMask", Plants(root, "exceptionMasks")),
        };
        foreach (var (list, rows) in lists)
            foreach (var row in rows.Select(r => r!.AsObject()).OrderBy(r => list == "transform" ? (string?)r["kind"] : null, StringComparer.Ordinal)
                .ThenBy(r => (string?)(r["id"] ?? r["ownerId"]), StringComparer.Ordinal))
                Row(trace, "thing", Western(row) ? -1 : 0, -1, list, row.ToJsonString());
    }

    static bool Western(JsonObject row) => (string?)row["id"] is "stage" or "near-guest" or "near-mask";

    static IEnumerable<JsonNode?> Plants(JsonObject root, string list) => root["foliage"]!["layers"]!.AsArray().SelectMany((layer, at) =>
        layer![list]!.AsArray().Select(row =>
        {
            var numbered = new JsonObject { ["layer"] = at + 1 };
            foreach (var (name, value) in row!.AsObject()) numbered[name] = value?.DeepClone();
            return (JsonNode?)numbered;
        }));

    /// <summary>What the model of the stage brings, by its names in the world.</summary>
    static void Stage(StringBuilder trace, MapDocument document, MapAssetClosure assets)
    {
        var owners = MapEffectiveResolutionKernel.Enumerate(MapEffectiveResolutionInput.FromDocument(document), assets).Owners;
        foreach (var (key, owner) in owners.Where(o => o.Value == "stage").OrderBy(o => o.Key, StringComparer.Ordinal))
        {
            int kind = key.IndexOf(':');
            Row(trace, "brought", key[..kind], key[(kind + 1)..], owner);
        }
    }

    static JsonNode?[] Floors(JsonObject root, bool moved)
    {
        var owners = root["nativeResourceTransforms"]!.AsArray().Where(t => (string)t!["kind"]! == "Surface").Select(t => (string)t!["ownerId"]!).ToHashSet();
        return root["surfaces"]!.AsArray().Where(s => owners.Contains((string)s!["id"]!) == moved).Select(s =>
        {
            var floor = s!.DeepClone().AsObject();
            floor.Remove("semanticSha256");
            return (JsonNode?)floor;
        }).ToArray();
    }

    /// <summary>The square of the lower corner of a slot, or of the transform that moves the floor.</summary>
    static string Corner(MapDocument document, MapPatchKey key)
    {
        var pose = document.NativeResourceTransforms!.SingleOrDefault(t => t.Kind == MapPrefabChildKind.Surface && t.OwnerId == key.SurfaceId);
        if (pose is not null) return At(pose.Transform.X, pose.Transform.Z);
        var frame = document.Surfaces.Refs.Single(s => s.Id == key.SurfaceId).Frame;
        var a = frame.WorldXz(MapLatticeAddress.Corner(key.SlotX * 64, key.SlotZ * 64));
        var b = frame.WorldXz(MapLatticeAddress.Corner(key.SlotX * 64 + 64, key.SlotZ * 64 + 64));
        return At(Math.Min(a.X.ToDouble(), b.X.ToDouble()), Math.Min(a.Z.ToDouble(), b.Z.ToDouble()));
        static string At(double x, double z) => FormattableString.Invariant($"{Math.Floor(x / Square)}\t{Math.Floor(z / Square)}");
    }

    /// <summary>The owners and patches that format 9 needs for a square because their own box touches it.</summary>
    static void Window(StringBuilder trace, MapSceneSource scene, int x, int z)
    {
        const float inside = .25f;
        float minX = x * Square + inside, minZ = z * Square + inside, maxX = (x + 1) * Square - inside, maxZ = (z + 1) * Square - inside;
        var scope = new MapSceneScope(new(WorldFrame.Origin, new(minX, minZ), new(maxX, maxZ), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
            new(minX, -128, minZ, maxX, 128, maxZ), MapSceneChannels.All);
        var result = scene.Acquire(scope);
        Assert.True(result.Witness.CompleteForScope, string.Join('\n', result.Findings));
        var names = result.Witness.Required.Where(key => scene.Data.MetadataByKey.TryGetValue(key, out var row) &&
                row.Bounds.MinX <= maxX && row.Bounds.MaxX >= minX && row.Bounds.MinZ <= maxZ && row.Bounds.MaxZ >= minZ)
            .Select(key => scene.Data.Producing.TryGetValue(key, out string? owner) ? owner
                : scene.Data.NativePatches.TryGetValue(key, out var patch) ? "Patch:" + Name(patch.Key) : null);
        foreach (string name in names.OfType<string>().Distinct().Order(StringComparer.Ordinal)) Row(trace, "window", x, z, name);
        result.Scene?.PreparationOwnership?.Dispose();
    }

    static string Name(MapPatchKey key) => new JsonArray(key.SurfaceId, key.SlotX.ToString(CultureInfo.InvariantCulture),
        key.SlotZ.ToString(CultureInfo.InvariantCulture)).ToJsonString();

    // Each marker belongs to a thing of the square (0, -1), wherever it stands itself.
    static void Marker(StringBuilder trace, MapEffectiveMarker marker) => Row(trace, "marker", new JsonArray("marker", marker.Id, marker.Name, marker.Role,
        marker.ArchetypeId, marker.Enabled, marker.Position.X.ToDouble(), marker.Position.Y.ToDouble(), marker.Position.Z.ToDouble(), 0, -1).ToJsonString());

    /// <summary>Where the points of every record lie in the world, by the building that brings it or by its own name.</summary>
    static void Points(StringBuilder trace, MapDocument document, MapEffectiveContext context)
    {
        var records = context.Surfaces.Patches.OrderBy(p => p.Key).SelectMany(p => p.Value.Records).ToDictionary(r => r.Id, StringComparer.Ordinal);
        var buildings = document.Prefabs!.Instances.SelectMany(i => i.Bindings.Entries.Where(b => b.Child.Kind == MapPrefabChildKind.Record).Select(b => (b.WorldId, i.Id)))
            .ToDictionary(StringComparer.Ordinal);
        foreach (var record in records.Values)
        {
            string owner = buildings.TryGetValue(record.Id, out string? building) ? "instance\t" + building : "record\t" + record.Id;
            var points = Of(record).Distinct().ToArray();
            foreach (var (x, z) in points.Where(p => p.X == points.Min(q => q.X) || p.X == points.Max(q => q.X)))
                Row(trace, "point", owner, Bits(x), Bits(z));
        }

        IEnumerable<(double X, double Z)> Of(MapTopologyRecord record) => record switch
        {
            MapBoundaryChain chain => chain.Vertices.Select(v => World(v.Vertex)),
            MapSurfaceSeam seam => new[] { seam.First.From, seam.First.To, seam.Second.From, seam.Second.To }.Select(World),
            MapWallStrip strip => Of(records[strip.LowerChain.Id]).Concat(Of(records[strip.UpperChain.Id])),
            MapCavePortal portal => portal.Interval.Select(World).Concat(Of(records[portal.BandBottom.Id]))
                .Concat(portal.BandTop is { } top ? Of(records[top.Id]) : []),
            MapHorizontalOpening opening => opening.SlotCells.SelectMany(cell => Corners(opening.Patch, cell)),
            MapSpaceFootprint footprint => footprint.SlotCells.SelectMany(cell => Corners(footprint.Lattice, cell)),
            _ => [],
        };
        (double, double) World(MapLatticeVertex vertex)
        {
            var point = MapEffectiveGeometry.Vertex(context, vertex);
            return (point.X.ToDouble(), point.Z.ToDouble());
        }
        IEnumerable<(double, double)> Corners(MapPatchKey patch, int cell) =>
            MapEffectiveGeometry.CellPolygon(context, patch, cell).Select(c => (c.X.ToDouble(), c.Z.ToDouble()));
    }

    static string Bits(double value) => BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);

    static void Row(StringBuilder trace, params object[] fields) =>
        trace.AppendJoin('\t', fields.Select(field => Convert.ToString(field, CultureInfo.InvariantCulture))).Append('\n');
}
