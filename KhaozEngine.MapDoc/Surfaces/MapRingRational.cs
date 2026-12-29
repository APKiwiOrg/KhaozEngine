using System;
using System.Numerics;
using Point = KhaozEngine.MapDoc.Surfaces.MapRingGrid.Point;

namespace KhaozEngine.MapDoc.Surfaces;

internal static class MapRingRational
{
    internal static bool TryProject(ReadOnlySpan<MapExactXz> ring, Span<Point> points)
    {
        ulong maxX = 0, maxZ = 0, maxDenominator = 0;
        for (int i = 0; i < ring.Length; i++)
        {
            var corner = ring[i];
            long dx = corner.X.Denominator, dz = corner.Z.Denominator;
            Int128 denominator = dx / MapExactValue.Gcd(dx, dz) * dz;
            if (denominator > long.MaxValue) return false;
            Int128 x = corner.X.Numerator * (denominator / dx), z = corner.Z.Numerator * (denominator / dz);
            if (x < long.MinValue || x > long.MaxValue || z < long.MinValue || z > long.MaxValue) return false;
            points[i] = new((long)x, (long)z, (long)denominator);
            maxX = Math.Max(maxX, (ulong)Int128.Abs(x));
            maxZ = Math.Max(maxZ, (ulong)Int128.Abs(z));
            maxDenominator = Math.Max(maxDenominator, (ulong)denominator);
        }
        points[ring.Length] = points[0];
        // A homogeneous determinant has six terms, each bounded by the product of the three column maxima.
        return Bits(maxX) + Bits(maxZ) + Bits(maxDenominator) <= 124;
    }

    static int Bits(ulong value) => 64 - BitOperations.LeadingZeroCount(value);

    internal readonly struct Edge(Point a, Point b)
    {
        readonly Int128 _x = (Int128)a.Z * b.Denominator - (Int128)a.Denominator * b.Z;
        readonly Int128 _z = (Int128)a.Denominator * b.X - (Int128)a.X * b.Denominator;
        readonly Int128 _constant = (Int128)a.X * b.Z - (Int128)a.Z * b.X;

        internal bool Meets(Point c, Point d)
        {
            int sideC = Side(c), sideD = Side(d);
            if (sideC == sideD && sideC != 0) return false;
            var other = new Edge(c, d);
            int sideA = other.Side(a), sideB = other.Side(b);
            return sideC * sideD < 0 && sideA * sideB < 0 ||
                sideC == 0 && Contains(c) || sideD == 0 && Contains(d) ||
                sideA == 0 && other.Contains(a) || sideB == 0 && other.Contains(b);
        }

        int Side(Point p) => Int128.Sign(_x * p.X + _z * p.Z + _constant * p.Denominator);

        bool Contains(Point p) =>
            Between(a.X, a.Denominator, b.X, b.Denominator, p.X, p.Denominator) &&
            Between(a.Z, a.Denominator, b.Z, b.Denominator, p.Z, p.Denominator);

        static bool Between(long a, long da, long b, long db, long p, long dp) =>
            ((Int128)p * da).CompareTo((Int128)a * dp) * ((Int128)p * db).CompareTo((Int128)b * dp) <= 0;
    }
}
