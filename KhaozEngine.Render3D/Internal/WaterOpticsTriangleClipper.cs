using System.Collections.Generic;
using P = KhaozEngine.Render3D.Internal.WaterOpticsExactPoint;
using R = KhaozEngine.Render3D.Internal.WaterOpticsExact;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Exact clipping and subtraction for convex triangle support.</summary>
internal static class WaterOpticsTriangleClipper
{
    internal readonly record struct Edge(R X, R Z, R Constant)
    {
        internal static Edge Through(P a, P b, int inward)
        {
            R x = (a.Z - b.Z) * inward, z = (b.X - a.X) * inward;
            return new(x, z, -(x * a.X + z * a.Z));
        }

        internal R Evaluate(P point) => X * point.X + Z * point.Z + Constant;
    }

    internal static bool ContainsRectangle(WaterOpticsExactTriangle triangle, R minX, R minZ, R maxX, R maxZ) =>
        NonnegativeCorner(triangle.AB, minX, minZ, maxX, maxZ)
        && NonnegativeCorner(triangle.BC, minX, minZ, maxX, maxZ)
        && NonnegativeCorner(triangle.CA, minX, minZ, maxX, maxZ);

    private static bool NonnegativeCorner(Edge edge, R minX, R minZ, R maxX, R maxZ)
    {
        // The minimum of a linear edge equation over a rectangle is attained at this corner.
        P corner = new(edge.X.Sign >= 0 ? minX : maxX, edge.Z.Sign >= 0 ? minZ : maxZ);
        return edge.Evaluate(corner).Sign >= 0;
    }

    internal static List<P> Intersect(WaterOpticsExactTriangle a, WaterOpticsExactTriangle b)
    {
        List<P> polygon = [a.A, a.B, a.C];
        return Clip(Clip(Clip(polygon, b.AB), b.BC), b.CA);
    }

    internal static void Subtract(List<P> polygon, WaterOpticsExactTriangle triangle, List<List<P>> result)
    {
        // The three outside pieces are disjoint in area. A residual with area is a hole.
        List<P>? remaining = Split(polygon, triangle.AB, result);
        if (remaining is null) return;
        remaining = Split(remaining, triangle.BC, result);
        if (remaining is null) return;
        Split(remaining, triangle.CA, result);
    }

    private static List<P>? Split(List<P> polygon, Edge edge, List<List<P>> result)
    {
        var distances = new R[polygon.Count];
        bool positive = false, negative = false;
        for (int i = 0; i < polygon.Count; i++)
        {
            R distance = edge.Evaluate(polygon[i]);
            distances[i] = distance;
            positive |= distance.Sign > 0;
            negative |= distance.Sign < 0;
        }
        if (!negative) return polygon;
        if (!positive)
        {
            result.Add(polygon);
            return null;
        }

        var inside = new List<P>();
        var outside = new List<P>();
        int previous = polygon.Count - 1;
        for (int current = 0; current < polygon.Count; current++)
        {
            int here = distances[current].Sign, before = distances[previous].Sign;
            if (here * before < 0)
            {
                P crossing = Interpolate(polygon[previous], polygon[current], distances[previous], distances[current]);
                inside.Add(crossing);
                outside.Add(crossing);
            }
            if (here >= 0) inside.Add(polygon[current]);
            if (here <= 0) outside.Add(polygon[current]);
            previous = current;
        }
        result.Add(outside);
        return inside;
    }

    internal static bool HasArea(List<P> polygon)
    {
        if (polygon.Count < 3) return false;
        R area = 0;
        for (int i = 1; i + 1 < polygon.Count; i++) area += P.Cross(polygon[0], polygon[i], polygon[i + 1]);
        return area.Sign != 0;
    }

    private static List<P> Clip(List<P> polygon, Edge edge)
    {
        if (polygon.Count == 0) return polygon;
        var result = new List<P>();
        P previous = polygon[^1];
        R previousDistance = edge.Evaluate(previous);
        foreach (P current in polygon)
        {
            R distance = edge.Evaluate(current);
            if (distance.Sign * previousDistance.Sign < 0)
                result.Add(Interpolate(previous, current, previousDistance, distance));
            if (distance.Sign >= 0) result.Add(current);
            previous = current;
            previousDistance = distance;
        }
        return result;
    }

    private static P Interpolate(P a, P b, R first, R second)
    {
        R t = first / (first - second);
        return new(a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t);
    }
}
