using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;

namespace KhaozEngine.Tests.WorldData;

internal enum TileFieldType : byte
{
    Bool = 1, U8 = 2, U16 = 3, U32 = 4, U64 = 5, I16 = 6, I32 = 7, I64 = 8,
    F32 = 9, F64 = 10, Utf8 = 11, Bytes = 12, Sha256 = 13, I8 = 14, RawUtf16LE = 0x10,
}

internal readonly record struct TileRow(uint Id, TileFieldType Type, ulong Bits = 0,
    string? Text = null, byte[]? Bytes = null, bool Present = true)
{
    internal static TileRow Float(uint id, float value) =>
        new(id, TileFieldType.F32, float.IsNaN(value) ? 0x7fc00000u : BitConverter.SingleToUInt32Bits(value));

    internal static TileRow Double(uint id, double value) =>
        new(id, TileFieldType.F64, double.IsNaN(value) ? 0x7ff8000000000000ul : BitConverter.DoubleToUInt64Bits(value));

    internal static TileRow String(uint id, TileFieldType type, string? value) =>
        new(id, type, Text: value, Present: value is not null);
}

internal readonly record struct TileWireField(uint Id, TileFieldType Type, bool Present, byte[] Bytes)
{
    internal string WireValue => $"{Type}/{(Present ? 1 : 0)}/{Convert.ToHexStringLower(Bytes)}";
}

internal sealed record TileRowFrame(uint Step, TileWireField[] Fields, byte[] Bytes);
internal enum TileRowChange { DifferentStep, DifferentField, MissingField, ExtraField }
internal sealed record TileRowDifference(uint Step, int Ordinal, uint? ExpectedField, uint? ActualField,
    string? ExpectedBits, string? ActualBits, TileRowChange Change);

internal enum TileFieldFault { UnknownType, InvalidPresence, AbsentPayload, InvalidWidth,
    InvalidBoolean, OddUtf16, InvalidUtf8, TruncatedPayload }

internal readonly record struct TileFieldLocation(uint? Step, int Ordinal, uint Field);

internal sealed class TileRowFormatException(TileFieldFault fault, TileFieldLocation location, string bits)
    : IOException($"{fault} at step {location.Step}, ordinal {location.Ordinal}, field {location.Field}, bits {bits}.")
{
    internal TileFieldFault Fault { get; } = fault;
    internal TileFieldLocation Location { get; } = location;
    internal string Bits { get; } = bits;
}

internal static class TileRowCodec
{
    internal const uint Schema = 1;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static byte[] Encode(ReadOnlySpan<TileRow> rows) => EncodeFields(rows, null);

