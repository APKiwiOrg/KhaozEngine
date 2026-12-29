using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapTileWideTraceTests
{
    static readonly MapDocumentLoadOptions Load = new() { VerifyTileHashes = true };
    static readonly MapResolveOptions Options = new("headless", 3, "options", 2);
    static readonly MapAssetClosure Closure = MapAssetClosure.Load([], new MapDirectoryAssetSource(AppContext.BaseDirectory));
    static readonly JsonSerializerOptions Compact = MapDocumentFile.CreateCompactOptions(Load.Registry);
    static readonly string TestHash = new('a', 64);
    static readonly string TestName = MapTileFile.FileName(default, TestHash);
    static readonly uint[] Seeds = [3, 23, 107];

    [Fact]
    public void Wide_maps_and_member_edits_match_managed_records_findings_and_digests()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "khaoz-map-wide-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
            var fixture = new StringBuilder();
            using var dump = Environment.GetEnvironmentVariable("KE_MAP_TILE_TRACE") is { } trace
                ? File.CreateText(Path.Combine(trace, "wide.managed")) : null;

            for (int count = 1; count <= 12; count++)
                Record(FormattableString.Invariant($"world-{count}"), WideAnswer(count, duplicate: false, scratch));
            Record("duplicate-world", WideAnswer(2, duplicate: true, scratch));
            foreach (string row in File.ReadLines(Path.Combine(dir, "map-tile-member-edits.tsv")))
            {
                string[] fields = row.Split('\t');
                foreach (uint seed in Seeds)
                {
                    string text = MapTileWideCases.RichTile(seed);
                    int at = text.IndexOf(fields[1], StringComparison.Ordinal);
                    Assert.True(at >= 0, fields[0]);
                    string replacement = fields[2] == "-" ? "" : fields[2];
                    string damaged = string.Concat(text.AsSpan(0, at), replacement, text.AsSpan(at + fields[1].Length));
                    Record(FormattableString.Invariant($"{fields[0]}-{seed}"), MemberAnswer(damaged, scratch));
                }
            }
            const string name = "map-tile-wide.tsv";
            if (Environment.GetEnvironmentVariable("KE_MAP_TILE_UPDATE") is { } output)
                File.WriteAllText(Path.Combine(output, name), fixture.ToString());
            else
                Assert.Equal(File.ReadAllText(Path.Combine(dir, name)).ReplaceLineEndings("\n"), fixture.ToString());

            void Record(string label, string answer)
            {
                dump?.WriteLine(label + "\t" + answer);
                fixture.Append(label).Append('\t').Append(Hex(SHA256.HashData(Encoding.UTF8.GetBytes(answer)))).Append('\n');
            }
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    static string WideAnswer(int count, bool duplicate, string folder)
    {
        var world = MapTileWideCases.Wide(count, duplicate);
        var manifest = new StringBuilder(MapTileWideCases.Globals(world.Size)).Append(""","schemeVersion":1,"sculptCellSize":0.5,"tiles":[""");
        var line = new StringBuilder();
        var accumulator = new MapAuthoredContentDigest();
        MapDocumentFinding? duplicateId = null;
        foreach (var tile in world.Tiles.OrderBy(t => t.Coord.Z).ThenBy(t => t.Coord.X))
        {
            string json = MapTileWideCases.TileText(tile);
            var parsed = MapTileFile.Parse(json, "wide", tile.Coord, TestHash, Load.Registry);
            string hash = TileHash(parsed.Lists);
            if (line.Length != 0)
                manifest.Append(',');
            manifest.Append(FormattableString.Invariant($"{{\"x\":{tile.Coord.X},\"z\":{tile.Coord.Z},\"hash\":\"{hash}\"}}"));
            Directory.CreateDirectory(MapTileFile.ShardPath(folder, tile.Coord));
            File.WriteAllText(MapTileFile.PathOf(folder, tile.Coord, hash), json);
            var checkedTile = MapTileFile.Read(folder, tile.Coord, hash, Load, world.Size, 0.5f);
            line.Append('|').Append(hash).Append(':').Append(MapTileSeedTraceTests.Snapshot(checkedTile.Lists));
            duplicateId ??= accumulator.AddFinding(checkedTile.Placements, checkedTile.Spawns, checkedTile.PlayerSpawns, checkedTile.SculptTiles);
        }
        File.WriteAllText(Path.Combine(folder, "map.json"), manifest.Append("]}").ToString());
        var index = MapTiledFile.ReadManifest(folder, Load, out _);
        string worldHash = MapDocumentHash.OfWorld(index, Load.Registry);
        line.Append('|').Append(worldHash);
        if (duplicate)
        {
            Assert.Equal(MapDocumentRefusal.IdentityDuplicate, duplicateId?.Reason);
            return line.Append("|E|").Append(duplicateId!.EntityId).ToString();
        }
        Assert.Null(duplicateId);
        var whole = MapDocumentFile.LoadText(MapTileWideCases.Whole(world), Load);
        Assert.Equal(worldHash, MapDocumentHash.OfWorld(whole, Load.Registry));
        MapTileLists lists = new(whole.Placements, whole.Spawns, whole.PlayerSpawns, whole.TerrainOverrides?.Tiles ?? []);
        line.Append('|').Append(MapTileSeedTraceTests.Snapshot(lists));
        string content = accumulator.Finish();
        Assert.Equal(content, MapAuthoredContentDigest.Compute(whole));
        var loaded = MapDocumentFile.LoadTiled(folder, Load);
        Assert.Equal(content, MapAuthoredContentDigest.Compute(loaded));
        string identity = Project(whole, content);
        Assert.Equal(identity, Project(loaded, content));
        if (count == 12)
        {
            var pinned = MapStoredSurfaceSource.Open(folder);
            Assert.Equal(content, pinned.IdentityContentDigest(Closure));
            Assert.Equal(identity, MapAuthoredIdentityV2.Compute(whole, Closure, Options));
            Assert.Equal(identity, MapAuthoredIdentityV2.Compute(loaded, Closure, Options));
            Assert.Equal(identity, MapAuthoredIdentityV2.Compute(pinned, Closure, Options));
        }
        return line.Append('|').Append(content).Append('|').Append(identity).ToString();
    }

    static string MemberAnswer(string input, string folder)
    {
        try
        {
            var tile = MapTileFile.Parse(input, "trace", default, TestHash, Load.Registry);
            MapTileValidator.Validate(tile, "trace", TestName, 17, 0.5f);
            var accumulator = new MapAuthoredContentDigest();
            if (accumulator.AddFinding(tile.Placements, tile.Spawns, tile.PlayerSpawns, tile.SculptTiles) is { } error)
                return RefusalRow(error);
            string hash = TileHash(tile.Lists);
            string content = accumulator.Finish();
            string prefix = MapTileWideCases.Globals(17) + ""","schemeVersion":1,"sculptCellSize":0.5,"tiles":[{"x":0,"z":0,"hash":""";
            File.WriteAllText(Path.Combine(folder, "map.json"), prefix + "\"" + hash + "\"}]}");
            var index = MapTiledFile.ReadManifest(folder, Load, out _);
            return $"D|{MapTileSeedTraceTests.Snapshot(tile.Lists)}|{hash}|{content}|{MapDocumentHash.OfWorld(index, Load.Registry)}|{Project(index, content)}";
        }
        catch (MapDocumentException ex) when (ex.Reason is not null)
        {
            string first = RefusalRow(MapDocumentFinding.FromException(ex)!);
            return ex.Findings is null ? first : first + ";" + string.Join(';', ex.Findings.Select(RefusalRow));
        }
    }

    static string RefusalRow(MapDocumentFinding finding) =>
        string.Join('|', "E", Number((int)finding.Reason), Text(finding.FieldPath), Number(finding.Index),
            Text(finding.SubjectKind), Text(finding.EntityId), Text(finding.PlacementId),
            Number(finding.Tile?.X), Number(finding.Tile?.Z), Number(finding.SculptTile?.X), Number(finding.SculptTile?.Z),
            Bits(finding.PositionX), Bits(finding.PositionZ), Bits(finding.ActualNumber), Bits(finding.MinimumNumber),
            Number(finding.ActualInteger), Number(finding.MinimumInteger), Number(finding.MaximumInteger),
            Text(finding.ActualText), Text(finding.SourceName), Text(finding.Path));

    static string Project(MapDocument document, string content) =>
        MapAuthoredIdentityProjection.Compute(MapSurfaceSemantics.RootDigest(document), content, [], Closure, Options);

    static string TileHash(MapTileLists lists) => MapCanonical.HashHex(writer =>
        MapCanonical.WriteTileBody(writer, lists, Compact, schemaRef: null));

    static string Number(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
    static string Bits(double? value) => value is { } n ? BitConverter.DoubleToUInt64Bits(n).ToString(CultureInfo.InvariantCulture) : "";
    static string Text(string? value) => value is null ? "" : "+" + Hex(Encoding.UTF8.GetBytes(value.Replace('\\', '/')));
    static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
