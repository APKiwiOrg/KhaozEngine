using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>Address of one 64x64 region. <see cref="Of"/> floors, so negative world coordinates land in
/// negative regions with positive local coordinates.</summary>
public readonly record struct RegionCoord(int Rx, int Rz)
{
    /// <summary>Returns a process-local hash for this region address.</summary>
    public override int GetHashCode() => TileFileKeyHash.Hash(unchecked(((ulong)(uint)Rx << 32) | (uint)Rz));

    /// <summary>The region holding world tile (worldX, worldZ).</summary>
    public static RegionCoord Of(int worldX, int worldZ) =>
        new(FloorDiv(worldX, TileRegion.Size), FloorDiv(worldZ, TileRegion.Size));

    /// <summary>World x of this region's west edge (local x 0).</summary>
    public int OriginX => Rx * TileRegion.Size;
    /// <summary>World z of this region's south edge (local z 0).</summary>
    public int OriginZ => Rz * TileRegion.Size;

    /// <summary>The region dx regions east and dz regions north of this one.</summary>
    public RegionCoord Offset(int dx, int dz) => new(Rx + dx, Rz + dz);

    /// <summary>The 64x64 world rect this region covers.</summary>
    public TileRect Rect => new(OriginX, OriginZ, TileRegion.Size, TileRegion.Size);

    internal static int FloorDiv(int a, int b)
    {
        int q = a / b;
        if ((a % b != 0) && ((a < 0) != (b < 0))) q--;
        return q;
    }

    internal static int FloorMod(int a, int b)
    {
        int m = a % b;
        return m < 0 ? m + b : m;
    }

    /// <summary>Renders as (rx, rz), the form the error messages quote.</summary>
    public override string ToString() => $"({Rx}, {Rz})";
}

/// <summary>A world tile address: x east, z north, plane up.</summary>
public readonly record struct TileCoord(int X, int Z, int Plane)
{
    /// <summary>The region this tile falls in.</summary>
    public RegionCoord Region => RegionCoord.Of(X, Z);
    /// <summary>This tile's x within its region, always 0..63.</summary>
    public int LocalX => RegionCoord.FloorMod(X, TileRegion.Size);
    /// <summary>This tile's z within its region, always 0..63.</summary>
    public int LocalZ => RegionCoord.FloorMod(Z, TileRegion.Size);
    /// <summary>The tile dx east and dz north of this one, on the same plane.</summary>
    public TileCoord Offset(int dx, int dz) => new(X + dx, Z + dz, Plane);
    /// <summary>Renders as (x, z, pN).</summary>
    public override string ToString() => $"({X}, {Z}, p{Plane})";
}

