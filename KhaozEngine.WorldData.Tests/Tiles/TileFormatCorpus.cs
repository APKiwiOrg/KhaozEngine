using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_membership;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;
using static KhaozEngine.Tests.WorldData.TileFormatTree;

namespace KhaozEngine.Tests.WorldData;

internal static class TileFormatCorpus
{
    internal static TileFormatReceipt Compare(string inputRoot, string outputRoot)
    {
        var (input, output) = Roots(inputRoot, outputRoot);
        var paths = FilesUnder(input).Where(path => Path.GetFileName(path) == "world.json")
            .Order(StringComparer.Ordinal).ToArray();
        if (paths.Length == 0) throw new InvalidDataException("No TileWorld manifests found.");
        var worlds = paths.Select((manifest, i) => CompareWorld(input, Path.GetDirectoryName(manifest)!,
            Fresh(Path.Combine(output, FormattableString.Invariant($"world-{i}"))))).ToArray();
        return new(worlds);
    }

    private static TileFormatWorld CompareWorld(string input, string root, string output)
    {
        var original = Capture(root, worldOnly: true);
        var (header, options, sourceVersion) = FrozenHeader(original);
        var manifest = header.Manifest;
        var expectedPaths = manifest.Regions.Select(region => "regions/" + TileWorldFile.RegionFileName(new(region.Rx, region.Rz)))
            .Append("world.json").Order(StringComparer.Ordinal);
        Assert.Equal(expectedPaths, original.Files.Select(f => f.Path));

        var control = TileWorldSource.Open(root, options);
        string[] paths = manifest.CatalogPaths.Select(name =>
        {
            if (Path.IsPathRooted(name)) throw new InvalidDataException("Expected a relative catalog path.");
            string path = Path.GetFullPath(name, root);
            Relative(input, path);
            return path;
        }).ToArray();
        var catalogs = TileWorldCatalogs.Load(paths);
        var files = paths.Select(path => new TileFormatFile(Relative(input, path), File.ReadAllBytes(path))).ToArray();
        var expectedCatalog = RelativeRows(catalogs, input);
        foreach (var file in files) VerifyCatalog(file, expectedCatalog);

        string copyRoot = Fresh(Path.Combine(output, "reader"));
        string readerWorld = original.Seed(Path.Combine(copyRoot, "world-input"));
        string[] sources = files.Select(file =>
        {
            string path = Path.Combine(copyRoot, "external", file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file.Bytes);
            return path;
        }).ToArray();
        using var reader = TileOriginalReader.Read(readerWorld, options);
        Assert.Null(reader.Catalog);
        var (initial, loaded) = reader.CopyManifest();
        Assert.Equal(TileWorldFile.ManifestPath(readerWorld), initial.SourceName);
        Assert.Equal(header.Encode(), (initial with { SourceName = "world.json" }).Encode());
        Assert.Equal(control.KnownRegions, reader.KnownRegions);
        Assert.Equal(new bool[manifest.Regions.Count], loaded);
        var initialCatalog = TileOriginalCatalogReader.Load(reader, sources);

        string dirtyControl = original.Seed(Path.Combine(output, "dirty-control"));
        string dirtyCopy = original.Seed(Path.Combine(output, "dirty-copy"));
        var initialCopy = TileWorldSource.Open(dirtyCopy, options);
        using var initialLifetime = TileVersionReads.Open(initialCopy.Document);
        var unloaded = CompareIdentities(reader, control, initialCopy, catalogs, initialCatalog);
        var partial = TileWorldSource.Open(dirtyControl, options);
        if (manifest.Regions.Count > 0)
        {
            var key = control.KnownRegions.First();
            Assert.NotNull(reader.EnsureLoaded(key));
            Assert.NotNull(partial.EnsureLoaded(key));
        }
        using var full = TileOriginalReader.Read(readerWorld, options);
        full.LoadAll();
        Assert.Null(full.Catalog);
        TileOriginalCatalogReader.Load(full, sources);
        foreach (var key in control.KnownRegions) Assert.NotNull(control.EnsureLoaded(key));
        Assert.Equal(Enumerable.Repeat(true, manifest.Regions.Count), full.CopyManifest().Loaded);
        Directory.Delete(copyRoot, recursive: true);
        var (partialCopy, selection) = reader.Materialize(dirtyCopy);
        var selected = Assert.IsType<TileWorldCatalogs>(selection);
        string forced = Fresh(Path.Combine(output, "forced-copy"));
        var (restored, copy) = full.Materialize(forced);
        var catalog = Assert.IsType<TileWorldCatalogs>(copy);
        var copiedCatalog = RelativeRows(catalog, Path.Combine(copyRoot, "external"));
        Assert.Equal(expectedCatalog.Encode(), copiedCatalog.Encode());
        Assert.Equal(expectedCatalog.Encode(), RelativeRows(selected, Path.Combine(copyRoot, "external")).Encode());

        var bodies = CompareBodies(manifest, original, full, control, restored);
        using var fullLifetime = TileVersionReads.Open(restored.Document);
        var allResident = CompareIdentities(full, control, restored, catalogs, catalog);
        var identity = allResident.Managed;
        var validation = Findings(control.Document, catalogs);
        Assert.Equal(validation, Findings(restored.Document, catalog));

        string destination = Fresh(Path.Combine(output, "forced-control"));
        TileWorldFile.Save(control.Document, destination, force: true);
        TileWorldFile.Save(restored.Document, forced, force: true);
        var saved = Capture(forced);
        Capture(destination).AssertSame(saved);
        Assert.Equal(identity, Identity(TileWorldFile.Load(destination), catalogs));
        Assert.Equal(identity, Identity(TileWorldFile.Load(forced), catalog));

        using var partialLifetime = TileVersionReads.Open(partialCopy.Document);
        var firstResident = CompareIdentities(reader, partial, partialCopy, catalogs, selected);
        TileWorldFile.Save(partial.Document, dirtyControl);
        TileWorldFile.Save(partialCopy.Document, dirtyCopy);
        var dirty = Capture(dirtyCopy);
        // Save reads the previous manifest without migration. A failed bind rewrites only resident bodies.
        bool reuse = sourceVersion != 0 || TileOracleRunner.Evaluate(
            TileOracleInput.Migration(0, [6, .. original.FileAt("world.json").Bytes])).Any(row => row.Id == 202);
        foreach (var key in partial.KnownRegions)
        {
            string path = "regions/" + TileWorldFile.RegionFileName(key);
            var expected = reuse || !partial.IsLoaded(key) ? original : saved;
            Assert.Equal(expected.FileAt(path).Bytes, dirty.FileAt(path).Bytes);
        }
        Capture(dirtyControl).AssertSame(dirty);
        Assert.Equal(identity, Identity(TileWorldFile.Load(dirtyControl), catalogs));
        Assert.Equal(identity, Identity(TileWorldFile.Load(dirtyCopy), selected));
        Assert.Equal(original.Files.Select(f => (f.Path, f.Sha256)),
            Capture(root, worldOnly: true).Files.Select(f => (f.Path, f.Sha256)));
        foreach (var file in files)
            Assert.Equal(file.Bytes, File.ReadAllBytes(Path.Combine(input, file.Path)));
        return new(Relative(input, root), sourceVersion, original.Files, files, header, bodies, copiedCatalog, validation,
            unloaded, firstResident, allResident, saved.Files, dirty.Files);
    }

