using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.MetadataOracle;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileFormatParityTests
{
    internal static TileCommand[] Cases(string root)
    {
        string directory = Path.Combine(root, "format1");
        using var cases = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "cases.json")));
        return cases.RootElement.EnumerateArray().Select(item =>
        {
            uint step = item.GetProperty("step").GetUInt32();
            byte[] bytes = item.TryGetProperty("file", out var file)
                ? File.ReadAllBytes(Path.Combine(directory, file.GetString()!))
                : item.TryGetProperty("fileHex", out var hex)
                    ? Convert.FromHexString(hex.GetString()!)
                    : Encoding.UTF8.GetBytes(item.GetProperty("json").GetString()!);
            if (item.TryGetProperty("metadata", out _))
                return TileOracleInput.Metadata(step, bytes);
            return item.TryGetProperty("migration", out var action)
                ? TileOracleInput.Migration(step, [action.GetByte(), .. bytes])
                : TileOracleInput.Manifest(step, bytes);
        }).ToArray();
    }

    public static IEnumerable<object[]> OriginalSteps() => Cases(TileOracleRunner.FixtureRoot)
        .Where(command => command.Opcode == TileOpcode.Manifest).Select(command => new object[] { command.Step });

    [Theory]
    [MemberData(nameof(OriginalSteps))]
    public void OriginalManifestMatchesFrozenRows(uint step)
    {
        TileCommand command = Case(step);
        TileOracleTests.CheckPending(command);
        using var fixture = new ManifestFile(command.Payload);
        var options = new TileWorldLoadOptions();

        var rows = new List<TileRow>();
        Exception? failure = Record.Exception(() => AddHeader(rows, TileWorldFile.ReadManifest(fixture.Directory, options)));
        AssertRows(command, failure is null ? rows.ToArray() : Refusal(failure, fixture.Path));

        if (failure is ArgumentException or InvalidOperationException || failure is TileWorldException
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
    }

    public static IEnumerable<object[]> MetadataSteps() => Cases(TileOracleRunner.FixtureRoot)
        .Where(command => command.Opcode == TileOpcode.Metadata).Select(command => new object[] { command.Step });

    [Theory]
    [MemberData(nameof(MetadataSteps))]
    public void IndexedMetadataMatchesFrozenRows(uint step)
    {
        TileCommand command = Case(step);
        TileOracleTests.CheckPending(command);
        using var fixture = new ManifestFile(command.Payload);
        TileWorldSource? source = null;
        Exception? failure = Record.Exception(() => { source = TileWorldSource.Open(fixture.Directory); });
        if (failure is not null)
        {
            AssertRows(command, MetadataRefusal(failure, fixture.Path));
            return;
        }

        TileWorldManifest manifest = TileWorldFile.ReadManifest(fixture.Directory, new());
        TileWorldDocument doc = source!.Document;
        manifest.Regions = source.KnownRegions.Select(key => new TileWorldManifestRegion
            { Rx = key.Rx, Rz = key.Rz, Hash = doc.UnloadedRegionHashes[key] }).ToList();
        manifest.Markers = source.Markers.Select(name =>
        {
            var marker = Assert.IsType<TileMarker>(source.FindMarker(name));
            var copy = Assert.IsType<TileMarker>(source.FindMarker(name));
            Assert.NotSame(marker, copy);
            if (marker.Tags is not null) Assert.NotSame(marker.Tags, copy.Tags);
            return new TileWorldManifestMarker
                { Name = marker.Name, X = marker.X, Z = marker.Z, Plane = marker.Plane, Tags = marker.Tags };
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
        var e = Assert.IsType<TileWorldException>(failure);
        Assert.Equal(path, e.SourceName);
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
    public void MigrationBoundaryMatchesFrozenOrderAndCallbackIdentity(uint step)
    {
        TileCommand command = Case(step);
        TileOracleTests.CheckPending(command);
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
            AddHeader(rows, TileWorldFile.ReadManifest(fixture.Directory, options));
            ManifestOracle.AddPrepared(rows, Encoding.UTF8.GetString(prepared.Utf8));
            AssertRows(command, rows.ToArray());
        }
        else
        {
            if (step == 3004)
                Assert.Same(sentinel, failure);
            AssertRows(command, Refusal(failure, fixture.Path, sentinel));
            var live = Assert.IsAssignableFrom<Exception>(
                Record.Exception(() => { _ = TileWorldFile.ReadManifest(fixture.Directory, options); }));
            AssertRows(command, Refusal(live, fixture.Path, sentinel));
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
        Assert.Single(Cases(TileOracleRunner.FixtureRoot), command => command.Step == step);

    private static TileWorldLoadOptions Options(byte action, JsonException sentinel)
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

    private static void AssertRows(TileCommand command, TileRow[] actual)
    {
        var expected = TileRowCodec.EncodeFrame(command.Step, TileOracleRunner.Evaluate(command));
        Assert.Null(TileRowCodec.FirstDifference(expected, TileRowCodec.EncodeFrame(command.Step, actual)));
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

    private sealed class ManifestFile : IDisposable
    {
        internal string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("tile-manifest-").FullName;
        internal string Path => System.IO.Path.Combine(Directory, "world.json");

        internal ManifestFile(byte[] bytes) => File.WriteAllBytes(Path, bytes);
        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
