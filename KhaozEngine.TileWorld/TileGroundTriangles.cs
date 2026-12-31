using System;
using System.Numerics;

namespace KhaozEngine.TileWorld;

/// <summary>How one ground tile is cut into triangles.</summary>
/// <param name="Cut">The shape the tile is triangulated with: the authored overlay shape when the tile has an
/// overlay, <see cref="TileOverlayShape.Full"/> when it has none.</param>
/// <param name="Rotation">The authored overlay rotation, as it stands.</param>
/// <param name="SplitSwNe">True when the tile splits SW to NE, see <see cref="TileTriangulation.SplitSwNe"/>. Decided
/// from the AUTHORED shape, so a diagonal half forces it even on a tile with no overlay to cut.</param>
/// <param name="TriangleCount">How many triangles the cut writes: two, or four for a corner cut.</param>
public readonly record struct TileGroundCell(TileOverlayShape Cut, int Rotation, bool SplitSwNe, int TriangleCount);

/// <summary>
/// The full-detail ground triangle rule, GPU-free: which tiles draw ground, how each drawable tile is cut and split,
/// and where each of its lattice points sits. The ground mesher draws exactly these triangles, so a headless reader
/// (a server walk test, a raycast, a bake) can ask what the ground looks like without a renderer. A tile marked
/// <see cref="TileSettings.FeatherOverlay"/> draws more, smaller triangles, but it subdivides this same surface
/// without moving it.
/// <para>A tile has an overlay when its overlay id is not 0, whether or not the catalogs define that material. A
/// slot map hands every nonzero id a slot, a dangling one landing on the reserved missing slot, so the mesher paints
/// the cut of an undefined overlay rather than dropping it. That is why the rule reads no catalogs.</para>
/// </summary>
public static class TileGroundTriangles
{
    const int LatticeWidth = TileRegion.Size + 1;
    const int LatticeCount = LatticeWidth * LatticeWidth;