    private static (TileManifestRows Header, TileWorldLoadOptions Options, int SourceVersion) FrozenHeader(TileFormatTree original)
    {
        byte[] bytes = original.FileAt("world.json").Bytes;
        int version = TileOracleRunner.SourceVersion(TileOracleInput.Manifest(0, bytes));
        var options = new TileWorldLoadOptions();
        if (version == 0)
        {
            options = TileFormatParityTests.Options(5, new JsonException());
            var migration = TileOracleInput.Migration(0, [5, .. bytes]);
            string migrated = TileOracleRunner.Evaluate(migration).Single(row => row.Id == 202).Text!;
            bytes = Encoding.UTF8.GetBytes(migrated);
        }
        var metadata = TileOracleInput.Metadata(0, bytes);
        var header = TileManifestRows.Decode(TileRowCodec.Encode(TileOracleRunner.Evaluate(metadata)));
        return (header, options, version);
    }

    private static TileRegionRows[] CompareBodies(TileWorldManifest manifest, TileFormatTree original,
        TileOriginalReader full, TileWorldSource control, TileWorldSource restored)
    {
        return manifest.Regions.Select(entry =>
        {
            var key = new RegionCoord(entry.Rx, entry.Rz);
            byte[] raw = original.FileAt("regions/" + TileWorldFile.RegionFileName(key)).Bytes;
            Assert.Equal(TileOracleRunner.Hash(raw), full.VerifiedHash(key));
            byte[] regionHeader = JsonSerializer.SerializeToUtf8Bytes(new { manifest.PlaneCount, regions = new[] { entry } });
            byte[] payload = new byte[4 + regionHeader.Length + raw.Length];
            BinaryPrimitives.WriteInt32LittleEndian(payload, regionHeader.Length);
            regionHeader.CopyTo(payload, 4);
            raw.CopyTo(payload, 4 + regionHeader.Length);
            var command = TileOracleInput.Region(0, payload);
            var rows = full.CopyRegion(key) with { Revision = 0 };
            byte[] encoded = rows.Encode();
            TileOracleTests.AssertEncoded(command, encoded);
            Assert.Equal(encoded, Body(control.Document.Regions[key]));
            Assert.Equal(encoded, Body(restored.Document.Regions[key]));
            return rows;
        }).ToArray();
    }

