using System;
using B = KhaozEngine.TileWorld.Physics.TileWaterConvexShape.Basis;
using P = KhaozEngine.TileWorld.Physics.TileWaterConvexShape.Plane;
using V = KhaozEngine.TileWorld.Physics.TileWaterConvexShape.Vector;

namespace KhaozEngine.TileWorld.Physics;

/// <summary>The sets of at most three planes with independent normals, in evaluation order.</summary>
internal static class TileWaterPlaneSets
{
    // A parent's answers fit one mask: six planes give 64 sets, each addressed by the set of its indices.
    const int MaskPlanes = 6;

    internal static int Capacity(int planes) =>
        1 + planes + planes * (planes - 1) / 2 + planes * (planes - 1) * (planes - 2) / 6;

    internal static int Fill(ReadOnlySpan<P> planes, TileWaterConvexShape? parent, Span<B> sets)
    {
        if (parent is not null && parent.Planes.Length > MaskPlanes) parent = null;
        // Rank ignores the sign and order of normals, so planes parallel to parent planes have the parent's answer.
        Span<int> source = stackalloc int[planes.Length];
        for (int i = 0; i < planes.Length; i++) source[i] = Parallel(parent, planes[i].Normal);
        ulong known = 0;
        if (parent is not null)
            foreach (B set in parent.Bases[1..]) known |= Bit(set.A, set.B, set.C);

        int count = 0;
        sets[count++] = new(-1);
        for (int a = 0; a < planes.Length; a++)
        {
            if (!Independent(planes, source, known, a, -1, -1)) continue;
            sets[count++] = new(a);
            for (int b = a + 1; b < planes.Length; b++)
            {
                if (!Independent(planes, source, known, a, b, -1)) continue;
                sets[count++] = new(a, b);
                for (int c = b + 1; c < planes.Length; c++)
                    if (Independent(planes, source, known, a, b, c)) sets[count++] = new(a, b, c);
            }
        }
        return count;
    }

    static int Parallel(TileWaterConvexShape? parent, V normal)
    {
        if (parent is null) return -1;
        ReadOnlySpan<P> planes = parent.Planes;
        for (int i = 0; i < planes.Length; i++)
            if (normal == planes[i].Normal || normal == default(V) - planes[i].Normal) return i;
        return -1;
    }

    static ulong Bit(int a, int b, int c) => 1UL << ((1 << a) | (b < 0 ? 0 : 1 << b) | (c < 0 ? 0 : 1 << c));

    static bool Independent(ReadOnlySpan<P> planes, ReadOnlySpan<int> source, ulong known, int a, int b, int c)
    {
        int x = source[a], y = b < 0 ? -1 : source[b], z = c < 0 ? -1 : source[c];
        if (x < 0 || b >= 0 && y < 0 || c >= 0 && z < 0) return TileWaterLinearRank.Independent(planes, a, b, c);
        if (b >= 0 && x == y || c >= 0 && (x == z || y == z)) return false;
        return (known & Bit(x, y, z)) != 0;
    }
}