/// <summary>An axis-aligned rect of world tiles, far edges EXCLUSIVE (<see cref="X1"/> is one past the last
/// column). Empty when either dimension is not positive. An operation that needs a far edge refuses a rect whose
/// origin plus size falls outside the signed 32-bit coordinate domain.</summary>
public readonly record struct TileRect(int X, int Z, int Width, int Height)
{
    /// <summary>One past the last column, so the rect covers x in [X, X1).</summary>
    /// <exception cref="InvalidOperationException">The exclusive edge is outside the signed 32-bit coordinate
    /// domain.</exception>
    public int X1 => Edge(X, Width, "x");
    /// <summary>One past the last row, so the rect covers z in [Z, Z1).</summary>
    /// <exception cref="InvalidOperationException">The exclusive edge is outside the signed 32-bit coordinate
    /// domain.</exception>
    public int Z1 => Edge(Z, Height, "z");
    /// <summary>True when the rect covers no tiles at all.</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;
    /// <summary>True when world tile (x, z) falls inside the rect.</summary>
    public bool Contains(int x, int z)
    {
        int x1 = X1, z1 = Z1;
        return x >= X && x < x1 && z >= Z && z < z1;
    }

    /// <summary>The rect spanning two INCLUSIVE corners, given in any order.</summary>
    public static TileRect FromCorners(int x0, int z0, int x1, int z1) =>
        FromCornersCore(x0, z0, x1, z1, x1);

    internal static TileRect FromWideCorners(long x0, long z0, long x1, long z1) =>
        FromCornersCore(x0, z0, x1, z1, x1);

    private static TileRect FromCornersCore<T>(long x0, long z0, long x1, long z1, T actualX1)
    {
        long minX = Math.Min(x0, x1), maxX = Math.Max(x0, x1);
        long minZ = Math.Min(z0, z1), maxZ = Math.Max(z0, z1);
        return Create(minX, minZ, maxX - minX + 1, maxZ - minZ + 1, nameof(x1), actualX1);
    }

    /// <summary>The rect grown by n tiles on every side (shrunk when n is negative).</summary>
    /// <exception cref="ArgumentOutOfRangeException">The expanded rect cannot be represented by signed 32-bit
    /// origins, sizes and exclusive edges.</exception>
    public TileRect Expand(int n) => Create((long)X - n, (long)Z - n, (long)Width + 2L * n,
        (long)Height + 2L * n, nameof(n), n);

    /// <summary>The overlap of the two rects, empty when they do not overlap.</summary>
    public TileRect Intersect(TileRect o)
    {
        int x0 = Math.Max(X, o.X), z0 = Math.Max(Z, o.Z);
        int x1 = Math.Min(X1, o.X1), z1 = Math.Min(Z1, o.Z1);
        if (x1 <= x0 || z1 <= z0) return new TileRect(x0, z0, 0, 0);
        return Create(x0, z0, (long)x1 - x0, (long)z1 - z0, nameof(o), o);
    }

    /// <summary>The smallest rect covering both, ignoring an empty operand.</summary>
    public TileRect Union(TileRect o)
    {
        if (IsEmpty) return o;
        if (o.IsEmpty) return this;
        int x0 = Math.Min(X, o.X), z0 = Math.Min(Z, o.Z);
        int x1 = Math.Max(X1, o.X1), z1 = Math.Max(Z1, o.Z1);
        return Create(x0, z0, (long)x1 - x0, (long)z1 - z0, nameof(o), o);
    }

    /// <summary>True when the two rects share at least one tile.</summary>
    public bool Intersects(TileRect o) => !Intersect(o).IsEmpty;

    static int Edge(int origin, int size, string axis)
    {
        long edge = (long)origin + size;
        if (edge < int.MinValue || edge > int.MaxValue)
            throw new InvalidOperationException(
                $"TileRect {axis} far edge {edge} is outside {int.MinValue}..{int.MaxValue}");
        return (int)edge;
    }

    static TileRect Create<T>(long x, long z, long width, long height, string parameterName, T actualValue)
    {
        long x1 = x + width, z1 = z + height;
        if (x < int.MinValue || x > int.MaxValue || z < int.MinValue || z > int.MaxValue
            || width < int.MinValue || width > int.MaxValue || height < int.MinValue || height > int.MaxValue
            || x1 < int.MinValue || x1 > int.MaxValue || z1 < int.MinValue || z1 > int.MaxValue)
            throw DoesNotFit(parameterName, actualValue);
        return new TileRect((int)x, (int)z, (int)width, (int)height);
    }

    internal static ArgumentOutOfRangeException DoesNotFit(string parameterName, object? actualValue) => new(parameterName,
        actualValue, "TileRect origins, sizes and exclusive far edges must fit signed 32-bit coordinates");
}

/// <summary>The eight step directions in the OSRS neighbour-expansion order the pathfinder relies on.</summary>
public enum TileDirection : byte { W = 0, E = 1, S = 2, N = 3, SW = 4, SE = 5, NW = 6, NE = 7 }

/// <summary>Helpers over <see cref="TileDirection"/>.</summary>
public static class TileDirections
{
    static readonly TileDirection[] AllDirections =
    {
        TileDirection.W, TileDirection.E, TileDirection.S, TileDirection.N,
        TileDirection.SW, TileDirection.SE, TileDirection.NW, TileDirection.NE,
    };

    /// <summary>The eight directions in the fixed OSRS expansion order. Read only, because the pathfinder's
    /// tie-breaking depends on this exact order.</summary>
    public static IReadOnlyList<TileDirection> All => AllDirections;

    /// <summary>The (dx, dz) step for one direction.</summary>
    public static (int Dx, int Dz) Delta(TileDirection d) => d switch
    {
        TileDirection.W => (-1, 0),
        TileDirection.E => (1, 0),
        TileDirection.S => (0, -1),
        TileDirection.N => (0, 1),
        TileDirection.SW => (-1, -1),
        TileDirection.SE => (1, -1),
        TileDirection.NW => (-1, 1),
        TileDirection.NE => (1, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(d)),
    };

    /// <summary>True for the four corner directions, which need both their cardinal neighbours clear.</summary>
    public static bool IsDiagonal(TileDirection d) => d >= TileDirection.SW;
}
