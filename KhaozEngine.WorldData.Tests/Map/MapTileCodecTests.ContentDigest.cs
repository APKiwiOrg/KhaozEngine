using System;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Identity;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapTileCodecTests
{
    [Fact]
    public void Authored_content_digest_survives_storage_and_grid_changes()
    {
        const string expected = "b9c4b1aebe2cada7804499605f8ae53f134b67f1cd9aab589799b89310d71f59";
        string body = """
            {"formatVersion":9,"id":"example","tileSize":17,
              "bounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},
              "placements":[{"id":"p","kind":"kit","x":-1,"displayName":"label"}],
              "spawns":[{"id":"npc","archetypeId":"kit","x":17}],
              "playerSpawns":[{"id":"start","z":-1}],
              "terrainOverrides":{"cellSize":0.5,"tiles":[{"tileX":-1,"tileZ":0,"deltas":[-0,1e-45
            """ + string.Concat(Enumerable.Repeat(",0", 1022)) + "]}]}}";
        var map = MapDocumentFile.LoadText(body);
        Assert.Equal(expected, MapAuthoredContentDigest.Compute(map));

        string directory = Path.Combine(Path.GetTempPath(), "khaoz-map-content-digest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            MapDocumentFile.SaveTiled(map, Path.Combine(directory, "original"));
            Assert.Equal(expected, DigestStored(Path.Combine(directory, "original")));
            var repacked = MapDocumentFile.LoadText(body);
            repacked.TileSize = 21f;
            repacked.Placements[0].DisplayName = "changed";
            MapDocumentFile.SaveTiled(repacked, Path.Combine(directory, "repacked"));
            Assert.Equal(expected, DigestStored(Path.Combine(directory, "repacked")));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    static string DigestStored(string directory)
    {
        var options = new MapDocumentLoadOptions { VerifyTileHashes = true };
        MapDocument manifest = MapTiledFile.ReadManifest(directory, options, out var index);
        var digest = new MapAuthoredContentDigest();
        foreach (var entry in index.Entries)
        {
            var tile = MapTileFile.Read(directory, entry.Coord, entry.Hash,
                options, index.TileSize, MapCanonical.SculptCellSizeOf(manifest));
            Assert.Null(digest.AddFinding(tile.Placements, tile.Spawns, tile.PlayerSpawns, tile.SculptTiles));
        }
        return digest.Finish();
    }

    [Fact]
    public void Content_digest_preserves_the_first_duplicate_kind_and_identity()
    {
        var tile = Parse("""
            {"placements":[{"id":"z","kind":"k"},{"id":"a","kind":"k"}],
             "spawns":[{"id":"npc","archetypeId":"k"}]}
            """);
        var digest = new MapAuthoredContentDigest();
        Assert.Null(digest.AddFinding(tile.Placements, tile.Spawns, tile.PlayerSpawns, tile.SculptTiles));
        var finding = digest.AddFinding(tile.Placements, tile.Spawns, tile.PlayerSpawns, tile.SculptTiles);
        Assert.NotNull(finding);
        Assert.Equal(MapDocumentRefusal.IdentityDuplicate, finding.Reason);
        Assert.Equal("placement", finding.SubjectKind);
        Assert.Equal("z", finding.EntityId);
    }
}
