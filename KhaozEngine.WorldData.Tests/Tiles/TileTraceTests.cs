using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.WorldData.TileOracleRunner;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed class TileTraceTests(ITestOutputHelper output)
{
    [NativeFact]
    public void TileTraceMatchesGolden()
    {
        Assert.Null(TileOracleDependencies.Check());
        var commands = TileRowCodec.ReadCommands(File.ReadAllBytes(Path.Combine(FixtureRoot, "tiles.trace")));
        var expected = TileRowCodec.ReadRows(File.ReadAllBytes(Path.Combine(FixtureRoot, "tiles.expected")));
        CheckSteps(Common(), commands, expected);
        byte[] inventory = File.ReadAllBytes(Path.Combine(FixtureRoot, "inventory.json"));
        using var document = JsonDocument.Parse(inventory);
        var entries = document.RootElement.GetProperty("common").EnumerateArray().ToArray();
        Assert.Equal(commands.Length, entries.Length);
        var actual = new TileRowFrame[commands.Length];
        for (int i = 0; i < commands.Length; i++)
        {
            var command = commands[i];
            TileOracleTests.CheckFixture(command, entries[i]);
            var frozen = TileRowCodec.EncodeFrame(command.Step, Portable(command));
            Assert.Null(TileRowCodec.FirstDifference(expected[i], frozen));
            actual[i] = Replay(command);
            Assert.Null(TileRowCodec.FirstDifference(expected[i], actual[i]));
        }
        Assert.Equal(File.ReadAllText(Path.Combine(FixtureRoot, "tiles.sha256")), Digests(commands, actual));

        TileFormatParityTests.CheckEngineInventory(document.RootElement);
        foreach (var command in FormatCases(FixtureRoot).Where(c => c.Opcode == TileOpcode.Migration))
            TileFormatParityTests.ReplayMigration(command.Step);

        var families = commands.Select((command, i) => (command.Opcode, actual[i].Bytes))
            .GroupBy(row => row.Opcode).ToDictionary(group => (uint)group.Key,
                group => new { count = group.Count(), digest = HashFrames(group.Select(row => row.Bytes)) });
        output.WriteLine("KETT " + JsonSerializer.Serialize(new
        {
            schema = TileRowCodec.Schema,
            inventory = Hash(inventory),
            side = "managed",
            @case = typeof(TileTraceTests).FullName + "." + nameof(TileTraceMatchesGolden),
            families,
            all = HashFrames(actual.Select(row => row.Bytes)),
            companions = new { callbacks = "passed", residency = "passed" },
        }));
    }

    private static TileRowFrame Replay(TileCommand command) => command.Opcode switch
    {
        TileOpcode.Protocol => TileRowCodec.EncodeFrame(command.Step, Evaluate(command)),
        TileOpcode.Manifest when !OriginalReadback(command) => TileFormatParityTests.ReplayHeader(command),
        TileOpcode.Manifest or TileOpcode.Migration or TileOpcode.Metadata or TileOpcode.Region =>
            TileFormatParityTests.ReplayOriginal(command),
        TileOpcode.Catalog when CatalogReadback(command) => TileFormatParityTests.ReplayCatalog(command, native: true),
        TileOpcode.Catalog => TileFormatParityTests.ReplaySchema(command),
        TileOpcode.Live => TileLiveProjectionTests.ReplayLive(command),
        TileOpcode.Identity => TileFormatParityTests.ReplayIdentity(command),
        TileOpcode.Edit or TileOpcode.Unload or TileOpcode.Delete or TileOpcode.Reload =>
            TileResidencyTests.ReplayResidency(command, publish: true),
        _ => throw new InvalidDataException($"Unregistered TileWorld step {command.Step}."),
    };
}
