using System;
using System.Numerics;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Render3D.WaterOpticsBigIntegerReference;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class WaterOpticsExactNumberTests
{
    [Theory]
    [InlineData(62, 61)]
    [InlineData(63, 62)]
    [InlineData(64, 63)]
    [InlineData(127, 126)]
    public void OperationsAndOrderingAgreeWithBigIntegerAcrossStorageLimits(int numeratorBits, int denominatorBits)
    {
        BigInteger numerator = (BigInteger.One << numeratorBits) - 1;
        BigInteger denominator = (BigInteger.One << denominatorBits) + 1;
        var first = new ReferenceFraction(numerator, denominator);
        var other = new ReferenceFraction(-denominator, numerator);
        var a = new WaterOpticsExact(numerator, denominator);
        var b = new WaterOpticsExact(-denominator, numerator);

        Check(first + other, a + b);
        Check(first - other, a - b);
        Check(first * other, a * b);
        Check(first / other, a / b);
        Check(-first, -a);
        Assert.Equal(first.CompareTo(other), a.CompareTo(b));
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void NegativeNumeratorBoundaryNegatesAndCancelsExactly()
    {
        BigInteger boundary = BigInteger.One << 63;
        var negative = WaterOpticsExact.From(MathF.ScaleB(1f, 62)) * -2;

        Check(new ReferenceFraction(-boundary, BigInteger.One), negative);
        Check(new ReferenceFraction(boundary, BigInteger.One), -negative);
        Assert.Equal(default, negative + -negative);
    }

    [Fact]
    public void MixedStorageOrdersFractionsWithEqualBinary64Values()
    {
        BigInteger boundary = BigInteger.One << 63;
        var small = new WaterOpticsExact(boundary - 1, boundary - 2);
        var wide = new WaterOpticsExact(boundary, boundary - 1);

        Assert.True(small.CompareTo(wide) > 0);
        Assert.True(wide.CompareTo(small) < 0);
        Assert.NotEqual(small, wide);
    }

    [Theory]
    [InlineData(0x00000001)]
    [InlineData(unchecked((int)0x80000000))]
    [InlineData(0x20800000)]
    [InlineData(0x20000000)]
    [InlineData(0x5e800000)]
    [InlineData(0x5f000000)]
    [InlineData(0x7f7fffff)]
    public void Binary32DecodesToTheSameCanonicalFraction(int bits)
    {
        float value = BitConverter.Int32BitsToSingle(bits);
        var decoded = WaterOpticsExact.From(value);
        Check(ReferenceFraction.From(value), decoded);
        Check(ReferenceFraction.From(value) * 2, decoded * 2);
        Check(ReferenceFraction.From(value) / 2, decoded / 2);
    }

    private static void Check(ReferenceFraction expected, WaterOpticsExact value)
    {
        var canonical = new WaterOpticsExact(expected.Numerator, expected.Denominator);
        Assert.Equal(canonical, value);
        Assert.Equal(0, value.CompareTo(canonical));
        Assert.Equal(canonical.GetHashCode(), value.GetHashCode());
    }
}
