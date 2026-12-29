using System;
using System.Buffers;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using static KhaozEngine.MapDoc.Spaces.MapMembershipCoordinates;

namespace KhaozEngine.MapDoc.Spaces;

internal static class MapMembershipRingPreflight
{
    internal static MapSceneStatus Check(MapWaterDomainDoc domain, MapEffectiveTransform? pose, int piece, int count)
    {
        if (count <= 64)
            return Check(domain, pose, piece, stackalloc MapExactXz[count], stackalloc Bounds[count]);

        var points = ArrayPool<MapExactXz>.Shared.Rent(count);
        try
        {
            var boxes = ArrayPool<Bounds>.Shared.Rent(count);
            try
            {
                return Check(domain, pose, piece, points.AsSpan(0, count), boxes.AsSpan(0, count));
            }
            finally { ArrayPool<Bounds>.Shared.Return(boxes); }
        }
        finally { ArrayPool<MapExactXz>.Shared.Return(points); }
    }

    static MapSceneStatus Check(MapWaterDomainDoc domain, MapEffectiveTransform? pose, int piece,
        Span<MapExactXz> points, Span<Bounds> boxes)
    {
        int count = points.Length;
        if (!Read(domain, pose, piece, 0, out points[0]) || !Read(domain, pose, piece, 1, out points[1]) ||
            !Read(domain, pose, piece, 2, out points[2])) return MapSceneStatus.NotRepresentable;

        if (!Turn(points[0], points[1], points[2], out bool noncollinear)) return MapSceneStatus.Invalid;
        boxes[0] = new(points[0], points[1]);
        boxes[1] = new(points[1], points[2]);
        // Edge zero interleaves each new corner read with its first crossing test.
        for (int j = 2; j < count - 1; j++)
        {
            if (!Read(domain, pose, piece, j + 1, out points[j + 1])) return MapSceneStatus.NotRepresentable;
            boxes[j] = new(points[j], points[j + 1]);
            if (boxes[0].Touches(boxes[j]) && Intersects(points[0], points[1], points[j], points[j + 1]))
                return MapSceneStatus.Invalid;
        }
        boxes[^1] = new(points[^1], points[0]);
        if (count <= 64) return CheckRemaining(points, boxes, stackalloc MapRingGrid.Point[count + 1], noncollinear);

        var grid = ArrayPool<MapRingGrid.Point>.Shared.Rent(count + 1);
        try { return CheckRemaining(points, boxes, grid, noncollinear); }
        finally { ArrayPool<MapRingGrid.Point>.Shared.Return(grid); }
    }

    static MapSceneStatus CheckRemaining(ReadOnlySpan<MapExactXz> points, ReadOnlySpan<Bounds> boxes,
        Span<MapRingGrid.Point> grid, bool noncollinear)
    {
        int count = points.Length;
        var representation = MapRingGrid.Prepare(points, grid);
        for (int i = 1; i < count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % count];
            if (!Turn(a, b, points[(i + 2) % count], out bool turned)) return MapSceneStatus.Invalid;
            noncollinear |= turned;
            if (representation == MapRingGrid.Representation.CommonGrid)
            {
                var edge = new MapRingGrid.Edge(grid[i], grid[i + 1]);
                for (int j = i + 2; j < count; j++)
                {
                    var other = new MapRingGrid.Edge(grid[j], grid[j + 1]);
                    if (edge.BoundsTouch(other) && edge.Meets(other)) return MapSceneStatus.Invalid;
                }
            }
            else
            {
                bool perVertex = representation is MapRingGrid.Representation.PerVertex or MapRingGrid.Representation.PerVertex256;
                var edge = perVertex ? new MapRingRational.Edge(grid[i], grid[i + 1]) : default;
                for (int j = i + 2; j < count; j++)
                {
                    if (!boxes[i].Touches(boxes[j])) continue;
                    bool meets = perVertex ? edge.Meets(grid[j], grid[j + 1], representation == MapRingGrid.Representation.PerVertex256)
                        : Intersects(a, b, points[j], points[(j + 1) % count]);
                    if (meets) return MapSceneStatus.Invalid;
                }
            }
        }
        return noncollinear ? MapSceneStatus.CompleteForScope : MapSceneStatus.Invalid;
    }

    static bool Read(MapWaterDomainDoc domain, MapEffectiveTransform? pose, int piece, int vertex, out MapExactXz point)
    {
        MapLatticeAddress address;
        if (piece < domain.Rects.Count)
        {
            var rect = domain.Rects[piece];
            address = MapLatticeAddress.Corner(vertex is 0 or 3 ? rect.MinX : rect.MaxX, vertex < 2 ? rect.MinZ : rect.MaxZ);
        }
        else address = domain.Rings[piece - domain.Rects.Count].Vertices[vertex];
        return World(domain.Frame, address, out point) && Xz(pose, point, out point);
    }

    static bool Turn(MapExactXz a, MapExactXz b, MapExactXz c, out bool noncollinear)
    {
        noncollinear = false;
        if (a == b) return false;
        noncollinear = MapMembershipExact.Orientation(a, b, c) != 0;
        return noncollinear || a != c && !Between(c, a, b) && !Between(a, b, c);
    }

    static bool Intersects(MapExactXz a, MapExactXz b, MapExactXz c, MapExactXz d)
    {
        int abC = MapMembershipExact.Orientation(a, b, c), abD = MapMembershipExact.Orientation(a, b, d);
        int cdA = MapMembershipExact.Orientation(c, d, a), cdB = MapMembershipExact.Orientation(c, d, b);
        return abC * abD < 0 && cdA * cdB < 0 || abC == 0 && Between(c, a, b) ||
            abD == 0 && Between(d, a, b) || cdA == 0 && Between(a, c, d) ||
            cdB == 0 && Between(b, c, d);
    }

    static bool Between(MapExactXz p, MapExactXz a, MapExactXz b) =>
        MapMembershipPolygon.Between(p.X, a.X, b.X) && MapMembershipPolygon.Between(p.Z, a.Z, b.Z);

    readonly struct Bounds(MapExactXz a, MapExactXz b)
    {
        readonly MapExactValue _minX = MapSpaceGeometry.Min(a.X, b.X), _maxX = MapSpaceGeometry.Max(a.X, b.X);
        readonly MapExactValue _minZ = MapSpaceGeometry.Min(a.Z, b.Z), _maxZ = MapSpaceGeometry.Max(a.Z, b.Z);

        internal bool Touches(Bounds other) =>
            _minX.CompareTo(other._maxX) <= 0 && other._minX.CompareTo(_maxX) <= 0 &&
            _minZ.CompareTo(other._maxZ) <= 0 && other._minZ.CompareTo(_maxZ) <= 0;
    }
}
