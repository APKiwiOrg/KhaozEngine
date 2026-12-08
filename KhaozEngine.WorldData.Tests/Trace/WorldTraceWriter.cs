using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Trace;

/// <summary>Appends scalar bits in little-endian order and marks the start of each named step.</summary>
internal sealed class WorldTraceWriter
{
    private readonly ArrayBufferWriter<byte> _bytes = new();
    private readonly List<(string Name, int Offset)> _steps = [];

    internal ReadOnlySpan<byte> Bytes => _bytes.WrittenSpan;
    internal IReadOnlyList<(string Name, int Offset)> Steps => _steps;

    public void Add(float value) => Add(BitConverter.SingleToInt32Bits(value));
    public void Add(double value) => Add(BitConverter.DoubleToInt64Bits(value));

    public void Add(int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(_bytes.GetSpan(sizeof(int)), value);
        _bytes.Advance(sizeof(int));
    }

    public void Add(long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(_bytes.GetSpan(sizeof(long)), value);
        _bytes.Advance(sizeof(long));
    }

    public void Add(ReadOnlySpan<byte> bytes) => _bytes.Write(bytes);

    public void Step(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _steps.Add((name, _bytes.WrittenCount));
    }
}
