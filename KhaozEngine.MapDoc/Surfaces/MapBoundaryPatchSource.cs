using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.MapDoc.Surfaces;

internal interface IMapBoundarySource
{
    MapSurfaceRef Surface { get; }
    bool TryGetVertex(MapLatticeAddress address, out MapExactPoint point);
}

/// <summary>Queries checked boundary geometry through just the cells at an address or along a segment.</summary>
internal sealed class MapBoundaryPatchSource : IMapBoundarySource
{
    [ThreadStatic] static long t_sourceChecks, t_projectedLineVertices;

    internal static long ThreadProjectedLineVertices => t_projectedLineVertices;
    internal static long ThreadSourceChecks => t_sourceChecks;

    readonly MapExactValue _cellUnit;
    readonly bool _negativeZ;

    internal MapBoundaryPatchSource(MapSurfaceRef surface, MapSurfacePatch patch)
    {
        t_sourceChecks++;
        Geometry = new(new MapValidatedSurfacePatch(surface, patch));
        _ = new MapBoundarySurface(Geometry);
        _cellUnit = surface.Frame.CellUnitMetres.Exact();
        _negativeZ = surface.Frame.RowDirection == MapRowDirection.NegativeZ;
    }

    internal MapBoundaryPatchGeometry Geometry { get; }
    public MapSurfaceRef Surface => Geometry.Surface;

    public bool TryGetVertex(MapLatticeAddress address, out MapExactPoint point)
    {
        int d = address.Denominator;
        var patch = Geometry.Patch;
        Int128 x = (Int128)address.X - (Int128)Geometry.Origin.X * d;
        Int128 z = (Int128)address.Z - (Int128)Geometry.Origin.Z * d;
        if (d is >= 1 and <= MapLatticeAddress.MaxDenominator && x >= 0 && z >= 0 && x <= patch.Width * d && z <= patch.Depth * d)
        {
            if (d == 1)
            {
                point = Geometry.StoredCorner((int)x, (int)z);
                return true;
            }

            int column = (int)x / d, row = (int)z / d;
            int alongX = (int)x % d, alongZ = (int)z % d;
            if (alongX != 0 && alongZ == 0)
            {
                point = default;
                return (row > 0 && Geometry.TryEdgeVertex(column, row - 1, MapCellEdge.North, alongX, d, out point)) ||
                    (row < patch.Depth && Geometry.TryEdgeVertex(column, row, MapCellEdge.South, alongX, d, out point));
            }
            if (alongZ != 0 && alongX == 0)
            {
                point = default;
                return (column > 0 && Geometry.TryEdgeVertex(column - 1, row, MapCellEdge.East, alongZ, d, out point)) ||
                    (column < patch.Width && Geometry.TryEdgeVertex(column, row, MapCellEdge.West, alongZ, d, out point));
            }
        }
        point = default;
        return false;
    }

    internal IEnumerable<KeyValuePair<MapLatticeAddress, MapExactPoint>> Along(MapExactXz first, MapExactXz last)
    {
        var parents = new MapLatticeTriangle[4];
        foreach (var (column, row, line) in CellsAlong(first, last))
            foreach (var vertex in Geometry.VerticesOnLine(column, row, line, parents))
            {
                t_projectedLineVertices++;
                yield return new(vertex.Address, vertex.Exact);
            }
    }

    internal HashSet<MapLatticeAddress> CollectAddressesAlong(MapExactXz first, MapExactXz last)
    {
        var parents = new MapLatticeTriangle[4];
        var addresses = new HashSet<MapLatticeAddress>();
        foreach (var (column, row, line) in CellsAlong(first, last))
            Geometry.CollectLineAddresses(column, row, line, parents, addresses);
        return addresses;
    }

    IEnumerable<(int Column, int Row, MapBoundaryCellLine Line)> CellsAlong(MapExactXz first, MapExactXz last)
    {
        if (first == last) yield break;
        var (x0, z0) = Coordinates(first);
        var (x1, z1) = Coordinates(last);
        if (z0.CompareTo(z1) > 0) (x0, z0, x1, z1) = (x1, z1, x0, z0);
        var patch = Geometry.Patch;
        int firstRow = FirstCell(z0, patch.Depth), lastRow = LastCell(z1, patch.Depth);
        if (firstRow > lastRow) yield break;
        var line = new MapBoundaryLineClip(x0, z0, x1, z1);
        bool sameRow = z0.Equals(z1);
        for (int row = firstRow; row <= lastRow; row++)
        {
            MapWideRational a = sameRow ? x0 : line.AtRow(MapWideRational.Max(z0, MapWideRational.From(row)));
            MapWideRational b = sameRow ? x1 : line.AtRow(MapWideRational.Min(z1, MapWideRational.From(row + 1)));
            int firstColumn = FirstCell(MapWideRational.Min(a, b), patch.Width);
            int lastColumn = LastCell(MapWideRational.Max(a, b), patch.Width);
            for (int column = firstColumn; column <= lastColumn; column++)
                yield return (column, row, line.InCell(column, row));
        }
    }

    (MapWideRational X, MapWideRational Z) Coordinates(MapExactXz point)
    {
        MapWideRational unit = MapWideRational.From(_cellUnit);
        var z = MapWideRational.From(point.Z);
        if (_negativeZ) z = z.Negate();
        return (MapWideRational.From(point.X).Divide(unit).Subtract(MapWideRational.From(Geometry.Origin.X)),
            z.Divide(unit).Subtract(MapWideRational.From(Geometry.Origin.Z)));
    }

    static int FirstCell(MapWideRational value, int size)
    {
        if (value.Sign <= 0) return 0;
        if (value.CompareTo(MapWideRational.From(size)) > 0) return size;
        return (int)((value.Numerator - 1) / value.Denominator);
    }

    static int LastCell(MapWideRational value, int size)
    {
        if (value.Sign < 0) return -1;
        return value.CompareTo(MapWideRational.From(size)) >= 0 ? size - 1 : (int)(value.Numerator / value.Denominator);
    }
}
