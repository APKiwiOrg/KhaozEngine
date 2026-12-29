using System;
using System.Collections.Generic;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

internal readonly record struct DescentPoint(DescentNumber X, DescentNumber Z)
{
    internal DescentPoint(double x, double z) : this(new DescentNumber(x), new DescentNumber(z)) { }
    internal static DescentPoint Mix(DescentPoint a, DescentPoint b, DescentNumber t) =>
        new(a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t);
}

internal static class DescentGeometry
{
    internal static List<DescentPoint> Project(ReadOnlySpan<PhysicsEvidencePoint> points)
    {
        var result = new List<DescentPoint>(points.Length);
        foreach (var p in points) result.Add(new(p.X, p.Z));
        return result;
    }
    internal static DescentNumber Area2(IReadOnlyList<DescentPoint> polygon)
    {
        DescentNumber area = default;
        for (int i = 0; i < polygon.Count; i++)
        { var a = polygon[i]; var b = polygon[(i + 1) % polygon.Count]; area += a.X * b.Z - b.X * a.Z; }
        return area.Sign < 0 ? default(DescentNumber) - area : area;
    }
    internal static DescentNumber Cross(DescentPoint a, DescentPoint b, DescentPoint p) =>
        (b.X - a.X) * (p.Z - a.Z) - (b.Z - a.Z) * (p.X - a.X);
    internal static List<DescentPoint> Clip(List<DescentPoint> input, DescentPoint a, DescentPoint b)
    {
        var output = new List<DescentPoint>();
        if (input.Count == 0) return output;
        var previous = input[^1];
        var last = Cross(a, b, previous);
        foreach (var point in input)
        {
            var current = Cross(a, b, point);
            if ((last.Sign < 0) != (current.Sign < 0)) output.Add(DescentPoint.Mix(previous, point, last / (last - current)));
            if (current.Sign >= 0) output.Add(point);
            previous = point; last = current;
        }
        return output;
    }
    internal static List<DescentPoint> Cell(ReadOnlySpan<PhysicsEvidencePoint> points, double x, double z, double size) =>
        DescentCellClipper.Clip(points, x, z, x + size, z + size, allowContained: false, out _);

    internal static List<DescentPoint> Cell(ReadOnlySpan<PhysicsEvidencePoint> points, double x, double z, double size,
        out DescentNumber area)
    {
        var polygon = DescentCellClipper.Clip(points, x, z, x + size, z + size, allowContained: true, out var fullArea);
        area = fullArea ?? Area2(polygon);
        return polygon;
    }

    internal static List<DescentPoint> Overlap(List<DescentPoint> first, List<DescentPoint> second)
    {
        if (second.Count < 3) return [];
        DescentNumber signed = default;
        for (int i = 0; i < second.Count; i++)
        { var a = second[i]; var b = second[(i + 1) % second.Count]; signed += a.X * b.Z - b.X * a.Z; }
        var result = first;
        for (int i = 0; i < second.Count; i++)
        {
            var a = second[i]; var b = second[(i + 1) % second.Count];
            result = signed.Sign >= 0 ? Clip(result, a, b) : Clip(result, b, a);
        }
        return result;
    }
    internal static bool SameFromVertex(ReadOnlySpan<PhysicsEvidencePoint> first, ReadOnlySpan<PhysicsEvidencePoint> second, int start)
    {
        if (first.Length != second.Length) return false;
        for (int i = 0; i < first.Length; i++)
            if (first[i] != second[(i + start) % second.Length]) return false;
        return true;
    }
    internal static bool Contains(ReadOnlySpan<PhysicsEvidencePoint> points, double x, double z) =>
        ContainsPoint(Project(points), new(x, z));
    static bool ContainsPoint(List<DescentPoint> polygon, DescentPoint point)
    {
        int side = 0;
        for (int i = 0; i < polygon.Count; i++)
        { int sign = Cross(polygon[i], polygon[(i + 1) % polygon.Count], point).Sign; if (sign == 0) continue; if (side != 0 && side != sign) return false; side = sign; }
        return side != 0;
    }
    internal static DescentNumber Height(ReadOnlySpan<PhysicsEvidencePoint> points, DescentPoint p) =>
        new DescentHeightPlane(points).At(p);
}
