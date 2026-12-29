using System;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapTileCodecTests
{
    [Fact]
    public void World_composition_refuses_the_first_unordered_pair()
    {
        MapTileEntry[] rows = [new(new(4, -3), "first", false), new(new(-1, 2), "second", false)];
        Assert.Equal("9a4625535f92147623d32ffaa706b4c782d79c7d1f32fbdae7fa14428fa71267", MapDocumentHash.Compose("root", rows));

        Array.Reverse(rows);
        var error = Assert.Throws<MapDocumentException>(() => MapDocumentHash.Compose("root", rows));
        Assert.Equal(MapDocumentRefusal.OrderInvalid, error.Reason);
        Assert.Equal(new MapTileCoord(-1, 2), error.PreviousTile);
        Assert.Equal(new MapTileCoord(4, -3), error.Tile);
    }

    [Fact]
    public void World_hash_agrees_for_embedded_content_and_the_pinned_manifest()
    {
        string body = """
            {"formatVersion":9,"id":"example","tileSize":17,
              "bounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},
              "placements":[{"id":"p","kind":"kit","x":-1}],
              "spawns":[{"id":"npc","archetypeId":"kit","x":17}],
              "playerSpawns":[{"id":"start","z":-1}],
              "terrainOverrides":{"cellSize":0.5,"tiles":[{"tileX":-1,"tileZ":0,"deltas":[-0
            """ + string.Concat(Enumerable.Repeat(",0", 1023)) + "]}]}}";
        var map = MapDocumentFile.LoadText(body);
        string directory = Path.Combine(Path.GetTempPath(), "khaoz-map-world-hash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            MapDocumentFile.SaveTiled(map, directory);
            var manifest = MapTiledFile.ReadManifest(directory, new MapDocumentLoadOptions(), out var index);
            manifest.Tiles = index;
            Assert.Equal(new[] { new MapTileCoord(0, -1), new MapTileCoord(-1, 0), new MapTileCoord(1, 0) },
                index.Entries.Select(tile => tile.Coord));
            Assert.Equal(MapDocumentHash.OfWorld(MapDocumentFile.LoadText(body)), MapDocumentHash.OfWorld(manifest));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
