using System;
using System.IO;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Storage;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapTileCodecTests
{
    [Theory]
    [InlineData("short")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/")]
    public void Pinned_tile_refuses_an_invalid_hash_before_admitting_a_path(string hash)
    {
        string directory = Path.Combine(Path.GetTempPath(), "khaoz-map-pinned-tile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string manifest = """
                {"formatVersion":9,"id":"test","bounds":{"minX":-2,"minZ":-2,"maxX":2,"maxZ":2},
                "schemeVersion":1,"tileSize":17,"sculptCellSize":0.5,"tiles":[{"x":-17,"z":-16,"hash":"
                """ + hash + "\"}]}";
            File.WriteAllText(Path.Combine(directory, "map.json"), manifest);
            MapStoredSurfaceSource source = MapStoredSurfaceSource.Open(directory);
            MapAssetClosure closure = MapAssetClosure.Load([], new MapDirectoryAssetSource(directory));

            var error = Assert.Throws<MapDocumentException>(() => source.IdentityContentDigest(closure));

            Assert.Equal(MapDocumentRefusal.PinnedContentUnavailable, error.Reason);
            Assert.Equal(MapPatchStatus.Corrupt, error.PatchStatus);
            Assert.Equal(new MapTileCoord(-17, -16), error.Tile);
            Assert.Equal(hash, error.ExpectedHash);
            Assert.Equal("tile", error.SubjectKind);
            Assert.Null(error.Path);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
    [Fact]
    public void Pinned_read_wraps_unreadable_DTO_text_as_unavailable()
    {
        string directory = Path.Combine(Path.GetTempPath(), "khaoz-map-unreadable-tile-" + Guid.NewGuid().ToString("N"));
        var coord = new MapTileCoord(-1, -1);
        string hash = new('a', 64);
        Directory.CreateDirectory(MapTileFile.ShardPath(directory, coord));
        try
        {
            string manifest = """
                {"formatVersion":9,"id":"test","bounds":{"minX":-20,"minZ":-20,"maxX":20,"maxZ":20},
                "schemeVersion":1,"tileSize":17,"sculptCellSize":0.5,"tiles":[{"x":-1,"z":-1,"hash":"
                """ + hash + "\"}]}";
            File.WriteAllText(Path.Combine(directory, "map.json"), manifest);
            File.WriteAllText(MapTileFile.PathOf(directory, coord, hash), """{"placements":[{"numericId":"\uD800"}]}""");
            MapStoredSurfaceSource source = MapStoredSurfaceSource.Open(directory);
            MapAssetClosure closure = MapAssetClosure.Load([], new MapDirectoryAssetSource(directory));

            var error = Assert.Throws<MapDocumentException>(() => source.IdentityContentDigest(closure));

            Assert.Equal(MapDocumentRefusal.PinnedContentUnavailable, error.Reason);
            Assert.Equal(MapPatchStatus.Corrupt, error.PatchStatus);
            Assert.Equal(coord, error.Tile);
            Assert.Equal(hash, error.ExpectedHash);
            Assert.Equal("tile", error.SubjectKind);
            Assert.Null(error.FieldPath);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

}
