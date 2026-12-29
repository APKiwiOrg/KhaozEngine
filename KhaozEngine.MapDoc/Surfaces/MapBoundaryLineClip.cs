using System;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Intersects a segment in patch-local lattice space with the four edges of a cell.</summary>
internal readonly struct MapBoundaryLineClip(MapWideRational x0, MapWideRational z0, MapWideRational x1, MapWideRational z1)
{
    readonly MapWideRational _columnsPerRow = z0.Equals(z1) ? default : x1.Subtract(x0).Divide(z1.Subtract(z0));
    readonly MapWideRational _rowsPerColumn = x0.Equals(x1) ? default : z1.Subtract(z0).Divide(x1.Subtract(x0));

    readonly MapWideRational _minX = MapWideRational.Min(x0, x1);
    readonly MapWideRational _maxX = MapWideRational.Max(x0, x1);

    internal MapWideRational AtRow(MapWideRational row) =>
        x0.Equals(x1) ? x0 : x0.Add(row.Subtract(z0).Multiply(_columnsPerRow));

    internal MapBoundaryCellLine InCell(int x, int z) =>
        new(AcrossRow(x, z), AcrossColumn(x + 1, z), AcrossRow(x, z + 1), AcrossColumn(x, z));

    MapBoundaryEdgeInterval AcrossRow(int x, int z)
    {
        MapWideRational row = MapWideRational.From(z);
        if (row.CompareTo(z0) < 0 || row.CompareTo(z1) > 0) return default;
        return z0.Equals(z1) ? MapBoundaryEdgeInterval.Clip(x0, x1, x) : MapBoundaryEdgeInterval.Point(AtRow(row), x);
    }

    MapBoundaryEdgeInterval AcrossColumn(int x, int z)
    {
        MapWideRational column = MapWideRational.From(x);
        if (column.CompareTo(_minX) < 0 || column.CompareTo(_maxX) > 0)
            return default;
        return x0.Equals(x1) ? MapBoundaryEdgeInterval.Clip(z0, z1, z)
            : MapBoundaryEdgeInterval.Point(z0.Equals(z1) ? z0 : z0.Add(column.Subtract(x0).Multiply(_rowsPerColumn)), z);
    }
}

internal readonly record struct MapBoundaryCellLine(MapBoundaryEdgeInterval South, MapBoundaryEdgeInterval East,
    MapBoundaryEdgeInterval North, MapBoundaryEdgeInterval West)
{
    internal MapBoundaryEdgeInterval Edge(MapCellEdge edge) => edge switch
    {
        MapCellEdge.South => South, MapCellEdge.East => East, MapCellEdge.North => North, _ => West,
    };

    internal bool Includes(MapLatticePoint point) => point switch
    {
        MapLatticePoint.Sw => South.Contains(0, 1),
        MapLatticePoint.Se => South.Contains(1, 1),
        MapLatticePoint.Nw => North.Contains(0, 1),
        MapLatticePoint.Ne => North.Contains(1, 1),
        MapLatticePoint.MidS => South.Contains(1, 2),
        MapLatticePoint.MidE => East.Contains(1, 2),
        MapLatticePoint.MidN => North.Contains(1, 2),
        _ => West.Contains(1, 2),
    };
}

internal readonly record struct MapBoundaryEdgeInterval(bool Intersects, MapWideRational First, MapWideRational Last)
{
    static readonly MapWideRational One = MapWideRational.From(1);

    internal static MapBoundaryEdgeInterval Point(MapWideRational value, int cell)
    {
        var offset = value.Subtract(MapWideRational.From(cell));
        return offset.Sign < 0 || offset.CompareTo(One) > 0 ? default : new(true, offset, offset);
    }

    internal static MapBoundaryEdgeInterval Clip(MapWideRational a, MapWideRational b, int cell)
    {
        var origin = MapWideRational.From(cell);
        var first = MapWideRational.Max(default, MapWideRational.Min(a, b).Subtract(origin));
        var last = MapWideRational.Min(One, MapWideRational.Max(a, b).Subtract(origin));
        return first.CompareTo(last) > 0 ? default : new(true, first, last);
    }

    internal bool Contains(int step, int segments) => Intersects &&
        step * First.Denominator >= First.Numerator * segments && step * Last.Denominator <= Last.Numerator * segments;

    internal (int First, int Last) InteriorSteps(int segments)
    {
        if (!Intersects || segments < 2) return (1, 0);
        var denominator = First.Denominator;
        int first = (int)((First.Numerator * segments + denominator - 1) / denominator);
        int last = (int)(Last.Numerator * segments / Last.Denominator);
        return (Math.Max(1, first), Math.Min(segments - 1, last));
    }
}
