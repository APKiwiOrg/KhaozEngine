using System;
using System.Numerics;
using Point = KhaozEngine.MapDoc.Surfaces.MapRingGrid.Point;

namespace KhaozEngine.MapDoc.Surfaces;

internal static class MapRingRational
{
    internal static bool TryProject(ReadOnlySpan<MapExactXz> ring, Span<Point> points, out bool fits128)
    {
        fits128 = false;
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
        fits128 = Bits(maxX) + Bits(maxZ) + Bits(maxDenominator) <= 124;
        // Six products of three 64-bit components also fit in the signed 256-bit predicate.
        return true;
    }

    static int Bits(ulong value) => 64 - BitOperations.LeadingZeroCount(value);

    internal readonly struct Edge(Point a, Point b)
    {
        readonly Int128 _x = (Int128)a.Z * b.Denominator - (Int128)a.Denominator * b.Z;
        readonly Int128 _z = (Int128)a.Denominator * b.X - (Int128)a.X * b.Denominator;
        readonly Int128 _constant = (Int128)a.X * b.Z - (Int128)a.Z * b.X;

        internal bool Meets(Point c, Point d, bool extended = false)
        {
            int sideC = Side(c, extended), sideD = Side(d, extended);
            if (sideC == sideD && sideC != 0) return false;
            var other = new Edge(c, d);
            int sideA = other.Side(a, extended), sideB = other.Side(b, extended);
            return sideC * sideD < 0 && sideA * sideB < 0 ||
                sideC == 0 && Contains(c) || sideD == 0 && Contains(d) ||
                sideA == 0 && other.Contains(a) || sideB == 0 && other.Contains(b);
        }

        int Side(Point p, bool extended) => extended
            ? (MapRingInteger256.Product(_x, p.X) + MapRingInteger256.Product(_z, p.Z) +
                MapRingInteger256.Product(_constant, p.Denominator)).Sign
            : Int128.Sign(_x * p.X + _z * p.Z + _constant * p.Denominator);

        bool Contains(Point p) =>
            Between(a.X, a.Denominator, b.X, b.Denominator, p.X, p.Denominator) &&
            Between(a.Z, a.Denominator, b.Z, b.Denominator, p.Z, p.Denominator);

        static bool Between(long a, long da, long b, long db, long p, long dp) =>
            ((Int128)p * da).CompareTo((Int128)a * dp) * ((Int128)p * db).CompareTo((Int128)b * dp) <= 0;
    }
}
