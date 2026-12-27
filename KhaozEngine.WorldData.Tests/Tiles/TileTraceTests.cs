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
        var common = Common();
        CheckSteps(common, commands, expected);
        byte[] inventory = File.ReadAllBytes(Path.Combine(FixtureRoot, "inventory.json"));
        using var document = JsonDocument.Parse(inventory);
        var pending = Pending(FixtureRoot).ToArray();
        TileInventory.Validate(document.RootElement, common, pending);
        CheckFixtures("common", commands);
        CheckFixtures("pending", pending);
        for (int i = 0; i < commands.Length; i++)
        {
            var frozen = TileRowCodec.EncodeFrame(commands[i].Step, Portable(commands[i]));
            Assert.Null(TileRowCodec.FirstDifference(expected[i], frozen));
        }

        var actual = new TileRowFrame[commands.Length];
        for (int i = 0; i < commands.Length; i++)
        {
            actual[i] = Replay(commands[i]);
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

        void CheckFixtures(string group, TileCommand[] steps)
        {
            var entries = document.RootElement.GetProperty(group).EnumerateArray().ToArray();
            Assert.Equal(steps.Length, entries.Length);
            for (int i = 0; i < steps.Length; i++) TileOracleTests.CheckFixture(steps[i], entries[i]);
        }
    }

    private static TileRowFrame Replay(TileCommand command) => command.Opcode switch
    {
        _ when TileUnbuildableSteps.Contains(command.Step) => TileRowCodec.EncodeFrame(command.Step, Portable(command)),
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
        TileOpcode.Coordinates when command.Step >= LatticeOracle.First => TileLatticeParityTests.Replay(command),
        TileOpcode.Coordinates => TileCoordinatesRows.Replay(command),
        TileOpcode.Ground when command.Step >= GroundRayOracle.First => TileGroundRayParityTests.Replay(command),
        TileOpcode.Ground when command.Step >= DrawnOracle.First => TileDrawnParityTests.Replay(command),
        TileOpcode.Ground when command.Step >= MeshOracle.First => TileMeshParityTests.Replay(command),
        TileOpcode.Ground => TileCellsParityTests.Replay(command),
        TileOpcode.Collision when command.Step >= RebakeOracle.First => TileRebakeParityTests.Replay(command),
        TileOpcode.Collision when command.Step >= BakeOracle.First => TileBakeParityTests.Replay(command),
        TileOpcode.Collision when command.Step >= MovementOracle.First => TileMovementParityTests.Replay(command),
        TileOpcode.Collision => TileMapParityTests.Replay(command),
        TileOpcode.Pathfinder => TilePathRows.Replay(command),
        TileOpcode.Placement => TilePlacementParityTests.Replay(command),
        TileOpcode.Walk when command.Step >= WalkOracle.First => TileWalkParityTests.Replay(command),
        TileOpcode.Walk => TileWalkRowsParityTests.Replay(command),
        TileOpcode.Boxes when command.Step >= PhysicsRowsOracle.First => TilePhysicsRowsParityTests.Replay(command),
        TileOpcode.Boxes when command.Step >= BoxesOracle.First => TileBoxParityTests.Replay(command),
        TileOpcode.Boxes => TileLowestParityTests.Replay(command),
        TileOpcode.Water when command.Step >= WaterOracle.First => TileWaterParityTests.Replay(command),
        TileOpcode.Water => TileWaterMaskParityTests.Replay(command),
        TileOpcode.Clearance when command.Step >= ClearanceRulesOracle.First => TileClearanceRuleRows.Replay(command),
        TileOpcode.Clearance when command.Step >= PlanOracle.First => TilePlanParityTests.Replay(command),
        TileOpcode.Clearance when command.Step >= ProbeOracle.First => TileProbeRows.Replay(command),
        TileOpcode.Clearance when command.Step >= SolidOracle.First => TileSolidRows.Replay(command),
        TileOpcode.Clearance => TileGeometryRows.Replay(command),
        TileOpcode.Channels when command.Step >= ObjectChannelOracle.First => TileObjectChannelRows.Replay(command),
        TileOpcode.Channels when command.Step >= ReachChannelOracle.First => TileWalkChannelRows.Replay(command),
        TileOpcode.Channels when command.Step >= WaterChannelOracle.First => TileWaterChannelRows.Replay(command),
        TileOpcode.Channels => TileGroundChannelRows.Replay(command),
        TileOpcode.Cover when command.Step >= InteriorOracle.First => TileInteriorRows.Replay(command),
        TileOpcode.Cover when command.Step >= CoverChannelOracle.First => TileCoverChannelRows.Replay(command),
        TileOpcode.Cover => TileCoverRows.Replay(command),
        _ => throw new InvalidDataException($"Unregistered TileWorld step {command.Step}."),
    };
}
