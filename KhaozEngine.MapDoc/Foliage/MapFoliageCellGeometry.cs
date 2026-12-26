using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Foliage;

internal static class MapFoliageCellGeometry
{
    internal static MapExactRect UnitCell(MapRowDirection rows, long x, long z)
    {
        long nextZ = checked(z + 1);
        return rows == MapRowDirection.NegativeZ
            ? new(new(x, 1), new(checked(-nextZ), 1), new(checked(x + 1), 1), new(checked(-z), 1))
            : new(new(x, 1), new(z, 1), new(checked(x + 1), 1), new(nextZ, 1));
    }

    internal static void CheckPose(MapLatticeFrame frame, MapResourceTransform pose, MapCellRect possible)
    {
        // Inverse cell coordinates and forward freeze are monotone on each axis with the other held fixed.
        // Check all four extrema, including the extra corner of the last candidate cell.
        _ = LatticeBounds(frame, pose, possible.MinX, possible.MinZ, possible.MaxXExclusive, possible.MaxZExclusive);
    }

    internal static MapExactRect? SlotBounds(MapLatticeFrame frame, MapResourceTransform pose, MapPatchKey key, IEnumerable<int> slots)
    {
        int minX = 64, minZ = 64, maxX = -1, maxZ = -1;
        foreach (int slot in slots)
        {
            int x = slot % 64, z = slot / 64;
            minX = Math.Min(minX, x); minZ = Math.Min(minZ, z);
            maxX = Math.Max(maxX, x); maxZ = Math.Max(maxZ, z);
        }
        return maxX < 0 ? null : SlotBounds(frame, pose, key, minX, minZ, maxX + 1, maxZ + 1);
    }

    static MapExactRect SlotBounds(MapLatticeFrame frame, MapResourceTransform pose, MapPatchKey key,
        int x0, int z0, int x1, int z1)
    {
        long x = checked(key.SlotX * MapPatchKey.SlotCells), z = checked(key.SlotZ * MapPatchKey.SlotCells);
        return LatticeBounds(frame, pose, checked(x + x0), checked(z + z0), checked(x + x1), checked(z + z1));
    }

    static MapExactRect LatticeBounds(MapLatticeFrame frame, MapResourceTransform pose, long x0, long z0, long x1, long z1)
    {
        // Exact binary64 conversion of the integer numerator and denominator preserves the ordering of the lattice vertices.
        int numerator = frame.CellUnitMetres.Numerator;
        foreach (long index in new[] { x0, z0, x1, z1 })
            if (Int128.Abs((Int128)index * numerator) > 1L << 53) throw new MapExactOverflowException();
        return Bounds(frame, pose, x0, z0, x1, z1);
    }

    static MapExactRect Bounds(MapLatticeFrame frame, MapResourceTransform? pose, long x0, long z0, long x1, long z1)
    {
        return MapEffectiveGeometry.Bounds(new[] { At(x0, z0), At(x0, z1), At(x1, z0), At(x1, z1) });

        MapExactXz At(long x, long z) => Point(frame, pose, MapLatticeAddress.Corner(x, z));
    }

    static MapExactXz Point(MapLatticeFrame frame, MapResourceTransform? pose, MapLatticeAddress address)
    {
        MapExactXz point = frame.WorldXz(address);
        return pose?.Xz(point) ?? point;
    }

    internal static MapExactRect RoomBounds(MapScopedSurfaces view, MapPrismDomain prism)
    {
        var domain = prism.Footprint;
        var pose = view.EffectiveContext?.Transform(MapPrefabChildKind.Record, prism.Id);
        MapExactRect? bounds = null;
        foreach (var rect in domain.Rects)
            Include(Bounds(domain.Frame, pose, rect.MinX, rect.MinZ, rect.MaxX, rect.MaxZ));
        foreach (var ring in domain.Rings)
            foreach (var address in ring.Vertices)
            {
                var point = Point(domain.Frame, pose, address);
                Include(new(point.X, point.Z, point.X, point.Z));
            }
        return bounds ?? throw new MapExactOverflowException();

        void Include(MapExactRect piece) => bounds = bounds is not { } b ? piece : new(
            MapSpaceGeometry.Min(piece.MinX, b.MinX), MapSpaceGeometry.Min(piece.MinZ, b.MinZ),
            MapSpaceGeometry.Max(piece.MaxX, b.MaxX), MapSpaceGeometry.Max(piece.MaxZ, b.MaxZ));
    }

