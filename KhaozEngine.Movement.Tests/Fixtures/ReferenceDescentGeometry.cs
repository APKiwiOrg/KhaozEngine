using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Movement.Fixtures;

internal readonly struct ReferenceDescentNumber : IComparable<ReferenceDescentNumber>, IEquatable<ReferenceDescentNumber>
{
    readonly BigInteger _n, _d;
    BigInteger D => _d.IsZero ? BigInteger.One : _d;
    ReferenceDescentNumber(BigInteger n, BigInteger d)
    {
        if (d.Sign < 0) { n = -n; d = -d; }
        if (d.IsZero) throw new DivideByZeroException();
        BigInteger gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(n), d);
        _n = n / gcd; _d = d / gcd;
    }
    internal ReferenceDescentNumber(double value)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        long bits = BitConverter.DoubleToInt64Bits(value);
        int exponent = (int)((bits >> 52) & 2047);
        long mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent != 0) mantissa |= 1L << 52;
        int shift = (exponent == 0 ? -1022 : exponent - 1023) - 52;
        BigInteger n = bits < 0 ? -new BigInteger(mantissa) : new BigInteger(mantissa);
        BigInteger numerator = shift < 0 ? n : n << shift;
        BigInteger denominator = shift < 0 ? BigInteger.One << -shift : BigInteger.One;
        BigInteger gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
        _n = numerator / gcd;
        _d = denominator / gcd;
    }
    internal BigInteger Numerator => _n;
    internal BigInteger Denominator => D;
    internal int Sign => _n.Sign;
    internal double Value => (double)_n / (double)D;
    public int CompareTo(ReferenceDescentNumber b) => (_n * b.D).CompareTo(b._n * D);
    public bool Equals(ReferenceDescentNumber b) => CompareTo(b) == 0;
    public override bool Equals(object? obj) => obj is ReferenceDescentNumber q && Equals(q);
    public override int GetHashCode() { var gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(_n), D); return HashCode.Combine(_n / gcd, D / gcd); }
    public static ReferenceDescentNumber operator +(ReferenceDescentNumber a, ReferenceDescentNumber b) => new(a._n * b.D + b._n * a.D, a.D * b.D);
    public static ReferenceDescentNumber operator -(ReferenceDescentNumber a, ReferenceDescentNumber b) => new(a._n * b.D - b._n * a.D, a.D * b.D);
    public static ReferenceDescentNumber operator *(ReferenceDescentNumber a, ReferenceDescentNumber b) => new(a._n * b._n, a.D * b.D);
    public static ReferenceDescentNumber operator /(ReferenceDescentNumber a, ReferenceDescentNumber b) => new(a._n * b.D, a.D * b._n);
    public static bool operator <(ReferenceDescentNumber a, ReferenceDescentNumber b) => a.CompareTo(b) < 0;
    public static bool operator >(ReferenceDescentNumber a, ReferenceDescentNumber b) => a.CompareTo(b) > 0;
    public static bool operator <=(ReferenceDescentNumber a, ReferenceDescentNumber b) => a.CompareTo(b) <= 0;
    public static bool operator >=(ReferenceDescentNumber a, ReferenceDescentNumber b) => a.CompareTo(b) >= 0;
}

internal readonly record struct ReferenceDescentPoint(ReferenceDescentNumber X, ReferenceDescentNumber Z)
{
    internal ReferenceDescentPoint(double x, double z) : this(new ReferenceDescentNumber(x), new ReferenceDescentNumber(z)) { }
    internal static ReferenceDescentPoint Mix(ReferenceDescentPoint a, ReferenceDescentPoint b, ReferenceDescentNumber t) =>
        new(a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t);
}

