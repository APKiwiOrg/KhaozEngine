using System;
using System.IO;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Storage;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapTileCodecTests
{
    [Fact]
    public void Checked_tile_hashes_are_opt_in_while_pinned_tiles_always_verify()
    {
        string directory = Path.Combine(Path.GetTempPath(), "khaoz-map-hash-choice-" + Guid.NewGuid().ToString("N"));
        var coord = new MapTileCoord(-1, 0);
        string stale = new('a', 64);
        Directory.CreateDirectory(MapTileFile.ShardPath(directory, coord));
        try
        {
            File.WriteAllText(Path.Combine(directory, "map.json"), """
                {"formatVersion":9,"id":"test","bounds":{"minX":-20,"minZ":-20,"maxX":20,"maxZ":20},
                "schemeVersion":1,"tileSize":17,"sculptCellSize":0.5,"tiles":[{"x":-1,"z":0,"hash":"
                """ + stale + "\"}]}");
            File.WriteAllText(MapTileFile.PathOf(directory, coord, stale), """{"spawns":[{"id":"changed","archetypeId":"npc","x":-1}]}""");

            var accepted = MapTileFile.Read(directory, coord, stale, new(), 17, 0.5f);
            var checkedError = Assert.Throws<MapDocumentException>(() =>
                MapTileFile.Read(directory, coord, stale, new() { VerifyTileHashes = true }, 17, 0.5f));
            var dotted = Assert.Throws<MapDocumentException>(() =>
                MapTileFile.Read(directory + "/absent/..", coord, stale, new() { VerifyTileHashes = true }, 17, 0.5f));
            var closure = MapAssetClosure.Load([], new MapDirectoryAssetSource(directory));
            var pinnedError = Assert.Throws<MapDocumentException>(() => MapStoredSurfaceSource.Open(directory).IdentityContentDigest(closure));

            Assert.Equal("changed", Assert.Single(accepted.Spawns).Id);
            Assert.Equal(MapDocumentRefusal.DigestMismatch, checkedError.Reason);
            Assert.Equal("tile lists", checkedError.DigestKind);
            Assert.Equal(MapDocumentRefusal.DigestMismatch, dotted.Reason);
            Assert.Contains("/absent/..", dotted.Path);
            Assert.Equal(MapDocumentRefusal.DigestMismatch, pinnedError.Reason);
            Assert.Equal("tile content", pinnedError.DigestKind);
            Assert.Equal(stale, pinnedError.ExpectedHash);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Pinned_content_and_identity_retain_ordered_unwrapped_findings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "khaoz-map-pinned-findings-" + Guid.NewGuid().ToString("N"));
        var coord = new MapTileCoord(1, 0);
        const string tile = """{"spawns":[{"id":"n","archetypeId":"npc","x":1}],"playerSpawns":[{"id":"p","z":-1}]}""";
        var parsed = MapTileFile.Parse(tile, directory, coord, new string('a', 64), Registry);
        string hash = MapDocumentHash.OfLists(parsed.Lists, Registry);
        Directory.CreateDirectory(MapTileFile.ShardPath(directory, coord));
        try
        {
            File.WriteAllText(Path.Combine(directory, "map.json"), """
                {"formatVersion":9,"id":"test","bounds":{"minX":-20,"minZ":-20,"maxX":30,"maxZ":20},
                "playableBounds":{"minX":-20,"minZ":-20,"maxX":30,"maxZ":20},
                "resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"supportRecipe":"AuthoredBindingsV2",
                "schemeVersion":1,"tileSize":17,"sculptCellSize":0.5,"tiles":[{"x":1,"z":0,"hash":"
                """ + hash + "\"}]}");
            File.WriteAllText(MapTileFile.PathOf(directory, coord, hash), tile);
            var source = MapStoredSurfaceSource.Open(directory);
            var closure = MapAssetClosure.Load([], new MapDirectoryAssetSource(directory));

            var content = Assert.Throws<MapDocumentException>(() => source.IdentityContentDigest(closure));
            var identity = Assert.Throws<MapDocumentException>(() => MapAuthoredIdentityV2.Compute(source, closure, IdentityOptions));

            foreach (var refusal in new[] { content, identity })
            {
                Assert.Equal(MapDocumentRefusal.DocumentTileOwnershipMismatch, refusal.Reason);
                Assert.Equal(MapPatchStatus.Corrupt, refusal.PatchStatus);
                Assert.Equal(hash, refusal.ExpectedHash);
                Assert.Equal("$.spawns[0]", refusal.FieldPath);
                Assert.Collection(refusal.Findings!,
                    first =>
                    {
                        Assert.Equal("$.spawns[0]", first.FieldPath);
                        Assert.Equal(1.0, first.PositionX);
                        Assert.Null(first.PatchStatus);
                    },
                    second =>
                    {
                        Assert.Equal("$.playerSpawns[0]", second.FieldPath);
                        Assert.Equal(-1.0, second.PositionZ);
                        Assert.Equal("pinned tile", second.SourceName);
                        Assert.Null(second.ExpectedHash);
                    });
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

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
