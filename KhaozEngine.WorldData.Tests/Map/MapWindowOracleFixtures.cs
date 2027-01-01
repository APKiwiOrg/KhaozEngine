using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Prefabs;
using KhaozEngine.Tests.MapDoc.Water;
using KhaozEngine.Tests.WorldData.MapScenes;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapWindowOracleFixtures
{
    internal static void Write(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (string name in new[] { "fine-ring", "rim-wall", "rim-chain", "rim-chain-turned", "rim-seat", "far-mask" })
        {
            MapDocument map = Build(name);
            string text = MapDocumentFile.SaveText(map);
            MapDocumentFile.SaveText(MapDocumentFile.LoadText(text));
            File.WriteAllText(Path.Combine(directory, name + ".json"), text);
        }
        var (paint, assets) = PaintGap();
        string painted = MapDocumentFile.SaveText(paint);
        _ = MapDocumentFile.SaveText(MapDocumentFile.LoadText(painted));
        File.WriteAllText(Path.Combine(directory, "paint-gap.json"), painted);
        string paintedPlants = MapDocumentFile.SaveText(PaintPlants());
        _ = MapDocumentFile.SaveText(MapDocumentFile.LoadText(paintedPlants));
        File.WriteAllText(Path.Combine(directory, "paint-plant-gap.json"), paintedPlants);
        string edge = MapDocumentFile.SaveText(PaintAcrossGroundEdge());
        _ = MapDocumentFile.SaveText(MapDocumentFile.LoadText(edge));
        File.WriteAllText(Path.Combine(directory, "paint-edge-gap.json"), edge);
        WriteUnreadMovedWall(directory);
        foreach (var resource in assets.CapturedResources)
        {
            string asset = Path.Combine(directory, resource.Reference.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(asset)!);
            File.WriteAllBytes(asset, resource.Bytes.Span);
        }
    }

    static void WriteUnreadMovedWall(string directory)
    {
        var surfaces = new MapSurfaceSet();
        WaterFixtures.Surface(surfaces, "f0", MapSurfaceRole.SupportFloor, WaterFixtures.Frame,
            1283, 38, 1286, 41, (_, _) => 0);
        WaterFixtures.Surface(surfaces, "f2", MapSurfaceRole.SupportFloor, WaterFixtures.Frame,
            1697, 72, 1703, 78, (_, _) => 100);
        var carrier = new MapPatchKey("f0", 20, 0);
        var storage = new MapPatchKey("f2", 26, 1);
        MapChainVertex Vertex(long x, int height) => new(new("f0", MapLatticeAddress.Corner(x, 34)), height);
        MapBoundaryChain Line(string id, int height) => new(id, MapChainKind.Authored, null,
            [Vertex(1300, height), Vertex(1302, height)]);
        surfaces.Patches[carrier].Records.AddRange([Line("low-0-1", 100), Line("high-0-1", 300)]);
        surfaces.Patches[storage].Records.Add(new MapWallStrip("wall-2-0", new("low-0-1", carrier),
            new("high-0-1", carrier), MapStripFacing.TwoSided, 1));
        var map = new MapDocument
        {
            Id = "unread-moved-wall",
            Bounds = new() { MinX = 400, MinZ = -64, MaxX = 615, MaxZ = 96 },
            Surfaces = surfaces,
            SupportRecipe = MapSupportRecipe.AuthoredBindingsV2,
            ResolverIdentity = new(1, 2),
            NativeResourceTransforms =
            [
                new(MapPrefabChildKind.Surface, "f0", new(-130, 0, 19, 0, .5), new string('a', 64)),
                new(MapPrefabChildKind.Surface, "f2", new(-1225, 0, 110, 0, 1), new string('a', 64)),
            ],
        };
        MapScenesBuilder.Seal(map);
        string text = MapDocumentFile.SaveText(map);
        _ = MapDocumentFile.SaveText(MapDocumentFile.LoadText(text));
        string solid = Path.Combine(directory, "solid");
        Directory.CreateDirectory(solid);
        File.WriteAllText(Path.Combine(solid, "seed-unread-moved-wall.json"), text);
    }

    internal static void ValidateGenerated(string directory, string? receipt = null)
    {
        var accepted = new List<string>();
        var refused = new List<string>();
        var registry = MapDocRegistry.CreateDefault();
        foreach (string file in Directory.EnumerateFiles(directory, "seed-*.json").Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(file);
            try
            {
                byte[] bytes = File.ReadAllBytes(file);
                using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8);
                var document = MapDocumentFile.LoadText(reader.ReadToEnd(), sourcePath: file);
                var findings = MapDocumentValidator.Validate(document, registry);
                if (findings.Count != 0)
                    throw new InvalidOperationException(string.Join("\n", findings));
                _ = MapDocumentFile.LoadText(MapDocumentFile.SaveText(document));
                accepted.Add(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
                Console.WriteLine(name);
            }
            catch (Exception failure) when (failure is MapDocumentException or InvalidOperationException)
            {
                refused.Add($"{name} {failure.Message}");
            }
        }
        if (accepted.Count + refused.Count == 0)
            throw new InvalidOperationException("No generated maps were found.");
        if (receipt is not null)
            File.WriteAllLines(receipt, accepted.Order(StringComparer.Ordinal));
        if (refused.Count != 0)
            throw new InvalidOperationException(string.Join("\n", refused));
    }

    internal static MapDocument Build(string name)
    {
        if (name == "paint-gap") return PaintGap().Document;
        if (name == "paint-plant-gap") return PaintPlants();
        if (name == "paint-edge-gap") return PaintAcrossGroundEdge();
        var (map, _, _) = MapScenesBuilder.Build("shore");
        map.Id = name;
        switch (name)
        {
            case "fine-ring": AddFineRing(map); break;
            case "rim-wall": AddWall(map); break;
            case "rim-chain": AddChain(map, 0); break;
            case "rim-chain-turned": AddChain(map, Math.PI / 4); break;
            case "rim-seat": AddSeat(map); break;
            case "far-mask": AddFarMask(map); break;
            default: throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }
        MapScenesBuilder.Seal(map);
        return map;
    }

    static void AddFineRing(MapDocument map)
    {
        const long cell = 19_200_000_064;
        var frame = WaterFixtures.Frame with { CellUnitMetres = new(1, 200_000_000) };
        WaterFixtures.Surface(map.Surfaces, "fine", MapSurfaceRole.SupportFloor, frame, cell, 0, cell + 1, 1, (_, _) => 100);
        var anchor = new MapPatchKey("fine", cell / 64, 0);
        var far = map.Surfaces.Patches[anchor];
        far.Records.Add(MapScenesFarPatch.Exterior("outside-map"));
        var near = map.Surfaces.Patches[new("floor", 0, 0)];
        var parent = new MapRecordRef("outside-map", anchor);
        int outdoor = near.Records.FindIndex(record => record.Id == "outside");
        near.Records[outdoor] = (MapSpaceDoc)near.Records[outdoor] with { Parent = parent };
        MapScenesBuilder.AddRoom(far, parent, "distant-ring", "lower-storey", new(80, 0, 84, 2), 1, 3.5f);
    }

    static void AddWall(MapDocument map)
    {
        var builder = new MapScenesFarPatch(map);
        var patch = builder.Far;
        var key = patch.Key;
        patch.Records.AddRange([
            new MapBoundaryChain("wall-bottom", MapChainKind.Authored, null, [Corner("far", 1280, 100), Corner("far", 1282, 100)]),
            new MapBoundaryChain("wall-top", MapChainKind.Authored, null, [Corner("far", 1280, 200), Corner("far", 1282, 200)]),
            new MapWallStrip("rim-wall", new("wall-bottom", key), new("wall-top", key), MapStripFacing.TwoSided, 1),
        ]);
        map.Surfaces.Patches.Remove(new("far-ledge", 20, 0));
        map.Surfaces.Refs.RemoveAll(surface => surface.Id == "far-ledge");
    }

    static void AddChain(MapDocument map, double yaw)
    {
        var builder = new MapScenesFarPatch(map);
        var ledge = new MapPatchKey("far-ledge", 20, 0);
        builder.Far.Records.Clear();
        builder.Far.Records.Add(new MapBoundaryChain("rim-chain", MapChainKind.SurfaceEdge, ledge,
            [Corner("far-ledge", 1280, null), Corner("far-ledge", 1282, null)]));
        int outdoor = builder.Near.Records.FindIndex(record => record.Id == "outside");
        builder.Near.Records[outdoor] = (MapSpaceDoc)builder.Near.Records[outdoor] with { Parent = null };
        builder.Add("far", MapSurfaceRole.SupportFloor, 0, 100);
        map.NativeResourceTransforms = [new(MapPrefabChildKind.Surface, "far", new(0, 0, 0, yaw, 1), new string('a', 64))];
    }

    static void AddSeat(MapDocument map)
    {
        var surfaces = new MapSurfaceSet();
        WaterFixtures.Surface(surfaces, "perch", MapSurfaceRole.SupportFloor, WaterFixtures.Frame, 60, 0, 64, 2, (_, _) => 100);
        WaterFixtures.Surface(surfaces, "wall", MapSurfaceRole.SupportFloor, WaterFixtures.Frame, 1280, 0, 1284, 2, (_, _) => 200);
        var next = new MapSurfaceSet();
        WaterFixtures.Surface(next, "perch", MapSurfaceRole.SupportFloor, WaterFixtures.Frame, 66, 0, 70, 2, (_, _) => 100);
        MapSurfacePatch patch = next.Patches.Single().Value;
        patch.Records.Add(new MapBoundaryChain("upper-line", MapChainKind.SurfaceEdge, new MapPatchKey("wall", 20, 0),
            [Corner("wall", 1280, null), Corner("wall", 1282, null)]));
        surfaces.Patches.Add(patch.Key, patch);
        map.Surfaces = surfaces;
        map.BuildingIntent = null;
        map.Water = null;
        map.Foliage = null;
        map.Placements = [new() { Id = "rim-tree", Kind = "tree", AssetId = "tree", NumericId = 1, X = 63.5f, Z = -.5f, Scale = 1,
            SupportBinding = new(MapSupportBindingKind.Surface, "perch", null, null, null, null) }];
    }

    static void AddFarMask(MapDocument map)
    {
        map.Surfaces.Refs.RemoveAll(surface => surface.Id == "upper");
        foreach (var key in map.Surfaces.Patches.Keys.Where(key => key.SurfaceId == "upper").ToArray())
            map.Surfaces.Patches.Remove(key);
        foreach (var patch in map.Surfaces.Patches.Values)
        {
            Array.Fill(patch.Heights, 100);
            patch.Records.RemoveAll(record => record.Id.StartsWith("shore-room", StringComparison.Ordinal));
        }
        var far = new MapScenesFarPatch(map);
        far.Store(FarRecord.ChainOfOtherGround);
        map.BuildingIntent = null;
        map.Water = null;
        map.Placements = [];
        map.NumericIdHighWaterMark = 0;
        map.NativeResourceTransforms = [new(MapPrefabChildKind.Record, "far-edge", new(1280, 0, 0, 0, 1), new string('a', 64))];
        var support = new MapSupportBinding(MapSupportBindingKind.Surface, "floor", null, null, null, null);
        var mask = new MapFoliageMask("far-mask", new(MapPrefabReferenceScope.World, MapPrefabChildKind.Record, "far-edge"),
            support, MapFoliageClearanceKind.Solid, new(0, 0, 1, 1));
        var layer = map.Foliage!.Layers[0];
        var density = new byte[MapFoliageChunk.ByteLength];
        for (int z = 0; z < 8; z++)
            Array.Fill(density, byte.MaxValue, z * MapFoliageChunk.Size, 8);
        map.Foliage = new(1, [new(1, "bank", support, 0, 0, .125f, 8, 8, MapRowDirection.PositiveZ,
            17, .25f, .8f, 1.4f, 0, layer.Models, layer.AllowedVisibleMaterials, layer.Materials, layer.Policy,
            false, true, 0, 0, [new("floor", 0)], [], [mask], [], [new(new(0, 0), density)])]);
    }

    static MapDocument PaintPlants()
    {
        var (map, _) = PaintGap();
        map.Id = "paint-plant-gap";
        map.Prefabs = new(1, 1, [map.Prefabs!.Instances.Single(instance => instance.Id == "a")], []);
        foreach (var key in map.Surfaces.Patches.Keys.Where(key => key != new MapPatchKey("ground", 0, 0)).ToArray())
            map.Surfaces.Patches.Remove(key);
        map.Surfaces.Refs.RemoveAll(surface => surface.Id != "ground");
        MapScenesBuilder.Seal(map);
        var binding = new MapSupportBinding(MapSupportBindingKind.Surface, "ground", null, null, null, null);
        var density = new byte[MapFoliageChunk.ByteLength];
        for (int z = 0; z < 32; z++)
            Array.Fill(density, byte.MaxValue, z * MapFoliageChunk.Size, 32);
        map.Foliage = new(1, [new(1, "paint-bank", binding, 0, -8, .25f, 32, 32, MapRowDirection.PositiveZ,
            17, .5f, .8f, 1.4f, 0, [new("item", 1)], [3],
            [new(3, "material", MapFoliageMaterialKind.Ordinary), new(7, "pool-material", MapFoliageMaterialKind.Ordinary)],
            new("legacy-tile", 1, 0), false, false, 0, 0, [new("ground", 0)], [], [],
            [], [new(new(0, 0), density)])]);
        return map;
    }

    static MapDocument PaintAcrossGroundEdge()
    {
        var map = PaintPlants();
        map.Id = "paint-edge-gap";
        map.Foliage = null;
        var below = map.Surfaces.Patches[new("ground", 0, 0)];
        var above = below.Clone();
        above.Key = new("ground", 0, -1);
        above.CellMinZ = 64 - above.Depth;
        int stride = above.Width + 1;
        for (int i = 0; i < above.Heights.Length; i++)
            above.Heights[i] = below.Heights[i % stride];
        map.Surfaces.Patches.Add(above.Key, above);
        MapScenesBuilder.Seal(map);
        return map;
    }

    static (MapDocument Document, MapAssetClosure Assets) PaintGap()
    {
        var fixture = PrefabFixtures.Create("uneven-painted");
        var map = fixture.Document;
        map.Id = "paint-gap";
        var first = map.Prefabs!.Instances.Single();
        var second = first with
        {
            Id = "east",
            Transform = new(new Vector3(258.25f, 9, -2.125f), .371f, 1),
            Bindings = new(first.Bindings.Entries.Select(row => row with
            {
                WorldId = "east/" + row.Child.Key,
                NumericId = row.NumericId + 100,
            }).ToArray()),
        };
        map.Prefabs = new(1, 1, [first, second], []);
        map.NumericIdHighWaterMark += 100;
        map.Bounds = new() { MinX = -32, MinZ = -32, MaxX = 1400, MaxZ = 32 };
        var set = map.Surfaces;
        MapSurfacePatch Add(long slot)
        {
            var patch = set.Patches[new("ground", 0, 0)].Clone();
            patch.Key = new("ground", slot, 0);
            set.Patches.Add(patch.Key, patch);
            return patch;
        }
        Add(4);
        var between = Add(2);
        var ledge = new MapPatchKey("ledge", 20, 0);
        WaterFixtures.Surface(set, "ledge", MapSurfaceRole.SupportFloor, WaterFixtures.Frame, 1280, 0, 1284, 2, (_, _) => 200);
        between.Records.Add(new MapBoundaryChain("middle-chain", MapChainKind.SurfaceEdge, ledge,
            [Corner("ledge", 1280, null), Corner("ledge", 1282, null)]));
        MapScenesBuilder.Seal(map);
        return (map, fixture.Assets);
    }

    static MapChainVertex Corner(string surface, long x, int? height) =>
        new(new(surface, MapLatticeAddress.Corner(x, 0)), height);
}
