using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace HostedWindows;

/// <summary>Eight made-up chunks, each in a map of its own with one window over it.</summary>
internal static class PlantMaps
{
    private const int Side = 64;
    private const int HeightUnitsPerMetre = 64;
    private const float Padding = 0.35f;
    private static readonly MapFoliageModel[] Models = [new("tuft", 4), new("fern", 2), new("reed", 1)];

    internal static void Write(string directory)
    {
        var list = new StringBuilder();
        (string Kind, int Example, long SlotX, long SlotZ)[] chunks =
        [
            ("open", 1, 0, 0), ("open", 2, 2, 1), ("rooms", 1, 0, 0), ("rooms", 2, 2, 1),
            ("space", 1, 0, 0), ("space", 2, 2, 1), ("reversed", 1, -2, 1), ("reversed", 2, -3, 2),
        ];
        var bytes = AssetBytes(out var closure);
        foreach (var asset in closure.Assets.OrderBy(a => a.Id, StringComparer.Ordinal))
        {
            var box = asset.RenderBounds;
            float[] words = [box.Min.X, box.Min.Y, box.Min.Z, box.Max.X, box.Max.Y, box.Max.Z,
                asset.SourceUnitsToMetres, Padding];
            list.Append("E\t").Append(asset.Id).Append('\t')
                .AppendJoin(',', words.Select(w => BitConverter.SingleToInt32Bits(w))).Append('\n');
        }
        foreach (var chunk in chunks)
        {
            string name = $"{chunk.Kind}{chunk.Example}";
            string folder = Path.Combine(directory, name);
            Directory.CreateDirectory(Path.Combine(folder, "assets"));
            foreach (var (id, content) in bytes) File.WriteAllBytes(Path.Combine(folder, "assets", id), content);
            var (document, x, z) = Document(chunk.Kind, chunk.Example, chunk.SlotX, chunk.SlotZ, closure);
            MapDocumentFile.Save(document, Path.Combine(folder, "whole.json"));
            list.Append(CultureInfo.InvariantCulture, $"W\t{name}\t{x + 1}\t{z + 1}\t{x + Side - 1}\t{z + Side - 1}\n");
        }
        File.WriteAllText(Path.Combine(directory, "windows.tsv"), list.ToString());
    }

    private static (MapDocument Document, long X, long Z) Document(string kind, int example, long slotX, long slotZ,
        MapAssetClosure closure)
    {
        bool reversed = kind == "reversed";
        bool withRooms = kind == "rooms";
        bool boundToSpace = kind == "space";
        var rows = reversed ? MapRowDirection.NegativeZ : MapRowDirection.PositiveZ;
        var frame = new MapLatticeFrame(new(1, 1), new(1, HeightUnitsPerMetre), rows, MapHeightDatum.WorldY0);
        var document = new MapDocument { Id = $"window-{kind}-{example}" };
        document.NativeAssets = closure.Roots.ToList();
        document.ResolverIdentity = new(1, 2);
        document.SupportRecipe = MapSupportRecipe.AuthoredBindingsV2;
        document.Bounds = new() { MinX = -512, MinZ = -512, MaxX = 512, MaxZ = 512 };
        document.PlayableBounds = document.Bounds;

        var key = new MapPatchKey("ground", slotX, slotZ);
        var ground = Ground(key, example, reversed);
        var patches = new List<MapSurfacePatch> { ground };
        var floor = new MapSurfaceRef("ground", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, "");
        var refs = new List<MapSurfaceRef> { floor };
        if (withRooms || boundToSpace)
            AddSpaces(document, refs, patches, ground, frame, withRooms, example);
        foreach (var patch in patches)
            document.Surfaces.Patches.Add(patch.Key, patch);
        foreach (var surface in refs)
            document.Surfaces.Refs.Add(surface with
            {
                SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface, patches
                    .Where(p => p.Key.SurfaceId == surface.Id)
                    .Select(p => KeyValuePair.Create(p.Key, MapSurfaceSemantics.PatchDigest(p)))),
            });

