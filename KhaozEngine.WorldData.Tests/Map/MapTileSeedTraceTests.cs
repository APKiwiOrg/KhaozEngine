using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Serialization;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapTileSeedTraceTests
{
    static readonly MapDocumentLoadOptions Load = new() { VerifyTileHashes = true };
    static readonly MapResolveOptions Identity = new("headless", 3, "options", 2);
    static readonly MapAssetClosure Closure = MapAssetClosure.Load([], new MapDirectoryAssetSource(AppContext.BaseDirectory));
    static readonly JsonSerializerOptions Compact = MapDocumentFile.CreateCompactOptions(Load.Registry);
    static readonly JsonSerializerOptions Read = MapDocumentFile.CreateOptions(Load.Registry, write: false);
    const string ManifestStart = """
        {"formatVersion":9,"id":"trace","tileSize":17,"bounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},"playableBounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},"resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"supportRecipe":"AuthoredBindingsV2","numericIdHighWaterMark":"9223372036854775807","schemeVersion":1,"sculptCellSize":0.5,"tiles":[
        """;

    static readonly (string Manifest, string Root) TileTraceGlobals = ReadTileTraceGlobals();

    static (string Manifest, string Root) ReadTileTraceGlobals()
    {
        int storage = ManifestStart.IndexOf(",\"schemeVersion\":", StringComparison.Ordinal);
        var document = MapDocumentFile.LoadText(ManifestStart[..storage] + "}", Load);
        document.TerrainOverrides = new(0.5f);
        return (MapDocumentHash.OfManifest(document, Load.Registry), MapSurfaceSemantics.RootDigest(document));
    }

    [Fact]
    public void Seeded_tile_and_whole_map_reads_match_the_reference_trace()
    {
        string folder = Path.Combine(Path.GetTempPath(), "khaoz-map-tile-trace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var results = new StringBuilder();
            foreach (bool document in new[] { true, false })
                foreach (string group in new[] { "valid", "member", "byte" })
                    Trace(document, group, folder, results);
            const string fixture = "map-tile-trace.tsv";
            if (Environment.GetEnvironmentVariable("KE_MAP_TILE_UPDATE") is { } output)
                File.WriteAllText(Path.Combine(output, fixture), results.ToString());
            else
                Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", fixture)).ReplaceLineEndings("\n"),
                    results.ToString());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    static void Trace(bool document, string group, string folder, StringBuilder results)
    {
        int count = group == "member" ? 2000 : 1000;
        int workers = Math.Clamp(Environment.ProcessorCount, 1, 4);
        string[] rows = new string[count];
        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, worker =>
        {
            string local = Path.Combine(folder, worker.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(local);
            for (int index = worker; index < count; index += workers)
            {
                byte[] bytes = MapTileCases.Input(document, group, (uint)index);
                rows[index] = Answer(bytes, document, local, group == "valid" && index % 31 == 0);
            }
        });
        int accepted = rows.Count(row => row.StartsWith("D|", StringComparison.Ordinal));
        string name = (document ? "document-" : "tile-") + group;
        string all = string.Concat(rows.Select((row, index) => FormattableString.Invariant($"{index}\t{row}\n")));
        results.Append(FormattableString.Invariant($"{name}\t{count}\t{accepted}\t{Hash(all)}\n"));
        if (Environment.GetEnvironmentVariable("KE_MAP_TILE_TRACE") is { } dump)
            File.WriteAllText(Path.Combine(dump, name + ".managed"), all);
        if (group == "valid")
            Assert.Equal(count, accepted);
    }

    static string Answer(byte[] bytes, bool document, string folder, bool verifyFile)
    {
        try
        {
            using var input = new StreamReader(new MemoryStream(bytes));
            string text = input.ReadToEnd();
            if (document)
            {
                var root = Whole(text);
                return Accepted(new(root.Placements, root.Spawns, root.PlayerSpawns, root.TerrainOverrides?.Tiles ?? []),
                    root, folder, bytes, verifyFile);
            }

            var tile = MapTileFile.Parse(text, folder, default, new string('a', 64), Load.Registry);
            try { MapTileValidator.Validate(tile, folder, "tile", 17, 0.5f); }
            catch (MapDocumentException ex)
            {
                return Error(ex.Reason!.Value, ex.FieldPath, ex.Index) + "|" +
                    string.Join("|", ex.Findings!.Select(f => Error(f.Reason, f.FieldPath, f.Index)));
            }
            return Accepted(tile.Lists, null, folder, bytes, verifyFile);
        }
        catch (MapDocumentException ex) when (ex.Reason is { } reason)
        {
            return Error(reason, ex.FieldPath, ex.Index);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or JsonException or FormatException)
        {
            return Error(MapDocumentRefusal.SchemaMalformed, null, null);
        }
    }

    static MapDocument Whole(string input)
    {
        try { return MapDocumentFile.LoadText(input, Load); }
        catch (MapDocumentException ex) when (ex.Findings is not null)
        {
            return Jsonc.ParseNode(input)!.Deserialize<MapDocument>(Read)!;
        }
    }

    static string Accepted(MapTileLists lists, MapDocument? document, string folder, byte[] bytes, bool verifyFile)
    {
        string hash = MapCanonical.HashHex(writer => MapCanonical.WriteTileBody(writer, lists, Compact, schemaRef: null));
        var accumulator = new MapAuthoredContentDigest();
        if (accumulator.AddFinding(lists.Placements, lists.Spawns, lists.PlayerSpawns, lists.SculptTiles) is { } error)
            return Error(error.Reason, error.FieldPath, error.Index);
        string content = accumulator.Finish();
        string world;
        string identity;
        if (document is null)
        {
            MapTileEntry[] entries = lists.IsEmpty ? [] : [new(default, hash, Loaded: false)];
            world = MapDocumentHash.Compose(TileTraceGlobals.Manifest, entries);
            identity = MapAuthoredIdentityProjection.Compute(TileTraceGlobals.Root, content, [], Closure, Identity);
            if (verifyFile)
                VerifyTileFile(lists.IsEmpty, folder, hash, bytes, world, content, identity);
        }
        else
        {
            world = MapDocumentHash.OfWorld(document, Load.Registry);
            identity = lists.Placements.Count == 0
                ? MapAuthoredIdentityV2.Compute(document, Closure, Identity)
                : MapAuthoredIdentityProjection.Compute(MapSurfaceSemantics.RootDigest(document), content, [], Closure, Identity);
        }
        return $"D|{Snapshot(lists)}|{hash}|{content}|{world}|{identity}";
    }

    static void VerifyTileFile(bool empty, string folder, string hash, byte[] bytes, string world, string content, string identity)
    {
        string row = empty ? "" : "{\"x\":0,\"z\":0,\"hash\":\"" + hash + "\"}";
        File.WriteAllText(Path.Combine(folder, "map.json"), ManifestStart + row + "]}");
        var manifest = MapTiledFile.ReadManifest(folder, Load, out _);
        Assert.Equal(world, MapDocumentHash.OfWorld(manifest, Load.Registry));
        Assert.Equal(identity, MapAuthoredIdentityProjection.Compute(MapSurfaceSemantics.RootDigest(manifest), content, [], Closure, Identity));

        string path = MapTileFile.PathOf(folder, default, hash);
        Directory.CreateDirectory(MapTileFile.ShardPath(folder, default));
        File.WriteAllBytes(path, bytes);
        var check = MapTileFile.Read(folder, default, hash, Load, 17f, 0.5f);
        Assert.Equal(hash, MapDocumentHash.OfLists(check.Lists, Load.Registry));
        File.Delete(path);
    }

    internal static string Snapshot(MapTileLists lists)
    {
        var snapshots = new MapTileFileDoc
        {
            Placements = lists.Placements.ToList(),
            Spawns = lists.Spawns.ToList(),
            PlayerSpawns = lists.PlayerSpawns.ToList(),
            Sculpt = lists.SculptTiles.Select(row => new MapSculptTileDoc { TileX = row.TileX, TileZ = row.TileZ, Deltas = row.Deltas }).ToList(),
        };
        return MapCanonical.HashHex(writer => JsonSerializer.Serialize(writer, snapshots, Compact));
    }

    static string Error(MapDocumentRefusal reason, string? field, int? index) =>
        FormattableString.Invariant($"E|{(int)reason}|{field}") + (index is { } i ? FormattableString.Invariant($"|{i}") : "");

    static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
