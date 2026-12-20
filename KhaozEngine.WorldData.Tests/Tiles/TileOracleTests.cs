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
        TileRowFrame[] actual = commands.Select(command => TileRowCodec.EncodeFrame(command.Step, TileOracleRunner.Portable(command))).ToArray();
        Assert.All(expected.Select((frame, i) => (frame, i)),
            row => Assert.Null(TileRowCodec.FirstDifference(row.frame, actual[row.i])));
        Assert.Equal(File.ReadAllText(Path.Combine(TileOracleRunner.FixtureRoot, "tiles.sha256")),
            TileOracleRunner.Digests(commands, actual));
    }

    [Fact]
    public void MissingMiddleFieldReportsTheFirstDiscontinuity()
    {
        TileRowFrame expected = TileRowCodec.ReadRows(Fixture("tiles.expected"))[0];
        TileRow[] fields = TileOracleRunner.Evaluate(TileOracleRunner.Common()[0]);
        TileRowFrame actual = TileRowCodec.EncodeFrame(1, [.. fields[..6], .. fields[7..]]);

        Assert.Equal(new TileRowDifference(1, 6, 7, 8, "RawUtf16LE/1/00d8", "RawUtf16LE/1/fdff", TileRowChange.MissingField),
            TileRowCodec.FirstDifference(expected, actual));
        Assert.Equal(new TileRowDifference(1, 6, 8, 7, "RawUtf16LE/1/fdff", "RawUtf16LE/1/00d8", TileRowChange.ExtraField),
            TileRowCodec.FirstDifference(actual, expected));
    }

    [Theory]
    [InlineData("boolean")]
    [InlineData("utf16")]
    [InlineData("utf8")]
    public void MalformedPayloadReportsItsFieldAndBits(string kind)
    {
        TileRow row = kind switch
        {
            "boolean" => new(7, TileFieldType.Bool, 1),
            "utf16" => TileRow.String(7, TileFieldType.RawUtf16LE, "\ud800"),
            "utf8" => TileRow.String(7, TileFieldType.Utf8, "a"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        byte[] bytes = TileRowCodec.EncodeFrame(3, [row]).Bytes;
        (TileFieldFault fault, string bits) = kind switch
        {
            "boolean" => (TileFieldFault.InvalidBoolean, "02"),
            "utf16" => (TileFieldFault.OddUtf16, "00"),
            _ => (TileFieldFault.InvalidUtf8, "ff"),
        };
        if (kind == "utf16")
        {
            const int fieldLength = 14;
            bytes[fieldLength] = 1;
            bytes = bytes[..^1];
        }
        else
        {
            bytes[^1] = kind == "boolean" ? (byte)2 : (byte)0xff;
        }

        var failure = Assert.Throws<TileRowFormatException>(() => TileRowCodec.DecodeFrame(bytes));
        Assert.Equal(fault, failure.Fault);
        Assert.Equal(new TileFieldLocation(3, 0, 7), failure.Location);
        Assert.Equal(bits, failure.Bits);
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
        CheckFixture(Assert.Single(TileOracleRunner.Pending(TileOracleRunner.FixtureRoot), command => command.Step == step));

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
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(trace.AsSpan(28), 1);
                break;
            case "extra":
                trace = [.. trace, .. trace[header..(header + commandSize)]];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(trace.AsSpan(28), (uint)expected.Length + 1);
                trace[^commandSize] = 3;
                break;
            case "reordered":
                trace = [.. trace[..header], .. trace[(header + commandSize)..], .. trace[header..(header + commandSize)]];
                break;
        }
        Assert.Throws<InvalidDataException>(() =>
            TileOracleRunner.CheckSteps(TileOracleRunner.Common(), TileRowCodec.ReadCommands(trace), expected));
    }

    internal static TileRowFrame AssertEncoded(TileCommand command, byte[] fields)
    {
        byte[] frame = new byte[sizeof(uint) + fields.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(frame, command.Step);
        fields.CopyTo(frame, sizeof(uint));
        return CompareFrame(command, TileRowCodec.DecodeFrame(frame));
    }

    internal static TileRowFrame AssertRows(TileCommand command, TileRow[] actual) =>
        CompareFrame(command, TileRowCodec.EncodeFrame(command.Step, actual));

    private static TileRowFrame CompareFrame(TileCommand command, TileRowFrame actual)
    {
        var expected = TileRowCodec.EncodeFrame(command.Step, TileOracleRunner.Evaluate(command));
        Assert.Null(TileRowCodec.FirstDifference(expected, actual));
        return actual;
    }

    internal static void CheckFixture(TileCommand command)
    {
        using var inventory = JsonDocument.Parse(Fixture("inventory.json"));
        JsonElement entry = Assert.Single(inventory.RootElement.GetProperty("pending").EnumerateArray()
            .Concat(inventory.RootElement.GetProperty("common").EnumerateArray()),
            row => row.GetProperty("step").GetUInt32() == command.Step);
        CheckFixture(command, entry);
    }

    internal static void CheckFixture(TileCommand command, JsonElement entry)
    {
        Assert.Equal(command.Step, entry.GetProperty("step").GetUInt32());
        Assert.Equal((uint)command.Opcode, entry.GetProperty("opcode").GetUInt32());
        Assert.Equal(TileOracleRunner.ExecutingSides(command),
            entry.GetProperty("executingSides").EnumerateArray().Select(side => side.GetString()));
        Assert.Equal(command.Payload, Convert.FromHexString(entry.GetProperty("input").GetString()!));
        string? nativeInput = TileOracleRunner.NativeHeaderInput(command);
        if (nativeInput is null)
            Assert.False(entry.TryGetProperty("nativeInput", out _));
        else
            Assert.Equal(nativeInput, entry.GetProperty("nativeInput").GetString());
        if (command.Opcode == TileOpcode.Live && LiveOracle.Canonical(command.Step) is { } canonical)
            Assert.Equal(canonical, entry.GetProperty("liveCanonical").GetString());
        else
            Assert.False(entry.TryGetProperty("liveCanonical", out _));
        TileRowFrame expected = TileRowCodec.DecodeFrame(Convert.FromHexString(entry.GetProperty("expected").GetString()!));
        var actual = TileRowCodec.EncodeFrame(command.Step, TileOracleRunner.Evaluate(command));
        Assert.Null(TileRowCodec.FirstDifference(expected, actual));
        if (command.Opcode == TileOpcode.Live)
            Assert.Equal(actual.Bytes[4..], Convert.FromHexString(entry.GetProperty("liveInput").GetString()!));
        else
            Assert.False(entry.TryGetProperty("liveInput", out _));
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(TileOracleRunner.FixtureRoot, name));
}
