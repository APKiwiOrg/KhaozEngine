using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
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
        TileOracleTests.CheckFixture(command);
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
        TileOracleTests.CheckFixture(command);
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

    internal static void CheckEngineInventory(JsonElement inventory)
    {
        var gate = inventory.GetProperty("engineFormat");
        string root = FormatFile("");
        Assert.Equal(gate.GetProperty("files").EnumerateArray().Select(name => name.GetString()),
            TileFormatTree.FilesUnder(root).Select(file => TileFormatTree.Relative(root, file)).Order(StringComparer.Ordinal));
        var families = gate.GetProperty("families").EnumerateArray().ToArray();
        Assert.NotEmpty(families);
        var commands = TileOracleRunner.FormatCases(TileOracleRunner.FixtureRoot);
        Assert.Equal(families.SelectMany(family =>
        {
            int first = family.GetProperty("first").GetInt32();
            return Enumerable.Range(first, family.GetProperty("last").GetInt32() - first + 1);
        }), commands.Select(command => (int)command.Step));
        Assert.Equal(gate.GetProperty("migrations").EnumerateArray().Select(item =>
            (item.GetProperty("step").GetUInt32(), item.GetProperty("from").GetInt32(), item.GetProperty("action").GetByte())),
            commands.Where(c => c.Opcode == TileOpcode.Migration).Select(TileOracleRunner.MigrationCase));
        var companions = inventory.GetProperty("companions").GetProperty("managed");
        foreach (var save in gate.GetProperty("saves").EnumerateArray())
            Assert.StartsWith("TileFormatParityTests.", companions.GetProperty(save.GetProperty("id").GetString()!).GetString());
        Assert.Equal(new[]
        {
            "TileWorldFileTests.Loaded_layers_keep_the_source_plane_and_layer_on_refusal(prefab=true)",
            "TilePrefabTests standalone TilePrefabFile reads and writes",
        }, gate.GetProperty("managedOnly").EnumerateArray().Select(name => name.GetString()));
    }

    [Fact]
    public Task OrdinaryCornerHeightNeedsNoNativeLibrary() =>
        NativeTestProcess.RunWithoutLibrary(typeof(TileFormatParityTests).Assembly, "tile-managed-height");

    internal static void ReadManagedHeight()
    {
        Assert.False(NativeLibrary.TryLoad("khaoz_native", typeof(TileWorldDocument).Assembly,
            DllImportSearchPath.SafeDirectories | DllImportSearchPath.AssemblyDirectory, out _));
        var doc = new TileWorldDocument { PlaneCount = 2 };
        var plane = doc.GetOrCreateRegion(default).Planes[0];
        plane.Heights = new short[TileRegion.TileCount];
        plane.Heights[0] = -123;
        Assert.Equal(-123, doc.CornerHeightCm(0, 0, 0));
        plane.Heights[0] = 51;
        Assert.Equal(51, doc.CornerHeightCm(0, 0, 0));
    }

    private static string FormatFile(string name) => Path.Combine(TileOracleRunner.FixtureRoot, "format1", name);

    private static void CopyCatalogs(string directory)
    {
        foreach (string name in new[] { CatalogOracle.A, CatalogOracle.B })
            File.Copy(FormatFile(name), Path.Combine(directory, name));
    }

    private static string CanonicalWorld(string directory)
    {
        string root = TileFormatTree.Fresh(Path.Combine(directory, "source"));
        var doc = new TileWorldDocument { Id = "canonical", PlaneCount = 3 };
        doc.CatalogPaths.AddRange(["catalog-a.json", "catalog-b.json"]);
        doc.GetOrCreateRegion(default);
        doc.GetOrCreateRegion(new(1, 0));
        doc.SetCornerHeightCm(10, 10, 0, 123);
        doc.SetUnderlay(2, 2, 0, 2);
        doc.SetOverlay(11, 11, 0, 9);
        doc.SetOverlayShape(11, 11, 0, TileOverlayShape.DiagonalHalf);
        doc.SetOverlayRotation(11, 11, 0, 3);
        doc.SetSettings(12, 12, 0, TileSettings.Indoors);
        doc.GetRegion(default)!.Planes[2].Heights = new short[TileRegion.TileCount];
        doc.SetUnderlay(70, 5, 1, 2);
        doc.AddObject("A", 3, 4, 0, 1, ["z", "a", "z"]);
        doc.AddObject("B", 65, 4, 0, 2);
        doc.SetMarker("spawn", 8, 8, 0, ["player"]);
        doc.SetMarker("dock", 65, 5, 0, ["z", "a"]);
        doc.SetFoliageLayer(new("grass", 0, -2, -3, 0.5f, 2, 1, [0, 255], 91, 0.4f, 0.7f, 1.2f,
            -0.04f, [new("A", 3), new("B", 1)], [2, 9]));
        doc.SetClearance(new("meshes", 0.25f, "waiver", [new("gate", ["z", "a"], ["b"], 0.125f)]));
        TileWorldFile.Save(doc, root, force: true);
        CopyCatalogs(root);
        Assert.Equal(123, doc.CornerHeightCm(10, 10, 0));
        Assert.Null(doc.TileTracking);
        return root;
    }

    private const string ExternalCatalogIdentity = "012ed2b4ff26b164acb6866626514b40fc7f592abceb0b2cb08383742b859058";
    private const string EmptyCatalogIdentity = "dbe58145494b00693ebb80e52e60f80e9a4bad8754265c9ffe76a35172606783";

    private static readonly TileFormatIdentity CanonicalIdentity = new(
        "7c00f215b2035aa81de0e490628d737621a06fcc593e9b07049f062469ce268c",
        ExternalCatalogIdentity,
        "dd47f135b906eb05a02bbdee27391afa63f6aa8633a574fad61f32ea0b825761");

    private static readonly TileFormatIdentity LegacyUnloaded = new(
        "b9629d4305107a83fa873b7ff97028cc732032e8784cb15c6ecff177396774c3",
        ExternalCatalogIdentity,
        "afa2bcd76725fb40f6925328b931fab17ab5a00e96a5219f1a2f4dd14df889a1");

    private static readonly TileFormatIdentity LegacyResident = new(
        "cf9fe9f114947a64dd278187c4aca505465b6a06955ed1837d4399ddee3c7e99",
        ExternalCatalogIdentity,
        "2423031d6b0d8e8b9582420ec9277dcc82db8cd067cece55824c1d88debb2161");

    private static readonly TileFormatIdentity LayersUnloaded = new(
        "ba6dd4846b8442cf148a6544555ebc4635d54f13214b4339df4126e76c5cae2c",
        EmptyCatalogIdentity,
        "0ebba8bb2ca0f2c81f91c03874faf33277c8a5caceceaef0ac4435e64ab4c158");

    private static readonly TileFormatIdentity LayersResident = new(
        "111bd9699a3b9c1ddd7ad7955090710d20f5653479615c8979d288e03f50b9bb",
        EmptyCatalogIdentity,
        "3162d5f1c6b3acf9d67fe6277edde14751a7fa7467faa984b38c3e1b2eb6b94c");

    private static readonly TileFormatIdentity DirectEdit = new(
        "80c6cfb4e524f5d594f8a06e5edac0cf37a5115ff74d79078be1f3efbc9b1ae9",
        ExternalCatalogIdentity,
        "1f1f92c393623dee323d9601054dbd4a5dda00bf1ff266a39fd85fbc9a6cb3de");

    private static readonly TileFormatIdentity FirstDirty = new(
        "07d912c5f154d1e21ddae4810897f8dc46417b6c1fb2814445e9fb48fa4799bc",
        ExternalCatalogIdentity,
        "451bc99abef32bddb49006e406c80efd4af648d52637f0d16df0719cc655cb4e");

    private static readonly TileFormatIdentity BothDirty = new(
        "58c3af22d382aa10670a461a275b4baf6c455c848359c794bff9d3a6a91ec7ae",
        ExternalCatalogIdentity,
        "e7231a486eb0351f1fcb84a405e54f400a1d81065fbf1d9867d467df7b872ce5");

    private static readonly TileFormatIdentity OtherDeleted = new(
        "6ebca20c14a053aea91b233305e5d2ae2274d5d6c28920805be16851f6ad1fc9",
        ExternalCatalogIdentity,
        "db66b39c6c5feb3c5638ab449a134e65b6c055dc12dd28c4b57a80a3405fced4");

    [NativeFact]
    public void CanonicalTreeSurvivesIndependentReconstruction()
    {
        using var temp = new ManifestFile([]);
        string input = CanonicalWorld(temp.Directory);
        var source = TileFormatTree.Capture(input, worldOnly: true);
        var world = Assert.Single(TileFormatCorpus.Compare(input, Path.Combine(temp.Directory, "output")).Worlds);
        Assert.Empty(world.Validation);
        Assert.Equal(new[] { CatalogOracle.A, CatalogOracle.B }, world.CatalogFiles.Select(file => file.Path));
        Assert.Equal(new[]
        {
            "8b4522673489d21ce9f34b38a54659ebaa3eae594b06926854d74eafe41c6dc1",
            "a3848154cc347a4e27f2c128df7422eba60cc5a10d18dbb3ec0467879680a015",
            "ce54381265714c25e4c620b420226f916d551e8b9413ecf96f71beb9bf9b37ea",
        }, source.Files.Select(file => file.Sha256));
        Assert.Equal(source.Files.Select(f => f.Bytes), world.Forced.Select(f => f.Bytes));
        Assert.Equal(source.Files.Select(f => f.Bytes), world.DirtyOnly.Select(f => f.Bytes));
        world.Unloaded.AssertMatches(CanonicalIdentity);
        world.FirstResident.AssertMatches(CanonicalIdentity);
        world.AllResident.AssertMatches(CanonicalIdentity);
    }

    [NativeFact]
    public void LegacyTreeRestoresPlaneHeightBeforeReconstruction()
    {
        using var temp = new ManifestFile([]);
        string input = TileFormatTree.Fresh(Path.Combine(temp.Directory, "source"));
        CopyCatalogs(input);
        File.Copy(FormatFile("legacy.json"), TileWorldFile.ManifestPath(input));
        var region = Case(5105);
        Directory.CreateDirectory(Path.Combine(input, "regions"));
        File.WriteAllBytes(TileWorldFile.RegionPath(input, default), region.Payload[(4 + (int)region.Word(0))..]);
        var control = Assert.Throws<TileWorldException>(() => TileWorldSource.Open(input));
        var original = Assert.Throws<TileWorldException>(() => TileOriginalReader.Read(input, null));
        Assert.Equal((TileWorldRefusal.ManifestMigrationMissing, 0, 1, TileWorldFile.ManifestPath(input)),
            (control.Reason, control.MigrationFrom, control.MigrationTo, control.SourceName));
        Assert.Equal((control.Reason, control.MigrationFrom, control.MigrationTo, control.SourceName),
            (original.Reason, original.MigrationFrom, original.MigrationTo, original.SourceName));
        var world = Assert.Single(TileFormatCorpus.Compare(input, Path.Combine(temp.Directory, "output")).Worlds);
        Assert.Empty(world.Validation);
        Assert.Equal(0, world.SourceVersion);
        Assert.Equal(2.5f, world.Header.Manifest.PlaneHeight);
        Assert.Equal(new[]
        {
            "687fbe61e94ca505191b8f0b3bc8b44a6723c6f73247b91cad4a09845c81de54",
            "97bae9a6bd8f7ebd95c42a1e880557da6700bd75fbca0e7783af582d954c9e7b",
        }, world.Forced.Select(file => file.Sha256));
        Assert.Equal(world.Input[0].Bytes, world.DirtyOnly[0].Bytes);
        Assert.NotEqual(world.DirtyOnly[0].Bytes, world.Forced[0].Bytes);

        var legacy = JsonNode.Parse(world.Input.Single(f => f.Path == "world.json").Bytes)!;
        legacy["planeHeight"] = "old";
        File.WriteAllText(TileWorldFile.ManifestPath(input), legacy.ToJsonString());
        var repaired = Assert.Single(TileFormatCorpus.Compare(input, Path.Combine(temp.Directory, "repaired")).Worlds);
        Assert.Equal(0, repaired.SourceVersion);
        Assert.Equal(2.5f, repaired.Header.Manifest.PlaneHeight);
        Assert.Equal(world.Forced.Select(f => f.Path), repaired.Forced.Select(f => f.Path));
        Assert.Equal(world.Forced.Select(f => f.Bytes), repaired.Forced.Select(f => f.Bytes));
        Assert.Equal(world.Forced.Select(f => f.Bytes), repaired.DirtyOnly.Select(f => f.Bytes));
        CheckIdentities(world);
        CheckIdentities(repaired);

        static void CheckIdentities(TileFormatWorld item)
        {
            item.Unloaded.AssertMatches(LegacyUnloaded);
            item.FirstResident.AssertMatches(LegacyResident);
            item.AllResident.AssertMatches(LegacyResident);
        }
    }

    [NativeFact]
    public void NoncanonicalLayersNormalizeOnForcedSave()
    {
        var command = Case(5001);
        int end = 4 + (int)command.Word(0);
        using var temp = new ManifestFile([]);
        string input = TileFormatTree.Fresh(Path.Combine(temp.Directory, "source"));
        Directory.CreateDirectory(Path.Combine(input, "regions"));
        string path = TileWorldFile.RegionPath(input, new(-1, 0));
        File.WriteAllBytes(TileWorldFile.ManifestPath(input), command.Payload[4..end]);
        File.WriteAllBytes(path, command.Payload[end..]);
        var control = TileWorldFile.Load(input);
        using var reader = TileOriginalReader.Read(input, null);
        reader.LoadAll();
        string target = Path.Combine(temp.Directory, "refused-native");
        var copy = reader.Materialize(target).Source.Document;
        Assert.Equal("key", Assert.Throws<ArgumentNullException>(() =>
            TileWorldFile.Save(control, Path.Combine(temp.Directory, "refused-control"), force: true)).ParamName);
        Assert.Equal("key", Assert.Throws<ArgumentNullException>(() =>
            TileWorldFile.Save(copy, target, force: true)).ParamName);
        Assert.False(TileWorldFile.Exists(target));

        var raw = JsonNode.Parse(command.Payload[end..], null,
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })!;
        var body = new JsonObject { ["rx"] = -1, ["planes"] = raw["PLANES"]!.DeepClone() };
        byte[] bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
        File.WriteAllBytes(path, bytes);
        var manifest = JsonNode.Parse(command.Payload[4..end])!;
        manifest["regions"]![0]!["hash"] = TileOracleRunner.Hash(bytes).ToUpperInvariant();
        File.WriteAllText(TileWorldFile.ManifestPath(input), manifest.ToJsonString());
        var world = Assert.Single(TileFormatCorpus.Compare(input, Path.Combine(temp.Directory, "output")).Worlds);
        Assert.Contains(world.Validation, finding => finding.Code == "material.missing");
        Assert.Equal(new[]
        {
            "1c9b2acad82877498ee4d4a6390a8ee0b8c0d78a447d2ebe29135fcdf5d35778",
            "00c080362994e386314deebd0907ce194aab1fcd908c6ee21b9f1083c8eda970",
        }, world.Forced.Select(file => file.Sha256));
        Assert.Equal(bytes, world.DirtyOnly[0].Bytes);
        Assert.NotEqual(bytes, world.Forced[0].Bytes);
        world.Unloaded.AssertMatches(LayersUnloaded);
        world.FirstResident.AssertMatches(LayersResident);
        world.AllResident.AssertMatches(LayersResident);
    }

    [Fact]
    public void CorpusRejectsMissingEmptyOverlappingAndStaleRoots()
    {
        using var temp = new ManifestFile([]);
        string root = temp.Directory;
        string input = Path.Combine(root, "input");
        string output = Path.Combine(root, "out");
        Assert.Throws<ArgumentException>(() => TileFormatCorpus.Compare("", output));
        Assert.Throws<ArgumentException>(() => TileFormatCorpus.Compare(input, ""));
        Assert.Throws<DirectoryNotFoundException>(() => TileFormatCorpus.Compare(input, output));
        Directory.CreateDirectory(input);
        Assert.Throws<ArgumentException>(() => TileFormatCorpus.Compare(input, input));
        Assert.Throws<ArgumentException>(() => TileFormatCorpus.Compare(input, Path.Combine(input, "output")));
        Assert.Throws<ArgumentException>(() => TileFormatCorpus.Compare(input, root));
        Assert.Throws<InvalidDataException>(() => TileFormatCorpus.Compare(input, output));
        File.WriteAllText(TileWorldFile.ManifestPath(input), """{"formatVersion":1,"id":"ok"}""");
        Directory.CreateDirectory(output);
        string stale = TileWorldFile.ManifestPath(output);
        File.WriteAllText(stale, "stale");
        Assert.Throws<IOException>(() => TileFormatCorpus.Compare(input, output));
        Assert.Equal("stale", File.ReadAllText(stale));
    }

    [NativeFact]
    public void ComparisonReadsPreserveDirtyOnlySavesAndRollback()
    {
        using var temp = new ManifestFile([]);
        string root = CanonicalWorld(temp.Directory);
        var original = TileFormatTree.Capture(root, worldOnly: true);
        string controlRoot = original.Seed(Path.Combine(temp.Directory, "control"));
        string copyRoot = original.Seed(Path.Combine(temp.Directory, "copy"));
        string readerRoot = original.Seed(Path.Combine(temp.Directory, "reader"));
        CopyCatalogs(readerRoot);
        RegionCoord first = default, other = new(1, 0);
        var control = TileWorldSource.Open(controlRoot);
        var expected = Assert.IsType<TileRegion>(control.EnsureLoaded(first));
        var catalogs = TileWorldCatalogs.Load(control.Document.CatalogPaths.Select(name => Path.Combine(root, name)));
        using var reader = TileOriginalReader.Read(readerRoot, null);
        TileOriginalCatalogReader.Load(reader, reader.Header.CatalogPaths.Select(name => Path.Combine(readerRoot, name)).ToArray());
        Assert.NotNull(reader.EnsureLoaded(first));
        Directory.Delete(readerRoot, recursive: true);
        var (subject, selection) = reader.Materialize(copyRoot);
        var selected = Assert.IsType<TileWorldCatalogs>(selection);
        var doc = subject.Document;
        var actual = Assert.IsType<TileRegion>(doc.GetRegion(first));
        using var mirror = doc.StartNativeMirror();

        void Check(TileFormatIdentity pin, RegionCoord? absent = null)
        {
            var (managed, live) = TileFormatCorpus.CompareLive(control, subject, catalogs, selected, absent);
            Assert.Equal(pin, managed);
            Assert.Equal(pin, live);
            TileProductFixture.CompareProducts(control.Document, doc, catalogs, selected);
        }

        void Save(TileFormatIdentity pin)
        {
            TileWorldFile.Save(control.Document, controlRoot);
            TileWorldFile.Save(doc, copyRoot);
            TileFormatTree.Capture(controlRoot).AssertSame(TileFormatTree.Capture(copyRoot));
            Check(pin);
        }

        Check(CanonicalIdentity);
        Assert.Null(actual.Planes[1].Heights);
        Assert.Equal(new short[TileRegion.TileCount], actual.Planes[2].Heights);
        static ushort[] Edit(TileRegion region)
        {
            region.Planes[0].Heights![0] = -5;
            Assert.Single(region.Objects).Tags!.Add("direct");
            return region.Planes[1].Overlay = new ushort[TileRegion.TileCount];
        }
        var heldControl = Edit(expected);
        var held = Edit(actual);
        Check(DirectEdit);
        Assert.Same(held, actual.Planes[1].Overlay);
        Assert.False(actual.Dirty);
        Save(DirectEdit);
        Assert.Same(held, actual.Planes[1].Overlay);
        Assert.Equal(original.FileAt("regions/r_0_0.json").Bytes, File.ReadAllBytes(TileWorldFile.RegionPath(copyRoot, first)));
        Assert.Equal(0, TileWorldFile.Load(copyRoot).CornerHeightCm(0, 0, 0));
        Assert.Equal(-5, doc.CornerHeightCm(0, 0, 0));
        heldControl[4] = held[4] = 9;
        control.Document.SetCornerHeightCm(2, 1, 0, 51);
        doc.SetCornerHeightCm(2, 1, 0, 51);
        Check(FirstDirty);
        Assert.True(actual.Dirty);
        Save(FirstDirty);
        Assert.Equal(original.FileAt("regions/r_1_0.json").Bytes, File.ReadAllBytes(TileWorldFile.RegionPath(copyRoot, other)));
        Assert.Equal("dock", TileWorldSource.Open(copyRoot).FindMarker("dock")!.Name);
        Assert.True(control.Unload(first));
        Assert.True(subject.Unload(first));
        Check(FirstDirty);
        var reloaded = Assert.IsType<TileRegion>(subject.EnsureLoaded(first));
        Assert.NotNull(control.EnsureLoaded(first));
        Assert.NotSame(actual, reloaded);
        Assert.Equal((ushort)9, reloaded.Planes[1].Overlay![4]);
        Assert.Equal(new[] { "z", "a", "z", "direct" }, Assert.Single(reloaded.Objects).Tags);
        Check(FirstDirty);

        static void BreakLoad(TileWorldSource source, RegionCoord key)
        {
            string path = TileWorldFile.RegionPath(source.Directory, key);
            byte[] bytes = File.ReadAllBytes(path);
            File.Delete(path);
            try
            {
                var failure = Assert.Throws<TileWorldException>(() => source.EnsureLoaded(key));
                Assert.Equal(TileWorldRefusal.RegionReadFailed, failure.Reason);
                Assert.Equal(path, failure.SourceName);
                Assert.Equal(key, failure.Region);
                Assert.IsType<FileNotFoundException>(failure.InnerException);
                Assert.False(source.IsLoaded(key));
                Assert.Equal(TileOracleRunner.Hash(bytes), source.Document.UnloadedRegionHashes[key]);
            }
            finally { File.WriteAllBytes(path, bytes); }
        }
        BreakLoad(control, other);
        BreakLoad(subject, other);
        Assert.Same(reloaded, doc.GetRegion(first));
        Check(FirstDirty);
        var before = Assert.IsType<TileRegion>(control.EnsureLoaded(other));
        var after = Assert.IsType<TileRegion>(subject.EnsureLoaded(other));
        Check(FirstDirty);

        static void FailSave(TileWorldSource source)
        {
            var document = source.Document;
            document.SetUnderlay(2, 2, 0, 9);
            document.SetUnderlay(70, 6, 0, 9);
            string obstacle = TileWorldFile.RegionPath(source.Directory, new(1, 0));
            string manifest = TileWorldFile.ManifestPath(source.Directory);
            byte[] previous = File.ReadAllBytes(manifest);
            File.Delete(obstacle);
            Directory.CreateDirectory(obstacle);
            try
            {
                var failure = Record.Exception(() => TileWorldFile.Save(document, source.Directory));
                Assert.True(failure is IOException or UnauthorizedAccessException);
                Assert.Equal(previous, File.ReadAllBytes(manifest));
                Assert.All(document.Regions.Values, region => Assert.True(region.Dirty));
            }
            finally { Directory.Delete(obstacle); }
        }
        FailSave(control);
        FailSave(subject);
        Check(BothDirty);
        Save(BothDirty);
        Assert.True(control.Document.DeleteRegion(other));
        Assert.True(doc.DeleteRegion(other));
        Check(OtherDeleted, other);
        Save(OtherDeleted);
        Assert.False(File.Exists(TileWorldFile.RegionPath(copyRoot, other)));
        Assert.Null(TileWorldSource.Open(copyRoot).FindMarker("dock"));
        control.Document.RestoreRegion(before);
        doc.RestoreRegion(after);
        Check(BothDirty);
        Save(BothDirty);
        catalogs.Archetypes["B"].SizeX = selected.Archetypes["B"].SizeX = 3;
        TileProductFixture.CompareProducts(control.Document, doc, catalogs, selected);
        catalogs.Archetypes["B"].SizeX = selected.Archetypes["B"].SizeX = 1;
        Check(BothDirty);
        var reopened = TileWorldFile.Load(copyRoot);
        Assert.Equal("dock", reopened.FindMarker("dock")!.Name);
        Assert.Equal((ushort)9, reopened.GetUnderlay(70, 6, 0));

        reloaded.Planes[1].Settings = new byte[TileRegion.TileCount];
        Assert.NotNull(reloaded.Planes[1].Settings);
        _ = TileWorldHash.OfRegion(reloaded);
        Assert.Null(reloaded.Planes[1].Settings);
        reloaded.Planes[1].Underlay = new ushort[TileRegion.TileCount];
        _ = TileWorldHash.OfWorld(doc);
        Assert.Null(reloaded.Planes[1].Underlay);
        Assert.NotNull(reloaded.Planes[2].Heights);
    }
}
