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
