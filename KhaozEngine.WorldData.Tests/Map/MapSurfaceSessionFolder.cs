using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>A tiled map with several pages for each surface, and the damages that both sides make to its files.</summary>
internal static class MapSurfaceSessionFolder
{
    internal static MapDocument Dense()
    {
        var document = new MapDocument
        {
            Id = "dense",
            Bounds = new() { MinX = -640, MinZ = -640, MaxX = 640, MaxZ = 640 },
            ResolverIdentity = new(1, 2),
            SupportRecipe = MapSupportRecipe.AuthoredBindingsV2,
        };
        MapSurfaceSet set = document.Surfaces;
        var hall = new MapRecordRef("hall", new("floor", 0, 0));
        set.Refs.Add(new("floor", new(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0),
            MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
        set.Refs.Add(new("roof", new(new(3, 2), new(1, 64), MapRowDirection.NegativeZ, MapHeightDatum.WorldY0),
            MapSurfaceRole.Ceiling, MapPresencePolicy.Native, null, null, ""));
        set.Refs.Add(new("band", new(new(1, 2), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0),
            MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, new MapIndoorSpan("band-span", hall, 0, 300, ["inside"]), ""));
        var dice = new MapGroundRandom(0x73657373696f6eUL, 0);
        foreach ((string surface, int count, int reach) in new[] { ("floor", 16, 4), ("roof", 9, 3), ("band", 6, 2) })
        {
            for (int made = 0; made < count;)
            {
                long x = made == 0 ? 0 : dice.Below(2 * reach + 1) - reach, z = made == 0 ? 0 : dice.Below(2 * reach + 1) - reach;
                var key = new MapPatchKey(surface, x, z);
                if (set.Patches.ContainsKey(key)) continue;
                int width = 1 + dice.Below(3), depth = 1 + dice.Below(2), height = (surface == "roof" ? 400 : 0) + dice.Below(300);
                set.Patches.Add(key, Flat(key, dice.Below(61), dice.Below(62), width, depth, height));
                made++;
            }
        }
        AddRecords(set, hall);
        for (int i = 0; i < set.Refs.Count; i++)
        {
            MapSurfaceRef surface = set.Refs[i];
            set.Refs[i] = surface with
            {
                SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface, set.Patches.Where(p => p.Key.SurfaceId == surface.Id)
                    .Select(p => new KeyValuePair<MapPatchKey, string>(p.Key, MapSurfaceSemantics.PatchDigest(p.Value)))),
            };
        }
        return document;
    }

    internal static MapSurfacePatch Flat(MapPatchKey key, int x, int z, int width, int depth, int height) => new()
    {
        Key = key,
        CellMinX = x,
        CellMinZ = z,
        Width = width,
        Depth = depth,
        Heights = Enumerable.Range(0, (width + 1) * (depth + 1)).Select(i => height + i * 7 % 17).ToArray(),
        Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, default, 0, default, default), width * depth).ToArray(),
        Presence = [(1UL << (width * depth)) - 1],
    };

    // Three spaces on three patches, one with a footprint that reaches the patch beside it.
    static void AddRecords(MapSurfaceSet set, MapRecordRef hall)
    {
        MapSurfacePatch[] floors = set.Patches.Values.Where(p => p.Key.SurfaceId == "floor").ToArray();
        MapSurfacePatch home = set.Patches[hall.Anchor];
        home.Records.Add(new MapSpaceDoc("hall", MapSpaceKind.Cave, null, null, ["hall-tag"], [], [], []));
        foreach ((string id, int at) in new[] { ("attic", 2), ("cellar", 9) })
        {
            MapSurfacePatch patch = floors[at].Key == hall.Anchor ? floors[at + 1] : floors[at];
            patch.Records.Add(new MapSpaceDoc(id, MapSpaceKind.Cave, null, null, [id + "-tag"], [], [], []));
            MapPatchKey target = floors[at + 3].Key;
            patch.Records.Add(new MapBoundaryChain(id + "-line", MapChainKind.Authored, null,
            [
                new(new("floor", MapLatticeAddress.Corner(patch.Key.SlotX * 64 + patch.CellMinX, patch.Key.SlotZ * 64 + patch.CellMinZ)), 10),
                new(new("floor", MapLatticeAddress.Corner(target.SlotX * 64 + floors[at + 3].CellMinX, target.SlotZ * 64 + floors[at + 3].CellMinZ)), 20),
            ]));
        }
    }

    /// <summary>The manifest without line breaks and the surface files, one in a line.</summary>
    internal static string Lines(string folder)
    {
        var lines = new StringBuilder("map.json\t").Append(JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "map.json")))!.ToJsonString()).Append('\n');
        foreach (string file in "dip".SelectMany(kind => Files(folder, kind)))
            lines.Append(Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/')).Append('\t').Append(File.ReadAllText(file)).Append('\n');
        return lines.ToString();
    }

    /// <summary>Every file of a folder as it is, by its place.</summary>
    internal static Dictionary<string, byte[]> Snapshot(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .ToDictionary(file => Path.GetRelativePath(folder, file), File.ReadAllBytes);

    internal static void Restore(string folder, string lines) =>
        Restore(folder, lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t'))
            .ToDictionary(fields => fields[0].Replace('/', Path.DirectorySeparatorChar), fields => Encoding.UTF8.GetBytes(fields[1])));

    /// <summary>Brings the folder to these files, writing only what differs.</summary>
    internal static void Restore(string folder, IReadOnlyDictionary<string, byte[]> files)
    {
        var wanted = files.ToDictionary(f => Path.Combine(folder, f.Key), f => f.Value);
        Directory.CreateDirectory(folder);
        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToArray())
            if (!wanted.TryGetValue(file, out byte[]? bytes)) File.Delete(file);
            else if (File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes)) wanted.Remove(file);
        foreach ((string file, byte[] bytes) in wanted)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
        }
    }

    /// <summary>The files of a kind: d, i and p of the surfaces, t for the tiles and m for the manifest.</summary>
    internal static string[] Files(string folder, char kind)
    {
        if (kind == 'm') return [Path.Combine(folder, "map.json")];
        string tiles = Path.Combine(folder, "tiles");
        return (kind == 't' ? Directory.EnumerateFiles(tiles, "t_*.json", SearchOption.AllDirectories)
            : Directory.EnumerateFiles(Path.Combine(tiles, "surfaces", kind.ToString()), "*.json", SearchOption.AllDirectories))
            .OrderBy(Path.GetFileName, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Damages are separated by a blank: m, b, t and s name a file by kind and place, e rewrites an index page, j replaces text.</summary>
    internal static void Damage(string folder, string damages)
    {
        foreach (string damage in damages.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = damage.Split('~');
            char kind = parts[0][1];
            string file = At(folder, kind, parts[0][2..]);
            byte[] bytes = File.ReadAllBytes(file);
            switch (parts[0][0])
            {
                case 'm': File.Delete(file); break;
                case 'b': bytes[int.Parse(parts[1], CultureInfo.InvariantCulture) % bytes.Length] ^= 1; File.WriteAllBytes(file, bytes); break;
                case 't': File.WriteAllBytes(file, bytes[..int.Parse(parts[1], CultureInfo.InvariantCulture)]); break;
                case 's': File.WriteAllBytes(file, File.ReadAllBytes(At(folder, kind, parts[1]))); break;
                case 'j': File.WriteAllText(file, File.ReadAllText(file).Replace(parts[1], parts[2], StringComparison.Ordinal)); break;
                case 'e': Rewrite(folder, file, parts[1], parts[2]); break;
                default: throw new InvalidOperationException(damage);
            }
        }
    }

    // An earlier damage can have taken a file away.
    static string At(string folder, char kind, string place)
    {
        string[] files = Files(folder, kind);
        return files[int.Parse(place, CultureInfo.InvariantCulture) % files.Length];
    }

    // A changed index page gets a new name, and so do its directory page and the entry in the manifest.
    static void Rewrite(string folder, string index, string before, string after)
    {
        string text = File.ReadAllText(index);
        int at = text.IndexOf(before, StringComparison.Ordinal);
        if (at < 0) throw new InvalidOperationException(before);
        string old = Path.GetFileNameWithoutExtension(index), name = Save(index, text[..at] + after + text[(at + before.Length)..]);
        string directory = Files(folder, 'd').Single(f => File.ReadAllText(f).Contains(old, StringComparison.Ordinal));
        string oldDirectory = Path.GetFileNameWithoutExtension(directory);
        string newDirectory = Save(directory, File.ReadAllText(directory).Replace(old, name, StringComparison.Ordinal));
        string manifest = Path.Combine(folder, "map.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(oldDirectory, newDirectory, StringComparison.Ordinal));
        File.Delete(index);
        File.Delete(directory);
    }

    static string Save(string beside, string text)
    {
        string name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(beside)!, name + ".json"), text);
        return name;
    }
}
