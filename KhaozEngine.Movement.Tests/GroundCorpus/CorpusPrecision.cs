using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Xunit;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal static class CorpusPrecision
{
    internal readonly record struct MathField(int Offset, int Width);

    internal static void AssertMap(byte[] current, byte[] recorded, List<MathField> mathFields)
    {
        Assert.Equal(current.Length, recorded.Length);
        foreach (var (offset, width) in mathFields)
        {
            var actual = current.AsSpan(offset, width);
            var expected = recorded.AsSpan(offset, width);
            if (width == sizeof(float))
                AssertOneUlp(BinaryPrimitives.ReadSingleLittleEndian(actual), BinaryPrimitives.ReadSingleLittleEndian(expected));
            else
                AssertOneUlp(BinaryPrimitives.ReadDoubleLittleEndian(actual), BinaryPrimitives.ReadDoubleLittleEndian(expected));
            expected.CopyTo(actual);
        }
        Assert.Equal(recorded, current);
    }

    internal static void AssertOneUlp(double current, double recorded)
    {
        long bits = BitConverter.DoubleToInt64Bits(recorded);
        Assert.True(bits == BitConverter.DoubleToInt64Bits(current) ||
            bits == BitConverter.DoubleToInt64Bits(Math.BitDecrement(current)) ||
            bits == BitConverter.DoubleToInt64Bits(Math.BitIncrement(current)),
            $"Recorded double {recorded:R} differs from {current:R} by more than one step.");
    }

    private static void AssertOneUlp(float current, float recorded)
    {
        int bits = BitConverter.SingleToInt32Bits(recorded);
        Assert.True(bits == BitConverter.SingleToInt32Bits(current) ||
            bits == BitConverter.SingleToInt32Bits(MathF.BitDecrement(current)) ||
            bits == BitConverter.SingleToInt32Bits(MathF.BitIncrement(current)),
            $"Recorded single {recorded:R} differs from {current:R} by more than one step.");
    }
}
