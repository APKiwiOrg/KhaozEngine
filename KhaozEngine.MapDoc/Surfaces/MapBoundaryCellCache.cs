using System;
using System.Collections.Generic;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Reuses a fixed number of emitted cell boundaries across all sources of an operation.</summary>
internal sealed class MapBoundaryCellCache
{
    const int MaxCells = 16;
    const int MaxCellVertices = 4 + 4 * MapSurfaceCompiler.MaxChildrenPerParent;

    sealed class Cell
    {
        internal MapBoundaryPatchGeometry? Source;
        internal int X, Z, Count;
        internal readonly KeyValuePair<MapLatticeAddress, MapExactPoint>[] Vertices = new KeyValuePair<MapLatticeAddress, MapExactPoint>[MaxCellVertices];
    }

    Cell?[]? _cells;
    int _next;

    internal int RetainedVertices
    {
        get
        {
            int count = 0;
            if (_cells is { } cells)
                foreach (var cell in cells)
                    if (cell is not null) count += cell.Count;
            return count;
        }
    }

    internal ArraySegment<KeyValuePair<MapLatticeAddress, MapExactPoint>> Read(MapBoundaryPatchGeometry source, int x, int z)
    {
        var cells = _cells ??= new Cell[MaxCells];
        foreach (var cell in cells)
            if (cell is not null && ReferenceEquals(cell.Source, source) && cell.X == x && cell.Z == z)
                return new(cell.Vertices, 0, cell.Count);

        var next = cells[_next] ??= new();
        _next = (_next + 1) % MaxCells;
        next.Source = null;
        next.Count = 0;
        source.VisitCell(x, z, vertex => next.Vertices[next.Count++] = new(vertex.Address, vertex.Exact));
        next.Source = source;
        next.X = x;
        next.Z = z;
        return new(next.Vertices, 0, next.Count);
    }

    internal void Forget(MapBoundaryPatchGeometry source)
    {
        if (_cells is { } cells)
            foreach (var cell in cells)
                if (cell is not null && ReferenceEquals(cell.Source, source))
                {
                    cell.Source = null;
                    cell.Count = 0;
                }
    }

    internal void Clear()
    {
        _cells = null;
        _next = 0;
    }
}
