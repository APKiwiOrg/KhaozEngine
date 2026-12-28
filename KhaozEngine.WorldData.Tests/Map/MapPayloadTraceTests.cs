using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPayloadTraceTests
{
    enum Role { Prefab, Light, Support }
    sealed record Payload(string Name, Role Kind, string Id, byte[] Bytes, bool Detect = false, long? Limit = null);

    static string Files => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Payload_envelopes_match_the_native_trace()
    {
        var result = new StringBuilder();
        foreach (Payload payload in Directed())
            Append(result, "directed", payload);
        for (int seed = 1; seed <= 16; seed++)
            foreach (Payload row in Seeded(seed))
                Append(result, "seeds", row);
        if (Environment.GetEnvironmentVariable("KE_MAP_PAYLOAD_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, "payload-cases.tsv"), result.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Files, "payload-cases.tsv")).ReplaceLineEndings("\n"), result.ToString());
    }

    static IEnumerable<Payload> Directed()
    {
        const string id = "building/β.%";
        var asset = new Payload("asset", Role.Prefab, id, Prefab(73, id));
        var lamp = new Payload("lamp", Role.Light, "lamp", Light(73, 2));
        var support = new Payload("floor", Role.Support, "floor", Support(73));
        foreach (Payload row in new[] { asset, lamp, support })
        {
            yield return row;
            if (row.Kind != Role.Prefab)
            {
                var displaced = With(row, "moved-schema", root =>
                {
                    var value = root["resourceSchema"]!.DeepClone();
                    root.Remove("resourceSchema");
                    root["resourceSchema"] = value;
                });
                yield return displaced with { Detect = true };
                yield return displaced with { Name = "moved-schema-required" };
                yield return With(row, "wrong-schema", root => root["resourceSchema"] = "kemap/other") with { Detect = true };
                string tagged = Encoding.UTF8.GetString(row.Bytes)
                    .Replace("resourceSchema", @"resourceSchem\u0061", StringComparison.Ordinal)
                    .Replace("kemap/", @"kemap\/", StringComparison.Ordinal);
                yield return row with { Name = "escaped-discriminant", Bytes = Encoding.UTF8.GetBytes(tagged), Detect = true };
                yield return row with { Name = "unterminated-name", Bytes = "{\"resourceSchema"u8.ToArray(), Detect = true };
                yield return row with { Name = "claimed-before-value", Bytes = "{\"resourceSchema\":"u8.ToArray(), Detect = true };
                yield return row with { Name = "array", Bytes = "[]"u8.ToArray() };
            }
            yield return row with { Name = "depth64", Bytes = Nested(row, 63) };
            yield return row with { Name = "depth65", Bytes = Nested(row, 64) };
        }

        yield return asset with { Name = "matching-pin", Id = MapAssetVersionIdentity.Address("prefab", id, asset.Bytes) };
        yield return asset with { Name = "wrong-pin", Id = MapAssetVersionIdentity.Address("prefab", id, "other"u8) };
        yield return With(asset, "id-before-version", root => root["payloadVersion"] = 3) with { Id = "other" };
        yield return With(asset, "version", root => root["payloadVersion"] = 3);
        yield return With(asset, "child-duplicate", root => root["children"]!.AsArray().Add(root["children"]![0]!.DeepClone()));
        yield return With(asset, "required-before-kind", root =>
        {
            var child = root["children"]!.AsArray().First(value => (string?)value!["type"] == "Light")!.AsObject();
            child["type"] = "Unknown";
            child.Remove("key");
        });
        yield return With(asset, "unknown-child", root =>
            root["children"]!.AsArray().First(value => (string?)value!["type"] == "Light")!["type"] = "Unknown");
        yield return With(asset, "numeric-before-key", root =>
        {
            var child = root["children"]!.AsArray().First(value => (string?)value!["type"] == "Placement")!;
            child["value"]!["numericId"] = "3";
            child["key"]!["kind"] = "Wrong";
        });
        yield return With(asset, "dimension-before-dto", root =>
        {
            root.Remove("id");
            var child = root["children"]!.AsArray().First(value => (string?)value!["type"] == "Surface")!;
            child["patches"]![0]!["width"] = 65;
        });
        yield return asset with { Name = "member-duplicate", Bytes = Tail(asset, ",\"ID\":0}") };
        yield return asset with { Name = "bytes-before-syntax", Bytes = Tail(asset, ","), Limit = asset.Bytes.Length - 1 };
        yield return lamp with { Name = "byte-boundary", Limit = lamp.Bytes.Length };
        yield return lamp with { Name = "byte-over", Limit = lamp.Bytes.Length - 1 };
        yield return With(lamp, "light-required-before-dto", root => { root.Remove("radius"); root["position"] = "bad"; });
        yield return With(lamp, "light-version", root => root["payloadVersion"] = 2);
        yield return With(lamp, "light-owner", root => root["owner"]!["id"] = "another-owner");
        yield return With(lamp, "light-radius-before-owner", root => { root["radius"] = 0; root["owner"]!["id"] = "another-owner"; });
        yield return With(lamp, "light-colour", root => root["colour"]!["y"] = -2);
        yield return With(lamp, "fixture-needs-owner", root => root["owner"] = null);
        yield return With(lamp, "fixture-bounds", root => root["shadowExclusion"]!["margin"] = -1);
        yield return With(lamp, "shadow-none", root => root["shadowExclusion"]!["kind"] = "None");
        yield return With(lamp, "shadow-sphere-missing", root => root["shadowExclusion"] = JsonNode.Parse("""{"kind":"NearSphere"}"""));
        yield return With(support, "support-required", root => root.Remove("references"));
        yield return With(support, "support-unknown", root => { root["extra.field"] = true; root.Remove("surfaces"); });
        yield return support with { Name = "support-duplicate", Bytes = Tail(support, ",\"references\":[]}") };
        yield return With(support, "patch-before-version", root =>
        {
            root["payloadVersion"] = 3;
            root["patches"]!.AsArray().Add(root["patches"]![0]!.DeepClone());
        });
        yield return With(support, "support-version", root => root["payloadVersion"] = 2);
        yield return With(support, "support-version-shape", root => root["payloadVersion"] = "2");
        yield return With(support, "support-nested-required", root => root["surfaces"]![0]!.AsObject().Remove("semanticSha256"));
        yield return With(support, "support-surface-duplicate", root => root["surfaces"]![1]!["id"] = root["surfaces"]![0]!["id"]!.DeepClone());
        yield return With(support, "support-surface-blank", root => root["surfaces"]![0]!["id"] = " ");
        yield return With(support, "support-role", root => root["surfaces"]![0]!["role"] = "Ceiling");
        yield return With(support, "support-presence", root => root["surfaces"]![0]!["presencePolicy"] = "LegacyTileWorld");
        yield return With(support, "support-undeclared", root => root["patches"]![0]!["key"]!["surfaceId"] = "undeclared");
        yield return With(support, "support-undeclared-key-order", root =>
        {
            var patches = root["patches"]!.AsArray();
            patches[0]!["key"]!["surfaceId"] = "zzz-missing";
            patches[1]!["key"]!["surfaceId"] = "yyy-missing";
        });
        yield return With(support, "support-record-duplicate", root =>
        {
            var patches = root["patches"]!.AsArray();
            var record = patches.Single(patch => patch!["records"]!.AsArray().Count > 0)!["records"]!.DeepClone();
            var early = patches.Single(patch => (string?)patch!["key"]!["surfaceId"] == "🧱")!;
            var late = patches.Single(patch => (string?)patch!["key"]!["surfaceId"] == "\uE000")!;
            early["records"] = record.DeepClone();
            late["records"] = record;
            patches.Remove(late);
            patches.Remove(early);
            patches.Insert(0, late);
            patches.Insert(1, early);
        });

        yield return With(support, "slots-null-list", root => root["references"] = null);
        yield return With(support, "slots-null-row", root => root["references"]![0] = null);
        yield return With(support, "slots-null-path", root => root["references"]![0]!["path"] = null);
        yield return With(support, "slots-null-target", root => root["references"]![0]!["target"] = null);
        yield return With(support, "slot-null-id", root => Slot(root, "/patches/0/key/surfaceId")["target"]!["id"] = null);
        yield return With(support, "slot-unknown-member", root => root["references"]![0]!["extra"] = true);
        yield return With(support, "slots-duplicate-before-count", root =>
            root["references"]!.AsArray().Add(root["references"]![0]!.DeepClone()));
        yield return With(support, "slots-count-before-kind", root =>
        {
            Slot(root, "/patches/0/key/surfaceId")["target"]!["kind"] = "Record";
            root["references"]!.AsArray().Remove(Slot(root, "/space/id"));
        });
        yield return With(support, "slot-missing", root => Slot(root, "/patches/0/key/surfaceId")["path"] = "/unexpected");
        yield return With(support, "slot-kind-before-id", root =>
        {
            Slot(root, "/patches/0/key/surfaceId")["target"]!["kind"] = "Record";
            Slot(root, "/patches/0/key/surfaceId")["target"]!["id"] = "other";
        });
        yield return With(support, "slot-id-before-scope", root =>
        {
            Slot(root, "/patches/0/key/surfaceId")["target"]!["id"] = "other";
            Slot(root, "/patches/0/key/surfaceId")["target"]!["scope"] = "World";
        });
        yield return With(support, "slot-owned-patch", root => Slot(root, "/patches/0/key/surfaceId")["target"]!["scope"] = "World");
        yield return With(support, "slot-record-scope", root => Slot(root, "/space/anchor/surfaceId")["target"]!["scope"] = "World");
        yield return With(support, "slot-local-record", root =>
        {
            root["space"]!["id"] = "absent";
            Slot(root, "/space/id")["target"]!["id"] = "absent";
        });
        yield return With(support, "slot-wrong-record-anchor", root => root["space"]!["anchor"]!["slotZ"] = "33");
        yield return With(support, "slot-world-record", root =>
        {
            root["space"]!["anchor"]!["slotZ"] = "33";
            Slot(root, "/space/id")["target"]!["scope"] = "World";
            Slot(root, "/space/anchor/surfaceId")["target"]!["scope"] = "World";
        });
        yield return With(support, "slot-parent-anchor", root =>
        {
            root["space"]!["id"] = "$parent";
            Slot(root, "/space/id")["target"]!["id"] = "$parent";
        });

        foreach (string folder in Directory.GetDirectories(Path.Combine(Files, "maps")).Order(StringComparer.Ordinal))
            foreach (var (name, role) in new[] { ("light", Role.Light), ("surface", Role.Support) })
            {
                string file = Path.Combine(folder, "assets", name);
                if (File.Exists(file))
                    yield return new(Path.GetFileName(folder), role, name, File.ReadAllBytes(file), Detect: true);
            }
    }

    static JsonNode Slot(JsonObject root, string path) =>
        root["references"]!.AsArray().Single(row => (string?)row!["path"] == path)!;

    static IEnumerable<Payload> Seeded(int seed)
    {
        string id = $"building-{seed}/🧱";
        var random = new Dice((uint)seed);
        var samples = new[]
        {
            new Payload($"prefab-{seed}", Role.Prefab, id, Prefab(seed, id)),
            new Payload($"light-{seed}", Role.Light, "leaf-light", Light(seed, seed % 4)),
            new Payload($"support-{seed}", Role.Support, "leaf-support", Support(seed)),
        };
        foreach (var row in samples)
        {
            yield return row;
            int damages = 1 + random.Below(3);
            yield return With(row, row.Name + "-member", root =>
            {
                string[] remove = row.Kind switch
                {
                    Role.Prefab => ["payloadVersion", "id", "children"],
                    Role.Light => ["radius", "owner", "position"],
                    _ => ["surfaces", "patches", "references"],
                };
                random.Shuffle(remove);
                foreach (string field in remove.Take(damages)) root.Remove(field);
            });
            byte[] damaged = row.Bytes[..^damages];
            if (seed % 3 == 1)
            {
                damaged = row.Bytes.ToArray();
                damaged[Array.IndexOf(damaged, (byte)'"') + 1] ^= 32;
            }
            else if (seed % 3 == 2)
                damaged = Tail(row, ",}");
            yield return row with { Name = row.Name + "-byte", Bytes = damaged, Detect = row.Kind != Role.Prefab };
        }
    }

    internal static byte[] Prefab(int seed, string id)
    {
        var random = new Dice((uint)seed);
        var children = new List<MapPrefabChild>();
        string[] owners = ["top", "\uE000", "🧱", "roof", "deck"];
        foreach (string owner in owners.Take(2 + random.Below(4)))
        {
            var key = new MapPrefabChildKey(MapPrefabChildKind.Placement, owner);
            children.Add(new MapPrefabPlacementChild(key, new MapPlacement
            {
                Id = owner, Kind = "mesh", AssetId = "part", X = random.Below(31) * 0.125f, Y = 0, Z = -2, Scale = 1,
                Tags = [seed.ToString(CultureInfo.InvariantCulture), owner],
            }));
        }
        var surface = Surface("floor");
        var patch = Patch("floor", 0, 0, seed);
        children.Add(WithSlots(new MapPrefabSurfaceChild(new(MapPrefabChildKind.Surface, "floor"), surface, [patch])));
        children.Add(WithSlots(new MapPrefabRecordChild(new(MapPrefabChildKind.Record, "room"),
            new MapSpaceDoc("room", MapSpaceKind.Room, new("$parent", new("$parent", 0, 0)), null, [], [], [], []), patch.Key)));
        children.Add(new MapPrefabStoreyChild(new(MapPrefabChildKind.Storey, "lower"), "Lower"));
        children.Add(new MapPrefabLightChild(new(MapPrefabChildKind.Light, "lantern"), Lamp(seed, 0) with { Id = "lantern", Owner = Place("top") }));
        children.Add(new MapPrefabMarkerChild(new(MapPrefabChildKind.Marker, "marker"), new(1, "marker", "Entry", new(0, 1, 0), 0, "entrance", true, [])));
        var room = new MapPrefabReference(MapPrefabReferenceScope.Local, MapPrefabChildKind.Record, "room");
        children.Add(new MapPrefabRoofGroupChild(new(MapPrefabChildKind.RoofGroup, "group"), new("group", [room])));
        children.Add(new MapPrefabRoofChild(new(MapPrefabChildKind.RoofLink, "link"), new("link", Place("top"), [room],
            [new(MapPrefabReferenceScope.Local, MapPrefabChildKind.RoofGroup, "group")], 1.25f)));
        var water = new MapWaterDomainDoc(MapLatticeFrame.ImportedMetreCentimetre, [new(0, 0, 2, 2)], []);
        children.Add(new MapPrefabMediumChild(new(MapPrefabChildKind.WaterMedium, "water"), new("water", MapWaterMediumKind.Water, 1)));
        children.Add(WithSlots(new MapPrefabWaterChild(new(MapPrefabChildKind.WaterBody, "pool"),
            new("pool", 1, "water", "pool-material", water, [new("room", patch.Key)], "Upper pool"))));
        var roofs = owners.Take(children.Count(child => child.Key.Kind == MapPrefabChildKind.Placement)).Select(Place)
            .Append(new(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, "another-building")).ToArray();
        var asset = new MapPrefabAsset(1, id, children) { Roofs = roofs };
        if (seed % 2 != 0)
            asset = asset with { MaterializedAttachments = Materializations(children) };
        var root = JsonNode.Parse(MapPrefabFile.Write(asset))!.AsObject();
        Shuffle(root["children"]!.AsArray(), random);
        Shuffle(root["roofs"]!.AsArray(), random);
        foreach (var child in root["children"]!.AsArray())
            Shuffle(child!["references"]!.AsArray(), random);
        if (root["materializedAttachments"] is JsonArray materializations)
        {
            Shuffle(materializations, random);
            foreach (var row in materializations)
                Shuffle(row!["children"]!.AsArray(), random);
        }
        return Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    static MapPrefabLocalMaterialization[] Materializations(List<MapPrefabChild> children)
    {
        var frame = new MapEffectiveTransform(0.25, -0.5, 3, 0.125, 1);
        string digest = new('0', 64);
        MapPrefabLocalMaterializedChild Capture(MapPrefabChildKind kind)
        {
            MapPrefabChild child = children.Single(candidate => candidate.Key.Kind == kind);
            return new(new(MapPrefabReferenceScope.Local, kind, child.Key.Key), frame, MapPrefabIdentity.ChildDigest(child));
        }
        return
        [
            new(Place("top"), "surface", digest, MapPrefabAttachmentKind.Support, frame,
                [Capture(MapPrefabChildKind.Surface), Capture(MapPrefabChildKind.Record)]),
            new(Place("top"), "light-a", digest, MapPrefabAttachmentKind.Light, frame, [Capture(MapPrefabChildKind.Light)]),
            new(Place("top"), "light-z", digest, MapPrefabAttachmentKind.Light, frame, []),
            new(Place("\uE000"), "surface", digest, MapPrefabAttachmentKind.Support, frame, []),
        ];
    }

    static MapPrefabChild WithSlots(MapPrefabChild child)
    {
        var (_, occurrences) = MapPrefabReferenceWalker.Child(child, MapPrefabReferenceMap.Identity);
        return child with { References = MapPrefabReferences.Slots(occurrences, MapPrefabReferenceScope.Local) };
    }

    static MapPrefabReference Place(string id) => new(MapPrefabReferenceScope.Local, MapPrefabChildKind.Placement, id);

    static MapLocalLightDoc Lamp(int seed, int exclusion) => new(1, "glow", Place("$owner"),
        new(seed * 0.125f, -1, 2), new(1, 0.5f, 0.125f), seed, 2.75f, seed % 2 != 0)
    {
        ShadowExclusion = exclusion switch
        {
            1 => new(MapLightShadowExclusionKind.NearSphere) { Radius = 0.375f },
            2 => new(MapLightShadowExclusionKind.FixtureBox) { Min = new(-1, -1, -1), Max = Vector3.One, Margin = 0.25f },
            3 => new(MapLightShadowExclusionKind.None),
            _ => null,
        },
    };

    static byte[] Light(int seed, int exclusion) => MapLightFile.Write(Lamp(seed, exclusion));

    internal static byte[] Support(int seed)
    {
        var set = new MapSurfaceSet();
        string[] ids = ["a-floor", "\uE000", "🧱"];
        foreach (string id in ids)
            set.Refs.Add(Surface(id));
        foreach (var patch in new[] { Patch(ids[0], 1, 1, seed), Patch(ids[0], 1, -1, seed), Patch(ids[0], -1, -1, seed), Patch(ids[1], -1, 0, seed), Patch(ids[2], 0, 0, seed) })
            set.Patches.Add(patch.Key, patch);
        MapPatchKey anchor = new(ids[1], -1, 0);
        set.Patches[anchor].Records.Add(new MapSpaceDoc("room", MapSpaceKind.Room, null, null, [], [], [], []));
        var floor = new MapSupportResource(1, set, new("room", anchor), []);
        var (_, occurrences) = MapPrefabReferenceWalker.Resource(floor, MapPrefabReferenceMap.Identity);
        floor = floor with { References = MapPrefabReferences.Slots(occurrences, MapPrefabReferenceScope.Local) };
        var root = JsonNode.Parse(MapSupportResourceFile.Write(floor))!.AsObject();
        var random = new Dice((uint)seed);
        foreach (string list in new[] { "surfaces", "patches", "references" })
            Shuffle(root[list]!.AsArray(), random);
        return Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    static MapSurfaceRef Surface(string id) => new(id, MapLatticeFrame.ImportedMetreCentimetre,
        MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, "");

    static MapSurfacePatch Patch(string id, long x, long z, int seed) => new()
    {
        Key = new(id, x, z), Width = 2, Depth = 1 + seed % 3,
        Heights = Enumerable.Repeat(seed, (2 + 1) * (2 + seed % 3)).ToArray(),
        Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, MapOverlayCut.Full, 0, MapCellFlags.None, MapCellTopology.Auto),
            2 * (1 + seed % 3)).ToArray(),
        Presence = [(1UL << (2 * (1 + seed % 3))) - 1],
    };

    static void Shuffle(JsonArray rows, Dice random)
    {
        var values = rows.ToArray();
        rows.Clear();
        random.Shuffle(values);
        foreach (var value in values)
            rows.Add(value);
    }

    static Payload With(Payload basis, string name, Action<JsonObject> edit)
    {
        var root = JsonNode.Parse(basis.Bytes)!.AsObject();
        edit(root);
        return basis with { Name = name, Bytes = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    static byte[] Tail(Payload basis, string suffix) =>
        basis.Bytes[..^1].Concat(Encoding.UTF8.GetBytes(suffix)).ToArray();

    static byte[] Nested(Payload basis, int arrays) =>
        Tail(basis, ",\"deep\":" + new string('[', arrays) + "0" + new string(']', arrays) + "}");

    static void Append(StringBuilder output, string group, Payload row)
    {
        output.AppendJoin('\t', group, row.Kind, row.Name, row.Id, row.Detect ? "detect" : "require",
            row.Limit?.ToString(CultureInfo.InvariantCulture) ?? "-", Convert.ToHexStringLower(row.Bytes), Answer(row));
        output.Append('\n');
    }

    static string Answer(Payload row)
    {
        if (row.Detect && !MapTypedResourceSchema.Carries(row.Bytes))
            return "opaque";
        try
        {
            byte[] canonical = row.Kind switch
            {
                Role.Prefab => MapPrefabFile.Write(row.Limit is { } prefabLimit
                    ? MapPrefabFile.ReadWithPayloadByteLimitForTests(row.Bytes, row.Id, prefabLimit) : MapPrefabFile.Read(row.Bytes, row.Id)),
                Role.Light => MapLightFile.Write(row.Limit is { } lightLimit
                    ? MapLightFile.ReadWithPayloadByteLimitForTests(row.Bytes, row.Id, lightLimit) : MapLightFile.Read(row.Bytes, row.Id)),
                _ => MapSupportResourceFile.Write(MapSupportResourceFile.Read(row.Bytes, row.Id)),
            };
            string address = row.Kind == Role.Prefab
                ? MapAssetVersionIdentity.Address("prefab", (string)JsonNode.Parse(row.Bytes)!["id"]!, row.Bytes) : "-";
            return $"ok|{address}|{Convert.ToHexStringLower(canonical)}";
        }
        catch (MapDocumentException error)
        {
            return string.Join('|', "refused", (int)error.Reason!.Value, error.FieldPath ?? "-", error.ResourceId ?? "-",
                error.ExpectedSchema ?? "-", error.EntityId ?? "-", error.Budget ?? "-", error.Limit?.ToString(CultureInfo.InvariantCulture) ?? "-",
                error.ActualByteCount?.ToString(CultureInfo.InvariantCulture) ?? "-", error.Operation ?? "-",
                error.Child?.Kind.ToString() ?? "-", error.Child?.Key ?? "-", error.ChildKind?.ToString() ?? "-",
                error.SubjectKind ?? "-", error.RecordId ?? "-", error.SurfaceId ?? "-",
                Number(error.Index), Number(error.ActualVersion), Number(error.ActualInteger),
                error.EnumType?.Name ?? "-", error.ActualText ?? "-", Key(error.Patch), Key(error.ExpectedPatch),
                Number(error.Width), Number(error.Depth), Number(error.ActualCount), Number(error.LineNumber),
                error.FieldPath is null ? Number(error.BytePositionInLine) : "-", Number(error.ActualNumber),
                Number(error.MinimumNumber), error.SupportedVersions is { } versions ? string.Join(",", versions) : "-",
                error.ReferencePath ?? "-", error.ReferenceScope is { } scope ? Number((int)scope) : "-",
                error.ExpectedChildKind?.ToString() ?? "-", Number(error.ExpectedCount), Key(error.ActualAnchor));
        }
    }

    static string Number(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";
    static string Number(double? value) => value is { } number
        ? BitConverter.DoubleToInt64Bits(number).ToString("x16", CultureInfo.InvariantCulture) : "-";
    static string Key(MapPatchKey? key) => key is { } value
        ? FormattableString.Invariant($"{value.SurfaceId},{value.SlotX},{value.SlotZ}") : "-";
}