    private static byte[] EncodeFields(ReadOnlySpan<TileRow> rows, uint? step)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((uint)rows.Length);
        for (int i = 0; i < rows.Length; i++)
        {
            TileRow row = rows[i];
            var location = new TileFieldLocation(step, i, row.Id);
            int width = Width(row.Type) ?? throw Malformed(TileFieldFault.UnknownType, location, []);
            byte[] bytes = row.Present ? EncodeValue(row, width) : [];
            Validate(row.Type, row.Present ? (byte)1 : (byte)0, bytes, location);
            writer.Write(row.Id);
            writer.Write((byte)row.Type);
            writer.Write(row.Present);
            writer.Write((uint)bytes.Length);
            writer.Write(bytes);
        }
        return buffer.ToArray();
    }

    internal static TileRowFrame EncodeFrame(uint step, ReadOnlySpan<TileRow> rows)
    {
        byte[] fields = EncodeFields(rows, step);
        byte[] frame = new byte[sizeof(uint) + fields.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, step);
        fields.CopyTo(frame, sizeof(uint));
        return DecodeFrame(frame);
    }

    internal static TileRowFrame DecodeFrame(ReadOnlySpan<byte> bytes)
    {
        var reader = new WireReader(bytes);
        TileRowFrame frame = ReadFrame(ref reader);
        reader.End();
        return frame;
    }

    internal static TileCommand[] ReadCommands(ReadOnlySpan<byte> bytes)
    {
        var reader = new WireReader(bytes);
        var commands = new TileCommand[ReadHeader(ref reader, 12)];
        var seen = new HashSet<uint>();
        for (int i = 0; i < commands.Length; i++)
        {
            uint step = reader.Word();
            var opcode = (TileOpcode)reader.Word();
            CheckStep(step, seen);
            if (!TileOracleRunner.InFamily(step, opcode))
                throw new InvalidDataException($"Step {step} has unknown or mismatched opcode {(uint)opcode}.");
            commands[i] = new TileCommand(step, opcode, reader.Block().ToArray());
        }
        reader.End();
        return commands;
    }

    internal static TileRowFrame[] ReadRows(ReadOnlySpan<byte> bytes)
    {
        var reader = new WireReader(bytes);
        var frames = new TileRowFrame[ReadHeader(ref reader, 8)];
        var seen = new HashSet<uint>();
        for (int i = 0; i < frames.Length; i++)
        {
            frames[i] = ReadFrame(ref reader);
            CheckStep(frames[i].Step, seen);
        }
        reader.End();
        return frames;
    }

    internal static TileRowDifference? FirstDifference(TileRowFrame expected, TileRowFrame actual)
    {
        if (expected.Step != actual.Step)
            return new(expected.Step, -1, null, null, expected.Step.ToString(), actual.Step.ToString(), TileRowChange.DifferentStep);

        TileWireField[] wanted = expected.Fields, observed = actual.Fields;
        int shared = Math.Min(wanted.Length, observed.Length);
        for (int i = 0; i < shared; i++)
        {
            if (SameField(wanted[i], observed[i])) continue;

            TileRowChange change = TileRowChange.DifferentField;
            if (wanted.Length > observed.Length && AppearsAfter(wanted, i, observed[i]))
                change = TileRowChange.MissingField;
            else if (observed.Length > wanted.Length && AppearsAfter(observed, i, wanted[i]))
                change = TileRowChange.ExtraField;
            return Difference(i, wanted[i], observed[i], change);
        }
        if (shared < wanted.Length) return Difference(shared, wanted[shared], null, TileRowChange.MissingField);
        if (shared < observed.Length) return Difference(shared, null, observed[shared], TileRowChange.ExtraField);
        return null;

        TileRowDifference Difference(int i, TileWireField? want, TileWireField? got, TileRowChange change) =>
            new(expected.Step, i, want?.Id, got?.Id, want?.WireValue, got?.WireValue, change);
    }

    private static bool SameField(TileWireField expected, TileWireField actual) =>
        expected.Id == actual.Id && expected.Type == actual.Type && expected.Present == actual.Present &&
        expected.Bytes.AsSpan().SequenceEqual(actual.Bytes);

    private static bool AppearsAfter(TileWireField[] fields, int ordinal, TileWireField key)
    {
        for (int i = ordinal + 1; i < fields.Length; i++)
            if (SameField(fields[i], key)) return true;
        return false;
    }

    private static int ReadHeader(ref WireReader reader, int frameWidth)
    {
        if (!reader.Take(4).SequenceEqual("KETT"u8) || reader.Word() != Schema ||
            !reader.Take(20).SequenceEqual(Convert.FromHexString(SourceInventory.Control)))
            throw new InvalidDataException("Invalid TileWorld row magic, schema or control pin.");
        return reader.Count(frameWidth);
    }

    private static TileRowFrame ReadFrame(ref WireReader reader)
    {
        ReadOnlySpan<byte> start = reader.Remaining;
        uint step = reader.Word();
        var fields = new TileWireField[reader.Count(10)];
        for (int i = 0; i < fields.Length; i++)
        {
            uint id = reader.Word();
            var type = (TileFieldType)reader.Take(1)[0];
            byte presence = reader.Take(1)[0];
            uint length = reader.Word();
            var location = new TileFieldLocation(step, i, id);
            if (length > (uint)reader.Remaining.Length)
                throw Malformed(TileFieldFault.TruncatedPayload, location, reader.Remaining);
            ReadOnlySpan<byte> bytes = reader.Take((int)length);
            Validate(type, presence, bytes, location);
            fields[i] = new(id, type, presence == 1, bytes.ToArray());
        }
        return new(step, fields, start[..(start.Length - reader.Remaining.Length)].ToArray());
    }

    private static void CheckStep(uint step, HashSet<uint> seen)
    {
        if (step == 0 || !seen.Add(step))
            throw new InvalidDataException($"Invalid or duplicate step {step}.");
    }

    private static byte[] EncodeValue(TileRow row, int width)
    {
        switch (row.Type)
        {
            case TileFieldType.Utf8:
                return StrictUtf8.GetBytes(row.Text!);
            case TileFieldType.RawUtf16LE:
                string units = row.Text!;
                byte[] raw = new byte[checked(units.Length * 2)];
                for (int i = 0; i < units.Length; i++)
                    BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(i * 2), units[i]);
                return raw;
            case TileFieldType.Bytes:
            case TileFieldType.Sha256:
                return row.Bytes!;
            default:
                Span<byte> bits = stackalloc byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(bits, row.Bits);
                return bits[..width].ToArray();
        }
    }

    private static void Validate(TileFieldType type, byte presence, ReadOnlySpan<byte> bytes, TileFieldLocation location)
    {
        int width = Width(type) ?? throw Malformed(TileFieldFault.UnknownType, location, bytes);
        if (presence > 1) throw Malformed(TileFieldFault.InvalidPresence, location, bytes);
        if (presence == 0)
        {
            if (!bytes.IsEmpty) throw Malformed(TileFieldFault.AbsentPayload, location, bytes);
            return;
        }

        if (width >= 0 && bytes.Length != width) throw Malformed(TileFieldFault.InvalidWidth, location, bytes);
        if (type == TileFieldType.Bool && bytes[0] > 1) throw Malformed(TileFieldFault.InvalidBoolean, location, bytes);
        if (type == TileFieldType.RawUtf16LE && (bytes.Length & 1) != 0)
            throw Malformed(TileFieldFault.OddUtf16, location, bytes);
        if (type == TileFieldType.Utf8)
        {
            try { _ = StrictUtf8.GetCharCount(bytes); }
            catch (DecoderFallbackException) { throw Malformed(TileFieldFault.InvalidUtf8, location, bytes); }
        }
    }

    private static TileRowFormatException Malformed(TileFieldFault fault, TileFieldLocation location, ReadOnlySpan<byte> bytes) =>
        new(fault, location, Convert.ToHexStringLower(bytes));

    private static int? Width(TileFieldType type) => type switch
    {
        TileFieldType.Bool or TileFieldType.I8 or TileFieldType.U8 => 1,
        TileFieldType.I16 or TileFieldType.U16 => 2,
        TileFieldType.I32 or TileFieldType.U32 or TileFieldType.F32 => 4,
        TileFieldType.I64 or TileFieldType.U64 or TileFieldType.F64 => 8,
        TileFieldType.Sha256 => 32,
        TileFieldType.Utf8 or TileFieldType.RawUtf16LE or TileFieldType.Bytes => -1,
        _ => null,
    };

    private ref struct WireReader(ReadOnlySpan<byte> bytes)
    {
        internal ReadOnlySpan<byte> Remaining = bytes;

        internal ReadOnlySpan<byte> Take(int count)
        {
            if ((uint)count > (uint)Remaining.Length) throw new InvalidDataException("Truncated TileWorld frame.");
            ReadOnlySpan<byte> value = Remaining[..count];
            Remaining = Remaining[count..];
            return value;
        }

        internal uint Word() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        internal ReadOnlySpan<byte> Block() => Take(checked((int)Word()));

        internal int Count(int entryWidth)
        {
            uint count = Word();
            if (count > (uint)(Remaining.Length / entryWidth))
                throw new InvalidDataException("TileWorld frame count exceeds the available bytes.");
            return (int)count;
        }

        internal void End()
        {
            if (!Remaining.IsEmpty) throw new InvalidDataException("Trailing TileWorld stream data.");
        }
    }
}
