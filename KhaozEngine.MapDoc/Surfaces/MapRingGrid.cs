using System;

namespace KhaozEngine.MapDoc.Surfaces;

internal static class MapRingGrid
{
    internal enum Representation { CommonGrid, PerVertex, PerVertex256, Wide }

    internal static Representation Prepare(ReadOnlySpan<MapExactXz> ring, Span<Point> points)
    {
        if (TryProject(ring, points)) return Representation.CommonGrid;
        if (!MapRingRational.TryProject(ring, points, out bool fits128)) return Representation.Wide;
        return fits128 ? Representation.PerVertex : Representation.PerVertex256;
    }

    static bool TryProject(ReadOnlySpan<MapExactXz> ring, Span<Point> points)
    {
        long scaleX = 1, scaleZ = 1;
        foreach (var corner in ring)
            if (!Include(ref scaleX, corner.X.Denominator) || !Include(ref scaleZ, corner.Z.Denominator)) return false;

        Int128 originX = Scale(ring[0].X, scaleX), originZ = Scale(ring[0].Z, scaleZ);
        for (int i = 0; i < ring.Length; i++)
        {
            Int128 x = Scale(ring[i].X, scaleX) - originX, z = Scale(ring[i].Z, scaleZ) - originZ;
            // Leave a bit for subtraction between any two corners and a bit in Int128 for the determinant.
            const long reach = long.MaxValue / 2;
            if (x < -reach || x > reach || z < -reach || z > reach) return false;
            points[i] = new((long)x, (long)z);
        }
        points[ring.Length] = points[0];
        return true;
    }

    static bool Include(ref long scale, long denominator)
    {
        if (scale % denominator == 0) return true;
        Int128 common = scale / MapExactValue.Gcd(scale, denominator) * denominator;
        if (common > long.MaxValue) return false;
        scale = (long)common;
        return true;
    }

    static Int128 Scale(MapExactValue value, long scale) => (Int128)value.Numerator * (scale / value.Denominator);

    internal readonly record struct Point(long X, long Z, long Denominator = 1);

    internal readonly record struct Edge(Point A, Point B)
    {
        internal bool BoundsTouch(Edge other) =>
            Math.Min(A.X, B.X) <= Math.Max(other.A.X, other.B.X) &&
            Math.Min(other.A.X, other.B.X) <= Math.Max(A.X, B.X) &&
            Math.Min(A.Z, B.Z) <= Math.Max(other.A.Z, other.B.Z) &&
            Math.Min(other.A.Z, other.B.Z) <= Math.Max(A.Z, B.Z);

        internal bool Meets(Edge other)
        {
            int sideA = Side(other.A), sideB = Side(other.B);
            if (sideA == sideB && sideA != 0) return false;
            int otherA = other.Side(A), otherB = other.Side(B);
            return sideA * sideB < 0 && otherA * otherB < 0 ||
                sideA == 0 && Contains(other.A) || sideB == 0 && Contains(other.B) ||
                otherA == 0 && other.Contains(A) || otherB == 0 && other.Contains(B);
        }

        int Side(Point p) => Int128.Sign((Int128)(B.X - A.X) * (p.Z - A.Z) - (Int128)(B.Z - A.Z) * (p.X - A.X));

        bool Contains(Point p) =>
            Math.Min(A.X, B.X) <= p.X && p.X <= Math.Max(A.X, B.X) &&
            Math.Min(A.Z, B.Z) <= p.Z && p.Z <= Math.Max(A.Z, B.Z);
    }
}