        var binding = boundToSpace
            ? new MapSupportBinding(MapSupportBindingKind.Space, null, "outside", 3f, 3f, 0f)
            : new MapSupportBinding(MapSupportBindingKind.Surface, "ground", null, null, null, null);
        long worldX = slotX * Side;
        long worldZ = reversed ? -(slotZ + 1) * Side : slotZ * Side;
        document.Foliage = new(1,
        [
            new MapFoliageLayer(1, "plants", binding, worldX, worldZ, 2f, 32, 32, MapRowDirection.PositiveZ, 113 + 17 * example, 0.3125f,
                0.75f, 1.25f, 0.0625f, Models, [1],
                [
                    new(1, "ground-material", MapFoliageMaterialKind.Ordinary),
                    new(2, "ground-material", MapFoliageMaterialKind.Ordinary),
                ],
                new("legacy-tile", 1, 0f), withRooms, false, 0f, 1.5f, [], [], [], [],
                [new MapFoliageChunk(new(0, 0), Density(example))]),
        ]);
        return (document, worldX, worldZ);
    }

    private static MapSurfacePatch Ground(MapPatchKey key, int example, bool holes)
    {
        int ridge = 37 + 3 * example;
        int Height(int x, int z) => 24 + (3 * x + 5 * z + (x * z + 7 * example) % 11) % 13 +
            (x >= ridge && x < ridge + 2 ? 96 : 0);
        bool Present(int x, int z) => !holes || !(x is >= 9 and < 14 && z is >= 20 and < 30 ||
            x is >= 46 and < 53 && z is >= 43 and < 49);
        ushort Material(int x, int z)
        {
            // The layer rejects cells with a rise of at least one metre along an edge.
            int a = Height(x, z), b = Height(x + 1, z), c = Height(x, z + 1), d = Height(x + 1, z + 1);
            int rise = Math.Max(Math.Max(Math.Abs(a - b), Math.Abs(c - d)), Math.Max(Math.Abs(a - c), Math.Abs(b - d)));
            return rise >= HeightUnitsPerMetre ? (ushort)2 : (ushort)1;
        }
        return Patch(key, Height, Present, Material);
    }

    private static byte[] Density(int example)
    {
        int side = MapFoliageChunk.Size;
        var density = new byte[MapFoliageChunk.ByteLength];
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
                density[z * side + x] = (byte)(x >= 25 - example && z < 8 + example ? 48 : 248);
        return density;
    }

    private static void AddSpaces(MapDocument document, List<MapSurfaceRef> refs, List<MapSurfacePatch> patches,
        MapSurfacePatch ground, MapLatticeFrame frame, bool withRooms, int example)
    {
        var key = ground.Key;
        var outside = new MapRecordRef("outside", key);
        var floor = new MapBoundRef(MapBoundKind.SupportFloor, "ground", null);
        bool InCave(int x, int z) => x >= 8 + example && x < 22 + example && z is >= 36 and < 48;
        ground.Records.Add(new MapSpaceDoc(outside.Id, MapSpaceKind.Exterior, null, null, [], [], [], []));
        ground.Records.Add(new MapSpaceFootprint("outdoor-footprint", outside, key,
            Slots((x, z) => !withRooms || !InCave(x, z)), floor, new(MapBoundKind.OpenTop, null, null)));
        if (!withRooms) return;

        var ceilingKey = new MapPatchKey("cave-ceiling", key.SlotX, key.SlotZ);
        refs.Add(new(ceilingKey.SurfaceId, frame, MapSurfaceRole.Ceiling, MapPresencePolicy.Native, null, null, ""));
        patches.Add(Patch(ceilingKey, (_, _) => 4 * HeightUnitsPerMetre, InCave, (_, _) => 1));
        var cave = new MapRecordRef("cave", key);
        ground.Records.Add(new MapSpaceDoc(cave.Id, MapSpaceKind.Cave, null, null, [], [], [], []));
        ground.Records.Add(new MapSpaceFootprint("cave-footprint", cave, key, Slots(InCave), floor,
            new(MapBoundKind.Ceiling, ceilingKey.SurfaceId, null)));

        var room = new MapRecordRef("house-room", key);
        long x = key.SlotX * Side + 28 + example, z = key.SlotZ * Side + 18;
        ground.Records.Add(new MapSpaceDoc(room.Id, MapSpaceKind.Room, outside, null, [], [], [], []));
        ground.Records.Add(new MapPrismDomain("house-prism", 1, room, outside, "", "ground-storey",
            new(frame, [new MapWaterRect(x, z, x + 14, z + 12)], []), 0f, 3f));
        document.BuildingIntent = new(1, [], [], [], []) { Storeys = [new(1, "ground-storey", "Ground floor", null)] };
    }

    private static int[] Slots(Func<int, int, bool> present) =>
        Enumerable.Range(0, Side * Side).Where(cell => present(cell % Side, cell / Side)).ToArray();

    private static MapSurfacePatch Patch(MapPatchKey key, Func<int, int, int> height, Func<int, int, bool> present,
        Func<int, int, ushort> material)
    {
        var heights = new int[(Side + 1) * (Side + 1)];
        for (int z = 0; z <= Side; z++)
            for (int x = 0; x <= Side; x++)
                heights[z * (Side + 1) + x] = height(x, z);
        var cells = new MapSurfaceCell[Side * Side];
        var presence = new ulong[cells.Length / 64];
        for (int cell = 0; cell < cells.Length; cell++)
        {
            int x = cell % Side, z = cell / Side;
            cells[cell] = new(material(x, z), 0, default, 0, default, MapCellTopology.Auto);
            if (present(x, z))
                presence[cell / 64] |= 1UL << (cell % 64);
        }
        return new()
        {
            Key = key, CellMinX = 0, CellMinZ = 0, Width = Side, Depth = Side,
            Heights = heights, Cells = cells, Presence = presence,
        };
    }

    private static Dictionary<string, byte[]> AssetBytes(out MapAssetClosure closure)
    {
        var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["mesh"] = "mesh"u8.ToArray(),
            ["ground-material"] = "ground"u8.ToArray(),
        };
        string[] none = [];
        bytes["models"] = JsonSerializer.SerializeToUtf8Bytes(new
        {
            payloadVersion = 1,
            assets = Models.Select(model => new
            {
                id = model.AssetId,
                meshResourceId = "mesh",
                supportResourceIds = none,
                materialResourceIds = none,
                lodResourceIds = none,
                lightResourceIds = none,
                sourceUnitsToMetres = 1f,
                renderBounds = new { min = new { x = -1, y = 0, z = -1 }, max = new { x = 1, y = 1, z = 1 } },
                source = "synthetic",
                license = "CC0",
                textured = false,
            }).ToArray(),
            resources = new[] { Resource("mesh", "Mesh"), Resource("ground-material", "Material") },
        });
        closure = MapAssetClosure.Load([Reference("models")], new Source(bytes));
        return bytes;

        MapAssetRef Reference(string id) =>
            new(id, "assets/" + id, Convert.ToHexStringLower(SHA256.HashData(bytes[id])), 1);

        object Resource(string id, string kind)
        {
            var reference = Reference(id);
            return new
            {
                reference = new { id, path = reference.Path, sha256 = reference.Sha256, payloadVersion = 1 },
                kind,
                dependencies = none,
            };
        }
    }

    private sealed class Source(Dictionary<string, byte[]> bytes) : IMapAssetSource
    {
        public ReadOnlyMemory<byte> Read(MapAssetRef reference) => bytes[reference.Id];
    }
}
