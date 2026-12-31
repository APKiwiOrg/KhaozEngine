using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Physics;

/// <summary>The frozen managed triangles before the movement capture moved to native.</summary>
internal sealed class FrozenTileMovementGround
{
    const int Side = TileRegion.Size;
    readonly Dictionary<(int X, int Z), DrawnGroundTriangle[]> _cells;
    float TileSize { get; }
    internal int CellCount => _cells.Count;

    internal FrozenTileMovementGround(TileWorldDocument document, RegionCoord[] regions)
    {
        TileSize = document.TileSize;
        List<(int X, int Z, TilePlaneData Plane)>? sources = null;
        int capacity = 0;
        foreach (RegionCoord region in regions)
        {
            int x = region.OriginX, z = region.OriginZ;
            // The exclusive tile bounds can wrap at the positive edge of the signed tile domain.
            if (x + Side <= x || z + Side <= z) continue;
            document.RequirePlane(0);
            if (document.RegionAt(x, z)?.Plane(0) is not { Underlay: { } underlay } plane) continue;
            using var ground = underlay.Read();
            using var settings = Read(plane.Settings);
            int drawable = 0;
            for (int i = 0; i < ground.Values.Length; i++)
                if (IsDrawable(ground.Values[i], settings.Values, i)) drawable++;
            if (drawable == 0) continue;
            (sources ??= new(regions.Length)).Add((x, z, plane));
            capacity += drawable;
        }
        _cells = new(capacity);
        if (sources is not null)
            foreach (var (x, z, plane) in sources)
                CaptureRegion(document, x, z, plane);
    }

    void CaptureRegion(TileWorldDocument document, int originX, int originZ, TilePlaneData plane)
    {
        Span<short> heights = stackalloc short[TileRegion.TileCount];
        TileWorldRowReader.ReadCorners(document, new TileRect(originX, originZ, Side, Side), 0, heights);

        using var ground = plane.Underlay!.Read();
        using var settings = Read(plane.Settings);
        using var overlay = Read(plane.Overlay);
        using var shapes = Read(plane.OverlayShape);
        using var rotations = Read(plane.OverlayRotation);
        Span<TileLatticeTriangle> layout = stackalloc TileLatticeTriangle[TileTriangulation.MaxTriangles];
        Span<Vector3> corners = stackalloc Vector3[4];
        for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++)
            {
                int index = z * Side + x;
                if (!IsDrawable(ground.Values[index], settings.Values, index)) continue;

                int worldX = originX + x, worldZ = originZ + z;
                bool east = x == Side - 1, north = z == Side - 1;
                short h00 = heights[index];
                short h10 = east ? document.CornerHeightCm(worldX + 1, worldZ, 0) : heights[index + 1];
                short h01 = north ? document.CornerHeightCm(worldX, worldZ + 1, 0) : heights[index + Side];
                short h11 = east || north ? document.CornerHeightCm(worldX + 1, worldZ + 1, 0) : heights[index + Side + 1];
                var shape = (TileOverlayShape)At(shapes.Values, index);
                int rotation = At(rotations.Values, index);
                bool split = TileTriangulation.SplitSwNe(h00, h10, h01, h11, shape, rotation);
                TileOverlayShape cut = At(overlay.Values, index) == 0 ? TileOverlayShape.Full : shape;
                int count = TileTriangulation.Triangulate(cut, rotation, split, layout);

                corners[0] = TileGroundTriangles.CornerPosition(0, 0, h00, 0, 0, TileSize);
                corners[1] = TileGroundTriangles.CornerPosition(1, 0, h10, 0, 0, TileSize);
                corners[2] = TileGroundTriangles.CornerPosition(0, 1, h01, 0, 0, TileSize);
                corners[3] = TileGroundTriangles.CornerPosition(1, 1, h11, 0, 0, TileSize);
                var triangles = new DrawnGroundTriangle[count];
                for (int i = 0; i < count; i++)
                {
                    TileLatticeTriangle t = layout[i];
                    triangles[i] = new(t.A, t.B, t.C,
                        TileGroundTriangles.LatticePositionFromCorners(corners, t.A),
                        TileGroundTriangles.LatticePositionFromCorners(corners, t.B),
                        TileGroundTriangles.LatticePositionFromCorners(corners, t.C));
                }
                _cells.Add((worldX, worldZ), triangles);
            }
    }

    static TileLayerSpan<T> Read<T>(TileLayer<T>? layer) where T : unmanaged, IEquatable<T> =>
        layer is null ? default : layer.Read();

    static T At<T>(ReadOnlySpan<T> values, int index) where T : unmanaged =>
        values.IsEmpty ? default : values[index];

    static bool IsDrawable(ushort underlay, ReadOnlySpan<byte> settings, int index) =>
        underlay != 0 && ((TileSettings)At(settings, index) & TileSettings.NoDraw) == 0;

    internal ReadOnlySpan<DrawnGroundTriangle> Triangles(int x, int z) =>
        _cells.TryGetValue((x, z), out var triangles) ? triangles : [];
}
