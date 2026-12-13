using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;

namespace KhaozEngine.Tests.WorldData;

internal static class TileOracleRunner
{
    internal const uint FamilyWidth = 1000;

    internal static TileRow[] Evaluate(in TileCommand input) => input.Opcode switch
    {
        TileOpcode.Protocol => Protocol(input.Payload[0]),
        TileOpcode.W0c => TileOracleWitness.Evaluate(input),
        TileOpcode.Manifest => TileOracleWitness.MinimalManifest(input),
        _ => throw new InvalidOperationException(),
    };

    private static TileRow[] Protocol(byte selector)
    {
        if (selector == 1)
            return [new(1, TileFieldType.Bool, 1), TileRow.String(2, TileFieldType.Utf8, "é𐀀")];
        if (selector != 0)
            throw new InvalidOperationException();

        float zero = selector;
        double wideZero = zero;
        return
        [
            new(1, TileFieldType.Bool, 0),
            new(2, TileFieldType.U32, 1),
            new(3, TileFieldType.I32, 0),
            new(4, TileFieldType.I32, Present: false),
            TileRow.String(5, TileFieldType.Utf8, null),
            TileRow.String(6, TileFieldType.Utf8, ""),
            TileRow.String(7, TileFieldType.RawUtf16LE, "\ud800"),
            TileRow.String(8, TileFieldType.RawUtf16LE, "\ufffd"),
            TileRow.Float(9, zero), TileRow.Float(10, -zero),
            TileRow.Float(11, zero / zero), TileRow.Double(12, wideZero / wideZero),
            new(13, TileFieldType.F32, 0x7fc00123),
            new(14, TileFieldType.Sha256, Bytes: new byte[32]),
        ];
    }

    internal static TileCommand[] Common() => [TileOracleInput.Protocol(1, 0), TileOracleInput.Protocol(2, 1)];

    internal static TileOpcode[] CommonFamilies() => [TileOpcode.Protocol];

    internal static IEnumerable<TileCommand> Pending(string root)
    {
        yield return Witness(1001, 0, -53.3690071105957f, 0f, 35.00184631347656f, 35.00185012817383f);
        yield return Witness(1002, 0, 106.7380142211914f, 0f, 35.018035888671875f, 35.01803970336914f);
        yield return Witness(1003, 0, 0f, 90f, 40f, 55f);
        yield return Witness(1004, 1, 0f, -90f, 40f, 55f);
        yield return Witness(1005, 2, 0f, 0f, 40f, 55f);
        yield return Witness(1006, -1, 0f, 0f, 40f, 55f);
        foreach (TileCommand command in TileFormatParityTests.Cases(root))
            yield return command;
    }

    internal static string FixtureRoot => Path.Combine(AppContext.BaseDirectory, "Fixtures", "tiles");

    internal static bool InFamily(uint step, TileOpcode opcode) =>
        Enum.IsDefined(opcode) && step != 0 && step / FamilyWidth == (uint)opcode - 1;

    internal static void CheckSteps(TileCommand[] roster, TileCommand[] actual, TileRowFrame[] expected)
    {
        if (roster.Length == 0 || roster.Length != actual.Length || roster.Length != expected.Length)
            throw new InvalidDataException($"TileWorld step count differs ({roster.Length}/{actual.Length}/{expected.Length}).");
        if (!roster.Select(command => command.Opcode).Distinct().SequenceEqual(CommonFamilies()))
            throw new InvalidDataException("TileWorld common family order or coverage differs from its registration.");
        for (int i = 0; i < roster.Length; i++)
        {
            TileCommand command = roster[i];
            if (!InFamily(command.Step, command.Opcode) || command.Step != actual[i].Step ||
                command.Step != expected[i].Step || command.Opcode != actual[i].Opcode ||
                !command.Payload.AsSpan().SequenceEqual(actual[i].Payload))
                throw new InvalidDataException($"TileWorld command at ordinal {i} differs for expected step {command.Step}.");
        }
    }

    internal static string Digests(TileCommand[] commands, TileRowFrame[] frames)
    {
        var result = new StringBuilder();
        for (int i = 0; i < frames.Length; i++)
            result.Append(FormattableString.Invariant($"step {frames[i].Step} {Hash(frames[i].Bytes)}\n"));
        foreach (var family in commands.Select((command, i) => (command.Opcode, frames[i].Bytes)).GroupBy(row => row.Opcode))
            result.Append(FormattableString.Invariant($"family {(uint)family.Key} {HashFrames(family.Select(row => row.Bytes))}\n"));
        return result.Append($"all {HashFrames(frames.Select(frame => frame.Bytes))}\n").ToString();
    }

    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string HashFrames(IEnumerable<byte[]> frames)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (byte[] frame in frames)
            hash.AppendData(frame);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static TileCommand Witness(uint step, int rotation, float yaw, float box, float from, float to)
    {
        byte[] payload = new byte[20];
        BinaryPrimitives.WriteInt32LittleEndian(payload, rotation);
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(4), yaw);
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(8), box);
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(12), from);
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(16), to);
        return TileOracleInput.W0c(step, payload);
    }
}
