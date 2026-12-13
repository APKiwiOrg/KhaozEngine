using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileOracleTests
{
    private const string HeightAtTarget =
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileWorldDocument::HeightAt(System.Single,System.Single,System.Int32)->System.Single";

    [Fact]
    public void FrozenPathsRejectReroutedHelper()
    {
        Assert.Null(TileOracleDependencies.Check(typeof(TileOracleTests), nameof(FrozenRoute)));
        TileOracleDependencies.Violation? refusal = TileOracleDependencies.Check(typeof(TileOracleTests), nameof(Rerouted));
        Assert.NotNull(refusal);
        Assert.Equal(HeightAtTarget, refusal.Target);
        Assert.Null(TileOracleDependencies.Check());
    }

    [Fact]
    public void CompiledSwitchReachesReroutedArm()
    {
        Assert.Null(TileOracleDependencies.Check(typeof(TileOracleTests), nameof(FrozenSwitch)));
        var refusal = TileOracleDependencies.Check(typeof(TileOracleTests), nameof(ReroutedSwitch));
        Assert.NotNull(refusal);
        Assert.Equal(HeightAtTarget, refusal.Target);
    }

    private static float FrozenSwitch(int selector)
    {
        switch (selector)
        {
            case 0: return 1f;
            case 1: return 2f;
            case 2: return 3f;
            case 3: return 4f;
            case 4: return 5f;
            case 5: return FrozenRoute();
            default: return 0f;
        }
    }

    private static float ReroutedSwitch(int selector, TileWorldDocument document)
    {
        switch (selector)
        {
            case 0: return 1f;
            case 1: return 2f;
            case 2: return 3f;
            case 3: return 4f;
            case 4: return 5f;
            case 5: return Rerouted(document);
            default: return 0f;
        }
    }

    internal static float Rerouted(TileWorldDocument document)
    {
        return Height(document);

        static float Height(TileWorldDocument doc) => doc.HeightAt(0f, 0f, 0);
    }

    internal static float FrozenRoute() => Forward(TileOracleWitness.InterpolateHeight(0f, 1f, 2f, 3f, 0.5f, 0.5f));

    private static T Forward<T>(T value) => value;

    [Fact]
    public void FramedProtocolPreservesOrderedFieldsAndRawCodeUnits()
    {
        TileCommand[] commands = TileRowCodec.ReadCommands(Fixture("tiles.trace"));
        TileRowFrame[] expected = TileRowCodec.ReadRows(Fixture("tiles.expected"));
        TileOracleRunner.CheckSteps(TileOracleRunner.Common(), commands, expected);
        TileRowFrame[] actual = commands.Select(command => TileRowCodec.EncodeFrame(command.Step, TileOracleRunner.Evaluate(command))).ToArray();
        Assert.All(expected.Select((frame, i) => (frame, i)),
            row => Assert.Null(TileRowCodec.FirstDifference(row.frame, actual[row.i])));
        Assert.Equal(File.ReadAllText(Path.Combine(TileOracleRunner.FixtureRoot, "tiles.sha256")),
            TileOracleRunner.Digests(commands, actual));
    }

    [Fact]
    public void InventoryAccountsForEveryPairedAndPendingStep()
    {
        using var document = JsonDocument.Parse(Fixture("inventory.json"));
        JsonElement inventory = document.RootElement;
        Assert.Equal(SourceInventory.Control, inventory.GetProperty("control").GetString());
        Assert.Equal(SourceInventory.ControlTree, inventory.GetProperty("tree").GetString());
        Assert.Equal(TileRowCodec.Schema, inventory.GetProperty("schema").GetUInt32());
        Assert.Equal(TileOracleRunner.Hash(Fixture(Path.Combine("format1", "cases.json"))),
            inventory.GetProperty("formatCasesSha256").GetString());
        TileCommand[] common = TileOracleRunner.Common();
        Assert.Equal(common.Length, inventory.GetProperty("commonCount").GetInt32());
        Assert.Equal(common.Select(command => command.Step), StepIds("common"));
        Assert.Equal(TileOracleRunner.Pending(TileOracleRunner.FixtureRoot).Select(command => command.Step), StepIds("pending"));

        uint[] StepIds(string group) => inventory.GetProperty(group).EnumerateArray()
            .Select(row => row.GetProperty("step").GetUInt32()).ToArray();
    }

    [NativeTheory]
    [InlineData(1001u)]
    [InlineData(1002u)]
    [InlineData(1003u)]
    [InlineData(1004u)]
    [InlineData(1005u)]
    [InlineData(1006u)]
    public void W0cWitnessMatchesFrozenRows(uint step) =>
        CheckPending(Assert.Single(TileOracleRunner.Pending(TileOracleRunner.FixtureRoot), command => command.Step == step));

    [Theory]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("trailing")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("reordered")]
    public void CommonStreamRefusesInvalidStepSequence(string fault)
    {
        byte[] trace = Fixture("tiles.trace");
        TileRowFrame[] expected = TileRowCodec.ReadRows(Fixture("tiles.expected"));
        const int header = 32, commandSize = 13;
        switch (fault)
        {
            case "duplicate":
                trace[header + commandSize] = 1;
                break;
            case "unknown":
                trace[header + 4] = 0;
                break;
            case "trailing":
                trace = [.. trace, 0];
                break;
            case "missing":
                trace = trace[..(header + commandSize)];
                trace[28] = 1;
                break;
            case "extra":
                trace = [.. trace, .. trace[header..(header + commandSize)]];
                trace[28] = 3;
                trace[header + 2 * commandSize] = 3;
                break;
            case "reordered":
                trace = [.. trace[..header], .. trace[(header + commandSize)..], .. trace[header..(header + commandSize)]];
                break;
        }
        Assert.Throws<InvalidDataException>(() =>
            TileOracleRunner.CheckSteps(TileOracleRunner.Common(), TileRowCodec.ReadCommands(trace), expected));
    }

    internal static void CheckPending(TileCommand command)
    {
        using var inventory = JsonDocument.Parse(Fixture("inventory.json"));
        JsonElement pending = Assert.Single(inventory.RootElement.GetProperty("pending").EnumerateArray(),
            row => row.GetProperty("step").GetUInt32() == command.Step);
        Assert.Equal((uint)command.Opcode, pending.GetProperty("opcode").GetUInt32());
        Assert.Equal("managed", Assert.Single(pending.GetProperty("executingSides").EnumerateArray()).GetString());
        Assert.Equal(command.Payload, Convert.FromHexString(pending.GetProperty("input").GetString()!));
        TileRowFrame expected = TileRowCodec.DecodeFrame(Convert.FromHexString(pending.GetProperty("expected").GetString()!));
        Assert.Null(TileRowCodec.FirstDifference(expected, TileRowCodec.EncodeFrame(command.Step, TileOracleRunner.Evaluate(command))));
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(TileOracleRunner.FixtureRoot, name));
}
