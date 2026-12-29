using System;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Validated patch metadata and the corner and boundary operations for one cell.</summary>
internal sealed class MapBoundaryPatchGeometry
{
    readonly MapSurfaceVertexBuilder _builder;
    readonly byte[]? _subdivisions;

    internal MapBoundaryPatchGeometry(MapValidatedSurfacePatch validated)
    {
        Surface = validated.Surface;
        Patch = validated.Patch;
        _builder = new(Surface, Patch, MapSurfaceCompiler.Anchor(Surface, Patch));
        Origin = Patch.CornerAddress(0, 0);
        if (Patch.EdgeSubdivisions.Count != 0)
        {
            _subdivisions = new byte[Patch.Cells.Length * 4];
            foreach (MapEdgeSubdivision edge in Patch.EdgeSubdivisions)
                _subdivisions[4 * (edge.CellZ * Patch.Width + edge.CellX) + (int)edge.Edge] = (byte)edge.Segments;
        }
    }

    internal MapSurfaceRef Surface { get; }
    internal MapSurfacePatch Patch { get; }
    internal MapLatticeAddress Origin { get; }

    internal MapExactPoint StoredCorner(int x, int z) => _builder.Point(x, z, MapLatticePoint.Sw).Exact;

    internal bool TryEdgeVertex(int x, int z, MapCellEdge edge, int numerator, int denominator, out MapExactPoint point)
    {
        point = default;
        if (!Patch.IsPresent(x, z)) return false;
        int segments = _subdivisions?[4 * (z * Patch.Width + x) + (int)edge] ?? 0;
        int scaled = numerator * segments;
        bool divided = segments > 0 && scaled % denominator == 0;
        bool midpoint = 2 * numerator == denominator;
        if (!divided && !midpoint) return false;
        int step = scaled / denominator;
        MapLatticePoint middle = (MapLatticePoint)((int)MapLatticePoint.MidS + (int)edge);
        Span<MapLatticeTriangle> parents = stackalloc MapLatticeTriangle[4];
        Span<MapLatticePoint> corners = stackalloc MapLatticePoint[3];
        int count = MapSurfaceCompiler.Describe(Patch, x, z, parents);
        foreach (var parent in parents[..count])
        {
            (corners[0], corners[1], corners[2]) = (parent.A, parent.B, parent.C);
            for (int i = 0; i < corners.Length; i++)
            {
                MapLatticePoint a = corners[i], b = corners[(i + 1) % corners.Length];
                if (midpoint && a == middle)
                {
                    point = _builder.Point(x, z, a).Exact;
                    return true;
                }
                if (divided && MapSubdividedTriangle.Edge(a, b, out var current, out int from, out int to) &&
                    current == edge && MapSubdividedTriangle.Between(step, segments, from, to))
                {
                    point = _builder.Insert(x, z, edge, step, segments, _builder.Point(x, z, a),
                        _builder.Point(x, z, b), from, to).Exact;
                    return true;
                }
            }
        }
        return false;
    }

    internal void VisitCell(int x, int z, Action<MapSurfaceVertex> visit)
    {
        // Stored corners remain addressable even beside an authored hole.
        visit(_builder.Point(x, z, MapLatticePoint.Sw));
        visit(_builder.Point(x, z, MapLatticePoint.Se));
        visit(_builder.Point(x, z, MapLatticePoint.Nw));
        visit(_builder.Point(x, z, MapLatticePoint.Ne));
        if (!Patch.IsPresent(x, z)) return;

        Span<int> segments = stackalloc int[4];
        if (_subdivisions is { } degrees)
        {
            int offset = 4 * (z * Patch.Width + x);
            for (int edge = 0; edge < segments.Length; edge++) segments[edge] = degrees[offset + edge];
        }
        else segments.Clear();
        Span<MapLatticeTriangle> parents = stackalloc MapLatticeTriangle[4];
        Span<MapSurfaceVertex> boundary = stackalloc MapSurfaceVertex[MapSurfaceCompiler.MaxChildrenPerParent];
        int count = MapSurfaceCompiler.Describe(Patch, x, z, parents);
        for (int p = 0; p < count; p++)
        {
            int vertices = MapSubdividedTriangle.Boundary(_builder, x, z, parents[p], segments, boundary);
            for (int i = 0; i < vertices; i++) visit(boundary[i]);
        }
    }
}
