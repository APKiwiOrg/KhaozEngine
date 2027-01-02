using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPrefabInstanceTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Verified_instances_match_reconciliation_and_document_findings()
    {
        var rows = new StringBuilder();
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked" })
        {
            var root = Scene(scene);
            var source = new MapDirectoryAssetSource(Path.Combine(Fixture, "maps", scene));
            var assets = MapAssetClosure.Load(Read(root.ToJsonString()).NativeAssets, source);
            Append(rows, "public-" + scene, scene, root, assets);
            if (scene == "rooms")
                Rooms(rows, root, assets);
        }
        var packed = new Dictionary<string, object>();
        Captured(rows, packed);
        Implicit(rows, packed);
        Compare("prefab-instance-files.json", JsonSerializer.Serialize(packed) + "\n");
        Compare("prefab-instance.tsv", rows.ToString());
    }

    [Fact]
    public void ImplicitChildrenAreAdmittedAtTheLimit()
    {
        var line = File.ReadLines(Path.Combine(Fixture, "prefab-instance.tsv"))
            .Single(line => line.StartsWith("implicit-support-record-light-binding\t", StringComparison.Ordinal)).Split('\t');
        var files = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixture, "prefab-instance-files.json")))![line[1]]!.AsObject();
        var source = new MapAssetGraphSource(files.ToDictionary(row => row.Key,
            row => new MapAssetGraphFile("bytes", Convert.FromHexString((string)row.Value!)), StringComparer.Ordinal));
        var assets = MapAssetClosure.Load(Read(line[2]).NativeAssets, source);
        var prefab = assets.GetPrefab("house");
        MapPrefabValidation.RequireAsset(prefab, assets, maximumImplicitChildren: 5);
        var children = MapPrefabChildSet.Compute(prefab, assets, [], maximumImplicitChildren: 5);
        Assert.Equal(5, children.Live.Count - children.Known.Count);

        Refused(() => MapPrefabValidation.RequireAsset(prefab, assets, maximumImplicitChildren: 4));
        Refused(() => MapPrefabChildSet.Compute(prefab, assets, [], maximumImplicitChildren: 4));

        static void Refused(Action run)
        {
            var error = Assert.Throws<MapDocumentException>(run);
            Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, error.Reason);
            Assert.Equal("MaxChildren", error.Budget);
            Assert.Equal(5L, error.ActualCount);
            Assert.Equal(4L, error.Limit);
        }
    }

    [Fact]
    public void AnOverrideHashesOnlyItsChangedVerifiedChild()
    {
        var root = Scene("rooms");
        var assets = MapAssetClosure.Load(Read(root.ToJsonString()).NativeAssets,
            new MapDirectoryAssetSource(Path.Combine(Fixture, "maps", "rooms")));
        var prefab = assets.BorrowPrefab("house");
        MapPrefabOverride[] overrides = [MapPrefabJson.ReadOverride("""
            {"type":"Transform","child":{"kind":"Placement","key":"roof"},
             "transform":{"position":{"x":4,"y":-2,"z":6},"yawRadians":-0.5,"scale":1.25}}
            """)];
        var original = MapPrefabMaterializationOverrides.Reconcile(prefab, overrides);
        var reuse = MapPrefabReuse.ForVerifiedAsset(prefab, overrides);
        var cached = MapPrefabMaterializationOverrides.Reconcile(prefab, overrides, reuse);
        Assert.Equal(original.EffectiveDigests, cached.EffectiveDigests);
        Assert.Equal(1, reuse.DigestsWritten);
        Assert.Equal(1, reuse.FormsWritten);
        Assert.Equal(1, reuse.VerdictsChecked);
    }

    static void Rooms(StringBuilder rows, JsonObject rooms, MapAssetClosure assets)
    {
        void Case(string name, Action<JsonObject> edit)
        {
            var copy = Copy(rooms);
            edit(copy);
            Append(rows, name, "rooms", copy, assets);
        }
        Case("resource-kind-before-pin", r => First(r)["resourceId"] = "mesh");
        Case("resource-pin", r => First(r)["resourceSha256"] = new string('a', 64));
        Case("resource-missing", r => First(r)["resourceId"] = "missing");
        Case("second-instance-resource-missing", r => Instances(r)[1]!["resourceId"] = "missing");
        Case("retained-add-collision-before-target", r =>
        {
            var row = Storey("lower-storey");
            First(r)["overrides"] = List(Override("Add", row), Parse("""{"type":"Remove","child":{"kind":"Storey","key":"unknown"}}"""));
        });
        Case("unknown-override-target", r =>
            First(r)["overrides"] = List(Override("Replace", Storey("missing"))));
        Case("missing-before-binding-liveness", r =>
        {
            var bindings = Bindings(First(r));
            bindings[0]!["removed"] = true;
            bindings.RemoveAt(1);
        });
        Case("binding-liveness", r => Bindings(First(r))[0]!["removed"] = true);
        Case("replacement-asset-before-parent", r =>
        {
            First(r).AsObject().Remove("parentSpace");
            First(r)["overrides"] = List(Parse("""
                {"type":"Placement","child":{"kind":"Placement","key":"roof"},"tags":["retag"],"assetId":"missing"}
                """));
        });
        Case("parent-required", r => First(r).AsObject().Remove("parentSpace"));
        Case("parent-required-without-overrides", r =>
        {
            First(r).AsObject().Remove("parentSpace");
            First(r)["overrides"] = List();
        });
        Case("retained-replacement-checks-local-targets", r =>
        {
            var roof = assets.GetPrefab("house").Children.Single(child => child.Key.Key == "main-roof");
            var replacement = JsonNode.Parse(MapPrefabJson.Bytes(roof))!;
            replacement["value"]!["groups"] = List(Parse("""{"scope":"Local","kind":"RoofGroup","id":"unknown"}"""));
            var remove = Override("Remove", replacement);
            remove.Remove("value");
            remove["previous"] = Override("Replace", replacement);
            First(r)["overrides"] = List(remove);
            Bindings(First(r)).Single(binding => (string?)binding!["child"]!["key"] == "main-roof")!["removed"] = true;
        });
        Case("retained-removed-add", r =>
        {
            var row = Storey("dormant");
            var remove = Override("Remove", row);
            remove.Remove("value");
            remove["previous"] = Override("Add", row);
            First(r)["overrides"] = List(remove);
            AddBinding(First(r), row, "retired", removed: true);
        });
        Case("retained-placement-missing-asset", r => First(r)["overrides"] = List(Parse("""
            {"type":"Placement","child":{"kind":"Placement","key":"roof"},"tags":["retag"],"assetId":"missing"}
            """)));
        Case("transform-override", r => First(r)["overrides"] = List(Parse("""
            {"type":"Transform","child":{"kind":"Placement","key":"roof"},
             "transform":{"position":{"x":4,"y":-2,"z":6},"yawRadians":-0.5,"scale":1.25}}
            """)));
        Case("storey-replacement", r => First(r)["overrides"] = List(Override("Replace", Storey("lower-storey"))));
        Case("valid-retained-add", r =>
        {
            var row = Storey("new");
            First(r)["overrides"] = List(Override("Add", row));
            AddBinding(First(r), row, "new-storey");
        });
        Case("effective-marker-collisions", r =>
        {
            Globals(r, Marker("world", "Repeated"), Marker("B", "Other"));
            foreach (var instance in Instances(r))
            {
                string id = instance!["id"]!.GetValue<string>();
                var marker = Marker("local", id == "east" ? "Repeated" : "Other");
                instance["overrides"] = List(Override("Add", marker));
                AddBinding(instance, marker, id == "east" ? "B" : "world");
            }
        });
        Case("disabled-effective-names", r =>
        {
            Globals(r, Marker("world", "Repeated"));
            var marker = Marker("local", "Repeated");
            marker["value"]!["enabled"] = false;
            First(r)["overrides"] = List(Override("Add", marker));
            AddBinding(First(r), marker, "unique-id");
        });
        Case("removed-marker-not-in-candidates", r =>
        {
            Globals(r, Marker("world", "Repeated"));
            var marker = Marker("local", "Repeated");
            var remove = Override("Remove", marker);
            remove.Remove("value");
            remove["previous"] = Override("Add", marker);
            First(r)["overrides"] = List(remove);
            AddBinding(First(r), marker, "world", removed: true);
        });
        RoomSwap(rows, rooms, assets);
        var repeated = Copy(rooms);
        var prototype = First(rooms);
        Instances(repeated).Clear();
        for (int i = 0; i < 48; i++)
        {
            var instance = prototype.DeepClone();
            instance["id"] = $"unit-{i:00}";
            instance["overrides"] = List();
            Instances(repeated).Add(instance);
        }
        Append(rows, "repeated-base", "rooms", repeated, assets);
        var invalid = Instances(repeated)[43]!;
        Bindings(invalid)[1]!["removed"] = true;
        Instances(repeated)[45]!["resourceId"] = "later-fault";
        Append(rows, "repeated-base-opposite-faults", "rooms", repeated, assets);
    }

    /// <summary>Another room takes the place of the lower one and keeps its ring. The edit is saved, and the saved map opens.</summary>
    static void RoomSwap(StringBuilder rows, JsonObject rooms, MapAssetClosure assets)
    {
        var document = Read(rooms.ToJsonString());
        var children = assets.GetPrefab("house").Children;
        var swap = new MapPlacePrefab("swapped", "house", new(new(-3.5f, 0, -3), 0, 1), document.Prefabs!.Instances[0].ParentSpace)
        {
            InitialOverrides = [new MapPrefabRemoveOverride(Child("lower").Key), Cellar("Add", "lower"), Cellar("Replace", "lower-domain"), Cellar("Replace", "living")],
        };
        var saved = Parse(MapDocumentFile.SaveText(MapPrefabEdits.Prepare(document, assets, swap).After));
        var opened = Read(saved.ToJsonString());
        Assert.Empty(MapPrefabValidation.ValidateFindings(opened, assets));
        var standing = ((IMapEffectiveSurfaceContext)MapPrefabResolver.Expand(opened, assets).SurfaceSource).EffectiveContext.Surfaces.AllRecords().Select(r => r.Id).ToArray();
        Assert.Contains("prefab/swapped/Record/cellar", standing);
        Assert.DoesNotContain("prefab/swapped/Record/lower", standing);
        Append(rows, "room-swapped-under-its-ring", "rooms", saved, assets);

        var placed = Instances(saved).Single(instance => (string?)instance!["id"] == "swapped")!;
        var overrides = placed["overrides"]!.AsArray();
        overrides.Remove(overrides.Single(row => (string?)row!["child"]!["key"] == "lower-domain"));
        overrides.Add(Parse("""{"type":"Remove","child":{"kind":"Record","key":"lower-domain"}}"""));
        Bindings(placed).Single(row => (string?)row!["child"]!["key"] == "lower-domain")!["removed"] = true;
        Append(rows, "room-swapped-without-a-ring", "rooms", saved, assets);

        MapPrefabChild Child(string key) => children.Single(child => child.Key.Key == key);
        MapPrefabOverride Cellar(string kind, string key) => MapPrefabJson.ReadOverride(Override(kind,
            Parse(Encoding.UTF8.GetString(MapPrefabJson.Bytes(Child(key))).Replace("\"lower\"", "\"cellar\"", StringComparison.Ordinal))).ToJsonString());
    }

    static void Captured(StringBuilder rows, Dictionary<string, object> packed)
    {
        var root = Scene("rooms");
        var source = new MapPrefabInventorySource(Path.Combine(Fixture, "maps", "rooms", "assets"));
        string[] lamp = File.ReadLines(Path.Combine(Fixture, "payload-cases.tsv"))
            .Select(line => line.Split('\t')).First(row => row[0] == "directed" && row[1] == "Light" && row[2] == "lamp");
        byte[] bytes = Convert.FromHexString(lamp[6]);
        const string lampId = "captured-lamp";
        var lampRef = source.Add(lampId, "assets/captured-lamp", bytes);
        var rootA = source.Object("assets/root-a");
        var withoutLamp = rootA["assets"]![0]!.DeepClone();
        withoutLamp["id"] = "replacement";
        rootA["assets"]!.AsArray().Add(withoutLamp);
        rootA["assets"]![0]!["lightResourceIds"] = List(JsonValue.Create(lampId));
        rootA["resources"]!.AsArray().Add(NativeAssetFixtures.Resource(lampRef, "Light"));
        WriteRoot(root, source, "root-a", rootA);

        var light = JsonNode.Parse(bytes)!.AsObject();
        light.Remove("resourceSchema");
        const string childId = "roof/captured-lamp/glow";
        light["id"] = childId;
        light["owner"]!["id"] = "roof";
        var child = new JsonObject
        {
            ["type"] = "Light",
            ["key"] = Key("Light", childId),
            ["value"] = light,
        };
        var house = source.Object("assets/house");
        house["children"]!.AsArray().Add(child);
        var captured = Parse("""
            {"placement":{"scope":"Local","kind":"Placement","id":"roof"},"kind":"Light",
             "placementFrame":{"x":1,"y":4,"z":1,"yawRadians":0,"scale":1},
             "children":[{"child":{"scope":"Local","kind":"Light","id":"roof/captured-lamp/glow"},
               "ownerLocalPose":{"x":7,"y":0,"z":0,"yawRadians":0,"scale":1}}]}
            """);
        captured["resourceId"] = lampId;
        captured["resourceSha256"] = lampRef.Sha256;
        captured["children"]![0]!["sourceDigest"] = MapPrefabIdentity.ChildDigest(MapPrefabJson.ReadChild(child.ToJsonString()));
        house["materializedAttachments"] = List(captured);
        var houseRef = source.Add("house", "assets/house", Encoding.UTF8.GetBytes(house.ToJsonString()));
        var rootScene = source.Object("assets/root-scene");
        var houseRow = rootScene["resources"]!.AsArray().Single(row => row!["reference"]!["id"]!.GetValue<string>() == "house")!;
        houseRow["reference"]!["sha256"] = houseRef.Sha256;
        houseRow["dependencies"]!.AsArray().Add(lampId);
        WriteRoot(root, source, "root-scene", rootScene);
        foreach (var row in Instances(root))
        {
            row!["resourceSha256"] = houseRef.Sha256;
            AddBinding(row, child, row["id"]!.GetValue<string>() + "/lamp");
        }

        var assets = MapAssetClosure.Load(Read(root.ToJsonString()).NativeAssets, source.Reader);
        Append(rows, "captured-base", "packed-structure", root, assets);
        var owner = Copy(root);
        First(owner)["overrides"] = List(Parse("""
            {"type":"Placement","child":{"kind":"Placement","key":"roof"},
             "transform":{"position":{"x":11,"y":-2,"z":6},"yawRadians":0.5,"scale":1.25}}
            """));
        Append(rows, "captured-owner-frame", "packed-structure", owner, assets);
        var replaced = Copy(root);
        var ownerReplacement = house["children"]!.AsArray().Single(c => (string?)c!["key"]!["key"] == "roof")!.DeepClone();
        ownerReplacement["value"]!["x"] = 16;
        First(replaced)["overrides"] = List(Override("Replace", ownerReplacement));
        Append(rows, "captured-replaced-owner-frame", "packed-structure", replaced, assets);
        var zero = Copy(root);
        First(zero)["overrides"] = List(Parse("""
            {"type":"Transform","child":{"kind":"Placement","key":"roof"},
             "transform":{"position":{"x":-0.0,"y":4,"z":1},"yawRadians":-0.0,"scale":1}}
            """));
        Append(rows, "captured-negative-zero-frame", "packed-structure", zero, assets);
        var attached = Copy(root);
        var replacement = child.DeepClone();
        replacement["value"]!["intensity"] = 55;
        replacement["localTransform"] = Parse("""{"position":{"x":3,"y":1,"z":-1},"yawRadians":0.25,"scale":2}""");
        First(attached)["overrides"] = List(Override("Replace", replacement));
        Append(rows, "captured-replacement-frame", "packed-structure", attached, assets);
        var changed = Copy(root);
        First(changed)["overrides"] = List(Parse("""
            {"type":"Placement","child":{"kind":"Placement","key":"roof"},"assetId":"replacement"}
            """));
        Append(rows, "captured-leaf-edge-mismatch", "packed-structure", changed, assets);
        var removed = Copy(root);
        First(removed)["overrides"] = List(Parse("""{"type":"Remove","child":{"kind":"Placement","key":"roof"}}"""));
        Bindings(First(removed))[0]!["removed"] = true;
        Append(rows, "captured-owner-removal", "packed-structure", removed, assets);
        First(removed)["overrides"]!.AsArray().Add(Parse("""{"type":"Remove","child":{"kind":"RoofLink","key":"main-roof"}}"""));
        Bindings(First(removed)).Single(binding => (string?)binding!["child"]!["key"] == "main-roof")!["removed"] = true;
        Append(rows, "captured-owner-cascade", "packed-structure", removed, assets);
        packed.Add("packed-structure", source.Files);

        var heightless = Copy(root);
        var heightlessSource = source.Fork();
        var heightlessHouse = Copy(house);
        heightlessHouse["children"]!.AsArray().Single(c => (string?)c!["key"]!["key"] == "roof")!["value"]!.AsObject().Remove("y");
        heightlessHouse["materializedAttachments"]![0]!["placementFrame"]!["y"] = 0;
        PinHouse(heightless, heightlessSource, heightlessHouse);
        First(heightless)["overrides"] = List(Parse("""
            {"type":"Transform","child":{"kind":"Placement","key":"roof"},
             "transform":{"position":{"x":1,"y":12,"z":1},"yawRadians":0,"scale":1}}
            """));
        Append(rows, "heightless-placement-transform", "packed-heightless", heightless,
            MapAssetClosure.Load(Read(heightless.ToJsonString()).NativeAssets, heightlessSource.Reader));
        packed.Add("packed-heightless", heightlessSource.Files);
    }

    static void Implicit(StringBuilder rows, Dictionary<string, object> packed)
    {
        var root = Scene("rooms");
        var source = new MapPrefabInventorySource(Path.Combine(Fixture, "maps", "rooms", "assets"));
        var records = File.ReadLines(Path.Combine(Fixture, "payload-cases.tsv")).Select(line => line.Split('\t')).ToArray();
        var support = source.Add("implicit-floor", "assets/implicit-floor", Payload("Support", "floor"));
        var light = source.Add("implicit-light", "assets/implicit-light", Payload("Light", "lamp"));
        var rootA = source.Object("assets/root-a");
        rootA["assets"]![0]!["supportResourceIds"] = List(JsonValue.Create(support.Id));
        rootA["assets"]![0]!["lightResourceIds"] = List(JsonValue.Create(light.Id));
        rootA["resources"]!.AsArray().Add(NativeAssetFixtures.Resource(support, "Surface"));
        rootA["resources"]!.AsArray().Add(NativeAssetFixtures.Resource(light, "Light"));
        WriteRoot(root, source, "root-a", rootA);
        var rootScene = source.Object("assets/root-scene");
        var house = rootScene["resources"]!.AsArray().Single(row => (string?)row!["reference"]!["id"] == "house")!;
        house["dependencies"]!.AsArray().Add(support.Id);
        house["dependencies"]!.AsArray().Add(light.Id);
        WriteRoot(root, source, "root-scene", rootScene);
        var assets = MapAssetClosure.Load(Read(root.ToJsonString()).NativeAssets, source.Reader);
        Append(rows, "implicit-first-support-binding", "packed-implicit", root, assets);
        var model = assets.GetPrefab("house");
        foreach (var instance in Instances(root))
        {
            var target = MapPrefabChildSet.Compute(model, assets, []);
            foreach (var child in target.Live.Values.Where(child => !target.Known.Contains(child.Key)))
            {
                var node = JsonNode.Parse(MapPrefabJson.Bytes(child))!;
                AddBinding(instance!, node, (string)instance!["id"]! + "/" + child.Key.Key);
            }
        }
        Append(rows, "implicit-support-record-light-binding", "packed-implicit", root, assets);
        packed.Add("packed-implicit", source.Files);
        PlacedSum(rows, packed, root, source);

        var collision = Copy(root);
        var collisionSource = source.Fork();
        var secondLight = collisionSource.Add("implicit-light-second", "assets/implicit-light-second", Payload("Light", "lamp"));
        var collisionRoot = collisionSource.Object("assets/root-a");
        collisionRoot["assets"]![0]!["lightResourceIds"]!.AsArray().Add(secondLight.Id);
        collisionRoot["resources"]!.AsArray().Add(NativeAssetFixtures.Resource(secondLight, "Light"));
        WriteRoot(collision, collisionSource, "root-a", collisionRoot);
        var collisionManifest = collisionSource.Object("assets/root-scene");
        collisionManifest["resources"]!.AsArray().Single(node => (string?)node!["reference"]!["id"] == "house")!
            ["dependencies"]!.AsArray().Add(secondLight.Id);
        WriteRoot(collision, collisionSource, "root-scene", collisionManifest);
        var collisionHouse = collisionSource.Object("assets/house");
        foreach (string id in new[] { light.Id, secondLight.Id })
        {
            string key = $"roof/{id}/glow";
            var value = JsonNode.Parse(Payload("Light", "lamp"))!.AsObject();
            value.Remove("resourceSchema");
            value["id"] = key;
            value["owner"]!["id"] = "roof";
            collisionHouse["children"]!.AsArray().Add(new JsonObject
            {
                ["type"] = "Light", ["key"] = Key("Light", key), ["value"] = value,
            });
        }
        PinHouse(collision, collisionSource, collisionHouse);
        var firstCollision = AppendVerificationRefusal(rows, packed, "first-implicit-collision", collision, collisionSource);
        Assert.Equal(MapDocumentRefusal.IdentityDuplicate, firstCollision.Reason);
        Assert.Equal($"roof/{light.Id}/glow", firstCollision.Child!.Value.Key);

        var wrongAnchor = Copy(root);
        var wrongAnchorSource = source.Fork();
        var anchorHouse = wrongAnchorSource.Object("assets/house");
        var deck = anchorHouse["children"]!.AsArray().Single(node => (string?)node!["key"]!["key"] == "deck")!;
        deck["surface"]!["indoorSpan"] = Parse("""
            {"id":"volume","parentSpace":{"id":"roof/implicit-floor/room",
               "anchor":{"surfaceId":"roof/implicit-floor/a-floor","slotX":"-1","slotZ":"0"}},
             "lowerOffsetUnits":0,"upperOffsetUnits":100,"domainTags":[]}
            """);
        var (_, occurrences) = MapPrefabReferenceWalker.Child(MapPrefabJson.ReadChild(deck.ToJsonString()), MapPrefabReferenceMap.Identity);
        deck["references"] = new JsonArray(occurrences.Select(slot => (JsonNode)new JsonObject
        {
            ["path"] = slot.Path, ["target"] = new JsonObject { ["scope"] = "Local", ["kind"] = slot.Kind.ToString(), ["id"] = slot.Id }
        }).ToArray());
        PinHouse(wrongAnchor, wrongAnchorSource, anchorHouse);
        var anchorRefusal = AppendVerificationRefusal(rows, packed, "implicit-record-wrong-surface-anchor", wrongAnchor, wrongAnchorSource);
        Assert.Equal(MapDocumentRefusal.AuthoredOwnershipMismatch, anchorRefusal.Reason);
        Assert.Equal(new MapPatchKey("roof/implicit-floor/\uE000", -1, 0), anchorRefusal.ActualAnchor);

        byte[] Payload(string kind, string name) =>
            Convert.FromHexString(records.First(row => row[0] == "directed" && row[1] == kind && row[2] == name)[6]);
    }

    static void PlacedSum(StringBuilder rows, Dictionary<string, object> packed, JsonObject root, MapPrefabInventorySource source)
    {
        var authored = Copy(root);
        var expanded = source.Fork();
        var manifest = expanded.Object("assets/root-scene");
        var resources = manifest["resources"]!.AsArray();
        var house = resources.Single(row => (string?)row!["reference"]!["id"] == "house")!;
        var placed = Model("second-placed-house");
        for (int i = 0; i < 16; i++) _ = Model($"unplaced-house-{i:00}");
        WriteRoot(authored, expanded, "root-scene", manifest);
        var second = Instances(authored)[1]!;
        second["resourceId"] = placed.Id;
        second["resourceSha256"] = placed.Sha256;
        var doc = Read(authored.ToJsonString());
        var assets = MapAssetClosure.Load(doc.NativeAssets, expanded.Reader);
        const string key = "packed-placed-sum";
        packed.Add(key, expanded.Files);
        Row("placed-sum-at-limit", authored, 10);
        Row("placed-sum-one-over", authored, 9, placed.Id);
        IdentityProfile(doc, assets, placed.Id);
        var repeated = Copy(authored);
        var first = First(repeated);
        first["overrides"] = new JsonArray();
        Instances(repeated)[1]!["resourceId"] = first["resourceId"]!.DeepClone();
        Instances(repeated)[1]!["resourceSha256"] = first["resourceSha256"]!.DeepClone();
        Row("placed-sum-shared-definition", repeated, 9, "house");

        var retired = Copy(authored);
        Instances(retired)[1]!["removed"] = true;
        Row("placed-sum-retired", retired, 5);

        var unused = Copy(authored);
        Instances(unused).RemoveAt(1);
        var single = Read(unused.ToJsonString());
        int maximum = checked((int)MapPrefabPreflight.Count(single, assets, new()).Children);
        _ = MapPrefabResolver.Expand(single, assets, new(MaxChildren: maximum));
        Row("placed-sum-unplaced-definitions", unused, 5, expansionMaximum: maximum);

        MapAssetRef Model(string id)
        {
            var definition = expanded.Object("assets/house");
            definition["id"] = id;
            var reference = expanded.Add(id, "assets/" + id, Encoding.UTF8.GetBytes(definition.ToJsonString()));
            var declared = house.DeepClone();
            declared["reference"]!["id"] = reference.Id;
            declared["reference"]!["path"] = reference.Path;
            declared["reference"]!["sha256"] = reference.Sha256;
            resources.Add(declared);
            return reference;
        }

        void Row(string name, JsonObject input, int limit, string? crossing = null, int? expansionMaximum = null)
        {
            string text = input.ToJsonString();
            var findings = MapPrefabValidation.ValidateFindings(Read(text), assets, new MapPrefabExpansionLimits(MaxChildren: limit));
            if (crossing is null)
                Assert.Empty(findings);
            else
            {
                var finding = Assert.Single(findings);
                Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, finding.Reason);
                Assert.Equal("MaxChildren", finding.Budget);
                Assert.Equal("$.prefabs.instances", finding.FieldPath);
                Assert.Equal(10L, finding.ActualCount);
                Assert.Equal(limit, finding.Limit);
                Assert.Equal(crossing, finding.AssetId);
            }
            string detail = expansionMaximum is { } count ? $"aggregate:{limit}:{count}" : $"aggregate:{limit}";
            string verdict = findings.Count == 0 ? "ok" : string.Join('!', findings.Select(MapPrefabDocumentTraceTests.Fields));
            rows.AppendJoin('\t', name, key, text, verdict, detail).Append('\n');
        }
    }

    static void IdentityProfile(MapDocument document, MapAssetClosure assets, string crossing)
    {
        var options = new MapResolveOptions("prefab-instance-trace", 1, "prefab-instance/1", 2)
        {
            ExpansionLimits = new(MaxChildren: 9),
        };
        string folder = Directory.CreateTempSubdirectory("map-prefab-identity-").FullName;
        try
        {
            MapDocumentFile.SaveTiled(document, folder);
            var stored = MapStoredSurfaceSource.Open(folder);
            Assert.Multiple(
                () => Refused(() => MapAuthoredIdentityV2.Compute(stored, assets, options)),
                () => Refused(() => MapNativeResolution.Resolve(document, assets, options)));
            var admitted = options with { ExpansionLimits = new(MaxChildren: 10) };
            var higher = options with { ExpansionLimits = new(MaxChildren: 1_048_577) };
            string hash = MapAuthoredIdentityV2.Compute(document, assets, admitted);
            Assert.Equal(hash, MapAuthoredIdentityV2.Compute(stored, assets, admitted));
            Assert.Equal(hash, MapAuthoredIdentityV2.Compute(document, assets, higher));
            Assert.Equal(hash, MapAuthoredIdentityV2.Compute(stored, assets, higher));
        }
        finally { Directory.Delete(folder, recursive: true); }

        void Refused(Action operation)
        {
            var error = Assert.Throws<MapDocumentException>(operation);
            Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, error.Reason);
            Assert.Equal("$.prefabs.instances", error.FieldPath);
            Assert.Equal("MaxChildren", error.Budget);
            Assert.Equal(10L, error.ActualCount);
            Assert.Equal(9L, error.Limit);
            Assert.Equal(crossing, error.AssetId);
        }
    }

    static MapDocumentException AppendVerificationRefusal(StringBuilder rows, Dictionary<string, object> packed,
        string name, JsonObject root, MapPrefabInventorySource source)
    {
        string text = root.ToJsonString();
        var error = Assert.Throws<MapDocumentException>(() => MapAssetClosure.Load(Read(text).NativeAssets, source.Reader));
        var findings = error.Findings ?? new[] { MapDocumentFinding.FromException(error)! };
        string key = "packed-" + name;
        rows.AppendJoin('\t', name, key, text, string.Join('!', findings.Select(MapPrefabDocumentTraceTests.Fields)), "verification")
            .Append('\n');
        packed.Add(key, source.Files);
        return error;
    }

    static void Append(StringBuilder rows, string name, string source, JsonObject root, MapAssetClosure assets)
    {
        string text = root.ToJsonString();
        var document = Read(text);
        var findings = MapPrefabValidation.ValidateFindings(document, assets);
        string result = findings.Count == 0 ? "ok" : string.Join('!', findings.Select(MapPrefabDocumentTraceTests.Fields));
        string detail = "-";
        if (findings.Count == 0 && document.Prefabs is { } set)
            detail = string.Join('/', set.Instances.Where(row => !row.Removed).Select(row =>
            {
                var asset = assets.GetPrefab(row.ResourceId);
                var reconciled = MapPrefabMaterializationOverrides.Reconcile(asset, row.Overrides);
                string children = string.Join(',', reconciled.EffectiveAsset.Children.Select(child =>
                    string.Join("~", child.Key.Kind, child.Key.Key, reconciled.Removed.Contains(child.Key) ? "1" : "0",
                        reconciled.EffectiveDigests[child.Key])));
                var captures = reconciled.EffectiveAsset.MaterializedAttachments;
                return captures.Count == 0 ? children : children + ";" + string.Join(',', captures.Select(capture =>
                {
                    var frame = capture.PlacementFrame;
                    return string.Join("~", capture.Placement.Id, capture.Kind, capture.ResourceId,
                        string.Join(':', new[] { frame.X, frame.Y, frame.Z, frame.YawRadians, frame.Scale }
                            .Select(value => BitConverter.DoubleToInt64Bits(value).ToString(System.Globalization.CultureInfo.InvariantCulture))));
                }));
            }));
        rows.AppendJoin('\t', name, source, text, result, detail).Append('\n');
    }

    static void Compare(string name, string rows)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_DOCUMENT_UPDATE") is { } folder)
            File.WriteAllText(Path.Combine(folder, name), rows);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, name)).ReplaceLineEndings("\n"), rows);
    }

    static void PinHouse(JsonObject root, MapPrefabInventorySource source, JsonObject house)
    {
        var reference = source.Add("house", "assets/house", Encoding.UTF8.GetBytes(house.ToJsonString()));
        var manifest = source.Object("assets/root-scene");
        manifest["resources"]!.AsArray().Single(node => (string?)node!["reference"]!["id"] == reference.Id)!
            ["reference"]!["sha256"] = reference.Sha256;
        WriteRoot(root, source, "root-scene", manifest);
        foreach (var instance in Instances(root)) instance!["resourceSha256"] = reference.Sha256;
    }

    static void WriteRoot(JsonObject root, MapPrefabInventorySource source, string id, JsonObject manifest)
    {
        var address = source.Add(id, "assets/" + id, Encoding.UTF8.GetBytes(manifest.ToJsonString()));
        root["nativeAssets"]!.AsArray().Single(row => row!["id"]!.GetValue<string>() == id)!["sha256"] = address.Sha256;
    }

    static JsonObject Scene(string name) => Parse(File.ReadAllText(Path.Combine(Fixture, "maps", name, "whole.json")));
    static MapDocument Read(string text) => MapDocumentFile.ReadTextContents(text, new MapDocumentLoadOptions(), "prefab instance trace");
    static JsonObject Parse(string text) => JsonNode.Parse(text)!.AsObject();
    static JsonObject Copy(JsonObject row) => row.DeepClone().AsObject();
    static JsonArray List(params JsonNode?[] rows) => new(rows);
    static JsonArray Instances(JsonObject root) => root["prefabs"]!["instances"]!.AsArray();
    static JsonNode First(JsonObject root) => Instances(root)[0]!;
    static JsonArray Bindings(JsonNode instance) => instance["bindings"]!["entries"]!.AsArray();
    static JsonObject Key(string kind, string key) => new() { ["kind"] = kind, ["key"] = key };
    static JsonObject Storey(string id) => new() { ["type"] = "Storey", ["key"] = Key("Storey", id), ["name"] = "Attic" };
    static JsonObject Override(string kind, JsonNode child) => new()
    {
        ["type"] = kind, ["child"] = child["key"]!.DeepClone(), ["value"] = child.DeepClone(),
    };

    static JsonObject Marker(string id, string name) => new()
    {
        ["type"] = "Marker", ["key"] = Key("Marker", id),
        ["value"] = Parse($$"""
            {"payloadVersion":1,"id":"{{id}}","name":"{{name}}","position":{"x":0,"y":0,"z":0},
             "yawRadians":0,"role":"sample","enabled":true,"tags":[]}
            """),
    };

    static void Globals(JsonObject root, params JsonObject[] markers) => root["buildingIntent"] = new JsonObject
    {
        ["payloadVersion"] = 1, ["markers"] = List(markers.Select(row => row["value"]!.DeepClone()).ToArray()),
        ["lights"] = List(), ["roofLinks"] = List(), ["roofGroups"] = List(), ["roofs"] = List(), ["storeys"] = List(),
    };

    static void AddBinding(JsonNode instance, JsonNode child, string world, bool removed = false) =>
        Bindings(instance).Add(new JsonObject
        { ["child"] = child["key"]!.DeepClone(), ["worldId"] = world, ["removed"] = removed, ["numericId"] = null });
}