    private static void VerifyCatalog(TileFormatFile file, TileCatalogRows merged)
    {
        using var text = new StreamReader(new MemoryStream(file.Bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var command = new TileCommand(CatalogOracle.First, TileOpcode.Catalog, [0, 0, 0, 0, 1, .. Encoding.UTF8.GetBytes(text.ReadToEnd())]);
        var rows = new TileCatalogRows(
            merged.Materials.Where(m => m.SourceName == file.Path).Select(m => m with { SourceName = CatalogOracle.B }).ToArray(),
            merged.Archetypes.Where(a => a.SourceName == file.Path).Select(a => a with { SourceName = CatalogOracle.B }).ToArray());
        TileOracleTests.AssertEncoded(command, rows.Encode());
    }

    private static TileCatalogRows RelativeRows(TileWorldCatalogs catalogs, string root)
    {
        var rows = Assert.IsType<TileCatalogRows>(TileCatalogRows.Stage(catalogs));
        return new(rows.Materials.Select(m => m with { SourceName = Relative(root, m.SourceName) }).ToArray(),
            rows.Archetypes.Select(a => a with { SourceName = Relative(root, a.SourceName) }).ToArray());
    }

    private static TileFormatFinding[] Findings(TileWorldDocument doc, TileWorldCatalogs catalog) =>
        TileWorldValidator.Validate(doc, catalog).Select(issue => new TileFormatFinding(issue.Code, issue.Region, issue.Tile)).ToArray();

    private static TileFormatIdentities CompareIdentities(TileOriginalReader reader, TileWorldSource control,
        TileWorldSource subject, TileWorldCatalogs catalogs, TileWorldCatalogs selected)
    {
        var original = new TileFormatIdentity(reader.Identity(KHAOZ_TILES_IDENTITY_WORLD), reader.Identity(KHAOZ_TILES_IDENTITY_CATALOGS),
            reader.Identity(KHAOZ_TILES_IDENTITY_COMBINED));
        var (managed, live) = CompareLive(control, subject, catalogs, selected);
        Assert.Equal(managed, original);
        return new(managed, original, live);
    }

    internal static byte[] Body(TileRegion region) => TileRegionRows.Stage(region).Encode();

    private static TileFormatIdentity Identity(TileWorldDocument doc, TileWorldCatalogs catalog)
    {
        // Both managed hashes trim their argument. Keep the control's arrays intact between edits.
        var copy = new TileWorldDocument { TileSize = doc.TileSize, PlaneCount = doc.PlaneCount, PlaneHeight = doc.PlaneHeight };
        foreach (var region in doc.Regions.Values) copy.AttachRegion(TileRegionRows.Decode(Body(region)).Region);
        foreach (var (key, hash) in doc.UnloadedRegionHashes) copy.UnloadedRegionHashes.Add(key, hash);
        foreach (var layer in doc.FoliageLayers) copy.SetFoliageLayer(layer);
        return new(TileWorldHash.OfWorld(copy), TileWorldHash.OfCatalogs(catalog), TileWorldHash.OfWorldAndCatalogs(copy, catalog));
    }

    internal static (TileFormatIdentity Managed, TileFormatIdentity Live) CompareLive(TileWorldSource expected,
        TileWorldSource subject, TileWorldCatalogs catalogs, TileWorldCatalogs selected, RegionCoord? absent = null)
    {
        var control = expected.Document;
        var doc = subject.Document;
        Assert.Null(control.Native);
        var identity = Identity(control, catalogs);
        using var read = TileVersionReads.Read(doc, selected);
        Assert.Equal(expected.KnownRegions.ToArray(), subject.KnownRegions.ToArray());
        Assert.Equal(new Dictionary<RegionCoord, string>(control.UnloadedRegionHashes),
            new Dictionary<RegionCoord, string>(doc.UnloadedRegionHashes));
        Assert.Equal(control.Regions.Keys, doc.Regions.Keys);
        var header = TileVersionReads.StageManifest(doc);
        var (copied, loaded) = TileNativeWorldReadback.Manifest(in read);
        Assert.Equal(doc.Regions.Keys, copied.Regions.Where((_, i) => loaded[i] == 1).Select(r => new RegionCoord(r.Rx, r.Rz)));
        copied.Regions = [.. copied.Regions.Where((_, i) => loaded[i] == 0)];
        // The controls can discover the same source hashes in different orders.
        var managed = TileVersionReads.StageManifest(control);
        static void SortHashes(TileWorldManifest m) =>
            m.Regions = m.Regions.OrderBy(r => r.Rz).ThenBy(r => r.Rx).ToList();
        SortHashes(header.Manifest);
        SortHashes(copied);
        SortHashes(managed.Manifest);
        Assert.Equal(header.Encode(), TileManifestRows.Stage(copied, "").Encode());
        Assert.Equal(managed.Encode(), header.Encode());
        foreach (var key in control.UnloadedRegionHashes.Keys)
            Assert.Equal((uint)KHAOZ_TILES_UNLOADED, read.Admit(KHAOZ_TILES_MEMBERSHIP, key).membership);
        if (absent is { } removed)
            Assert.Equal((uint)KHAOZ_TILES_ABSENT, read.Admit(KHAOZ_TILES_MEMBERSHIP, removed).membership);
        foreach (var (key, region) in control.Regions)
        {
            Assert.Equal((uint)KHAOZ_TILES_RESIDENT, read.Admit(KHAOZ_TILES_MEMBERSHIP, key).membership);
            var actual = doc.Regions[key];
            Assert.Equal(region.Dirty, actual.Dirty);
            byte[] rows = Body(region);
            Assert.Equal(rows, Body(actual));
            Assert.Equal(rows, Body(read.CopyRegion(key)));
        }
        var live = new TileFormatIdentity(read.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD),
            read.ReadIdentity(KHAOZ_TILES_IDENTITY_CATALOGS), read.ReadIdentity(KHAOZ_TILES_IDENTITY_COMBINED));
        Assert.Equal(identity, live);
        return (identity, live);
    }
}