internal static class ReferenceDescentGeometry
{
    internal static List<ReferenceDescentPoint> Project(ReadOnlySpan<PhysicsEvidencePoint> points)
    {
        var result = new List<ReferenceDescentPoint>(points.Length);
        foreach (var p in points) result.Add(new(p.X, p.Z));
        return result;
    }
    internal static ReferenceDescentNumber Area2(IReadOnlyList<ReferenceDescentPoint> polygon)
    {
        ReferenceDescentNumber area = default;
        for (int i = 0; i < polygon.Count; i++)
        { var a = polygon[i]; var b = polygon[(i + 1) % polygon.Count]; area += a.X * b.Z - b.X * a.Z; }
        return area.Sign < 0 ? default(ReferenceDescentNumber) - area : area;
    }
    internal static ReferenceDescentNumber Cross(ReferenceDescentPoint a, ReferenceDescentPoint b, ReferenceDescentPoint p) =>
        (b.X - a.X) * (p.Z - a.Z) - (b.Z - a.Z) * (p.X - a.X);
    internal static List<ReferenceDescentPoint> Clip(List<ReferenceDescentPoint> input, ReferenceDescentPoint a, ReferenceDescentPoint b)
        => Clip(input, point => Cross(a, b, point));

    internal static List<ReferenceDescentPoint> Clip(List<ReferenceDescentPoint> input,
        Func<ReferenceDescentPoint, ReferenceDescentNumber> distance)
    {
        var output = new List<ReferenceDescentPoint>();
        if (input.Count == 0) return output;
        var previous = input[^1];
        var last = distance(previous);
        foreach (var point in input)
        {
            var current = distance(point);
            if ((last.Sign < 0) != (current.Sign < 0)) output.Add(ReferenceDescentPoint.Mix(previous, point, last / (last - current)));
            if (current.Sign >= 0) output.Add(point);
            previous = point; last = current;
        }
        return output;
    }
    internal static List<ReferenceDescentPoint> Cell(ReadOnlySpan<PhysicsEvidencePoint> points, double x, double z, double size)
    {
        var polygon = Project(points);
        polygon = Clip(polygon, new(x, z), new(x + size, z));
        polygon = Clip(polygon, new(x + size, z), new(x + size, z + size));
        polygon = Clip(polygon, new(x + size, z + size), new(x, z + size));
        return Clip(polygon, new(x, z + size), new(x, z));
    }
    internal static List<ReferenceDescentPoint> Overlap(List<ReferenceDescentPoint> first, List<ReferenceDescentPoint> second)
    {
        if (second.Count < 3) return [];
        ReferenceDescentNumber signedArea = default;
        for (int i = 0; i < second.Count; i++)
        {
            var a = second[i];
            var b = second[(i + 1) % second.Count];
            signedArea += a.X * b.Z - b.X * a.Z;
        }

        var result = first;
        for (int i = 0; i < second.Count; i++)
        {
            var a = second[i];
            var b = second[(i + 1) % second.Count];
            result = signedArea.Sign < 0 ? Clip(result, b, a) : Clip(result, a, b);
        }
        return result;
    }

    internal static ReferenceDescentNumber Height(ReadOnlySpan<PhysicsEvidencePoint> points, ReferenceDescentPoint p)
    {
        var a = points[0]; var b = points[1]; var c = points[2];
        var x = new ReferenceDescentNumber(a.X); var z = new ReferenceDescentNumber(a.Z); var y = new ReferenceDescentNumber(a.Y);
        var ux = new ReferenceDescentNumber(b.X) - x; var uz = new ReferenceDescentNumber(b.Z) - z; var uy = new ReferenceDescentNumber(b.Y) - y;
        var vx = new ReferenceDescentNumber(c.X) - x; var vz = new ReferenceDescentNumber(c.Z) - z; var vy = new ReferenceDescentNumber(c.Y) - y;
        var determinant = ux * vz - uz * vx;
        return y + ((p.X - x) * vz - (p.Z - z) * vx) / determinant * uy +
            (ux * (p.Z - z) - uz * (p.X - x)) / determinant * vy;
    }
}