    /// <summary>True when the tile draws ground: it has an underlay and is not marked
    /// <see cref="TileSettings.NoDraw"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool IsDrawable(TileWorldDocument document, int worldX, int worldZ, int plane)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.GetUnderlay(worldX, worldZ, plane) != 0
            && (document.GetSettings(worldX, worldZ, plane) & TileSettings.NoDraw) == 0;
    }

    /// <summary>How the tile is cut, with its triangles written into <paramref name="triangles"/> in the order and
    /// winding <see cref="TileTriangulation.Triangulate"/> gives them. False, with a default cell and nothing
    /// written, when the tile does not draw.</summary>
    /// <param name="document">The world.</param>
    /// <param name="worldX">World tile x.</param>
    /// <param name="worldZ">World tile z.</param>
    /// <param name="plane">The plane.</param>
    /// <param name="cell">The cut, rotation, split and triangle count.</param>
    /// <param name="triangles">Room for <see cref="TileTriangulation.MaxTriangles"/> triangles.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="triangles"/> is shorter than
    /// <see cref="TileTriangulation.MaxTriangles"/>.</exception>
    public static bool TryDescribe(
        TileWorldDocument document,
        int worldX,
        int worldZ,
        int plane,
        out TileGroundCell cell,
        Span<TileLatticeTriangle> triangles)
        => TryDescribeCore(document, worldX, worldZ, plane, out cell, triangles, includeNoDraw: false);

    /// <summary>The same geometry as <see cref="TryDescribe"/>, including NoDraw tiles with an underlay so an
    /// editor can inspect authored ground it did not render. Void tiles still return false.</summary>
    internal static bool TryDescribeIncludingNoDraw(
        TileWorldDocument document,
        int worldX,
        int worldZ,
        int plane,
        out TileGroundCell cell,
        Span<TileLatticeTriangle> triangles)
        => TryDescribeCore(document, worldX, worldZ, plane, out cell, triangles, includeNoDraw: true);

    static bool TryDescribeCore(
        TileWorldDocument document,
        int worldX,
        int worldZ,
        int plane,
        out TileGroundCell cell,
        Span<TileLatticeTriangle> triangles,
        bool includeNoDraw)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (triangles.Length < TileTriangulation.MaxTriangles)
            throw new ArgumentException($"Needs room for {TileTriangulation.MaxTriangles} triangles.", nameof(triangles));
        bool hasGround = includeNoDraw
            ? document.GetUnderlay(worldX, worldZ, plane) != 0
            : IsDrawable(document, worldX, worldZ, plane);
        if (!hasGround)
        {
            cell = default;
            return false;
        }

        cell = Describe(
            document, worldX, worldZ, plane,
            document.CornerHeightCm(worldX, worldZ, plane),
            document.CornerHeightCm(worldX + 1, worldZ, plane),
            document.CornerHeightCm(worldX, worldZ + 1, plane),
            document.CornerHeightCm(worldX + 1, worldZ + 1, plane),
            out _,
            triangles);
        return true;
    }

    /// <summary>The cut and split for a ground tile the caller has already selected, from the
    /// four corner heights it has already read (SW, SE, NW, NE), so a mesher holding a corner memo does not read
    /// them again. Hands back the overlay id it read, which the mesher paints the cut with.</summary>
    internal static TileGroundCell Describe(
        TileWorldDocument document,
        int worldX,
        int worldZ,
        int plane,
        short h00,
        short h10,
        short h01,
        short h11,
        out ushort overlay,
        Span<TileLatticeTriangle> triangles)
    {
        TileOverlayShape shape = document.GetOverlayShape(worldX, worldZ, plane);
        int rotation = document.GetOverlayRotation(worldX, worldZ, plane);
        bool splitSwNe = TileTriangulation.SplitSwNe(h00, h10, h01, h11, shape, rotation);

        // A shape only cuts the tile when there is an overlay to paint into the cut, and the split above still
        // comes from the authored shape, because a diagonal half forces its diagonal either way.
        overlay = document.GetOverlay(worldX, worldZ, plane);
        TileOverlayShape cut = overlay == 0 ? TileOverlayShape.Full : shape;
        int count = TileTriangulation.Triangulate(cut, rotation, splitSwNe, triangles);
        return new TileGroundCell(cut, rotation, splitSwNe, count);
    }

    /// <summary>Where one lattice point of the tile sits, relative to the tile corner
    /// (<paramref name="originX"/>, <paramref name="originZ"/>): a corner as it stands, a mid-edge point midway
    /// between the two corners it lies between. Heights are absolute metres and z is negated against tile z.</summary>
    /// <param name="document">The world.</param>
    /// <param name="worldX">World tile x of the tile.</param>
    /// <param name="worldZ">World tile z of the tile.</param>
    /// <param name="plane">The plane whose height lattice is read.</param>
    /// <param name="point">The lattice point.</param>
    /// <param name="originX">World tile x the position is relative to, a region's origin for a region mesh.</param>
    /// <param name="originZ">World tile z the position is relative to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static Vector3 LatticePosition(
        TileWorldDocument document,
        int worldX,
        int worldZ,
        int plane,
        TileLatticePoint point,
        int originX,
        int originZ)
    {
        ArgumentNullException.ThrowIfNull(document);
        TileTriangulation.Ends(point, out TileLatticePoint first, out TileLatticePoint second);
        Vector3 a = CornerPosition(document, worldX, worldZ, plane, first, originX, originZ);
        // A corner is its own pair, and taking it as it stands rather than averaging it with itself keeps every
        // copy of that corner bit-identical across the tiles and regions that share it.
        return first == second
            ? a
            : MidEdgePosition(a, CornerPosition(document, worldX, worldZ, plane, second, originX, originZ));
    }

    /// <summary>Where the lattice corner (<paramref name="cornerX"/>, <paramref name="cornerZ"/>) at
    /// <paramref name="heightCm"/> sits relative to (<paramref name="originX"/>, <paramref name="originZ"/>). The
    /// one corner position rule, shared with the mesher's corner memo.</summary>
    internal static Vector3 CornerPosition(
        int cornerX, int cornerZ, short heightCm, int originX, int originZ, float tileSize) =>
        TileWorldSpace.ToWorld(cornerX - originX, heightCm * 0.01f, cornerZ - originZ, tileSize);

    /// <summary>The mid-edge position between two corner positions. The one mid-edge rule, shared with the
    /// mesher.</summary>
    internal static Vector3 MidEdgePosition(Vector3 a, Vector3 b) => (a + b) * 0.5f;

    internal static Vector3 LatticePositionFromCorners(ReadOnlySpan<Vector3> corners, TileLatticePoint point)
    {
        TileTriangulation.Ends(point, out TileLatticePoint first, out TileLatticePoint second);
        Vector3 a = corners[(int)first];
        return first == second ? a : MidEdgePosition(a, corners[(int)second]);
    }

    /// <summary>Every full-detail ground triangle of one region-plane, in region-local positions, tile by tile with
    /// z outer and x inner, each tile's triangles in <see cref="TryDescribe"/> order and each point placed by
    /// <see cref="LatticePosition"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static TileGroundMesh Build(TileWorldDocument document, RegionCoord region, int plane) =>
        BuildCore(document, region, plane, null);

    internal static TileGroundMesh BuildCore(TileWorldDocument document, RegionCoord region, int plane, TileQueryView? heightView)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.RequirePlane(plane);
        int originX = region.OriginX, originZ = region.OriginZ;
        if (document.RegionAt(originX, originZ)?.Plane(plane) is not { Underlay: { } underlay } rows)
            return new TileGroundMesh(region, plane, [], []);

        using var ground = underlay.Read();
        using var flags = rows.Settings is { } settings ? settings.Read() : default;
        using var overlays = rows.Overlay is { } overlay ? overlay.Read() : default;
        using var shapes = rows.OverlayShape is { } shape ? shape.Read() : default;
        using var rotations = rows.OverlayRotation is { } rotation ? rotation.Read() : default;
        Span<ushort> tiles = stackalloc ushort[TileRegion.TileCount];
        int tileCount = SelectMeshTiles(ground.Values, flags.Values, overlays.Values, shapes.Values, tiles, out int positionCount);
        if (tileCount == 0) return new TileGroundMesh(region, plane, [], []);

        Span<short> heights = stackalloc short[LatticeCount];
        ReadMeshHeights(document, originX, originZ, plane, tiles[..tileCount], heights, heightView);
        Span<Vector3> lattice = stackalloc Vector3[LatticeCount];
        FillLattice(document.TileSize, heights, lattice);

        var positions = new Vector3[positionCount];
        WriteMeshPositions(tiles[..tileCount], overlays.Values, shapes.Values, rotations.Values, heights, lattice, positions);

        var indices = new int[positionCount];
        for (int i = 0; i < indices.Length; i++) indices[i] = i;
        return new TileGroundMesh(region, plane, positions, indices);
    }

    static int SelectMeshTiles(ReadOnlySpan<ushort> ground, ReadOnlySpan<byte> settings, ReadOnlySpan<ushort> overlays,
        ReadOnlySpan<byte> shapes, Span<ushort> tiles, out int positionCount)
    {
        int tileCount = 0;
        positionCount = 0;
        for (int i = 0; i < ground.Length; i++)
        {
            if (ground[i] == 0 || (!settings.IsEmpty && (settings[i] & (byte)TileSettings.NoDraw) != 0)) continue;
            tiles[tileCount++] = (ushort)i;
            bool cornerCut = !overlays.IsEmpty && overlays[i] != 0 && !shapes.IsEmpty
                && (TileOverlayShape)shapes[i] is TileOverlayShape.CornerQuarter or TileOverlayShape.CornerThreeQuarter;
            positionCount += cornerCut ? 12 : 6;
        }
        return tileCount;
    }

    static void ReadMeshHeights(TileWorldDocument document, int originX, int originZ, int plane,
        ReadOnlySpan<ushort> tiles, Span<short> heights, TileQueryView? heightView)
    {
        const int far = TileRegion.Size - 1;
        Span<bool> east = stackalloc bool[LatticeWidth];
        Span<bool> north = stackalloc bool[LatticeWidth];
        east.Clear();
        north.Clear();
        // Only drawn tiles read across a region edge.
        foreach (int tile in tiles)
        {
            int x = tile % TileRegion.Size, z = tile / TileRegion.Size;
            if (x == far) east[z] = east[z + 1] = true;
            if (z == far) north[x] = north[x + 1] = true;
        }

        int eastX = originX + TileRegion.Size, northZ = originZ + TileRegion.Size;
        Span<short> northRow = heights[(TileRegion.Size * LatticeWidth)..];
        for (int i = 0; i < TileRegion.Size; i++)
        {
            Span<short> row = heights.Slice(i * LatticeWidth, LatticeWidth);
            if (heightView is null)
                TileWorldRowReader.ReadCornerRow(document, originX, originZ + i, plane, row[..TileRegion.Size]);
            else
                TileLiveHeightQueries.ReadCorners(heightView, new TileRect(originX, originZ + i, TileRegion.Size, 1),
                    plane, row[..TileRegion.Size]);
            row[^1] = east[i] ? Corner(eastX, originZ + i) : (short)0;
            northRow[i] = north[i] ? Corner(originX + i, northZ) : (short)0;
        }
        northRow[^1] = north[^1] ? Corner(eastX, northZ) : (short)0;

        short Corner(int x, int z) => heightView is null ? document.CornerHeightCm(x, z, plane)
            : TileLiveHeightQueries.CornerHeightCm(heightView, x, z, plane);
    }

    static void FillLattice(float tileSize, ReadOnlySpan<short> heights, Span<Vector3> lattice)
    {
        for (int z = 0; z < LatticeWidth; z++)
            for (int x = 0; x < LatticeWidth; x++)
            {
                int i = z * LatticeWidth + x;
                lattice[i] = CornerPosition(x, z, heights[i], 0, 0, tileSize);
            }
    }

    static void WriteMeshPositions(ReadOnlySpan<ushort> tiles, ReadOnlySpan<ushort> overlays,
        ReadOnlySpan<byte> shapes, ReadOnlySpan<byte> rotations, ReadOnlySpan<short> heights,
        ReadOnlySpan<Vector3> lattice, Span<Vector3> positions)
    {
        Span<TileLatticeTriangle> triangles = stackalloc TileLatticeTriangle[TileTriangulation.MaxTriangles];
        Span<Vector3> corners = stackalloc Vector3[4];
        int at = 0;
        foreach (int tile in tiles)
        {
            int row = tile / TileRegion.Size;
            int sw = tile + row;
            int nw = sw + LatticeWidth;
            var shape = shapes.IsEmpty ? TileOverlayShape.Full : (TileOverlayShape)shapes[tile];
            int rotation = rotations.IsEmpty ? 0 : rotations[tile];
            bool splitSwNe = TileTriangulation.SplitSwNe(heights[sw], heights[sw + 1], heights[nw], heights[nw + 1], shape, rotation);
            TileOverlayShape cut = overlays.IsEmpty || overlays[tile] == 0 ? TileOverlayShape.Full : shape;
            int count = TileTriangulation.Triangulate(cut, rotation, splitSwNe, triangles);
            corners[0] = lattice[sw];
            corners[1] = lattice[sw + 1];
            corners[2] = lattice[nw];
            corners[3] = lattice[nw + 1];
            for (int i = 0; i < count; i++)
            {
                positions[at++] = LatticePositionFromCorners(corners, triangles[i].A);
                positions[at++] = LatticePositionFromCorners(corners, triangles[i].B);
                positions[at++] = LatticePositionFromCorners(corners, triangles[i].C);
            }
        }
    }

    static Vector3 CornerPosition(
        TileWorldDocument document, int worldX, int worldZ, int plane, TileLatticePoint corner, int originX, int originZ)
    {
        int cornerX = worldX + (corner is TileLatticePoint.Se or TileLatticePoint.Ne ? 1 : 0);
        int cornerZ = worldZ + (corner is TileLatticePoint.Nw or TileLatticePoint.Ne ? 1 : 0);
        return CornerPosition(cornerX, cornerZ, document.CornerHeightCm(cornerX, cornerZ, plane), originX, originZ,
                              document.TileSize);
    }
}
