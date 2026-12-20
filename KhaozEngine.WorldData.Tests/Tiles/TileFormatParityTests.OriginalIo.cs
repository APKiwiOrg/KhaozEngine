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
        var copy = reader.Materialize(fixture.Directory).Source;
        Assert.Equal(new[] { 0, 2, 1 }, copy.Document.Regions.Keys.Select(key => key.Rx));
        Assert.Empty(copy.Document.UnloadedRegionHashes);
    }

    [NativeFact]
    public void DuplicateOwnerWinsBeforeBrokenThirdCatalog()
    {
        var command = Case(6202);
        TileOracleTests.CheckPending(command);
        using var directory = new ManifestFile("""{"formatVersion":1,"id":"catalogs"}"""u8.ToArray());
        using var reader = TileOriginalReader.Read(directory.Directory, null);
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
        Assert.Null(reader.Catalog);
        Assert.Empty(TileOriginalCatalogReader.Load(reader, []).Materials);
        var held = TileOriginalCatalogReader.Load(reader, [a]);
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
            var refused = Assert.Throws<TileWorldException>(() => TileOriginalCatalogReader.Load(reader, paths));
            Assert.Equal((expected.Reason, expected.SourceName, expected.FirstSourceName, expected.MaterialId, expected.MaterialName),
                (refused.Reason, refused.SourceName, refused.FirstSourceName, refused.MaterialId, refused.MaterialName));
            Assert.Same(held, reader.Catalog);
            Assert.Equal(TileWorldHash.OfCatalogs(held), TileWorldHash.OfCatalogs(reader.Materialize(directory.Directory).Catalog!));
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
        var io = Assert.Throws<TileWorldException>(() => TileOriginalCatalogReader.Load(reader, [a, b, third]));
        Assert.Equal((missing.Reason, missing.SourceName), (io.Reason, io.SourceName));
        Assert.IsType<FileNotFoundException>(io.InnerException);
        Assert.Same(held, reader.Catalog);
        Assert.Empty(TileOriginalCatalogReader.Load(reader, []).Archetypes);
        Assert.NotSame(held, reader.Catalog);
    }

    [NativeFact]
    public void StreamingSourceAndCatalogSurviveInputRemovalAndRegionReplay()
    {
        using var inventory = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(TileOracleRunner.FixtureRoot, "inventory.json")));
        var readback = inventory.RootElement.GetProperty("originalReadback");
        Assert.Equal(CatalogReadbackSteps().Select(row => (uint)row[0]),
            readback.GetProperty("catalogSteps").EnumerateArray().Select(id => id.GetUInt32()));
        Assert.Equal(new uint[] { 4001, 5105, 6201, 6205 },
            readback.GetProperty("materializationSteps").EnumerateArray().Select(id => id.GetUInt32()));
        var command = Case(5105);
        TileOracleTests.CheckPending(command);
        int end = 4 + (int)command.Word(0);
        var manifest = JsonNode.Parse(command.Payload[4..end])!;
        var other = new RegionCoord(1, 0);
        byte[] second = """{"rx":1,"planes":[null]}"""u8.ToArray();
        string hash = TileOracleRunner.Hash(second);
        manifest["regions"]!.AsArray().Add(new JsonObject { ["rx"] = 1, ["hash"] = hash });
        using var files = new ManifestFile(JsonSerializer.SerializeToUtf8Bytes(manifest));
        using var destination = new ManifestFile([]);
        Directory.CreateDirectory(Path.Combine(files.Directory, TileWorldFile.RegionsDirectoryName));
        string body = TileWorldFile.RegionPath(files.Directory, default);
        File.WriteAllBytes(body, command.Payload[end..]);
        var catalogs = Case(6201);
        int split = 5 + (int)catalogs.Word(0);
        string a = Path.Combine(files.Directory, "a"), b = Path.Combine(files.Directory, "b");
        File.WriteAllBytes(a, catalogs.Payload[5..split]);
        File.WriteAllBytes(b, catalogs.Payload[split..]);
        var control = TileWorldSource.Open(files.Directory);
        control.EnsureLoaded(default(RegionCoord));
        var originals = TileWorldCatalogs.Load([a, b]);
        using var reader = TileOriginalReader.Read(files.Directory, null);
        var selection = TileOriginalCatalogReader.Load(reader, [a, b]);
        File.Delete(files.Path);
        File.Delete(a);
        File.Delete(b);
        var detached = Assert.IsType<TileRegion>(reader.EnsureLoaded(default));
        File.Delete(body);
        Assert.Same(selection, reader.Catalog);
        detached.Objects.Clear();
        selection.Archetype("A")!.Name = "edited";
        var (source, copied) = reader.Materialize(destination.Directory);
        var catalog = Assert.IsType<TileWorldCatalogs>(copied);
        Assert.Equal(a, catalog.MaterialSource(9));
        Assert.Equal(b, catalog.ArchetypeSource("A"));
        Assert.Equal("Gate", catalog.Archetype("A")!.Name);
        var doc = source.Document;
        Assert.Same(source, doc.Source);
        Assert.Equal(destination.Directory, source.Directory);
        Assert.Equal(control.KnownRegions, source.KnownRegions);
        Assert.Equal(control.Document.CatalogPaths, doc.CatalogPaths);
        Assert.Equal(control.Document.NextObjectId, doc.NextObjectId);
        Assert.Equal(new[] { other }, doc.UnloadedRegionHashes.Keys);
        Assert.Equal(hash, doc.UnloadedRegionHashes[other]);
        var resident = Assert.IsType<TileRegion>(doc.GetRegion(default));
        Assert.Same(resident, source.EnsureLoaded(default(RegionCoord)));
        Assert.Same(Assert.Single(resident.Objects), doc.FindObject(7));
        var marker = Assert.IsType<TileMarker>(source.FindMarker("start"));
        marker.Tags!.Clear();
        marker.X = 0;
        Assert.Equal("home", Assert.Single(source.FindMarker("start")!.Tags!));
        Assert.Equal(4, source.FindMarker("start")!.X);
        Assert.Equal("home", Assert.Single(Assert.Single(resident.Markers).Tags!));
        Assert.Null(source.FindMarker("Start"));
        Assert.Empty(TileWorldValidator.Validate(doc, catalog));
        string expected = TileWorldHash.OfWorldAndCatalogs(control.Document, originals);
        Assert.Equal(expected, TileWorldHash.OfWorldAndCatalogs(doc, catalog));

        File.Delete(destination.Path);
        Directory.CreateDirectory(Path.Combine(destination.Directory, TileWorldFile.RegionsDirectoryName));
        File.WriteAllBytes(TileWorldFile.RegionPath(destination.Directory, other), second);
        TileWorldFile.Save(doc, destination.Directory, force: true);
        Assert.True(source.Unload(default));
        Assert.Null(doc.FindObject(7));
        var reloaded = Assert.IsType<TileRegion>(source.EnsureLoaded(default(RegionCoord)));
        Assert.NotSame(resident, reloaded);
        Assert.Same(Assert.Single(reloaded.Objects), doc.FindObject(7));
        Assert.Equal(expected, TileWorldHash.OfWorldAndCatalogs(doc, catalog));
        var reopened = TileWorldSource.Open(destination.Directory);
        Assert.NotNull(reopened.EnsureLoaded(default(RegionCoord)));
        Assert.Equal(expected, TileWorldHash.OfWorldAndCatalogs(reopened.Document, catalog));
        Assert.NotNull(reopened.EnsureLoaded(other));
    }
}
