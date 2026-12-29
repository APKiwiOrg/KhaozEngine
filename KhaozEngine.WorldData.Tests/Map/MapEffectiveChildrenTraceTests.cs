using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapEffectiveChildrenTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Effective_enumeration_and_geometry_match_in_encounter_order()
    {
        var trace = new StringBuilder();
        foreach (string line in File.ReadLines(Path.Combine(Fixture, "prefab-instance.tsv")))
        {
            var row = line.Split('\t');
            if (row[4].StartsWith("aggregate:", StringComparison.Ordinal)) continue;
            if (row[3] != "ok" && row[0] is not ("resource-missing" or "implicit-first-support-binding"))
                continue;
            Append(trace, row[0], row[1], row[2], "whole");
            if (row[0] == "public-rooms")
            {
                var withStoreys = JsonNode.Parse(row[2])!;
                withStoreys["buildingIntent"] = JsonNode.Parse("""
                    {"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[],
                     "storeys":[{"payloadVersion":1,"id":"authored-floor","name":"Authored floor","instanceId":null}]}
                    """);
                Append(trace, "authored-and-generated-storeys", row[1], withStoreys.ToJsonString(), "whole");
            }
        }
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked" })
        {
            string root = File.ReadAllText(Path.Combine(Fixture, "maps", scene, "tiled", "map.json"));
            Append(trace, "tiled-" + scene, scene, root, "tiled");
        }
        Generated(trace);
        TiledSelection(trace);
        if (Environment.GetEnvironmentVariable("KE_MAP_EFFECTIVE_UPDATE") is { } folder)
            File.WriteAllText(Path.Combine(folder, "effective-children.tsv"), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, "effective-children.tsv")).ReplaceLineEndings("\n"), trace.ToString());
    }

    static void Generated(StringBuilder trace)
    {
        string basis = File.ReadLines(Path.Combine(Fixture, "prefab-instance.tsv"))
            .First(line => line.StartsWith("implicit-support-record-light-binding\t", StringComparison.Ordinal)).Split('\t')[2];
        var roll = new Dice(0x118bee03);
        for (int index = 0; index < 12; index++)
        {
            var root = JsonNode.Parse(basis)!;
            var instances = root["prefabs"]!["instances"]!.AsArray();
            foreach (var row in instances)
            {
                row!["transform"]!["scale"] = 0.5 + roll.Below(8) * 0.25;
                row["transform"]!["yawRadians"] = (roll.Below(9) - 4) * 0.125;
                row["transform"]!["position"]!["y"] = roll.Below(9) - 4;
            }
            if (index % 4 == 0)
                instances[0]!["removed"] = true;
            if (index % 4 == 1)
                instances[0]!["resourceId"] = "missing";
            if (index % 4 == 2)
                instances[0]!["bindings"]!["entries"]!.AsArray().RemoveAt(1);
            Append(trace, FormattableString.Invariant($"seed-{index}"), "packed-implicit", root.ToJsonString(), "whole");
        }
        var world = JsonNode.Parse(basis)!;
        var first = world["prefabs"]!["instances"]![0]!;
        var worldLight = JsonNode.Parse("""
            {"type":"Light","key":{"kind":"Light","key":"external"},
             "value":{"payloadVersion":1,"id":"external","owner":{"scope":"World","kind":"Placement","id":"west/roof"},
              "position":{"x":0,"y":1,"z":0},"colour":{"x":1,"y":1,"z":1},"intensity":2,"radius":5,"castShadows":false},
             "localTransform":{"position":{"x":0.25,"y":2,"z":1},"yawRadians":0.125,"scale":1}}
            """)!;
        Add(first, worldLight, "external-light");
        Append(trace, "world-light-owner", "packed-implicit", world.ToJsonString(), "whole");
        first["overrides"]![0]!["value"]!["value"]!["owner"]!["id"] = "unknown-placement";
        Append(trace, "world-light-deferred", "packed-implicit", world.ToJsonString(), "whole");
        var missingAnchor = JsonNode.Parse(basis)!;
        var orphan = JsonNode.Parse("""
            {"type":"Record","key":{"kind":"Record","key":"orphan"},"anchor":{"surfaceId":"missing-floor","slotX":"0","slotZ":"0"},
             "value":{"type":"space","id":"orphan","kind":2,"parent":null,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]},
             "references":[{"path":"/anchor/surfaceId","target":{"scope":"World","kind":"Surface","id":"missing-floor"}}]}
            """)!;
        Add(missingAnchor["prefabs"]!["instances"]![0]!, orphan, "orphan");
        Append(trace, "missing-effective-anchor", "packed-implicit", missingAnchor.ToJsonString(), "whole");
        var authoredAndPrefabWater = JsonNode.Parse(basis)!;
        var water = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixture, "maps", "river", "whole.json")))!["water"]!;
        authoredAndPrefabWater["water"] = water.DeepClone();
        var pool = water["bodies"]![0]!.DeepClone();
        pool["id"] = "pool";
        pool["covers"] = new JsonArray();
        var poolChild = new JsonObject
        {
            ["type"] = "WaterBody",
            ["key"] = new JsonObject { ["kind"] = "WaterBody", ["key"] = "pool" },
            ["value"] = pool,
            ["references"] = new JsonArray(new JsonObject
            {
                ["path"] = "/value/medium",
                ["target"] = new JsonObject { ["scope"] = "World", ["kind"] = "WaterMedium", ["id"] = pool["medium"]!.DeepClone() },
            }),
        };
        Add(authoredAndPrefabWater["prefabs"]!["instances"]![0]!, poolChild, "east/pool");
        Append(trace, "authored-and-prefab-water", "packed-implicit", authoredAndPrefabWater.ToJsonString(), "whole");
        string scene = "cave";
        var cave = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixture, "maps", scene, "whole.json")))!.AsObject();
        var document = Read(cave.ToJsonString());
        string surfaceId = document.Surfaces.Refs[0].Id;
        var key = new MapPrefabChildKey(MapPrefabChildKind.Surface, surfaceId);
        var pose = new MapEffectiveTransform(1, 2, 3, 0.25, 2);
        string pin = MapPrefabAttachmentDescriptors.Digest(MapPrefabAttachmentDescriptors.Read(document, key.Kind, key.Key)!, pose);
        var anchoredPlacement = cave.DeepClone().AsObject();
        anchoredPlacement["nativeResourceTransforms"] = JsonNode.Parse(MapPrefabJson.Bytes(new[]
        {
            new MapStandaloneResourceTransform(MapPrefabChildKind.Placement, document.Placements[0].Id, pose, new string('a', 64))
        }));
        Append(trace, "authored-standalone-pose", scene, anchoredPlacement.ToJsonString(), "whole");
        var transfer = new MapPrefabAttachmentTransfer(document.Placements[0].Id, "captured", new string('a', 64),
            MapPrefabAttachmentKind.Support, [new(key, key.Key, null, new(0, 0, 0, 0, 1), pin)], false);
        var set = new MapPrefabSet(1, 1, [], []) { Attachments = [transfer] };
        cave["prefabs"] = JsonNode.Parse(MapPrefabJson.Bytes(set));
        cave["nativeResourceTransforms"] = JsonNode.Parse(MapPrefabJson.Bytes(new[] { new MapStandaloneResourceTransform(key.Kind, key.Key, pose, pin) }));
        Append(trace, "reuse-captured-surface", scene, cave.ToJsonString(), "whole");
        cave["nativeResourceTransforms"]![0]!["transform"]!["x"] = 2;
        Append(trace, "recomputed-captured-pin", scene, cave.ToJsonString(), "whole");
        cave["nativeResourceTransforms"]![0]!["sourceDigest"] = new string('b', 64);
        Append(trace, "missing-captured-pin", scene, cave.ToJsonString(), "whole");
        cave["prefabs"]!["attachments"]![0]!["retired"] = true;
        Append(trace, "retired-captured-surface", scene, cave.ToJsonString(), "whole");
        var indexed = document.Surfaces.Patches.SelectMany(row => row.Value.Records
            .Select(record => (Anchor: row.Key, Record: record))).First();
        var recordKey = new MapPrefabChildKey(MapPrefabChildKind.Record, indexed.Record.Id);
        var recordDescriptor = new MapPrefabRecordChild(recordKey, indexed.Record, indexed.Anchor);
        string recordPin = MapPrefabAttachmentDescriptors.Digest(recordDescriptor, pose);
        var capturedRecord = new MapPrefabAttachedChild(recordKey, recordKey.Key, indexed.Anchor, new(0, 0, 0, 0, 1), recordPin);
        cave["prefabs"] = JsonNode.Parse(MapPrefabJson.Bytes(new MapPrefabSet(1, 1, [], [])
        {
            Attachments = [transfer with { Children = [capturedRecord] }],
        }));
        cave["nativeResourceTransforms"] = JsonNode.Parse(MapPrefabJson.Bytes(new[]
        {
            new MapStandaloneResourceTransform(recordKey.Kind, recordKey.Key, pose, recordPin),
        }));
        Append(trace, "reuse-captured-record", scene, cave.ToJsonString(), "whole");
        Append(trace, "captured-record-outside-selection", scene, cave.ToJsonString(), "selected-empty");
        cave["prefabs"]!["attachments"]![0]!["children"]![0]!["anchor"]!["slotZ"] = "9223372036854775807";
        Append(trace, "missing-captured-record", scene, cave.ToJsonString(), "whole");
    }

    static void TiledSelection(StringBuilder trace)
    {
        const string scene = "shore";
        string directory = Path.Combine(Fixture, "maps", scene, "tiled");
        string root = File.ReadAllText(Path.Combine(directory, "map.json"));
        var document = MapTiledFile.Load(directory, null, new());
        var placements = document.Placements.OrderBy(row => row.Id, StringComparer.Ordinal).ToArray();
        var anchor = new MapPatchKey("floor", 0, 0);
        var patch = document.Surfaces.Patches[anchor];
        var record = patch.Records.Single(row => row.Id == "outside");
        var key = new MapPrefabChildKey(MapPrefabChildKind.Record, record.Id);
        var pose = new MapEffectiveTransform(1, 2, 3, 0.25, 2);
        string pin = MapPrefabAttachmentDescriptors.Digest(new MapPrefabRecordChild(key, record, anchor), pose);
        var child = new MapPrefabAttachedChild(key, key.Key, anchor, new(0, 0, 0, 0, 1), pin);
        var transfer = new MapPrefabAttachmentTransfer(placements[0].Id, "captured", new string('a', 64),
            MapPrefabAttachmentKind.Support, [child], false);
        var intent = new MapBuildingIntent(1, [], [], [], [])
        {
            Storeys = [new(1, "selected-floor", "Selected floor", null)],
        };
        var surfaces = new MapSurfaceSet();
        surfaces.Refs.Add(document.Surfaces.Refs.Single(row => row.Id == anchor.SurfaceId));
        surfaces.Patches.Add(anchor, patch);
        var other = new MapPatchKey("floor", -1, 0);
        surfaces.Patches.Add(other, document.Surfaces.Patches[other]);
        var digests = new MapPatchDigests();
        digests.Of(patch);
        var input = new MapEffectiveResolutionInput(placements, new(1, 1, [], []) { Attachments = [transfer] },
            intent, [new(key.Kind, key.Key, pose, pin)], surfaces, null, "trace-root") { PatchDigests = digests };
        Append(trace, "tiled-selected-owners", scene, root, "selected-tiled:" + pin, input);
    }

    static void Add(JsonNode instance, JsonNode child, string world)
    {
        var key = child["key"]!;
        instance["overrides"] = new JsonArray(new JsonObject { ["type"] = "Add", ["child"] = key.DeepClone(), ["value"] = child });
        instance["bindings"]!["entries"]!.AsArray().Add(new JsonObject
            { ["child"] = key.DeepClone(), ["worldId"] = world, ["numericId"] = null, ["removed"] = false });
    }

    static MapDocument Read(string root) => MapDocumentFile.ReadTextContents(root, new MapDocumentLoadOptions(), "effective trace");

    static void Append(StringBuilder trace, string name, string scene, string root, string form, MapEffectiveResolutionInput? selection = null)
    {
        var document = form == "tiled" || selection is not null
            ? MapTiledFile.ReadManifest(Path.Combine(Fixture, "maps", scene, "tiled"), new(), out _) : Read(root);
        if (form == "selected-empty")
            document.Surfaces.Patches.Clear();
        IMapAssetSource source = new MapDirectoryAssetSource(Path.Combine(Fixture, "maps", scene));
        if (scene.StartsWith("packed", StringComparison.Ordinal))
        {
            var files = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixture, "prefab-instance-files.json")))![scene]!.AsObject();
            source = new MapAssetGraphSource(files.ToDictionary(row => row.Key,
                row => new MapAssetGraphFile("bytes", Convert.FromHexString((string)row.Value!)), StringComparer.Ordinal));
        }
        var closure = MapAssetClosure.Load(document.NativeAssets, source);
        var authored = selection ?? MapEffectiveResolutionInput.FromDocument(document, "trace-root");
        var text = JsonNode.Parse(root)!.ToJsonString();
        trace.Append(name).Append('\t').Append(scene).Append('\t').Append(form).Append('\t').Append(text).Append('\t')
            .Append(Answer(authored, closure, false)).Append('\t').Append(Answer(authored, closure, true)).Append('\n');
    }

    static string Answer(MapEffectiveResolutionInput authored, MapAssetClosure closure, bool metadataOnly)
    {
        try
        {
            var result = MapEffectiveResolutionKernel.Enumerate(authored, closure, metadataOnly: metadataOnly);
            string children = string.Join(',', result.Children.Select(child => Key(child.Key) +
                (child is MapPrefabPlacementChild placement ? "~" + Number(placement.Value.NumericId) : "")));
            string transforms = string.Join(',', result.Transforms.Select(pose => pose.Key + "~" + Bits(pose.Value)));
            string attachments = string.Join(',', result.Attachments.Select(row => row.PlacementId + "~" + row.ResourceId + "~" +
                row.Kind + "~" + string.Join('/', row.Children.Select(child => Key(child.LocalChild) + "~" + child.WorldId + "~" +
                    Patch(child.Anchor) + "~" + Bits(child.OwnerLocalPose) + "~" + child.SourceDigest))));
            var fields = new List<string> { children, transforms,
                string.Join(',', result.Owners.Select(owner => owner.Key + "~" + owner.Value)),
                string.Join(',', result.Roofs.Select(roof => roof.Scope + "~" + roof.Kind + "~" + roof.Id)),
                string.Join(',', result.StoreyOwners.Select(owner => owner.Key + "~" + owner.Value)),
                string.Join(',', result.StandaloneIds), attachments, string.Join(',', result.DigestParts),
                string.Join(',', result.WorldLightFrames.Select(frame => frame.Key + "~" + Bits(MapEffectiveTransform.From(frame.Value)))) };
            string geometry = metadataOnly ? "-" : Geometry(authored, closure, result);
            fields.Add(geometry);
            return string.Join('|', fields);
        }
        catch (MapDocumentException error)
        {
            return MapPrefabDocumentTraceTests.Fields(MapDocumentFinding.FromException(error)!);
        }
        catch (InvalidOperationException) { return "E|75"; }
        catch (ArgumentException) { return "E|75"; }
    }

    static string Geometry(MapEffectiveResolutionInput authored, MapAssetClosure closure, MapEffectiveEnumeration recorded)
    {
        var children = recorded.Children.OrderBy(child => child.Key.Kind).ThenBy(child => child.Key.Key, StringComparer.Ordinal).ToArray();
        var surfaces = MapEffectiveSupport.Install(closure, children, recorded.Transforms);
        surfaces.Refs.AddRange(authored.Surfaces.Refs);
        foreach (var row in authored.Surfaces.Patches)
            surfaces.Patches.Add(row.Key, row.Value);
        var patches = surfaces.Patches.Select(pair => new { pair.Key, Digest = authored.PatchDigests?.Find(pair.Value) ?? MapSurfaceSemantics.PatchDigest(pair.Value) }).ToArray();
        string digest = MapPrefabJson.Digest("kemap/effective-resources/1", new
        {
            Parts = recorded.DigestParts,
            Transforms = recorded.Transforms.OrderBy(pose => pose.Key, StringComparer.Ordinal).ToArray(),
            Patches = patches,
        });
        var storeys = (authored.BuildingIntent?.Storeys ?? []).Concat(children.OfType<MapPrefabStoreyChild>()
            .Select(child => new MapStoreyDoc(1, child.Key.Key, child.Name, recorded.StoreyOwners.GetValueOrDefault(child.Key.Key))));
        return string.Join(';', digest, string.Join(',', surfaces.Refs.Select(surface => surface.Id + "~" + surface.SemanticSha256)),
            string.Join(',', patches.Select(row => Patch(row.Key) + "~" + row.Digest)),
            string.Join(',', recorded.Children.Select(MapPrefabIdentity.ChildDigest)),
            string.Join(',', storeys.Select(storey => FormattableString.Invariant($"{storey.Id}~{storey.InstanceId ?? "-"}~{storey.PayloadVersion}"))));
    }

    static string Key(MapPrefabChildKey key) => key.Kind + ":" + key.Key;

    static string Patch(MapPatchKey? patch) => patch is { } key
        ? FormattableString.Invariant($"{key.SurfaceId}~{key.SlotX}~{key.SlotZ}") : "-";

    static string Number(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";

    static string Bits(MapEffectiveTransform value) => string.Join(',', new[] { value.X, value.Y, value.Z, value.YawRadians, value.Scale }
        .Select(component => Number(BitConverter.DoubleToInt64Bits(component))));
}
