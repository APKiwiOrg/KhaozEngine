using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneDiscoveryTraceTests
{
    [Fact]
    public void DirectedShapeAndTransformedBoundsTrace()
    {
        var text = new StringBuilder();
        ReachRows(text, MapSceneReachCases.Directed());
        for (int key = 0; key < 12; key++)
        {
            var pose = Pose(key);
            var frame = new MapLatticeFrame(new(3, 7), new(1, 100), key % 2 == 0 ?
                MapRowDirection.PositiveZ : MapRowDirection.NegativeZ, MapHeightDatum.WorldY0);
            var light = new MapLocalLightDoc(1, "light", null, new(-4, 7, 1), Vector3.One, 1, 0.125f, false);
            Row(text, "P", Number(key), Box(MapSceneResourceBounds.Point(new Vector3(-4, 7, 1), pose)));
            Row(text, "L", Number(key), Box(MapSceneResourceBounds.Light(light, pose)));
            Row(text, "R", Number(key), Box(MapSceneResourceBounds.Rectangle(new(-13, -7, 31, 37), frame, pose)));
        }

        foreach (string name in new[] { "cave", "river", "rooms", "shore", "stacked" })
        {
            string folder = Path.Combine(MapScenesStorage.Fixtures, name);
            var document = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapScenesStorage.ReadAssets(folder, document);
            var shapes = new MapSceneShapeReach(assets, new MapSceneScan(new()));
            string roots = string.Join(';', document.NativeAssets.Select(r => string.Join(',', r.Id, r.Path, r.Sha256)));
            foreach (var asset in assets.Assets)
            {
                var child = new MapPrefabPlacementChild(new(MapPrefabChildKind.Placement, "subject"), new MapPlacement { AssetId = asset.Id });
                Row(text, "A", name, roots, asset.Id, Box(MapSceneResourceBounds.Child(child, Pose(5), assets, shapes)!.Value));
            }
            foreach (var resource in assets.CapturedResources.Where(row => row.Kind == MapResourceKind.Prefab))
                foreach (var child in assets.BorrowPrefab(resource.Reference.Id).Children)
                {
                    var bounds = MapSceneResourceBounds.Child(child, Pose(5), assets, shapes);
                    Row(text, "D", name, roots, resource.Reference.Id, child.Key.Kind.ToString(), child.Key.Key,
                        Dependencies(child), Number(MapSceneResourceBounds.MetadataBytes(child)),
                        bounds.HasValue ? Box(bounds.Value) : "-");
                }
            foreach (var layer in document.Foliage?.Layers ?? [])
                Row(text, "F", name, roots, layer.Id, Number(MapSceneResourceBounds.FoliageMetadataBytes(layer)),
                    Bits(MapSceneResourceBounds.FoliageRadius(layer, assets)),
                    Box(MapSceneResourceBounds.Foliage(layer, new(-1, 2), assets)));
        }
        SyntheticMetadata(text);
        Compare("scene-discovery.tsv", text);
    }

    [Fact]
    public void SeededShapeReachTrace()
    {
        var text = new StringBuilder();
        ReachRows(text, MapSceneReachCases.Seeded());
        Compare("scene-shape-seeds.tsv", text);
    }

    [Fact]
    public void SceneScanCapacityAndSurfaceRowsTrace()
    {
        var text = new StringBuilder();
        ScanRows(text);
        foreach (string name in new[] { "cave", "river", "rooms", "shore", "stacked" })
        foreach (bool tiled in new[] { false, true })
        {
            string folder = Path.Combine(MapScenesStorage.Fixtures, name);
            var source = tiled ? MapStoredSurfaceSource.Open(Path.Combine(folder, "tiled")) :
                (IMapSurfaceSource)MapDocumentSurfaceSource.Capture(MapDocumentFile.Load(Path.Combine(folder, "whole.json")));
            var scan = new MapSceneScan(new());
            var rows = MapSceneMetadataReader.ReadSurfaces(source, scan);
            Row(text, "S", name, tiled ? "tiled" : "whole", Work(scan), string.Join(';', rows.Select(row =>
                FormattableString.Invariant($"{row.Key.SurfaceId},{row.Key.SlotX},{row.Key.SlotZ},{row.SemanticSha256}"))));
            if (!tiled)
            {
                if (name == "shore")
                {
                    using var resident = MapDocumentSource.FromDocument(MapDocumentFile.Load(Path.Combine(folder, "whole.json")));
                    var entry = resident.Tiles.Entries.Single();
                    foreach (bool loaded in new[] { true, false })
                    {
                        var tileScan = new MapSceneScan(new());
                        string status = "Ready", placements = "-";
                        try
                        {
                            var records = MapSceneMetadataReader.Read(resident, entry with { Loaded = loaded }, tileScan);
                            placements = string.Join(';', records.Select(record => record.Id));
                        }
                        catch (MapSceneSourceException error) { status = error.Status.ToString(); }
                        Row(text, "N", name, loaded ? "1" : "0", status, Work(tileScan, loaded), placements);
                    }
                }
                continue;
            }
            using var document = MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"));
            if (name == "shore")
            {
                var assets = MapScenesStorage.ReadAssets(folder, document.Manifest);
                int count = document.Tiles.Entries.Count;
                foreach (int max in new[] { count - 1, count })
                {
                    var capture = MapSceneSource.Capture(document, assets, new(MaxTiles: max));
                    string capacity = capture.Capacity is { } detail
                        ? string.Join(',', detail.LimitName, Number(detail.Requested), Number(detail.Allowance)) : "-";
                    Row(text, "M", name, Number(max), capture.Status.ToString(), capacity);
                }
            }
            foreach (var tile in document.Tiles.Entries)
            {
                scan = new MapSceneScan(new());
                var placements = MapSceneMetadataReader.Read(document, tile, scan);
                Row(text, "T", name, Number(tile.Coord.X), Number(tile.Coord.Z), Work(scan),
                    string.Join(';', placements.Select(row => row.Id)));
            }
        }
        Compare("scene-metadata.tsv", text);
    }

    static string Dependencies(MapPrefabChild child) =>
        string.Join(';', MapSceneResourceBounds.Dependencies(child).Select(key => key.Kind + "," + key.Id).DefaultIfEmpty("-"));

    static void SyntheticMetadata(StringBuilder text)
    {
        var frame = new MapLatticeFrame(new(3, 7), new(1, 100), MapRowDirection.NegativeZ, MapHeightDatum.WorldY0);
        var domain = new MapWaterDomainDoc(frame, [new(-3, -2, 19, 2)],
            [new([MapLatticeAddress.Create(-17, -21, 2), MapLatticeAddress.Corner(61, 29), MapLatticeAddress.Corner(19, 0)])]);
        var water = new MapWaterBodyDoc("pool", 0, "water", "material", domain,
            [new("space", new("floor", 0, 0)), new("space", new("floor", 0, 0))], "水");
        var waterChild = new MapPrefabWaterChild(new(MapPrefabChildKind.WaterBody, "pool"), water);
        Row(text, "W", Number(MapSceneWaterCapture.BodyBytes(water)), Number(MapSceneResourceBounds.MetadataBytes(waterChild)),
            Dependencies(waterChild), Box(MapSceneResourceBounds.Domain(domain, Pose(7))));
        var placement = new MapPrefabChildKey(MapPrefabChildKind.Placement, "café");
        var other = new MapPrefabChildKey(MapPrefabChildKind.Placement, "other");
        var add = new MapPrefabPlacementChild(other, new MapPlacement { AssetId = "model", Kind = "mesh", Tags = ["树"] });
        var instance = new MapPrefabInstance("hé", "building", new string('a', 64), new(Vector3.Zero, 0, 1), null,
            new([new(placement, "world", null, true)]),
            [new MapPrefabRemoveOverride(placement, new MapPrefabPlacementOverride(placement, null, "new", ["é","tag"])),
             new MapPrefabAddOverride(other, add)]);
        Row(text, "I", Number(MapSceneResourceBounds.InstanceBytes(instance)));
    }

    static void ScanRows(StringBuilder text)
    {
        var rows = new (int Rows, int Per, int Members, long Scan, long Bytes, string Operations)[]
        {
            (1, 1, 1, 1, 528, "r,0,1"), (0, 0, 0, 0, 0, "r,0,1"),
            (1, 0, 0, 0, 0, "r,0,1"), (1, 1, 0, 0, 0, "r,0,1"),
            (2, 1, 1, 0, 2000, "r,1,1;r,1,1"), (2, 1, 2, 0, 1057, "r,1,1;r,1,1"),
            (2, 1, 2, 0, 1058, "r,1,1;r,1,1"),
            (1, 1, 1, 10, 3, "s,4,0;s,6,0;b,1,0;q,2,0"),
            (1, 1, 1, 9, 3, "s,4,0;s,6,0;b,1,0;q,2,0"),
            (1, 1, 1, 9, 2, "b,1,0;q,2,0;s,10,0"),
            (1, 1, 1, 9, 2, "s,10,0;b,1,0;q,2,0"),
            (1, 1, 1, 0, 1, "b,2,0"),
            (1, 1, 1, 0, 200, "b,20,0;w,96,0;w,96,0"),
            (1, 1, 1, 0, 212, "b,20,0;w,96,0;w,96,0;f,192,0;b,96,0"),
        };
        foreach (var row in rows)
        {
            var scan = new MapSceneScan(new(MaxMetadataRows: row.Rows, MaxMembershipsPerResource: row.Per,
                MaxMemberships: row.Members, MaxScannedBytes: row.Scan, MaxMetadataBytes: row.Bytes));
            string error = "-";
            try
            {
                foreach (string operation in row.Operations.Split(';'))
                {
                    string[] cells = operation.Split(',');
                    long amount = long.Parse(cells[1], CultureInfo.InvariantCulture);
                    switch (cells[0])
                    {
                        case "r": scan.Retain(amount, int.Parse(cells[2], CultureInfo.InvariantCulture)); break;
                        case "s": scan.Scan(amount); break;
                        case "b": scan.RetainBytes(amount); break;
                        case "w": scan.ReserveWorkingBytes(amount); break;
                        case "f": scan.ReleaseWorkingBytes(amount); break;
                        default: scan.Scratch(amount); break;
                    }
                }
            }
            catch (MapSceneCapacityException refusal)
            {
                error = string.Join(',', refusal.LimitName, Number(refusal.Requested), Number(refusal.Allowance));
            }
            Row(text, "C", FormattableString.Invariant($"{row.Rows},{row.Per},{row.Members},{row.Scan},{row.Bytes}"),
                row.Operations, error, Work(scan, error == "-"));
        }
    }

    static void ReachRows(StringBuilder text, IEnumerable<(string Name, byte[] Bytes)> cases)
    {
        foreach (var (name, bytes) in cases)
        {
            var (roots, source) = NativeAssetFixtures.WithResourceBytes("collider", bytes);
            var assets = MapAssetClosure.Load(roots, source);
            var reader = new MapSceneShapeReach(assets, new MapSceneScan(new()));
            string expected;
            try { expected = Bits(reader.Radius(assets.GetAsset("tree"))); }
            catch (MapDocumentException error)
            {
                expected = FormattableString.Invariant($"E,{(int)error.Reason!.Value},{error.Operation}");
            }
            Row(text, "K", name, Convert.ToHexStringLower(bytes), expected);
        }
    }

    static MapEffectiveTransform Pose(int key) =>
        new(key % 3 == 0 ? 800000.25 : -0.375 * key, 63, key % 4 == 0 ? -900000.5 : 0.625 * key,
            key * -0.173, 0.25 + key * 0.125);

    static string Work(MapSceneScan scan, bool accepted = true)
    {
        var work = scan.Work(accepted);
        return FormattableString.Invariant($"{work.TileReads},{work.MetadataRows},{work.Memberships},{work.ScannedBytes},{work.RetainedBytes}");
    }

    static string Box(MapBox3 box) => string.Join(',', Bits(box.MinX), Bits(box.MinY), Bits(box.MinZ),
        Bits(box.MaxX), Bits(box.MaxY), Bits(box.MaxZ));
    static string Bits(double value) => BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);
    static string Number(decimal value) => value.ToString(CultureInfo.InvariantCulture);
    static void Row(StringBuilder text, params string[] fields) => text.AppendJoin('\t', fields).Append('\n');

    static void Compare(string fileName, StringBuilder text)
    {
        string? output = Environment.GetEnvironmentVariable("KE_MAP_SCENE_DISCOVERY_OUTPUT");
        if (output is not null) File.WriteAllText(Path.Combine(output, fileName), text.ToString());
        else Assert.Equal(File.ReadAllText(MapPageTrace.Fixture(fileName)).ReplaceLineEndings("\n"), text.ToString());
    }
}
