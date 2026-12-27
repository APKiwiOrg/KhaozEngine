using System;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapTileCodecTests
{
    [Fact]
    public void Tile_grid_floors_binary32_at_and_adjacent_to_a_boundary()
    {
        Assert.Equal(new MapTileCoord(1, -1), MapTileGrid.CoordOf(17f, -17f, 17f));
        Assert.Equal(new MapTileCoord(0, -2), MapTileGrid.CoordOf(MathF.BitDecrement(17f), MathF.BitDecrement(-17f), 17f));
        Assert.Equal(new MapTileCoord(1, -1), MapTileGrid.CoordOf(MathF.BitIncrement(17f), MathF.BitIncrement(-17f), 17f));
        Assert.Equal(new MapTileCoord(0, -1), MapTileGrid.OwnerOfSculptTile(1, -1, 0.5f, 17f));
        Assert.Equal(new MapTileCoord(int.MaxValue, int.MinValue), MapTileGrid.CoordOf(float.PositiveInfinity, float.NegativeInfinity, 17f));
        Assert.Equal(new MapTileCoord(0, 0), MapTileGrid.CoordOf(float.NaN, -0f, 17f));
    }

    [Fact]
    public void Tile_read_throws_the_first_finding_and_retains_all_findings_in_order()
    {
        const string input = """
            {
              "placements":[{"id":"p","kind":"\u2000","scale":-1,"x":17},{"id":"p","kind":"ok","x":1},
                            {"id":null,"kind":"ok"}],
              "spawns":[{"id":"npc","archetypeId":"","z":-1},{"id":"npc","archetypeId":"ok"}],
              "playerSpawns":[{"id":""},{"id":"start"},{"id":"start","x":17}],
              "sculpt":[
            """;
        string sculpt = """{"tileX":2,"tileZ":0,"deltas":[""" + string.Join(",", Enumerable.Repeat("0", 1024)) + "]}";
        string directory = Path.Combine(Path.GetTempPath(), "khaoz-map-tile-" + Guid.NewGuid().ToString("N"));
        var coord = new MapTileCoord(0, 0);
        string hash = new('a', 64);
        string path = MapTileFile.PathOf(directory, coord, hash);
        Directory.CreateDirectory(MapTileFile.ShardPath(directory, coord));
        try
        {
            File.WriteAllText(path, input + sculpt + "," + sculpt + "]}");
            var error = Assert.Throws<MapDocumentException>(() => MapTileFile.Read(directory, coord, hash,
                new MapDocumentLoadOptions { VerifyTileHashes = false }, 17f, 0.5f));
            var findings = error.Findings!;
            (MapDocumentRefusal Reason, string Path, string Subject, string? Id, int Index)[] expected =
            [
                (MapDocumentRefusal.SchemaValueRequired, "$.placements[0].kind", "placement", "p", 0),
                (MapDocumentRefusal.ValueOutsideRange, "$.placements[0].scale", "placement", "p", 0),
                (MapDocumentRefusal.DocumentTileOwnershipMismatch, "$.placements[0]", "placement", "p", 0),
                (MapDocumentRefusal.IdentityDuplicate, "$.placements[1].id", "placement", "p", 1),
                (MapDocumentRefusal.SchemaValueRequired, "$.placements[2].id", "placement", null, 2),
                (MapDocumentRefusal.SchemaValueRequired, "$.spawns[0].archetypeId", "spawn", "npc", 0),
                (MapDocumentRefusal.DocumentTileOwnershipMismatch, "$.spawns[0]", "spawn", "npc", 0),
                (MapDocumentRefusal.IdentityDuplicate, "$.spawns[1].id", "spawn", "npc", 1),
                (MapDocumentRefusal.SchemaValueRequired, "$.playerSpawns[0].id", "player spawn", "", 0),
                (MapDocumentRefusal.IdentityDuplicate, "$.playerSpawns[2].id", "player spawn", "start", 2),
                (MapDocumentRefusal.DocumentTileOwnershipMismatch, "$.playerSpawns[2]", "player spawn", "start", 2),
                (MapDocumentRefusal.DocumentTileOwnershipMismatch, "$.sculpt[0]", "sculpt tile", null, 0),
                (MapDocumentRefusal.IdentityDuplicate, "$.sculpt[1]", "sculpt tile", null, 1),
                (MapDocumentRefusal.DocumentTileOwnershipMismatch, "$.sculpt[1]", "sculpt tile", null, 1),
            ];
            Assert.Equal(expected, findings.Select(f => (f.Reason, f.FieldPath!, f.SubjectKind!, f.EntityId, f.Index!.Value)));
            Assert.Equal(expected[0].Reason, error.Reason);
            Assert.Equal(expected[0].Path, error.FieldPath);
            Assert.All(findings, f =>
            {
                Assert.Equal(directory, f.SourceName);
                Assert.Equal(Path.GetFileName(path), f.Path);
                Assert.Equal(coord, f.Tile);
                Assert.Equal(f.SubjectKind == "placement" ? f.EntityId : null, f.PlacementId);
            });
            Assert.Equal(-1d, findings[1].ActualNumber);
            Assert.Equal(0d, findings[1].MinimumNumber);
            Assert.Equal(17d, findings[2].PositionX);
            Assert.Equal(-1d, findings[6].PositionZ);
            Assert.Equal(32d, findings[11].PositionX);
            Assert.Equal(new MapTileCoord(2, 0), findings[12].SculptTile);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
