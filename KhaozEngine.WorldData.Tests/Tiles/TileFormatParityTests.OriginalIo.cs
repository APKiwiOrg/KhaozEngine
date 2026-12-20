using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TileFormatParityTests
{
    [NativeFact]
    public void ReuseAndMissPrecedeFileIoAndFailedLoadKeepsThePublishedBody()
    {
        var command = Case(5001);
        int end = 4 + (int)command.Word(0);
        var manifest = JsonNode.Parse(command.Payload[4..end])!;
        byte[] second = """{"rx":2,"planes":[null,null,null]}"""u8.ToArray();
        manifest["regions"]!.AsArray().Add(new JsonObject { ["rx"] = 2, ["hash"] = TileOracleRunner.Hash(second) });
        manifest["catalogPaths"] = new JsonArray("unavailable.json");
        using var fixture = new ManifestFile(JsonSerializer.SerializeToUtf8Bytes(manifest));
        var key = new RegionCoord(-1, 0);
        string path = TileWorldFile.RegionPath(fixture.Directory, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, command.Payload[end..]);
        using var reader = TileOriginalReader.Read(fixture.Directory, null);
        var loadFailure = Assert.Throws<TileWorldException>(reader.LoadAll);
        Assert.Equal(TileWorldRefusal.RegionReadFailed, loadFailure.Reason);
        Assert.Equal(new RegionCoord(2, 0), loadFailure.Region);
        Assert.Equal(TileWorldFile.RegionPath(fixture.Directory, new(2, 0)), loadFailure.SourceName);
        Assert.IsType<FileNotFoundException>(loadFailure.InnerException);
        Assert.Equal(new[] { false, false }, reader.CopyManifest().Loaded);
        var first = Assert.IsType<TileRegion>(reader.EnsureLoaded(key));
        File.Delete(path);
        Assert.Same(first, reader.EnsureLoaded(key));
        Assert.Null(reader.EnsureLoaded(default));
        var missing = new RegionCoord(2, 0);
        var failure = Assert.Throws<TileWorldException>(() => reader.EnsureLoaded(missing));
        Assert.Equal(TileWorldRefusal.RegionReadFailed, failure.Reason);
        Assert.Equal(TileWorldFile.RegionPath(fixture.Directory, missing), failure.SourceName);
        Assert.Equal(missing, failure.Region);
        Assert.IsType<FileNotFoundException>(failure.InnerException);
        Assert.Equal(new[] { true, false }, reader.CopyManifest().Loaded);
        var held = reader.CopyRegion(key);
        first.Planes[0].Heights![0] = 0;
        File.WriteAllBytes(TileWorldFile.RegionPath(fixture.Directory, missing), second);
        reader.LoadAll();
        Assert.Equal(new[] { true, true }, reader.CopyManifest().Loaded);
        Assert.Equal(held.Revision, reader.CopyRegion(key).Revision);
        Assert.True(held.Revision < reader.CopyRegion(missing).Revision);
        Assert.Same(first, reader.EnsureLoaded(key));
        Assert.Equal((short)0, first.Planes[0].Heights![0]);
        Assert.Equal(short.MinValue, reader.CopyRegion(key).Region.Planes[0].Heights![0]);
        Assert.Empty(reader.Header.Markers);
    }

    [NativeFact]
    public void FailedReadbackStaysUnloadedAfterAnotherRegionPublishes()
    {
        using var fixture = new ManifestFile([]);
        Directory.CreateDirectory(Path.Combine(fixture.Directory, TileWorldFile.RegionsDirectoryName));
        var manifest = new TileWorldManifest { FormatVersion = 1, Id = "world", PlaneCount = 1 };
        foreach (int rx in new[] { 0, 1, 2 })
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { rx, planes = new object?[] { null } });
            manifest.Regions.Add(new() { Rx = rx, Hash = TileOracleRunner.Hash(bytes) });
            File.WriteAllBytes(TileWorldFile.RegionPath(fixture.Directory, new(rx, 0)), bytes);
        }
        File.WriteAllBytes(fixture.Path, JsonSerializer.SerializeToUtf8Bytes(manifest, TileWorldJson.Manifest));
        using var reader = TileOriginalReader.Read(fixture.Directory, null);
        var held = Assert.IsType<TileRegion>(reader.EnsureLoaded(default));
        File.Delete(fixture.Path);
        File.Delete(TileWorldFile.RegionPath(fixture.Directory, default));
        var failure = Assert.Throws<OriginalOperationFailure>(() => reader.LoadWithShortReadbackForTests(new(1, 0)));
        Assert.Equal(khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY, failure.Status);
        Assert.Null(failure.Family);
        Assert.Null(failure.Reason);
        Assert.Equal(new[] { true, false, false }, reader.CopyManifest().Loaded);
        Assert.NotNull(reader.EnsureLoaded(new(2, 0)));
        Assert.Equal(new[] { true, false, true }, reader.CopyManifest().Loaded);
        Assert.Same(held, reader.EnsureLoaded(default));
        Assert.NotNull(reader.EnsureLoaded(new(1, 0)));
        Assert.Equal(new[] { true, true, true }, reader.CopyManifest().Loaded);
    }

    [NativeFact]
    public void DuplicateOwnerWinsBeforeBrokenThirdCatalog()
    {
        var command = Case(6202);
        TileOracleTests.CheckPending(command);
        using var directory = new ManifestFile([]);
        int split = 5 + (int)command.Word(0);
        string a = Path.Combine(directory.Directory, CatalogOracle.A);
        string b = Path.Combine(directory.Directory, CatalogOracle.B);
        var root = TileOracleRunner.FixtureRoot;
        using var inventory = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "inventory.json")));
        var merge = inventory.RootElement.GetProperty("originalReadback").GetProperty("orderedFileMerge");
        string third = Path.Combine(root, "format1", merge.GetProperty("third").GetString()!);
        Assert.Equal(command.Step, merge.GetProperty("duplicateStep").GetUInt32());
        Assert.Equal(ReadbackSteps().Select(row => (uint)row[0]),
            inventory.RootElement.GetProperty("originalReadback").GetProperty("steps").EnumerateArray().Select(id => id.GetUInt32()));
        Assert.Equal(merge.GetProperty("sha256").GetString(), TileOracleRunner.Hash(File.ReadAllBytes(third)));
        Assert.Equal(TileWorldRefusal.CatalogJsonMalformed,
            Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Load([third])).Reason);
        File.WriteAllBytes(a, command.Payload[5..split]);
        File.WriteAllBytes(b, command.Payload[split..]);
        var expected = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Load([a, b, third]));
        void CheckDuplicate(string last)
        {
            string[] paths = [a, b, last];
            var merged = new TileWorldCatalogs();
            var actual = Assert.Throws<TileWorldException>(() => TileOriginalReader.LoadSources(paths, (index, path, json) =>
            {
                Assert.Equal(paths[index], path);
                merged = TileWorldCatalogs.Merge(merged, TileWorldCatalogs.LoadJson(json, path));
            }));
            Assert.Equal(TileWorldRefusal.CatalogMaterialDuplicate, actual.Reason);
            Assert.Equal((expected.Reason, expected.SourceName, expected.FirstSourceName, expected.MaterialId, expected.MaterialName),
                (actual.Reason, actual.SourceName, actual.FirstSourceName, actual.MaterialId, actual.MaterialName));
        }
        CheckDuplicate(third);
        CheckDuplicate(Path.Combine(directory.Directory, "missing-c.json"));
        File.Delete(b);
        var missing = Assert.Throws<TileWorldException>(() =>
            TileOriginalReader.LoadSources([b, third], (_, path, json) => TileWorldCatalogs.LoadJson(json, path)));
        Assert.Equal(TileWorldRefusal.CatalogReadFailed, missing.Reason);
        Assert.Equal(b, missing.SourceName);
        Assert.IsType<FileNotFoundException>(missing.InnerException);
    }
}
