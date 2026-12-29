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