    internal static bool TryHeightRange(IReadOnlyList<MapBoundFace> faces, MapExactRect area, int heightDenominator,
        out MapExactValue min, out MapExactValue max)
    {
        min = max = default;
        if (faces.Count != 2) return false;
        var first = faces[0].Triangle;
        var second = faces[1].Triangle;
        int a = Mask(first, area), b = Mask(second, area);
        if (a == 0 || b == 0 || (a | b) != 15 || (a & b) is not (0b1001 or 0b0110)) return false;
        // Both triangles must assign the same height to their shared diagonal.
        if (!SameSharedHeight(first.A, second) || !SameSharedHeight(first.B, second) ||
            !SameSharedHeight(first.C, second)) return false;
        min = MapSpaceGeometry.Min(Min(first), Min(second));
        max = MapSpaceGeometry.Max(Max(first), Max(second));
        if (min == max) return true;
        if (!AuthoredHeights(first, heightDenominator) || !AuthoredHeights(second, heightDenominator)) return false;

        // At integer corners both unit triangle planes have integral barycentric coefficients in X and Z.
        // Multiplying the authored height denominator by the finest binary32 grid bounds every reduced height.
        long nearX = Math.Min(Math.Abs(area.MinX.Numerator), Math.Abs(area.MaxX.Numerator));
        long nearZ = Math.Min(Math.Abs(area.MinZ.Numerator), Math.Abs(area.MaxZ.Numerator));
        if (nearX == 0 || nearZ == 0) return false;
        int fractionBits = Math.Max(0, 23 - BitOperations.Log2((ulong)Math.Min(nearX, nearZ)));
        long denominator = (long)heightDenominator << fractionBits;
        return Fits(min) && Fits(max);

        bool Fits(MapExactValue height) =>
            Int128.Abs((Int128)height.Numerator) * denominator <= (Int128)long.MaxValue * height.Denominator;
    }

    static bool AuthoredHeights(MapExactTriangle t, int denominator) =>
        denominator % t.A.Y.Denominator == 0 && denominator % t.B.Y.Denominator == 0 && denominator % t.C.Y.Denominator == 0;

    static int Mask(MapExactTriangle t, MapExactRect area)
    {
        int a = Corner(t.A, area), b = Corner(t.B, area), c = Corner(t.C, area);
        return a == 0 || b == 0 || c == 0 || a == b || a == c || b == c ? 0 : a | b | c;
    }

    static int Corner(MapExactPoint p, MapExactRect a)
    {
        int x = p.X == a.MinX ? 0 : p.X == a.MaxX ? 1 : -1;
        int z = p.Z == a.MinZ ? 0 : p.Z == a.MaxZ ? 2 : -1;
        return x < 0 || z < 0 ? 0 : 1 << (x + z);
    }

    static bool SameSharedHeight(MapExactPoint p, MapExactTriangle t) => Same(p, t.A) && Same(p, t.B) && Same(p, t.C);
    static bool Same(MapExactPoint a, MapExactPoint b) => a.X != b.X || a.Z != b.Z || a.Y == b.Y;
    static MapExactValue Min(MapExactTriangle t) => MapSpaceGeometry.Min(t.A.Y, MapSpaceGeometry.Min(t.B.Y, t.C.Y));
    static MapExactValue Max(MapExactTriangle t) => MapSpaceGeometry.Max(t.A.Y, MapSpaceGeometry.Max(t.B.Y, t.C.Y));
}
