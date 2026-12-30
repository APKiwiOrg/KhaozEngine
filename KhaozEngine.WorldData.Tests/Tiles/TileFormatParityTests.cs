using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Content;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.MetadataOracle;
using static KhaozEngine.Tests.WorldData.TileOracleTests;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TileFormatParityTests
{
    private const int SchemaCaseCount = 127;

    public static IEnumerable<object[]> ReadbackSteps() => TileOracleRunner.FormatCases(TileOracleRunner.FixtureRoot)
        .Where(TileOracleRunner.OriginalReadback).Select(command => new object[] { command.Step });

    [NativeTheory]
    [MemberData(nameof(ReadbackSteps))]
    public void OriginalExportsMatchFrozenRows(uint step)
    {
        var command = Case(step);
        TileOracleTests.CheckFixture(command);
        ReplayOriginal(command);
    }

    internal static TileRowFrame ReplayOriginal(TileCommand command)
    {
        uint step = command.Step;
        if (command.Opcode == TileOpcode.Region)
        {
            return CompareRegion(command, native: true);
        }
        bool migration = command.Opcode == TileOpcode.Migration;
        using var fixture = new ManifestFile(migration ? command.Payload[1..] : command.Payload);
        var options = migration ? Options(command.Payload[0], new JsonException()) : new TileWorldLoadOptions();
        TileOriginalReader? result = null;
        var failure = Record.Exception(() => { result = TileOriginalReader.Read(fixture.Directory, options); });
        using var reader = result;
        if (failure is not null)
        {
            if (failure is TileNativeOperationException { Reason: khaoz_tiles_input_failure.KHAOZ_TILES_NULL_REFERENCE })
            {
                AssertInputFailure(failure, khaoz_tiles_input_failure.KHAOZ_TILES_NULL_REFERENCE);
                return AssertRows(command, ManifestOracle.Refused(untyped: 5));
            }
            Assert.IsNotType<NullReferenceException>(failure);
            if (failure is TileNativeOperationException)
            {
                AssertInputFailure(failure, khaoz_tiles_input_failure.KHAOZ_TILES_UNICODE_DECODE);
                return AssertRows(command, ManifestOracle.Refused(untyped: ManifestOracle.UnicodeDecodeFailure));
            }
            if (failure.GetType() == typeof(InvalidOperationException))
                Assert.Throws<InvalidOperationException>(() => TileMigrationAdapter.Prepare(fixture.Path, options));
            return AssertRows(command, MetadataRefusal(failure, fixture.Path));
        }
        Assert.NotNull(reader);
        var copy = reader.CopyManifest();
        Assert.Equal(fixture.Path, copy.Rows.SourceName);
        Assert.All(copy.Loaded, value => Assert.False(value));
        Assert.Equal(copy.Rows.Manifest.Regions.Count, copy.Loaded.Length);
        if (command.Opcode == TileOpcode.Metadata)
        {
            byte[] expected = TileRowCodec.Encode(TileOracleRunner.Evaluate(command));
            var observed = AssertEncoded(command, (copy.Rows with { SourceName = "world.json" }).Encode());
            if (step == 4001)
            {
                copy.Rows.Manifest.Markers[0].Tags!.Clear();
                File.Delete(fixture.Path);
                var (source, selection) = reader.Materialize(fixture.Directory);
                Assert.Null(selection);
                CompareMetadata(command, source, reader.CopyManifest().Rows.Manifest);
                var ownedHeader = reader.CopyManifest().Rows;
                ownedHeader.Manifest.FoliageLayers![0].AllowedUnderlays = [9, 2, 65535];
                var owned = TileWorldSource.FromRows(fixture.Directory, ownedHeader, []).Document;
                ownedHeader.Manifest.FoliageLayers[0].AllowedUnderlays!.Clear();
                ownedHeader.Manifest.Clearance!.Rules[0].SubjectTags.Clear();
                Assert.Equal(new ushort[] { 9, 2, 65535 }, owned.FoliageLayers[0].AllowedUnderlays);
                Assert.Equal(new[] { "b", "a", "b" }, owned.Clearance!.Rules[0].SubjectTags);
                Assert.Equal(expected, (reader.CopyManifest().Rows with { SourceName = "world.json" }).Encode());
            }
            return observed;
        }
        var rows = new List<TileRow>();
        AddHeader(rows, copy.Rows.Manifest);
        if (migration)
            ManifestOracle.AddPrepared(rows, Encoding.UTF8.GetString(TileMigrationAdapter.Prepare(fixture.Path, options).Utf8));
        return AssertRows(command, rows.ToArray());
    }

    private static void AssertInputFailure(Exception failure, khaoz_tiles_input_failure expected)
    {
        var result = Assert.IsType<TileNativeOperationException>(failure);
        Assert.Equal(khaoz_status_code.KHAOZ_OK, result.Status);
        Assert.Equal(khaoz_tiles_refusal_family.KHAOZ_TILES_FAMILY_INPUT_CONTRACT, result.Family);
        Assert.Equal(expected, result.Reason);
    }

    [Fact]
    public void CatalogSchemaAndCasesMatchReviewedInventory()
    {
        string root = TileOracleRunner.FixtureRoot;
        using var inventory = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "inventory.json")));
        CheckEngineInventory(inventory.RootElement);
        var pins = inventory.RootElement.GetProperty("catalogSchemaOracle");
        string hash = pins.GetProperty("schemaSha256").GetString()!;
        Assert.Equal(SourceInventory.CatalogSchemaSources[0].Sha256, hash);
        Assert.Equal(hash, TileOracleRunner.Hash(Encoding.UTF8.GetBytes(CatalogSchemaOracle.Schema.ReplaceLineEndings("\n"))));
        Assert.Equal(hash, TileOracleRunner.Hash(Encoding.UTF8.GetBytes(TileWorldSchema.GetCatalogJson().ReplaceLineEndings("\n"))));
        Assert.Equal(pins.GetProperty("casesSha256").GetString(),
            TileOracleRunner.Hash(File.ReadAllBytes(Path.Combine(root, "format1", "schema-cases.json"))));
        Assert.Equal(Enumerable.Range(6001, SchemaCaseCount).Select(step => (uint)step),
            SchemaSteps().Select(row => (uint)row[0]));
    }

    public static IEnumerable<object[]> SchemaSteps() => TileOracleRunner.FormatCases(TileOracleRunner.FixtureRoot)
        .Where(command => command.Opcode == TileOpcode.Catalog && command.Step < CatalogOracle.First).Select(command => new object[] { command.Step });

    [Fact]
    public void CatalogSchemaRejectsInvalidUtf8BeforeFreezeAndReplay()
    {
        byte[] malformed = Convert.FromHexString("7b2224736368656d61223a22ff227d");
        var replay = new TileCommand(6116, TileOpcode.Catalog, malformed);
        Assert.Multiple(
            () => Assert.Throws<DecoderFallbackException>(() => TileOracleInput.Catalog(replay.Step, malformed)),
            () => Assert.Throws<DecoderFallbackException>(() => TileOracleRunner.Evaluate(replay)));
    }

    [Theory]
    [MemberData(nameof(SchemaSteps))]
    public void CatalogSchemaMatchesFrozenRows(uint step)
    {
        TileCommand command = Case(step);
        TileOracleTests.CheckFixture(command);
        ReplaySchema(command);
    }

    internal static TileRowFrame ReplaySchema(TileCommand command)
    {
        uint step = command.Step;
        string json = CatalogSchemaOracle.Decode(command.Payload);
        Assert.Equal(command.Payload, Encoding.UTF8.GetBytes(json));
        if (step == 6116)
            Assert.Equal("{\"$schema\":\"\ufffd\"}", json);
        ValidationReport? report = null;
        var failure = Record.Exception(() => { report = JsonSchemaValidator.Validate(json, TileWorldSchema.GetCatalogJson()); });
        if (failure is InvalidOperationException)
        {
            Assert.IsType<InvalidOperationException>(failure);
            var wrapped = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(json, CatalogSchemaOracle.Source));
            Assert.Equal((TileWorldRefusal.CatalogJsonMalformed, CatalogSchemaOracle.Source), (wrapped.Reason, wrapped.SourceName));
            Assert.IsType<InvalidOperationException>(wrapped.InnerException);
            // The frozen schema row records the parser cause retained by the public refusal.
            return AssertRows(command, CatalogSchemaOracle.UnicodeFailure());
        }
        if (failure is null && report!.IsValid)
        {
            Assert.Empty(report.Findings);
            if (step is 6001 or 6119)
                _ = TileWorldCatalogs.LoadJson(json, CatalogSchemaOracle.Source);
            return AssertRows(command, CatalogSchemaOracle.Rows(null, null, null, 0, null, null));
        }

        var refused = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(json, CatalogSchemaOracle.Source));
        if (failure is not null)
        {
            Assert.Equal(TileWorldRefusal.CatalogJsonMalformed, refused.Reason);
            Assert.Equal(Assert.IsAssignableFrom<JsonException>(failure).Path, refused.Field);
            Assert.IsAssignableFrom<JsonException>(refused.InnerException);
        }
        else
        {
            Assert.Equal(TileWorldRefusal.CatalogSchemaMismatch, refused.Reason);
            Assert.Equal(report!.Findings, refused.SchemaFindings);
            Assert.Null(refused.InnerException);
        }
        var findings = refused.SchemaFindings?.SelectMany(finding => new[]
        {
            S(173, finding.InstanceLocation), S(174, finding.Keyword), S(175, finding.PropertyName),
        }).ToList();
        return AssertRows(command, CatalogSchemaOracle.Rows((uint)refused.Reason!.Value, refused.SourceName, refused.Field,
            (byte)(refused.InnerException is JsonException ? 1 : 0), refused.SchemaFields?.ToList(), findings));
    }

    public static IEnumerable<object[]> CatalogSteps(bool portableMath) => TileOracleRunner.FormatCases(TileOracleRunner.FixtureRoot)
        .Where(c => c.Opcode == TileOpcode.Catalog && c.Step >= CatalogOracle.First &&
            (c.Word(0) != 0 || c.Step is 6206 or 6207) == portableMath)
        .Select(c => new object[] { c.Step });

    [NativeTheory]
    [MemberData(nameof(CatalogSteps), true)]
    public void CatalogSourcesWithPortableCosinesMatchFrozenRows(uint step) => CompareCatalog(step);

    [Theory]
    [MemberData(nameof(CatalogSteps), false)]
    public void CatalogSourcesMatchFrozenRows(uint step) => CompareCatalog(step);

    public static IEnumerable<object[]> CatalogReadbackSteps() => TileOracleRunner.FormatCases(TileOracleRunner.FixtureRoot)
        .Where(TileOracleRunner.CatalogReadback).Select(command => new object[] { command.Step });

    [NativeTheory]
    [MemberData(nameof(CatalogReadbackSteps))]
    public void CatalogExportsMatchFrozenRows(uint step) => CompareCatalog(step, native: true);

    private static void CompareCatalog(uint step, bool native = false)
    {
        TileCommand command = Case(step);
        TileOracleTests.CheckFixture(command);
        ReplayCatalog(command, native);
    }

    internal static TileRowFrame ReplayCatalog(TileCommand command, bool native)
    {
        uint step = command.Step;
        int length = (int)command.Word(0);
        bool files = command.Payload[4] != 0;
        byte[] first = command.Payload[5..(5 + length)], second = command.Payload[(5 + length)..];
        using var directory = new ManifestFile("""{"formatVersion":1,"id":"world"}"""u8.ToArray());
        using var reader = native ? TileOriginalReader.Read(directory.Directory, null) : null;
        string a = Path.Combine(directory.Directory, CatalogOracle.A), b = Path.Combine(directory.Directory, CatalogOracle.B);
        TileWorldCatalogs? loaded = null;
        using var inventory = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(TileOracleRunner.FixtureRoot, "inventory.json")));
        var raw = inventory.RootElement.GetProperty("originalReadback").GetProperty("catalogFiles").EnumerateArray()
            .SingleOrDefault(row => row.GetProperty("step").GetUInt32() == step);
        if (raw.ValueKind != JsonValueKind.Undefined) second = Convert.FromHexString(raw.GetProperty("raw").GetString()!);
        var failure = Record.Exception(() =>
        {
            if (files)
            {
                File.WriteAllBytes(b, second);
                if (length > 0) File.WriteAllBytes(a, first);
                string[] paths = length > 0 ? [a, b] : [b];
                loaded = reader is null ? TileWorldCatalogs.Load(paths) : TileOriginalCatalogReader.Load(reader, paths);
            }
            else if (reader is not null)
            {
                loaded = TileOriginalCatalogReader.LoadLabels(reader, length > 0
                    ? [(CatalogOracle.A, first), (CatalogOracle.B, second)] : [(CatalogOracle.B, second)]);
            }
            else
            {
                var earlier = length > 0 ? TileWorldCatalogs.LoadJson(CatalogSchemaOracle.Decode(first), CatalogOracle.A) : null;
                var part = TileWorldCatalogs.LoadJson(CatalogSchemaOracle.Decode(second), CatalogOracle.B);
                loaded = earlier is null ? part : TileWorldCatalogs.Merge(earlier, part);
            }
        });
        string? Relative(string? name)
        {
            if (!files || name is null) return name;
            Assert.True(name == a || name == b);
            return Path.GetFileName(name);
        }
        if (failure is NullReferenceException or TileNativeOperationException)
        {
            if (native) AssertInputFailure(failure, khaoz_tiles_input_failure.KHAOZ_TILES_NULL_REFERENCE);
            return AssertRows(command, CatalogOracle.NullEntry());
        }
        if (failure is not null)
        {
            var e = Assert.IsType<TileWorldException>(failure);
            uint reason = (uint)e.Reason!.Value;
            if (e.Reason is TileWorldRefusal.CatalogJsonMalformed or TileWorldRefusal.CatalogSchemaMismatch)
            {
                if (e.Reason == TileWorldRefusal.CatalogJsonMalformed) Assert.IsAssignableFrom<JsonException>(e.InnerException);
                var findings = e.SchemaFindings?.SelectMany(f => new[]
                    { S(173, f.InstanceLocation), S(174, f.Keyword), S(175, f.PropertyName) }).ToList();
                return AssertRows(command, CatalogSchemaOracle.Rows(reason, Relative(e.SourceName), e.Field,
                    (byte)(e.InnerException is JsonException ? 1 : 0), e.SchemaFields?.ToList(), findings));
            }
            else
            {
                Assert.Null(e.InnerException);
                return AssertRows(command, CatalogOracle.Failure(reason, Relative(e.SourceName)!, e.MaterialId, e.MaterialName,
                    Relative(e.FirstSourceName), e.ArchetypeId, (int?)e.CollisionKind, e.SurfaceIndex, e.CollisionBoxIndex,
                    e.Field, e.Value, e.MinField, e.MaxField, e.Minimum, e.Maximum, e.CompanionMaterialId,
                    e.CompanionMaterialName, e.FromDegrees, e.ToDegrees, e.FromIsDefault, e.ToIsDefault));
            }
        }
        if (reader is not null)
        {
            File.Delete(directory.Path);
            File.Delete(a);
            File.Delete(b);
            loaded = reader.Materialize(directory.Directory).Catalog;
            Assert.Equal(TileWorldHash.OfCatalogs(loaded!), reader.Identity(khaoz_tiles_identity_kind.KHAOZ_TILES_IDENTITY_CATALOGS));
        }
        var catalog = Assert.IsType<TileWorldCatalogs>(loaded);
        var snapshot = Assert.IsType<TileCatalogRows>(TileCatalogRows.Stage(catalog));
        if (reader is not null)
        {
            var detached = Assert.IsType<TileCatalogRows>(reader.CopyCatalog());
            Assert.Equal(detached.Encode(), snapshot.Encode());
            snapshot = detached;
        }
        foreach (var row in snapshot.Materials)
            Assert.Equal(files ? row.SourceName : null, catalog.MaterialSource(row.Key));
        foreach (var row in snapshot.Archetypes)
            Assert.Equal(files ? row.SourceName : null, catalog.ArchetypeSource(row.Key));
        var rows = new TileCatalogRows(
            snapshot.Materials.Select(row => row with { SourceName = Relative(row.SourceName)! }).ToArray(),
            snapshot.Archetypes.Select(row => row with { SourceName = Relative(row.SourceName)! }).ToArray());
        var expected = TileRowCodec.Encode(TileOracleRunner.Evaluate(command));
        var observed = AssertEncoded(command, rows.Encode());
        Assert.Equal(expected, TileCatalogRows.Decode(expected).Encode());
        Assert.Throws<InvalidDataException>(() => TileCatalogRows.Decode(expected[..^1]));
        return observed;
    }

    [Fact]
    public void EffectiveCatalogRowsKeepLookupKeysAndAuthoredNulls()
    {
        var material = new GroundMaterial { Id = 9, Kind = (GroundMaterialKind)65537, AntiTiling = (GroundMaterialAntiTiling)(-511) };
        var archetype = new TileObjectArchetype
        {
            Id = "changed", CollisionKind = (TileCollisionKind)(-257), LodMeshRef = "", WalkSurfaces = [null!], CollisionBoxes = [],
        };
        var rows = new TileCatalogRows([new(2, "label", false, material)], [new("\ud800", "file", true, archetype)]);
        var bytes = rows.Encode();
        var decoded = TileCatalogRows.Decode(bytes);
        var decodedArchetype = Assert.Single(decoded.Archetypes).Value;
        Assert.Equal((2, 9), ((int)decoded.Materials[0].Key, (int)decoded.Materials[0].Value.Id));
        Assert.Equal("\ud800", decoded.Archetypes[0].Key);
        Assert.Equal("changed", decodedArchetype.Id);
        Assert.Equal(65537, (int)decoded.Materials[0].Value.Kind);
        Assert.Equal(-511, (int)decoded.Materials[0].Value.AntiTiling);
        Assert.Equal(-257, (int)decodedArchetype.CollisionKind);
        Assert.NotNull(decodedArchetype.WalkSurfaces);
        Assert.Null(Assert.Single(decodedArchetype.WalkSurfaces));
        Assert.NotNull(decodedArchetype.CollisionBoxes);
        Assert.Empty(decodedArchetype.CollisionBoxes);
        Assert.Equal(bytes, decoded.Encode());
        var actual = TileWorldCatalogs.FromRows(decoded);
        Assert.Same(decodedArchetype, actual.Archetype(decoded.Archetypes[0].Key));
        Assert.Same(decoded.Materials[0].Value, actual.Material(2));
        Assert.Equal(bytes, TileCatalogRows.Stage(actual)!.Encode());
        Assert.Throws<InvalidDataException>(() => (rows with { Materials = [rows.Materials[0], rows.Materials[0]] }).Encode());
    }

    public static IEnumerable<object[]> OriginalSteps() => TileOracleRunner.FormatCases(TileOracleRunner.FixtureRoot)
        .Where(command => command.Opcode == TileOpcode.Manifest).Select(command => new object[] { command.Step });

    [Theory]
    [MemberData(nameof(OriginalSteps))]
    public void OriginalManifestMatchesFrozenRows(uint step)
    {
        TileCommand command = Case(step);
        TileOracleTests.CheckFixture(command);
        ReplayHeader(command);
    }

    internal static TileRowFrame ReplayHeader(TileCommand command)
    {
        uint step = command.Step;
        using var fixture = new ManifestFile(command.Payload);
        var options = new TileWorldLoadOptions();

        var rows = new List<TileRow>();
        Exception? failure = Record.Exception(() => AddHeader(rows, TileLegacyFileReader.ReadManifest(fixture.Directory, options)));
        var observed = AssertRows(command, failure is null ? rows.ToArray() : Refusal(failure, fixture.Path));

        // Only root names are decoded at admission. Native binding checks the remaining text.
        if (step is 2039 or 2040 || failure is ArgumentException || failure is TileWorldException
            {
                Reason: TileWorldRefusal.ManifestNotObject or TileWorldRefusal.ManifestFormatVersionMissing
                    or TileWorldRefusal.ManifestFormatVersionNotInteger or TileWorldRefusal.ManifestFormatVersionUnsupported,
            } || failure is TileWorldException { Reason: TileWorldRefusal.ManifestJsonMalformed, Field: null })
        {
            Exception candidate = Assert.IsAssignableFrom<Exception>(
                Record.Exception(() => { _ = TileMigrationAdapter.Prepare(fixture.Path, options); }));
            AssertRows(command, Refusal(candidate, fixture.Path));
        }
        else
        {
            ManifestInput prepared = TileMigrationAdapter.Prepare(fixture.Path, options);
            Assert.Equal(ManifestInputTag.Original, prepared.Tag);
            Assert.Equal(fixture.Path, prepared.SourceName);
            Assert.Equal(Encoding.UTF8.GetBytes(File.ReadAllText(fixture.Path)), prepared.Utf8);
        }
        return observed;
    }

    public static IEnumerable<object[]> RegionSteps() => TileOracleRunner.FormatCases(TileOracleRunner.FixtureRoot)
        .Where(command => command.Opcode == TileOpcode.Region).Select(command => new object[] { command.Step });

    [Theory]
    [MemberData(nameof(RegionSteps))]
    public void RawRegionMatchesFrozenRows(uint step)
    {
        var command = Case(step);
        TileOracleTests.CheckFixture(command);
        CompareRegion(command, native: false);
    }

    private static TileRowFrame CompareRegion(TileCommand command, bool native)
    {
        uint step = command.Step;
        int end = 4 + (int)command.Word(0);
        using var fixture = new ManifestFile(command.Payload[4..end]);
        using var reader = native ? TileOriginalReader.Read(fixture.Directory, null) : null;
        var source = native ? null : TileWorldSource.Open(fixture.Directory);
        var key = Assert.Single(reader?.KnownRegions ?? source!.KnownRegions);
        string path = TileWorldFile.RegionPath(fixture.Directory, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, command.Payload[end..]);
        TileRegion? region = null;
        Exception? failure = Record.Exception(() => { region = reader is null ? source!.EnsureLoaded(key) : reader.EnsureLoaded(key); });
        if (failure is not null)
        {
            Assert.False(reader is null ? source!.IsLoaded(key) : Assert.Single(reader.CopyManifest().Loaded));
            if (failure is NullReferenceException or TileNativeOperationException { Reason: khaoz_tiles_input_failure.KHAOZ_TILES_NULL_REFERENCE })
            {
                if (native) AssertInputFailure(failure, khaoz_tiles_input_failure.KHAOZ_TILES_NULL_REFERENCE);
                return AssertRows(command, RegionOracle.Refused(null, untyped: RegionOracle.NullReference));
            }
            if (!native && step is 5067 or 5069)
            {
                var wrapped = Assert.IsType<TileWorldException>(failure);
                Assert.Equal((TileWorldRefusal.RegionJsonMalformed, path, key), (wrapped.Reason, wrapped.SourceName, wrapped.Region));
                Assert.IsType<InvalidOperationException>(wrapped.InnerException);
                return AssertRows(command, RegionOracle.Refused(null, untyped: RegionOracle.InvalidOperation));
            }
            if (failure is InvalidOperationException)
            {
                if (native) AssertInputFailure(failure, khaoz_tiles_input_failure.KHAOZ_TILES_INVALID_OPERATION);
                else Assert.IsType<InvalidOperationException>(failure);
                return AssertRows(command, RegionOracle.Refused(null, untyped: RegionOracle.InvalidOperation));
            }
            var e = Assert.IsType<TileWorldException>(failure);
            Assert.Equal(path, e.SourceName);
            Assert.NotNull(e.Reason);
            if (!native && e.InnerException is NullReferenceException)
            {
                Assert.Equal(TileWorldRefusal.RegionJsonMalformed, e.Reason);
                Assert.Equal(key, e.Region);
                Assert.Null(e.Field);
                return AssertRows(command, RegionOracle.Refused(null, untyped: RegionOracle.NullReference));
            }
            byte cause = e.InnerException switch
            {
                null => 0, JsonException => 1, FormatException => 5, _ => throw failure,
            };
            return AssertRows(command, RegionOracle.Refused((uint)e.Reason.Value, e.Region is { } r
                ? new ManifestOracle.Region { Rx = r.Rx, Rz = r.Rz } : null, e.Field,
                e.ActualHash, e.ExpectedHash, e.ActualRegion?.Rx, e.ActualRegion?.Rz,
                e.ActualPlaneCount, e.ExpectedPlaneCount, e.ObjectId, e.ArchetypeId, e.MarkerName,
                e.Tile?.X, e.Tile?.Z, e.Tile?.Plane, e.Plane, e.PlaneCount, e.LayerName,
                e.ActualByteCount, e.ExpectedByteCount, cause));
        }

        Assert.NotNull(region);
        if (reader is not null)
        {
            Assert.True(Assert.Single(reader.CopyManifest().Loaded));
            Assert.Equal(TileOracleRunner.Hash(command.Payload[end..]), reader.VerifiedHash(key));
            var detached = reader.Materialize(fixture.Directory).Source.Document;
            Assert.Equal(TileWorldHash.OfWorld(detached), reader.Identity(khaoz_tiles_identity_kind.KHAOZ_TILES_IDENTITY_WORLD));
        }
        byte[] expected = TileRowCodec.Encode(TileOracleRunner.Evaluate(command));
        var observed = AssertEncoded(command, TileRegionRows.Stage(region).Encode());
        var decoded = TileRegionRows.Decode(expected);
        Assert.Throws<InvalidDataException>(() => TileRegionRows.Decode(expected[..^1]));
        Assert.Equal(expected, decoded.Encode());
        if (step == 5001)
        {
            Assert.Equal(short.MinValue, decoded.Region.Planes[0].Heights![0]);
            Assert.Equal((ushort)32768, decoded.Region.Planes[0].Underlay![^1]);
            Assert.Null(decoded.Region.Planes[1].Heights);
            Assert.Equal(new short[4096], decoded.Region.Planes[2].Heights);
            Assert.NotEqual(command.Payload[end..], TileRegionFile.PreviewCanonical(decoded.Region));
        }
        return observed;
    }

    public static IEnumerable<object[]> MetadataSteps() => TileOracleRunner.FormatCases(TileOracleRunner.FixtureRoot)
        .Where(command => command.Opcode == TileOpcode.Metadata).Select(command => new object[] { command.Step });

    [Theory]
    [MemberData(nameof(MetadataSteps))]
    public void IndexedMetadataMatchesFrozenRows(uint step)
    {
        TileCommand command = Case(step);
        TileOracleTests.CheckFixture(command);
        using var fixture = new ManifestFile(command.Payload);
        TileWorldSource? source = null;
        Exception? failure = Record.Exception(() => { source = TileWorldSource.Open(fixture.Directory); });
        if (failure is not null)
        {
            AssertRows(command, MetadataRefusal(failure, fixture.Path));
            return;
        }

        CompareMetadata(command, source!, TileLegacyFileReader.ReadManifest(fixture.Directory, new()));
    }

    private static void CompareMetadata(TileCommand command, TileWorldSource source, TileWorldManifest manifest)
    {
        TileWorldDocument doc = source.Document;
        manifest.Id = doc.Id;
        manifest.DisplayName = doc.DisplayName;
        manifest.PlaneCount = doc.PlaneCount;
        manifest.PlaneHeight = doc.PlaneHeight;
        manifest.TileSize = doc.TileSize;
        manifest.NextObjectId = doc.NextObjectId;
        manifest.CatalogPaths = [.. doc.CatalogPaths];
        manifest.Regions = source.KnownRegions.Select(key => new TileWorldManifestRegion
            { Rx = key.Rx, Rz = key.Rz, Hash = doc.UnloadedRegionHashes[key] }).ToList();
        manifest.Markers = source.Markers.Select(name =>
        {
            var marker = Assert.IsType<TileMarker>(source.FindMarker(name));
            var copy = Assert.IsType<TileMarker>(source.FindMarker(name));
            Assert.NotSame(marker, copy);
            if (marker.Tags is not null) Assert.NotSame(marker.Tags, copy.Tags);
            return new TileWorldManifestMarker
                { Name = marker.Name, X = marker.X, Z = marker.Z, Plane = marker.Plane, Tags = marker.Tags?.ToList() };
        }).ToList();
        if (manifest.FoliageLayers is not null)
            manifest.FoliageLayers = doc.FoliageLayers.Select(TileWorldFile.FoliageToDto).ToList();
        manifest.Clearance = doc.Clearance is null ? null : TileWorldFile.ClearanceToDto(doc.Clearance);
        var actual = TileManifestRows.Stage(manifest, "world.json");
        byte[] expected = TileRowCodec.Encode(TileOracleRunner.Evaluate(command));
        Assert.Equal(expected, actual.Encode());
        var decoded = TileManifestRows.Decode(expected);
        Assert.Equal(expected, decoded.Encode());
        Assert.Throws<InvalidDataException>(() => TileManifestRows.Decode(expected[..^1]));
    }

    [Fact]
    public void MarkerKeysCompareOrdinallyAcrossTextEncodings()
    {
        var rows = TileOracleRunner.Evaluate(Case(4001));
        int index = Array.FindIndex(rows, row => row.Id == 17 && row.Text == "Spawn");
        Assert.True(index >= 0);
        TileWorldManifest Decode(string name)
        {
            rows[index] = TileRow.String(17, TileFieldType.RawUtf16LE, name);
            return TileManifestRows.Decode(TileRowCodec.Encode(rows)).Manifest;
        }

        Assert.Equal(new[] { "spawn", "Spawn", "" }, Decode("Spawn").Markers.Select(marker => marker.Name));
        Assert.Throws<InvalidDataException>(() => Decode("spawn"));
        const string multibyte = "\u00e9\u6c34\U00010000\0A";
        Assert.Equal(multibyte, Decode(multibyte).Markers[1].Name);
        Assert.Equal("\ud800", Decode("\ud800").Markers[1].Name);
    }

    [Fact]
    public void LiveTextPreservesUnpairedCodeUnitsAndStrictScalarText()
    {
        var image = TileManifestRows.Stage(new() { DisplayName = "\ufffd" }, "world.json");
        byte[] scalar = image.Encode();
        byte[] field = Convert.FromHexString("030000000b0103000000efbfbd");
        int offset = scalar.AsSpan().IndexOf(field);
        Assert.True(offset >= 0);
        byte[] Display(string hex) =>
            [.. scalar.AsSpan(0, offset), .. Convert.FromHexString(hex), .. scalar.AsSpan(offset + field.Length)];

        Assert.Equal("\ufffd", TileManifestRows.Decode(scalar).Manifest.DisplayName);
        Assert.Throws<InvalidDataException>(() => TileManifestRows.Decode(Display("0300000010010100000000")));
        Assert.Throws<DecoderFallbackException>(() => TileManifestRows.Decode(Display("030000000b0103000000eda080")));
        byte[] raw = Display("0300000010010200000000d8");
        var live = TileManifestRows.Stage(new() { DisplayName = "\ud800" }, "world.json");
        Assert.Equal(raw, live.Encode());
        var decoded = TileManifestRows.Decode(raw);
        Array.Clear(raw);
        Assert.Equal("\ud800", decoded.Manifest.DisplayName);
        Assert.Equal(Display("0300000010010200000000d8"), decoded.Encode());
    }

    [Fact]
    public void UnexaminedMetadataSurvivesStagingWithoutClearing()
    {
        var input = new TileManifestRows(new(), "world.json", TileBlockAction.Keep, TileBlockAction.Clear);
        var encoded = input.Encode();
        var decoded = TileManifestRows.Decode(encoded);
        Assert.Equal(TileBlockAction.Keep, decoded.Foliage);
        Assert.Equal(TileBlockAction.Clear, decoded.Clearance);
        Assert.Null(decoded.Manifest.FoliageLayers);
        Assert.Null(decoded.Manifest.Clearance);
        encoded[^1] = 3;
        Assert.Throws<InvalidDataException>(() => TileManifestRows.Decode(encoded));
    }

    private static TileRow[] MetadataRefusal(Exception failure, string path)
    {
        if (failure is ArgumentNullException missing)
            return ManifestOracle.Refused(field: missing.ParamName, untyped: 4);
        if (failure is NullReferenceException) return ManifestOracle.Refused(untyped: 5);
        if (failure.GetType() == typeof(InvalidOperationException)) return Refusal(failure, path);
        var e = Assert.IsType<TileWorldException>(failure);
        Assert.Equal(path, e.SourceName);
        if (e.Reason == TileWorldRefusal.ManifestJsonMalformed && e.InnerException is ArgumentNullException argumentNull)
            return ManifestOracle.Refused(field: argumentNull.ParamName, untyped: 4);
        if (e.Reason == TileWorldRefusal.ManifestJsonMalformed && e.InnerException is NullReferenceException)
            return ManifestOracle.Refused(untyped: 5);
        if (e.Reason == TileWorldRefusal.ManifestJsonMalformed && e.InnerException?.GetType() == typeof(InvalidOperationException))
            return ManifestOracle.Refused(untyped: ManifestOracle.UnicodeDecodeFailure);
        if (e.Reason is TileWorldRefusal.ManifestJsonMalformed or TileWorldRefusal.ManifestIdMissing
            or TileWorldRefusal.ManifestPlaneCountInvalid or TileWorldRefusal.ManifestTileSizeInvalid)
            return Refusal(e, path);
        byte cause;
        long? expected = null;
        switch (e.InnerException)
        {
            case TileFoliageArgumentException f:
                cause = 2;
                Assert.Equal(e.Reason, f.Reason);
                Assert.Null(f.ParamName);
                Assert.Equal((e.LayerId, e.LayerIndex, e.Plane, e.PlaneCount, e.OriginX, e.OriginZ, e.CellSize),
                    (f.LayerId, f.LayerIndex, f.Plane, f.PlaneCount, f.OriginX, f.OriginZ, f.CellSize));
                Assert.Equal((e.Width, e.Height, e.SampleCount, e.MaximumSampleCount, e.ActualCount, (long?)e.ExpectedCount),
                    (f.Width, f.Height, f.SampleCount, f.MaximumSampleCount, f.ActualCount, f.ExpectedCount));
                Assert.Equal((e.Spacing, e.ScaleMin, e.ScaleMax, e.RootOffset, e.DoorClearance, e.EdgeFade),
                    (f.Spacing, f.ScaleMin, f.ScaleMax, f.RootOffset, f.DoorClearance, f.EdgeFade));
                Assert.Equal((e.ArchetypeCount, e.ArchetypeId, e.ArchetypeIndex, e.Weight, e.TotalWeight, e.MaterialId),
                    (f.ArchetypeCount, f.ArchetypeId, f.ArchetypeIndex, f.Weight, f.TotalWeight, f.MaterialId));
                expected = f.ExpectedCount;
                break;
            case TileClearanceArgumentException c:
                cause = 3;
                Assert.Equal(e.Reason, c.Reason);
                Assert.Null(c.ParamName);
                Assert.Equal((e.MeshRoot, e.CellSize, e.Minimum, e.Maximum, e.WaiverTag, e.RuleName, e.RuleCount),
                    (c.MeshRoot, c.CellSize, c.Minimum, c.Maximum, c.WaiverTag, c.RuleName, c.RuleCount));
                Assert.Equal((e.RuleIndex, e.Field, e.Tolerance, e.TagCount, e.TagIndex, e.Tag),
                    (c.RuleIndex, c.Field, c.Tolerance, c.TagCount, c.TagIndex, c.Tag));
                break;
            case ArgumentNullException argument:
                cause = 4;
                Assert.Equal(e.Field, argument.ParamName);
                break;
            default:
                cause = 0;
                Assert.Null(e.InnerException);
                break;
        }
        static TileRow Float(uint id, float? value) => value.HasValue
            ? TileRow.Float(id, value.Value) : new(id, TileFieldType.F32, Present: false);
        static TileRow Long(uint id, long? value) =>
            new(id, TileFieldType.I64, unchecked((ulong)value.GetValueOrDefault()), Present: value.HasValue);
        return MetadataOracle.Failure((uint)e.Reason!.Value, cause, e.Field,
            S(115, e.LayerId), I(116, e.LayerIndex), I(117, e.Plane), I(118, e.PlaneCount),
            Float(119, e.OriginX), Float(120, e.OriginZ), Float(121, e.CellSize), I(122, e.Width), I(123, e.Height),
            Long(124, e.SampleCount), I(125, e.MaximumSampleCount), I(126, e.ActualCount), I(127, e.ExpectedCount),
            Long(128, expected), Float(129, e.Spacing), Float(130, e.ScaleMin), Float(131, e.ScaleMax),
            Float(132, e.RootOffset), Float(133, e.DoorClearance), Float(134, e.EdgeFade), I(135, e.ArchetypeCount),
            S(136, e.ArchetypeId), I(137, e.ArchetypeIndex), Float(138, e.Weight), Float(139, e.TotalWeight),
            new TileRow(140, TileFieldType.U16, e.MaterialId.GetValueOrDefault(), Present: e.MaterialId.HasValue),
            S(141, e.MeshRoot), Float(142, e.Minimum), Float(143, e.Maximum), S(144, e.WaiverTag), S(145, e.RuleName),
            I(146, e.RuleIndex), Float(147, e.Tolerance), I(148, e.TagCount), I(149, e.TagIndex),
            I(150, e.Region?.Rx), I(151, e.Region?.Rz), I(152, e.RuleCount), S(153, e.Tag));
    }

    [Theory]
    [InlineData(3001u)]
    [InlineData(3002u)]
    [InlineData(3003u)]
    [InlineData(3004u)]
    [InlineData(3005u)]
    [InlineData(3006u)]
    public void MigrationBoundaryMatchesFrozenOrderAndCallbackIdentity(uint step) => ReplayMigration(step);

    internal static void ReplayMigration(uint step)
    {
        TileCommand command = Case(step);
        TileOracleTests.CheckFixture(command);
        using var fixture = new ManifestFile(command.Payload[1..]);
        var sentinel = new JsonException();
        TileWorldLoadOptions options = Options(command.Payload[0], sentinel);

        var rows = new List<TileRow>();
        ManifestInput prepared = default;
        Exception? failure = Record.Exception(() => { prepared = TileMigrationAdapter.Prepare(fixture.Path, options); });
        if (failure is null)
        {
            Assert.Equal(ManifestInputTag.MigratedOriginal, prepared.Tag);
            Assert.Equal(fixture.Path, prepared.SourceName);
            var control = TileLegacyFileReader.ReadManifest(fixture.Directory, options);
            AddHeader(rows, control);
            var live = TileWorldSource.Open(fixture.Directory, options).Document;
            Assert.Equal((control.Id, control.PlaneHeight), (live.Id, live.PlaneHeight));
            ManifestOracle.AddPrepared(rows, Encoding.UTF8.GetString(prepared.Utf8));
            AssertRows(command, rows.ToArray());
        }
        else
        {
            if (step == 3004)
                Assert.Same(sentinel, failure);
            AssertRows(command, Refusal(failure, fixture.Path, sentinel));
            var live = Assert.IsAssignableFrom<Exception>(
                Record.Exception(() => { _ = TileWorldSource.Open(fixture.Directory, options); }));
            AssertRows(command, Refusal(live, fixture.Path, sentinel));
            var staged = Assert.IsAssignableFrom<Exception>(
                Record.Exception(() => { using var reader = TileOriginalReader.Read(fixture.Directory, options); }));
            AssertRows(command, Refusal(staged, fixture.Path, sentinel));
        }
    }

    [Fact]
    public void ManifestReadFailureKeepsPathAndOriginalIoCause()
    {
        using var fixture = new ManifestFile([]);
        File.Delete(fixture.Path);
        var failure = Assert.Throws<TileWorldException>(() => TileMigrationAdapter.Prepare(fixture.Path, new()));
        Assert.Equal(TileWorldRefusal.ManifestReadFailed, failure.Reason);
        Assert.Equal(fixture.Path, failure.SourceName);
        Assert.IsType<FileNotFoundException>(failure.InnerException);
    }

    private static TileCommand Case(uint step) =>
        Assert.Single(TileOracleRunner.FormatCases(TileOracleRunner.FixtureRoot), command => command.Step == step);

    internal static TileWorldLoadOptions Options(byte action, JsonException sentinel)
    {
        var options = new TileWorldLoadOptions();
        int caller = Environment.CurrentManagedThreadId;
        switch (action)
        {
            case 1:
                options.RegisterMigration(0, root =>
                {
                    Assert.Equal(caller, Environment.CurrentManagedThreadId);
                    Assert.Equal(0, (int)root["formatVersion"]!);
                    Assert.Equal("first", (string?)root["id"]);
                    root["id"] = "migrated";
                    root["formatVersion"] = 999;
                    return root;
                });
                goto case 2;
            case 2:
                options.RegisterMigration(-1, root =>
                {
                    Assert.Equal(caller, Environment.CurrentManagedThreadId);
                    Assert.Equal(-1, (int)root["formatVersion"]!);
                    return new JsonObject { ["FormatVersion"] = 747, ["formatVersion"] = 888, ["id"] = "first" };
                });
                break;
            case 3:
                options.RegisterMigration(0, _ => null!);
                break;
            case 4:
                options.RegisterMigration(0, _ => throw sentinel);
                break;
            case 5:
                options.RegisterMigration(0, root => { root["planeHeight"] = 2.5f; return root; });
                break;
            case 6:
                options.RegisterMigration(0, root => root);
                break;
        }
        return options;
    }

    private static TileRow[] Refusal(Exception failure, string path, Exception? sentinel = null)
    {
        if (ReferenceEquals(sentinel, failure))
            return ManifestOracle.Refused(untyped: ManifestOracle.CallbackException);
        if (failure.GetType() == typeof(ArgumentException))
            return ManifestOracle.Refused(untyped: ManifestOracle.DuplicateRootKey);
        if (failure.GetType() == typeof(InvalidOperationException))
            return ManifestOracle.Refused(untyped: ManifestOracle.UnicodeDecodeFailure);
        var refused = Assert.IsType<TileWorldException>(failure);
        Assert.Equal(path, refused.SourceName);
        Assert.NotNull(refused.Reason);
        if (refused.Reason == TileWorldRefusal.ManifestJsonMalformed)
            Assert.IsAssignableFrom<JsonException>(refused.InnerException);
        return ManifestOracle.Refused((uint)refused.Reason.Value, refused.Field, refused.FormatVersion,
            refused.SupportedFormatVersion, refused.PlaneCount, refused.TileSize, refused.MigrationFrom, refused.MigrationTo);
    }

    private static void AddHeader(List<TileRow> rows, TileWorldManifest m) => ManifestOracle.AddHeader(rows, new()
    {
        Schema = m.Schema, FormatVersion = m.FormatVersion, Id = m.Id, DisplayName = m.DisplayName,
        TileSize = m.TileSize, PlaneCount = m.PlaneCount, PlaneHeight = m.PlaneHeight, NextObjectId = m.NextObjectId,
        CatalogPaths = m.CatalogPaths?.ToArray(),
        Regions = m.Regions?.Select(region => region is null ? null : new ManifestOracle.Region
        { Rx = region.Rx, Rz = region.Rz, Hash = region.Hash }).ToArray(),
        Markers = m.Markers?.Select(marker => marker is null ? null : new ManifestOracle.Marker
        {
            Name = marker.Name, X = marker.X, Z = marker.Z, Plane = marker.Plane, Tags = marker.Tags?.ToArray(),
        }).ToArray(),
    });

    internal sealed class ManifestFile : IDisposable
    {
        internal string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("tile-manifest-").FullName;
        internal string Path => System.IO.Path.Combine(Directory, "world.json");

        internal ManifestFile(byte[] bytes) => File.WriteAllBytes(Path, bytes);
        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
