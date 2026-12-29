using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Interop;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_map_digest_kind;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapReaderTests
{
    public static TheoryData<string> Maps => ["cave", "river", "rooms", "shore", "stacked"];

    [NativeTheory]
    [MemberData(nameof(Maps))]
    public void APublicMapReadsNativelyAsItReadsManaged(string map)
    {
        string whole = MapPageTrace.Fixture("maps/" + map + "/whole.json"), folder = MapPageTrace.Fixture("maps/" + map + "/tiled");
        MapDocument document = MapDocumentFile.Load(whole), tiled = MapDocumentFile.LoadTiled(folder);
        MapAssetClosure assets = MapScenesStorage.ReadAssets(MapPageTrace.Fixture("maps/" + map), document);
        var captured = MapDocumentSurfaceSource.Capture(document);
        var stored = MapStoredSurfaceSource.Open(folder);
        string identity = MapAuthoredIdentityV2.Compute(document, assets, MapScenesBuilder.Options);

        using (var reader = MapReader.OpenFile(whole)) Same(reader, document, captured.SnapshotId, captured.RootSha256);
        using (var reader = MapReader.OpenBytes(File.ReadAllBytes(whole))) Same(reader, document, captured.SnapshotId, captured.RootSha256);
        using (var reader = MapReader.OpenFolder(folder)) Same(reader, tiled, stored.SnapshotId, stored.RootSha256);

        void Same(MapReader reader, MapDocument managed, string snapshot, string root)
        {
            using MapReaderLease lease = reader.Lease();
            var facts = lease.Facts();
            Assert.Equal(lease.Generation, facts.generation);
            Assert.Equal(managed.FormatVersion, (int)facts.version);
            Assert.Equal(managed.Tiles?.SchemeVersion ?? 1, (int)facts.scheme_version);
            Assert.Equal(managed.TerrainOverrides?.CellSize ?? MapTerrainOverrides.DefaultCellSize, facts.sculpt_cell_size);
            Assert.Equal(managed.Tiles?.Surfaces?.Directory.Count ?? 0, (int)facts.directory_pages);
            Assert.Equal(snapshot, (facts.one_file == 1 ? "doc:" : "manifest:") + Convert.ToHexStringLower(facts.snapshot.bytes));
            Assert.Equal((managed.Surfaces.Refs.Count, managed.TileSize), ((int)facts.surfaces, facts.tile_size));
            Assert.Equal(facts.one_file == 1 ? managed.Surfaces.Patches.Count : 0, (int)facts.patches);
            Assert.Equal(managed.Tiles?.Entries.Select(e => e with { Loaded = false }) ?? [], lease.Tiles());
            Assert.Equal(MapDocumentHash.OfManifest(managed), lease.Digest(KHAOZ_MAP_DIGEST_MANIFEST));
            Assert.Equal(root, lease.Digest(KHAOZ_MAP_DIGEST_ROOT));
            Assert.Equal(MapDocumentHash.OfWorld(managed), lease.Digest(KHAOZ_MAP_DIGEST_WORLD));
            Assert.Equal(identity, lease.Identity(assets.Hash, MapScenesBuilder.Options));
        }
    }

    [NativeFact]
    public void ManifestFactsUseTheStoredVersionAndSculptCellSize()
    {
        string folder = Directory.CreateTempSubdirectory("map-reader-facts-").FullName;
        try
        {
            string source = MapPageTrace.Fixture("maps/shore/tiled");
            MapSurfaceSessionFolder.Restore(folder, MapSurfaceSessionFolder.Snapshot(source));
            string manifestPath = Path.Combine(folder, "map.json");
            JsonObject manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
            manifest["schemeVersion"] = 7;
            manifest["sculptCellSize"] = 0.25;
            File.WriteAllText(manifestPath, manifest.ToJsonString());
            MapDocument managed = MapTiledFile.ReadManifest(folder, new(), out var index);
            using var reader = MapReader.OpenFolder(folder);
            using var lease = reader.Lease();
            var facts = lease.Facts();
            Assert.Equal(managed.FormatVersion, (int)facts.version);
            Assert.Equal(index.SchemeVersion, (int)facts.scheme_version);
            Assert.Equal(managed.TerrainOverrides!.CellSize, facts.sculpt_cell_size);
            Assert.Equal(index.Surfaces!.Directory.Count, (int)facts.directory_pages);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [NativeFact]
    public void ARefusalComesBackWithEverythingThatTheManagedReaderNames()
    {
        string work = Directory.CreateTempSubdirectory("map-reader-").FullName;
        try
        {
            string source = MapPageTrace.Fixture("maps/shore"), folder = Path.Combine(work, "shore");
            var files = MapSurfaceSessionFolder.Snapshot(Path.Combine(source, "tiled"));
            MapAssetClosure assets = MapScenesStorage.ReadAssets(source, MapDocumentFile.Load(Path.Combine(source, "whole.json")));
            MapSurfaceSessionFolder.Restore(folder, files);
            // A missing, a changed and a cut file of each kind: directory, index, patch and tile.
            foreach (char kind in "dipt")
                foreach (char operation in "mbt")
                {
                    MapSurfaceSessionFolder.Damage(folder, FormattableString.Invariant($"{operation}{kind}0~7"));
                    SameIdentityRefusal();
                    MapSurfaceSessionFolder.Restore(folder, files);
                }
            NameATileWithTwoFaults(folder);
            Assert.Equal(2, SameIdentityRefusal().Findings!.Count);
            MapSurfaceSessionFolder.Restore(folder, files);

            MapDocumentException SameIdentityRefusal()
            {
                var managed = Assert.Throws<MapDocumentException>(() =>
                    MapAuthoredIdentityV2.Compute(MapStoredSurfaceSource.Open(folder), assets, MapScenesBuilder.Options));
                using var reader = MapReader.OpenFolder(folder);
                using var lease = reader.Lease();
                var native = Assert.Throws<MapDocumentException>(() => lease.Identity(assets.Hash, MapScenesBuilder.Options));
                Same(managed, native);
                return native;
            }

            string manifestPath = Path.Combine(folder, "map.json");
            string manifest = File.ReadAllText(manifestPath);
            foreach (string damaged in new[]
            {
                "[]",
                Changed("surfaceStorage", null),
                Changed("tiles", new JsonArray((JsonNode?)null)),
                Changed("sculptCellSize", JsonValue.Create(-1)),
            })
            {
                File.WriteAllText(manifestPath, damaged);
                SameManifestRefusal(folder);
            }
            File.Delete(manifestPath);
            Directory.CreateDirectory(manifestPath);
            SameManifestRefusal(folder);
            Directory.Delete(manifestPath);
            SameManifestRefusal(folder + "\0");
            Assert.Throws<ArgumentException>(() => MapReader.OpenFolder(" "));
            Assert.Throws<ArgumentException>(() => MapReader.OpenFile(" "));

            string Changed(string field, JsonNode? value)
            {
                JsonObject root = JsonNode.Parse(manifest)!.AsObject();
                root[field] = value;
                return root.ToJsonString();
            }

            static void SameManifestRefusal(string directory) =>
                Same(Assert.Throws<MapDocumentException>(() => MapStoredSurfaceSource.Open(directory)),
                    Assert.Throws<MapDocumentException>(() => MapReader.OpenFolder(directory)));

            string missing = Path.Combine(work, "not-there");
            Same(Assert.Throws<MapDocumentException>(() => MapStoredSurfaceSource.Open(missing)),
                Assert.Throws<MapDocumentException>(() => MapReader.OpenFolder(missing)));
        }
        finally { Directory.Delete(work, recursive: true); }

        static void Same(MapDocumentException managed, MapDocumentException native)
        {
            Assert.Equal(MapRefusalRow.Of(managed), MapRefusalRow.Of(native));
            Assert.Equal(managed.Findings?.Select(MapRefusalRow.Of) ?? [], native.Findings?.Select(MapRefusalRow.Of) ?? []);
        }
    }

    [NativeTheory]
    [InlineData("foliage", "shore")]
    [InlineData("prefabs", "rooms")]
    public void SectionRefusalsKeepTheSourceContextTheirReaderProvides(string member, string map)
    {
        string folder = Directory.CreateTempSubdirectory("map-section-refusal-").FullName;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(MapPageTrace.Fixture($"maps/{map}/tiled/map.json")))!.AsObject();
            if (member == "foliage") root["foliage"]!["unexpected"] = true;
            else root["prefabs"]!["instances"]![0]!["transform"]!["position"]!["x"] = new JsonArray((JsonNode?)null);
            File.WriteAllText(Path.Combine(folder, "map.json"), root.ToJsonString());

            var managed = Assert.Throws<MapDocumentException>(() => MapStoredSurfaceSource.Open(folder));
            var native = Assert.Throws<MapDocumentException>(() => MapReader.OpenFolder(folder));
            Assert.Null(managed.SourceName);
            Assert.Null(managed.Path);
            Assert.Equal(MapRefusalRow.Of(managed), MapRefusalRow.Of(native));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    // Three placements with one id, in a file that has the hash of its content, so only the check of its rows refuses it.
    static void NameATileWithTwoFaults(string folder)
    {
        MapTileEntry entry = MapDocumentFile.LoadTiled(folder).Tiles!.Entries.Single(e => e.Coord == default);
        JsonNode tile = JsonNode.Parse(File.ReadAllText(MapTileFile.PathOf(folder, entry.Coord, entry.Hash)))!;
        JsonArray rows = tile["placements"]!.AsArray();
        JsonNode third = rows[1]!.DeepClone();
        third.AsObject().Remove("numericId");
        rows.Add(third);
        foreach (JsonNode? row in rows) row!["id"] = "door";
        string text = tile.ToJsonString(), hash = MapDocumentHash.OfLists(
            MapTileFile.Parse(text, "tile", entry.Coord, entry.Hash, MapDocRegistry.CreateDefault()).Lists, MapDocRegistry.CreateDefault());
        File.WriteAllText(MapTileFile.PathOf(folder, entry.Coord, hash), text);
        string manifest = Path.Combine(folder, "map.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(entry.Hash, hash, StringComparison.Ordinal));
    }

    [NativeFact]
    public void ALeaseReadsOnAfterItsMapIsClosedAndNotAfterItsOwnEnd()
    {
        byte[] bytes = File.ReadAllBytes(MapPageTrace.Fixture("maps/stacked/whole.json"));
        var reader = MapReader.OpenBytes(bytes);
        MapReaderLease first = reader.Lease();
        using MapReaderLease second = reader.Reload();
        Assert.Equal(first.Generation, second.Generation);
        reader.Dispose();
        reader.Dispose();
        Assert.Throws<ObjectDisposedException>(reader.Lease);
        Assert.Equal(first.Generation, first.Facts().generation);
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.Facts());
        Assert.Equal(second.Generation, second.Facts().generation);
    }

    [Fact]
    public void EveryFieldOfANativeRefusalHasItsPlace()
    {
        string[] lines = File.ReadAllLines(MapPageTrace.Fixture("refusal-record.tsv"));
        MapDocumentFinding finding = MapRefusalRecord.Read(Convert.FromHexString(lines[0]));
        Assert.Equal(lines[1], MapRefusalRow.Of(finding));
    }

    [Fact]
    public void ARefusalThatNativeMemoryCannotHoldIsNotAMissingRecord()
    {
        Assert.Throws<InsufficientMemoryException>(() => MapReaderRefusal.RequireRecord((int)KHAOZ_ERROR_OUT_OF_MEMORY, 0));
        Assert.Throws<InvalidOperationException>(() => MapReaderRefusal.RequireRecord((int)KHAOZ_OK, 0));
    }
}
