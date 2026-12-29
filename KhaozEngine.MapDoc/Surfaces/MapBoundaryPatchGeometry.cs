using System;
using System.Collections.Generic;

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
        int segments = Segments(x, z, edge);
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

    int Segments(int x, int z, MapCellEdge edge) => _subdivisions?[4 * (z * Patch.Width + x) + (int)edge] ?? 0;

    internal IEnumerable<MapSurfaceVertex> VerticesOnLine(int x, int z, MapBoundaryCellLine line, MapLatticeTriangle[] parents)
    {
        for (var corner = MapLatticePoint.Sw; corner <= MapLatticePoint.Ne; corner++)
            if (line.Includes(corner)) yield return _builder.Point(x, z, corner);
        if (!Patch.IsPresent(x, z)) yield break;

        int count = MapSurfaceCompiler.Describe(Patch, x, z, parents);
        for (int p = 0; p < count; p++)
        {
            MapLatticeTriangle parent = parents[p];
            for (int i = 0; i < 3; i++)
            {
                MapLatticePoint from = ParentPoint(parent, i), to = ParentPoint(parent, (i + 1) % 3);
                if (line.Includes(from)) yield return _builder.Point(x, z, from);
                if (!MapSubdividedTriangle.Edge(from, to, out var edge, out int start, out int end)) continue;
                int segments = Segments(x, z, edge);
                var (first, last) = line.Edge(edge).InteriorSteps(segments);
                if (first > last) continue;
                int afterStart = Math.Min(start, end) * segments / 2 + 1;
                int beforeEnd = (Math.Max(start, end) * segments - 1) / 2;
                first = Math.Max(first, afterStart);
                last = Math.Min(last, beforeEnd);
                if (first > last) continue;
                MapSurfaceVertex a = _builder.Point(x, z, from), b = _builder.Point(x, z, to);
                int direction = start < end ? 1 : -1;
                for (int iStep = direction > 0 ? first : last; iStep >= first && iStep <= last; iStep += direction)
                    yield return _builder.Insert(x, z, edge, iStep, segments, a, b, start, end);
            }
        }
    }

    static MapLatticePoint ParentPoint(MapLatticeTriangle parent, int i) => i == 0 ? parent.A : i == 1 ? parent.B : parent.C;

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
