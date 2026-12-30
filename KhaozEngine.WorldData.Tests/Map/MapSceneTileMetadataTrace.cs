using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneDiscoveryTraceTests
{
    [Fact]
    public void PinnedTileMetadataTrace()
    {
        var text = new StringBuilder();
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(MapScenesStorage.Fixtures, "shore", "tiled", "map.json")))!;
        var low = new MapSculptTile(0, 0);
        var high = new MapSculptTile(1, 0);
        var placement = new MapPlacement { Id = "metadata-test", Kind = "mesh", X = 1, Z = 1 };
        var registry = MapDocRegistry.CreateDefault();
        string hash = MapDocumentHash.OfLists(new([placement], [], [], [low, high]), registry);
        manifest["sculptCellSize"] = 0.25f;
        manifest["tiles"]![0]!["hash"] = hash;
        string longArray = "[" + string.Join(", ", low.Deltas.Select(_ => "0.0")) + "]";
        string shortArray = "[" + string.Join(",", high.Deltas.Select(_ => "0")) + "]";
        string placementJson = JsonSerializer.Serialize(placement, MapDocumentFile.CreateCompactOptions(registry));
        string header = "{\"placements\":[" + placementJson + "],\"spawns\":[],\"playerSpawns\":[],\"sculpt\":[";
        string sculptRows = "{\"tileX\":1,\"tileZ\":0,\"deltas\":" + shortArray + "}," +
                            "{\"tileX\":0,\"tileZ\":0,\"deltas\":" + longArray + "}]}";
        string valid = header + sculptRows;
        Row(text, "I", hash, manifest.ToJsonString(), valid);
        var cases = new (string Label, string Damage, string? Json, long Scanned, int Rows)[]
        {
            ("exact", "-", valid, valid.Length + longArray.Length + shortArray.Length, 1),
            ("file-size", "-", valid, valid.Length - 1, 1),
            ("sculpt-order", "-", valid, valid.Length + shortArray.Length, 1),
            ("sculpt-second", "-", valid, valid.Length + longArray.Length + shortArray.Length - 1, 1),
            ("entity-rows", "-", valid, 30_000, 0),
            ("missing", "m", null, 30_000, 1),
            ("syntax", "t", valid[..^1], 30_000, 1),
            ("non-object-row", "o", valid.Replace(placementJson, "7"), 30_000, 1),
            ("bad-sculpt-count", "c", header + sculptRows.Replace(longArray, "[0]"), 30_000, 1),
            ("digest", "d", valid.Replace("0.0, 0.0", "1.0, 0.0"), 30_000, 1),
            ("damage-before-row-limit", "c", header + sculptRows.Replace(longArray, "[0]"), 30_000, 0),
        };
        string folder = Directory.CreateTempSubdirectory("scene-tile-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "map.json"), manifest.ToJsonString());
            Directory.CreateDirectory(MapTileFile.ShardPath(folder, default));
            string tilePath = MapTileFile.PathOf(folder, default, hash);
            foreach (var entry in cases)
            {
                if (entry.Json is null) File.Delete(tilePath);
                else File.WriteAllText(tilePath, entry.Json);
                using var source = MapDocumentSource.OpenTiled(folder);
                var scan = new MapSceneScan(new(MaxMetadataRows: entry.Rows, MaxScannedBytes: entry.Scanned));
                string result = "Ready", reason = "-", capacity = "-";
                try { _ = MapSceneMetadataReader.Read(source, source.Tiles.Entries.Single(), scan); }
                catch (Exception error) when (MapSceneSource.Classify(error) is { } status)
                {
                    result = status.ToString();
                    if (error is MapDocumentException document)
                        reason = Number((int)document.Reason!.Value);
                    if (MapSceneCapacity.From(error) is { } limit)
                        capacity = string.Join(',', limit.LimitName, Number(limit.Requested), Number(limit.Allowance));
                }
                Row(text, "T", entry.Label, entry.Damage, Number(entry.Scanned), Number(entry.Rows), result, reason,
                    capacity, Work(scan, result == "Ready"));
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
        Compare("scene-tile-metadata.tsv", text);
    }
}
