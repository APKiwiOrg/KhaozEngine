using System;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

public class DescentNumberParityTests
{
    [Fact]
    [Trait("Issue", "2441")]
    public void Binary64ConversionAndOperationsKeepTheBigIntegerResults()
    {
        double[] boundaries =
        [
            0, -0.0, double.MaxValue, -double.MaxValue,
            BitConverter.Int64BitsToDouble(1), BitConverter.Int64BitsToDouble(long.MinValue | 1),
            Math.ScaleB(1, -1022), Math.ScaleB(1, -62), Math.ScaleB(1, -63),
            Math.ScaleB(1, 62), Math.ScaleB(1, 63), Math.BitDecrement(Math.ScaleB(1, 63)),
            Math.BitIncrement(0.5), -Math.BitIncrement(0.5)
        ];
        foreach (double value in boundaries)
        {
            Check(new(value), new(value));
            CheckPair(value, value);
            CheckPair(value, -3);
        }
        var rng = new Random(7421);
        for (int i = 0; i < 192; i++)
            CheckPair(Dyadic(), Dyadic());

        CheckPair(Math.ScaleB(1, 62), Math.ScaleB(1, 62) + 1024);
        CheckPair(Math.ScaleB(1, -62), Math.ScaleB(1, -63));
        Assert.Throws<DivideByZeroException>(() => new DescentNumber(1) / default(DescentNumber));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DescentNumber(double.PositiveInfinity));

        double Dyadic() => Math.ScaleB(rng.NextInt64(-(1L << 52), 1L << 52), rng.Next(-1074, 970));
    }

    [Fact]
    [Trait("Issue", "2441")]
    public void ClippingAndHeightKeepExactEdgesAndThinTriangleResults()
    {
        double edge = Math.BitDecrement(1);
        PhysicsEvidencePoint[][] triangles =
        [
            [new(0, 1, 0), new(1, 1, 0), new(1, 1, 1)],
            [new(edge, -1, 0), new(1, 0, 1), new(Math.BitIncrement(1), 1, 0)],
            [new(1, 0, 0), new(1, 2, 0.5), new(1, 4, 1)],
            [new(0, -1, 0), new(0.5, 0, 0.5), new(1, 1, 1)],
            [new(0, 4, 0), new(1.25, 5, 0.25), new(0.5, 6, 1.25)]
        ];
        foreach (var triangle in triangles)
        {
            var reference = ReferenceDescentGeometry.Cell(triangle, edge, 0, 0.5);
            var actual = DescentGeometry.Cell(triangle, edge, 0, 0.5);
            var area = ReferenceDescentGeometry.Area2(reference);
            Check(area, DescentGeometry.Area2(actual));
            Assert.Equal(reference.Count, actual.Count);
            for (int i = 0; i < actual.Count; i++)
            {
                Check(reference[i].X, actual[i].X);
                Check(reference[i].Z, actual[i].Z);
                if (area.Sign != 0)
                    Check(ReferenceDescentGeometry.Height(triangle, reference[i]), DescentGeometry.Height(triangle, actual[i]));
            }
        }
    }

    static void CheckPair(double a, double b)
    {
        var first = new ReferenceDescentNumber(a);
        var other = new ReferenceDescentNumber(b);
        var x = new DescentNumber(a);
        var y = new DescentNumber(b);
        Check(first + other, x + y);
        Check(first - other, x - y);
        Check(first * other, x * y);
        if (other.Sign != 0) Check(first / other, x / y);
        Assert.Equal(Math.Sign(first.CompareTo(other)), Math.Sign(x.CompareTo(y)));
        Assert.Equal(first.Equals(other), x.Equals(y));
    }

    static void Check(ReferenceDescentNumber expected, DescentNumber actual)
    {
        var canonical = new DescentNumber(expected.Numerator, expected.Denominator);
        Assert.Equal(canonical, actual);
        Assert.Equal(expected.Sign, actual.Sign);
        Assert.Equal(expected.GetHashCode(), actual.GetHashCode());
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.Value), BitConverter.DoubleToInt64Bits(actual.Value));
    }
}
