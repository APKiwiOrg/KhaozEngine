using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Spaces;

internal static class MapMembershipCellContact
{
    // Both four-vertex polygons and the rectangle discovery iterators coexist within this workspace.
    internal const int RectangleWorkspaceBytes = 1024;

    internal static bool TryRectangle(IReadOnlyList<MapExactXz> polygon, out MapExactRect rectangle)
    {
        rectangle = default;
        if (polygon.Count != 4) return false;
        var a = polygon[0]; var b = polygon[1]; var c = polygon[2]; var d = polygon[3];
        if (a.X == c.X || a.Z == c.Z) return false;
        var horizontal = new MapExactXz(c.X, a.Z);
        var vertical = new MapExactXz(a.X, c.Z);
        if (!(b == horizontal && d == vertical || b == vertical && d == horizontal)) return false;
        bool xAscending = a.X.CompareTo(c.X) < 0, zAscending = a.Z.CompareTo(c.Z) < 0;
        rectangle = new(xAscending ? a.X : c.X, zAscending ? a.Z : c.Z,
            xAscending ? c.X : a.X, zAscending ? c.Z : a.Z);
        return true;
    }

    readonly record struct ContactPoint(MapExactXz Exact, double X, double Z)
    {
        internal ContactPoint(MapExactXz exact) : this(exact, exact.X.ToDouble(), exact.Z.ToDouble()) { }
    }

    internal static bool Touches(IReadOnlyList<MapExactXz> a, IReadOnlyList<MapExactXz> b)
    {
        if (a.Count != 4 || b.Count != 4) return TouchesExact(a, b);
        Span<ContactPoint> left = stackalloc ContactPoint[4], right = stackalloc ContactPoint[4];
        double magnitude = 1;
        for (int i = 0; i < 4; i++)
        {
            var p = left[i] = new(a[i]);
            var q = right[i] = new(b[i]);
            magnitude = Math.Max(magnitude, Math.Max(Math.Max(Math.Abs(p.X), Math.Abs(p.Z)), Math.Max(Math.Abs(q.X), Math.Abs(q.Z))));
        }
        // With unit roundoff u, conversion and determinant evaluation together cost less than 256u * magnitude squared.
        double error = (magnitude * magnitude) * (1.0 / (1L << 44));
        return !Separated(left, right, error) && !Separated(right, left, error);
    }

    static bool Separated(ReadOnlySpan<ContactPoint> a, ReadOnlySpan<ContactPoint> b, double error)
    {
        for (int edge = 0; edge < 4; edge++)
        {
            var start = a[edge]; var end = a[(edge + 1) & 3];
            int inside = Orientation(start, end, a[(edge + 2) & 3], error);
            bool outside = true;
            for (int i = 0; i < 4 && outside; i++)
                outside = Orientation(start, end, b[i], error) * inside < 0;
            if (outside) return true;
        }
        return false;
    }

    static int Orientation(ContactPoint a, ContactPoint b, ContactPoint c, double error)
    {
        double cross = (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
        return cross > error ? 1 : cross < -error ? -1 : MapMembershipExact.Orientation(a.Exact, b.Exact, c.Exact);
    }

    internal static bool TouchesExact(IReadOnlyList<MapExactXz> a, IReadOnlyList<MapExactXz> b) =>
        !Separated(a, b) && !Separated(b, a);

    static bool Separated(IReadOnlyList<MapExactXz> a, IReadOnlyList<MapExactXz> b)
    {
        for (int edge = 0; edge < a.Count; edge++)
        {
            int inside = MapMembershipExact.Orientation(a[edge], a[(edge + 1) % a.Count], a[(edge + 2) % a.Count]);
            bool outside = true;
            for (int i = 0; i < b.Count; i++)
                outside &= MapMembershipExact.Orientation(a[edge], a[(edge + 1) % a.Count], b[i]) * inside < 0;
            if (outside) return true;
        }
        return false;
    }
}
