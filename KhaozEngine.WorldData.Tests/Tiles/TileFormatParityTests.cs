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
