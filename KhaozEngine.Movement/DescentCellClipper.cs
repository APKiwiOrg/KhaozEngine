using System;
using System.Collections.Generic;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

internal static class DescentCellClipper
{
    readonly record struct Vertex(double X, double Z, DescentPoint? Crossing)
    {
        internal DescentPoint Exact => Crossing ?? new(X, Z);

        internal int Side(bool alongX, long boundary, DescentNumber exactBoundary)
        {
            if (Crossing is { } exact)
                return (alongX ? exact.X : exact.Z).CompareTo(exactBoundary);
            return Order(alongX ? X : Z).CompareTo(boundary);
        }

        internal static Vertex Intersect(Vertex a, Vertex b, bool alongX, DescentNumber boundary)
        {
            var first = a.Exact;
            var second = b.Exact;
            var axis = alongX ? first.X : first.Z;
            var end = alongX ? second.X : second.Z;
            var t = (boundary - axis) / (end - axis);
            var point = alongX ? new DescentPoint(boundary, first.Z + (second.Z - first.Z) * t)
                : new DescentPoint(first.X + (second.X - first.X) * t, boundary);
            return new(0, 0, point);
        }
    }

    internal static List<DescentPoint> Clip(ReadOnlySpan<PhysicsEvidencePoint> points,
        double left, double bottom, double right, double top, bool allowContained, out DescentNumber? fullArea)
    {
        fullArea = null;
        long west = Order(left), east = Order(right), south = Order(bottom), north = Order(top);
        long minX = long.MaxValue, maxX = long.MinValue, minZ = long.MaxValue, maxZ = long.MinValue;
        foreach (var point in points)
        {
            long x = Order(point.X), z = Order(point.Z);
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minZ = Math.Min(minZ, z);
            maxZ = Math.Max(maxZ, z);
        }
        if (west > east || south > north)
            return ClipInverted(points, left, bottom, right, top);

        bool width = west != east, height = south != north;
        if (points.IsEmpty || height && (maxX < west || minX > east) || width && (maxZ < south || minZ > north))
            return [];
        if (allowContained && points.Length == 3 && width && height &&
            minX < west && east < maxX && minZ < south && north < maxZ)
        {
            DescentPoint lower = new(left, bottom), upper = new(right, top);
            if (Contained(points, lower, upper) is { } rectangle)
            {
                fullArea = new DescentNumber(2) * (upper.X - lower.X) * (upper.Z - lower.Z);
                return rectangle;
            }
        }

        bool cutSouth = width && minZ < south, cutEast = height && maxX > east;
        bool cutNorth = width && maxZ > north, cutWest = height && minX < west;
        if (!(cutSouth || cutEast || cutNorth || cutWest)) return DescentGeometry.Project(points);

        var polygon = new List<Vertex>(points.Length + 4);
        foreach (var point in points) polygon.Add(new(point.X, point.Z, null));
        var scratch = new List<Vertex>(polygon.Capacity);
        if (cutSouth) Cut(alongX: false, south, bottom, inward: 1);
        if (cutEast) Cut(alongX: true, east, right, inward: -1);
        if (cutNorth) Cut(alongX: false, north, top, inward: -1);
        if (cutWest) Cut(alongX: true, west, left, inward: 1);
        var result = new List<DescentPoint>(polygon.Count);
        foreach (var vertex in polygon) result.Add(vertex.Exact);
        return result;

        void Cut(bool alongX, long boundary, double value, int inward)
        {
            if (polygon.Count == 0) return;
            scratch.Clear();
            var exactBoundary = new DescentNumber(value);
            var previous = polygon[^1];
            int last = previous.Side(alongX, boundary, exactBoundary) * inward;
            foreach (var current in polygon)
            {
                int side = current.Side(alongX, boundary, exactBoundary) * inward;
                if ((last < 0) != (side < 0))
                    scratch.Add(last == 0 ? previous : side == 0 ? current : Vertex.Intersect(previous, current, alongX, exactBoundary));
                if (side >= 0) scratch.Add(current);
                previous = current;
                last = side;
            }
            (polygon, scratch) = (scratch, polygon);
        }
    }

    static List<DescentPoint>? Contained(ReadOnlySpan<PhysicsEvidencePoint> points, DescentPoint lower, DescentPoint upper)
    {
        DescentPoint a = new(points[0].X, points[0].Z), b = new(points[1].X, points[1].Z), c = new(points[2].X, points[2].Z);
        int winding = DescentGeometry.Cross(a, b, c).Sign;
        if (winding == 0 || !StrictlyInside(a, b, lower, upper, winding) ||
            !StrictlyInside(b, c, lower, upper, winding) || !StrictlyInside(c, a, lower, upper, winding)) return null;
        DescentPoint lowerRight = new(upper.X, lower.Z), upperLeft = new(lower.X, upper.Z);
        return winding > 0 ? [lower, lowerRight, upper, upperLeft] : [lower, upperLeft, upper, lowerRight];
    }

    static bool StrictlyInside(DescentPoint a, DescentPoint b, DescentPoint lower, DescentPoint upper, int winding)
    {
        var dx = b.X - a.X;
        var dz = b.Z - a.Z;
        // An affine edge predicate reaches its minimum inward distance at this rectangle corner.
        var x = dz.Sign * winding > 0 ? upper.X : lower.X;
        var z = dx.Sign * winding < 0 ? upper.Z : lower.Z;
        return (dx * (z - a.Z) - dz * (x - a.X)).Sign == winding;
    }

    static List<DescentPoint> ClipInverted(ReadOnlySpan<PhysicsEvidencePoint> points, double left, double bottom, double right, double top)
    {
        DescentPoint lowerLeft = new(left, bottom), lowerRight = new(right, bottom),
            upperRight = new(right, top), upperLeft = new(left, top);
        var polygon = DescentGeometry.Clip(DescentGeometry.Project(points), lowerLeft, lowerRight);
        polygon = DescentGeometry.Clip(polygon, lowerRight, upperRight);
        polygon = DescentGeometry.Clip(polygon, upperRight, upperLeft);
        return DescentGeometry.Clip(polygon, upperLeft, lowerLeft);
    }

    static long Order(double value)
    {
        long bits = BitConverter.DoubleToInt64Bits(value);
        if ((bits & 0x7ff0000000000000L) == 0x7ff0000000000000L) throw new ArgumentOutOfRangeException(nameof(value));
        // Integer ordering preserves subnormals when the caller flushes floating point inputs.
        return bits < 0 ? long.MinValue - bits : bits;
    }
}
