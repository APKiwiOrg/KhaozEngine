using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Prefabs;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapVerifiedAssetTraceTests
{
    static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Typed_closures_and_first_refusals_match_the_native_reader()
    {
        var output = new StringBuilder();
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked" })
        foreach (string form in new[] { "whole", "tiled" })
            Public(output, scene, form);
        foreach (string damage in Directed())
            Synthetic(output, "directed", 73, damage);
        for (int seed = 1; seed <= 6; seed++)
            foreach (string damage in new[] { "valid", "stale-pin", "bad-frame", "bad-source", "local-target", "undeclared-dependency" })
                Synthetic(output, "seeds", seed, damage);
        if (Environment.GetEnvironmentVariable("KE_MAP_VERIFIED_UPDATE") is { } update)
            File.WriteAllText(Path.Combine(update, "verified-assets.tsv"), output.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, "verified-assets.tsv")).ReplaceLineEndings("\n"), output.ToString());
    }

    static IEnumerable<string> Directed() =>
    [
        "valid", "bad-source", "stale-pin", "bad-frame", "frame-conflict", "bad-anchor",
        "unadvertised", "duplicate-capture", "duplicate-edge", "local-target", "local-slot-count",
        "roof-duplicate", "implicit-collision", "undeclared-dependency", "water-kind", "missing-asset",
        "opaque-support", "typed-order", "prefab-registration", "id-before-slots", "source-before-dependency",
        "unadvertised-typed", "implicit-before-duplicate", "typed-asset-order", "typed-edge-order",
        "record-world-anchor", "dependency-order", "cache-suppression",
    ];

    static void Public(StringBuilder output, string scene, string form)
    {
        string source = Path.Combine(Fixture, "maps", scene);
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(source,
            form == "whole" ? "whole.json" : Path.Combine("tiled", "map.json"))));
        MapAssetRef[] roots = json.RootElement.GetProperty("nativeAssets").EnumerateArray().Select(r =>
            new MapAssetRef(r.GetProperty("id").GetString()!, r.GetProperty("path").GetString()!,
                r.GetProperty("sha256").GetString()!, r.GetProperty("payloadVersion").GetInt32())).ToArray();
        Write(output, "directed", scene + "/" + form, scene, roots, new MapDirectoryAssetSource(source), []);
    }

    static void Synthetic(StringBuilder output, string group, int seed, string damage)
    {
        var source = new MapPrefabInventorySource(Path.Combine(Fixture, "maps", "rooms", "assets"));
        source.Snapshot();
        JsonObject manifest = source.Object("assets/root-a");
        JsonObject scene = source.Object("assets/root-scene");
        var leaf = manifest["assets"]![0]!;
        leaf["id"] = "part";
        leaf["supportResourceIds"] = new JsonArray("surface", "surface-extra");
        leaf["lightResourceIds"] = new JsonArray("light", "light-a", "light-z");
        var records = scene["resources"]!.AsArray();
        var prefabRow = records.Single(r => (string?)r!["reference"]!["id"] == "house")!;
        prefabRow["dependencies"] = new JsonArray("mesh", "collider", "selection", "surface", "surface-extra",
            "material", "lod", "light", "light-a", "light-z", "water-material");
        byte[] support = MapPayloadTraceTests.Support(seed);
        var lamp = new MapLocalLightDoc(1, "glow", new(MapPrefabReferenceScope.Local, MapPrefabChildKind.Placement, "$owner"),
            new(0, 2, 0), new(1, 0.25f, 0.5f), seed, 3, true);
        byte[] light = MapLightFile.Write(lamp);
        MapAssetRef mainSupport = source.Add("surface", "assets/surface", support);
        MapAssetRef mainLight = source.Add("light", "assets/light", light);
        Replace(manifest, mainSupport);
        Replace(manifest, mainLight);
        AddResource(scene, source.Add("surface-extra", "assets/surface-extra", support), "Surface");
        AddResource(scene, source.Add("light-a", "assets/light-a", light), "Light");
        AddResource(scene, source.Add("light-z", "assets/light-z", light), "Light");

        var asset = JsonNode.Parse(MapPayloadTraceTests.Prefab(2 * seed + 1, "house"))!.AsObject();
        var children = asset["children"]!.AsArray();
        var water = children.Single(c => (string?)c!["type"] == "WaterBody")!;
        water["value"]!["renderMaterial"] = "water-material";
        var top = children.Single(c => (string?)c!["key"]!["key"] == "top")!;
        var captures = asset["materializedAttachments"]!.AsArray();
        var supportRow = captures.Single(r => (string?)r!["placement"]!["id"] == "top" && (string?)r["kind"] == "Support")!;
        foreach (JsonNode? row in captures)
            row!["resourceSha256"] = (string?)row["kind"] == "Support" ? mainSupport.Sha256 : mainLight.Sha256;

        const string target = "top/surface-extra/a-floor";
        top["value"]!["supportBinding"] = new JsonObject
        {
            ["kind"] = "Surface", ["surfaceId"] = target, ["spaceId"] = null, ["referenceY"] = null,
            ["searchBelow"] = null, ["searchAbove"] = null,
        };
        top["references"] = new JsonArray(new JsonObject
        {
            ["path"] = "/value/supportBinding/surfaceId",
            ["target"] = new JsonObject { ["scope"] = "Local", ["kind"] = "Surface", ["id"] = target },
        });
        switch (damage)
        {
            case "bad-source":
            case "source-before-dependency":
                supportRow["children"]![0]!["sourceDigest"] = new string('f', 64);
                if (damage == "source-before-dependency") prefabRow["dependencies"]!.AsArray().RemoveAt(0);
                break;
            case "stale-pin": supportRow["resourceSha256"] = new string('f', 64); break;
            case "bad-frame": supportRow["placementFrame"]!["scale"] = 0; break;
            case "frame-conflict":
                captures.First(r => (string?)r!["placement"]!["id"] == "top" && (string?)r["kind"] == "Light")!
                    ["placementFrame"]!["z"] = 19;
                break;
            case "bad-anchor":
                var captured = supportRow["children"]!.AsArray();
                captured.Remove(captured.Single(c => (string?)c!["child"]!["kind"] == "Surface"));
                break;
            case "unadvertised": supportRow["resourceId"] = "not-advertised"; break;
            case "duplicate-capture": supportRow["children"]!.AsArray().Add(supportRow["children"]![0]!.DeepClone()); break;
            case "duplicate-edge": captures.Add(supportRow.DeepClone()); break;
            case "local-target":
                top["value"]!["supportBinding"]!["surfaceId"] = "top/surface-extra/missing";
                top["references"]![0]!["target"]!["id"] = "top/surface-extra/missing";
                break;
            case "local-slot-count": top["references"] = new JsonArray(); break;
            case "roof-duplicate": asset["roofs"]!.AsArray().Add(asset["roofs"]![0]!.DeepClone()); break;
            case "implicit-before-duplicate":
                var surface = children.Single(c => (string?)c!["type"] == "Surface")!.DeepClone();
                surface["key"]!["key"] = target;
                surface["surface"]!["id"] = target;
                surface["patches"] = new JsonArray();
                surface["references"] = new JsonArray();
                children.Add(surface);
                Replace(scene, source.Add("light-z", "assets/light-z", "{}"u8.ToArray()));
                break;
            case "implicit-collision":
            case "cache-suppression":
                var other = children.Single(c => (string?)c!["type"] == "Light")!.DeepClone();
                string implicitLight = damage == "cache-suppression" ? "top/light-a/glow" : "top/light/glow";
                other["key"]!["key"] = implicitLight;
                other["value"]!["id"] = implicitLight;
                children.Add(other);
                break;
            case "undeclared-dependency": prefabRow["dependencies"]!.AsArray().RemoveAt(0); break;
            case "dependency-order":
                prefabRow["dependencies"]!.AsArray().RemoveAt(4);
                prefabRow["dependencies"]!.AsArray().RemoveAt(1);
                break;
            case "record-world-anchor":
                children.Single(c => (string?)c!["type"] == "Record")!["references"]!.AsArray()
                    .Single(r => (string?)r!["path"] == "/anchor/surfaceId")!["target"]!["scope"] = "World";
                break;
            case "water-kind": water["value"]!["renderMaterial"] = "mesh"; break;
            case "missing-asset": top["value"]!["assetId"] = "missing"; break;
            case "opaque-support":
                Replace(scene, source.Add("surface-extra", "assets/surface-extra", "{}"u8.ToArray()));
                break;
            case "typed-order":
                Replace(manifest, source.Add("surface", "assets/surface", """{"resourceSchema":"wrong"}"""u8.ToArray()));
                Replace(manifest, source.Add("light", "assets/light", """{"resourceSchema":"wrong"}"""u8.ToArray()));
                asset["id"] = "another-id";
                break;
            case "typed-asset-order":
                var first = leaf.DeepClone();
                first["id"] = "aaa-leaf";
                first["supportResourceIds"] = new JsonArray("surface-extra");
                manifest["assets"]!.AsArray().Add(first);
                Replace(scene, source.Add("surface-extra", "assets/surface-extra", """{"resourceSchema":"wrong"}"""u8.ToArray()));
                Replace(manifest, source.Add("surface", "assets/surface", """{"resourceSchema":"wrong"}"""u8.ToArray()));
                break;
            case "typed-edge-order":
                leaf["supportResourceIds"] = new JsonArray("surface-extra", "surface");
                Replace(scene, source.Add("surface-extra", "assets/surface-extra", """{"resourceSchema":"wrong"}"""u8.ToArray()));
                Replace(manifest, source.Add("surface", "assets/surface", """{"resourceSchema":"wrong"}"""u8.ToArray()));
                break;
            case "prefab-registration":
                asset["id"] = "another-id";
                AddResource(scene, source.Add("aaa-prefab", "assets/aaa-prefab", """{"children":[]}"""u8.ToArray()), "Prefab");
                break;
            case "id-before-slots":
                asset["id"] = "another-id";
                top["references"] = new JsonArray();
                break;
            case "unadvertised-typed":
                AddResource(scene, source.Add("unused", "assets/unused", """{"resourceSchema":"wrong"}"""u8.ToArray()), "Surface");
                break;
        }
        Replace(scene, source.Add("house", "assets/house", Encode(asset)));
        MapAssetRef[] roots =
        [
            source.Add("root-scene", "assets/root-scene", Encode(scene)),
            source.Add("root-a", "assets/root-a", Encode(manifest)),
            source.Add("root-b", "assets/root-b", Encode(source.Object("assets/root-b"))),
        ];
        Write(output, group, FormattableString.Invariant($"{seed}/{damage}"), "rooms", roots, source.Reader,
            source.Files.Where(row => !source.Original.TryGetValue(row.Key, out string? prior) || row.Value != prior));
    }

    static byte[] Encode(JsonNode value) => Encoding.UTF8.GetBytes(value.ToJsonString());
    static JsonNode Address(MapAssetRef address) => JsonSerializer.SerializeToNode(address, new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    })!;
    static void Replace(JsonObject parent, MapAssetRef address) =>
        parent["resources"]!.AsArray().Single(r => (string?)r!["reference"]!["id"] == address.Id)!["reference"] = Address(address);
    static void AddResource(JsonObject parent, MapAssetRef address, string kind) => parent["resources"]!.AsArray().Add(new JsonObject
    {
        ["reference"] = Address(address), ["kind"] = kind, ["dependencies"] = new JsonArray(),
    });

    static void Write(StringBuilder output, string group, string name, string scene, MapAssetRef[] roots,
        IMapAssetSource source, IEnumerable<KeyValuePair<string, string>> files)
    {
        Row(output, "C", group, name, scene);
        foreach (var root in roots)
            Row(output, "R", root.Id, root.Path, root.Sha256, root.PayloadVersion.ToString(CultureInfo.InvariantCulture));
        foreach (var file in files)
            Row(output, "I", file.Key, file.Value);
        try
        {
            var assets = MapAssetClosure.Load(roots, source);
            Row(output, "H", assets.Hash);
            foreach (var resource in assets.CapturedResources)
            {
                string id = resource.Reference.Id;
                if (assets.HasSupport(id))
                    Row(output, "S", id, string.Join(',', assets.BorrowSupport(id).Surfaces.Refs.Select(s => s.Id)));
                if (assets.HasLight(id))
                    Row(output, "L", id, assets.BorrowLight(id).Id);
                if (resource.Kind != MapResourceKind.Prefab)
                    continue;
                var asset = assets.BorrowPrefab(id);
                foreach (var child in asset.Children)
                    Row(output, "P", id, child.Key.Kind.ToString(), child.Key.Key, MapPrefabIdentity.ChildDigest(child));
                foreach (var row in asset.MaterializedAttachments)
                foreach (var captured in row.Children)
                    Row(output, "F", MapPrefabJson.Digest("kemap/effective-frame/1",
                        new { captured.SourceDigest, row.PlacementFrame, captured.OwnerLocalPose }));
                if (name.EndsWith("/cache-suppression", StringComparison.Ordinal))
                {
                    for (int instance = 0; instance < 8; instance++)
                    {
                        try { MapPrefabValidation.RequireAsset(asset, assets, instance == 7 ? [] : null); }
                        catch (MapDocumentException error)
                        {
                            Row(output, "V", instance.ToString(CultureInfo.InvariantCulture));
                            Error(output, "M", error);
                            break;
                        }
                    }
                }
                try { MapPrefabLocalMaterializations.Validate(asset, assets); }
                catch (MapDocumentException error) { Error(output, "M", error); }
            }
        }
        catch (MapDocumentException error) { Error(output, "E", error); }
        Row(output, "X");
    }

    static void Error(StringBuilder output, string phase, MapDocumentException error)
    {
        static string Number(long n) => n.ToString(CultureInfo.InvariantCulture);
        static string Hex(string value) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(value));
        static string Pose(MapEffectiveTransform pose) =>
            string.Join(",", new[] { pose.X, pose.Y, pose.Z, pose.YawRadians, pose.Scale }
                .Select(n => Number(BitConverter.DoubleToInt64Bits(n))));
        string[] original = MapRootReference.Refused(error).Split('|');
        var fields = original.Skip(2).ToList();
        void Text(string key, string? value) { if (value is not null) fields.Add($"{key}={Hex(value)}"); }
        void Integer(string key, int? value) { if (value is { } n) fields.Add($"{key}={Number(n)}"); }
        Text("placement_id", error.PlacementId);
        Text("digest_kind", error.DigestKind);
        Text("reference_path", error.ReferencePath);
        Text("expected_child_kind", error.ExpectedChildKind?.ToString());
        Text("expected_schema", error.ExpectedSchema);
        Integer("attachment_kind", (int?)error.AttachmentKind);
        Integer("expected_resource_kind", (int?)error.ExpectedResourceKind);
        Integer("actual_resource_kind", (int?)error.ActualResourceKind);
        if (error.ActualTransform is { } actual) fields.Add($"actual_transform={Pose(actual)}");
        if (error.ExpectedTransform is { } expected) fields.Add($"expected_transform={Pose(expected)}");
        if (error.ActualAnchor is { } anchor)
            fields.Add(FormattableString.Invariant($"actual_anchor={Hex(anchor.SurfaceId)},{anchor.SlotX},{anchor.SlotZ}"));
        Row(output, phase, string.Join('|', original.Take(2).Concat(fields.Order(StringComparer.Ordinal))));
    }

    static void Row(StringBuilder output, params string[] columns) => output.AppendJoin('\t', columns).Append('\n');
}
