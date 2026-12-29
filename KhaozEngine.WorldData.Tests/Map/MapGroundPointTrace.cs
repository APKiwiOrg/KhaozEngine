using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>The kind of place a point hits. A point set 2^-40 beside another also counts as beside.</summary>
internal enum MapGroundPlace
{
    Outside,
    InFace,
    InFan,
    CellCorner,
    SharedSide,
    OutlineSide,
    InnerSide,
    SideVertex,
    InnerVertex,
    Beside,
}

/// <summary>The managed answers for the points of one compiled shape.</summary>
internal sealed class MapGroundPointTrace
{
    private readonly MapGroundShape _shape;
    private readonly MapCompiledPatch _compiled;
    private readonly (MapExactValue MinX, MapExactValue MaxX, MapExactValue MinZ, MapExactValue MaxZ)[] _boxes;
    private readonly Dictionary<int, List<int>> _cells = [];
    private readonly MapFoliagePatchFaces _faces;

    internal MapGroundPointTrace(MapGroundShape shape)
    {
        _shape = shape;
        _compiled = shape.Compiled!;
        _faces = new MapFoliagePatchFaces(_compiled);
        _boxes = new (MapExactValue, MapExactValue, MapExactValue, MapExactValue)[_compiled.Faces.Count];
        for (int i = 0; i < _boxes.Length; i++)
        {
            MapExactTriangle t = _compiled.ExactTriangle(_compiled.Faces[i]);
            _boxes[i] = (Least(Least(t.A.X, t.B.X), t.C.X), Most(Most(t.A.X, t.B.X), t.C.X),
                Least(Least(t.A.Z, t.B.Z), t.C.Z), Most(Most(t.A.Z, t.B.Z), t.C.Z));
            int primitive = _compiled.Faces[i].Key.Primitive;
            if (!_cells.TryGetValue(primitive, out List<int>? list)) _cells.Add(primitive, list = []);
            list.Add(i);
        }
    }

    private static MapExactValue Least(MapExactValue a, MapExactValue b) => a.CompareTo(b) <= 0 ? a : b;
    private static MapExactValue Most(MapExactValue a, MapExactValue b) => a.CompareTo(b) >= 0 ? a : b;

    private bool Boxed(int face, MapExactValue x, MapExactValue z)
    {
        var (minX, maxX, minZ, maxZ) = _boxes[face];
        return x.CompareTo(minX) >= 0 && x.CompareTo(maxX) <= 0 && z.CompareTo(minZ) >= 0 && z.CompareTo(maxZ) <= 0;
    }

    private MapExactValue? Height(int face, MapExactValue x, MapExactValue z) =>
        MapSubdividedTriangle.Height(_compiled.ExactTriangle(_compiled.Faces[face]), x, z);

    /// <summary>ExactHeight over the compiled faces, passing by the faces whose box cannot hold the point.</summary>
    internal (int Status, int Face, MapExactValue Height) First(MapExactValue x, MapExactValue z)
    {
        for (int i = 0; i < _boxes.Length; i++)
        {
            if (!Boxed(i, x, z)) continue;
            try
            {
                if (Height(i, x, z) is { } height) return (0, i, height);
            }
            catch (MapExactOverflowException) { return (2, i, default); }
        }
        return (1, 0, default);
    }

    /// <summary>The faces of one slot cell that hold the point, or null when a height overflows.</summary>
    internal List<(int Face, MapExactValue Height)>? Holders(int cell, MapExactValue x, MapExactValue z)
    {
        var found = new List<(int, MapExactValue)>();
        if (!_cells.TryGetValue(cell, out List<int>? list)) return found;
        foreach (int face in list)
        {
            try
            {
                if (Height(face, x, z) is { } height) found.Add((face, height));
            }
            catch (MapExactOverflowException) { return null; }
        }
        return found;
    }

    /// <summary>The face search of the foliage support, with 1 for a parent without faces and 2 for an overflow.</summary>
    internal (int Status, int Face) Child(int cell, byte parent, MapExactValue x, MapExactValue z)
    {
        try
        {
            MapFaceKey key = _faces.Face(cell, parent, new(x, z)).Face;
            foreach (int face in _cells[cell])
                if (_compiled.Faces[face].Key == key) return (0, face);
            throw new InvalidOperationException("the chosen face is not in the cell");
        }
        catch (KeyNotFoundException) { return (1, 0); }
        catch (MapExactOverflowException) { return (2, 0); }
    }

    internal bool Meets(MapExactValue low, MapExactValue high) => _faces.IntersectsHeight(low, high);

    /// <summary>Writes the answers of the given number of seeded points. Returns how many had a place.</summary>
    internal long Run(int count, ulong seed, int index, MapGroundWords words, MapGroundGroup group)
    {
        if (_compiled.Faces.Count == 0) return 0;
        var random = new MapGroundRandom(seed, index);
        long asked = 0;
        for (int i = 0; i < count; i++)
        {
            int kind = random.Below(8);
            words.Add(kind);
            MapExactValue x, z;
            try { (x, z) = Place(kind, ref random); }
            catch (ArithmeticException)
            {
                words.Add(-1);
                continue;
            }

            asked++;
            words.Add(x);
            words.Add(z);
            var (status, face, height) = First(x, z);
            words.Add(status);
            if (status == 0)
            {
                words.Add(face);
                words.Add(height);
            }
            group.Tally((int)(status == 1 ? MapGroundPlace.Outside : PlaceOf(face, x, z)));
            if (kind == 4) group.Tally((int)MapGroundPlace.Beside);
            if (i % 4 == 0) Cell(x, z, words);
            if (i % 4 == 2) Parent(x, z, ref random, words);
            if (i % 16 == 1)
            {
                MapExactValue low = _compiled.ExactVertices[random.Below(_compiled.ExactVertices.Count)].Y;
                MapExactValue high = _compiled.ExactVertices[random.Below(_compiled.ExactVertices.Count)].Y;
                words.Add(Meets(low, high) ? 1 : 0);
            }
        }
        return asked;
    }

    private static int Side(MapExactPoint a, MapExactPoint b, MapExactValue x, MapExactValue z) =>
        MapSubdividedTriangle.CrossWide(a, b, new(x, default, z)).Sign;

    private bool Holds(int face, MapExactValue x, MapExactValue z)
    {
        MapExactTriangle t = _compiled.ExactTriangle(_compiled.Faces[face]);
        int area = MapSubdividedTriangle.CrossWide(t.A, t.B, t.C).Sign;
        return Side(t.A, t.B, x, z) != -area && Side(t.B, t.C, x, z) != -area && Side(t.C, t.A, x, z) != -area;
    }

    private MapGroundPlace PlaceOf(int face, MapExactValue x, MapExactValue z)
    {
        MapExactTriangle t = _compiled.ExactTriangle(_compiled.Faces[face]);
        int zeros = (Side(t.A, t.B, x, z) == 0 ? 1 : 0) + (Side(t.B, t.C, x, z) == 0 ? 1 : 0) +
            (Side(t.C, t.A, x, z) == 0 ? 1 : 0);
        MapWideRational unit = MapWideRational.From(_shape.Surface.Frame.CellUnitMetres.Exact());
        bool column = MapWideRational.From(x).Divide(unit).Denominator.IsOne;
        bool row = MapWideRational.From(z).Divide(unit).Denominator.IsOne;
        if (column && row) return MapGroundPlace.CellCorner;
        if (column || row)
        {
            if (zeros == 2) return MapGroundPlace.SideVertex;
            for (int other = 0; other < _boxes.Length; other++)
                if (_compiled.Faces[other].Key.Primitive != _compiled.Faces[face].Key.Primitive &&
                    Boxed(other, x, z) && Holds(other, x, z))
                    return MapGroundPlace.SharedSide;
            return MapGroundPlace.OutlineSide;
        }
        if (zeros == 2) return MapGroundPlace.InnerVertex;
        if (zeros == 1) return MapGroundPlace.InnerSide;
        MapFaceKey key = _compiled.Faces[face].Key;
        int children = 0;
        foreach (int other in _cells[key.Primitive])
            if (_compiled.Faces[other].Key.ParentTriangle == key.ParentTriangle) children++;
        return children > 1 ? MapGroundPlace.InFan : MapGroundPlace.InFace;
    }

    private void Cell(MapExactValue x, MapExactValue z, MapGroundWords words)
    {
        long column, row;
        try { (column, row) = MapSpaceGeometry.Cell(_shape.Surface.Frame, new(x, z)); }
        catch (MapExactOverflowException)
        {
            words.Add(2);
            return;
        }

        words.Add(0);
        words.Add(column);
        words.Add(row);
        bool here = MapPatchKey.ForCell(_compiled.Key.SurfaceId, column, row) == _compiled.Key;
        List<(int Face, MapExactValue Height)>? found =
            Holders(here ? MapLowerCellClassifier.SlotCell(column, row) : -1, x, z);
        if (found is null)
        {
            words.Add(2);
            return;
        }

        words.Add(found.Count == 0 ? 1 : 0);
        words.Add(found.Count);
        foreach (var (face, height) in found)
        {
            words.Add(face);
            words.Add(height);
        }
    }

    private void Parent(MapExactValue x, MapExactValue z, ref MapGroundRandom random, MapGroundWords words)
    {
        int cell = _compiled.Faces[random.Below(_compiled.Faces.Count)].Key.Primitive;
        byte parent = (byte)random.Below(4);
        var (status, face) = Child(cell, parent, x, z);
        words.Add(status);
        if (status != 0) return;
        words.Add(_compiled.Faces[face].Key.ParentTriangle);
        words.Add(_compiled.Faces[face].Key.Child);
    }

    private (MapExactValue, MapExactValue) Place(int kind, ref MapGroundRandom random)
    {
        switch (kind)
        {
            case 0:
                {
                    MapExactPoint vertex = _compiled.ExactVertices[random.Below(_compiled.ExactVertices.Count)];
                    return (vertex.X, vertex.Z);
                }
            case 1:
            case 2:
                return OnSide(kind, ref random);
            case 3:
                {
                    MapExactTriangle t = _compiled.ExactTriangle(_compiled.Faces[random.Below(_compiled.Faces.Count)]);
                    var third = new MapExactValue(1, 3);
                    return (t.A.X.Add(t.B.X).Add(t.C.X).Multiply(third), t.A.Z.Add(t.B.Z).Add(t.C.Z).Multiply(third));
                }
            case 4:
                {
                    var (x, z) = Place(random.Below(3), ref random);
                    var step = new MapExactValue(1, 1L << 40);
                    var across = new MapExactValue(random.Below(3) - 1, 1);
                    var along = new MapExactValue(random.Below(3) - 1, 1);
                    return (x.Add(step.Multiply(across)), z.Add(step.Multiply(along)));
                }
            case 5:
            case 6:
                return Lattice(kind, ref random);
            default:
                {
                    var x = new MapExactValue(unchecked((long)random.Next()), (long)(random.Next() >> 1) | 1);
                    var z = new MapExactValue(unchecked((long)random.Next()), (long)(random.Next() >> 1) | 1);
                    return (x, z);
                }
        }
    }

    private (MapExactValue, MapExactValue) OnSide(int kind, ref MapGroundRandom random)
    {
        MapExactTriangle t = _compiled.ExactTriangle(_compiled.Faces[random.Below(_compiled.Faces.Count)]);
        int side = random.Below(3);
        MapExactPoint from = side == 0 ? t.A : side == 1 ? t.B : t.C;
        MapExactPoint to = side == 0 ? t.B : side == 1 ? t.C : t.A;
        var along = kind == 1 ? new MapExactValue(1, 2) : new MapExactValue(random.Below(9), 8);
        return (from.X.Add(to.X.Subtract(from.X).Multiply(along)), from.Z.Add(to.Z.Subtract(from.Z).Multiply(along)));
    }

    private (MapExactValue, MapExactValue) Lattice(int kind, ref MapGroundRandom random)
    {
        MapSurfacePatch patch = _shape.Patch;
        MapExactValue unit = _shape.Surface.Frame.CellUnitMetres.Exact();
        long parts = kind == 5 ? 16 : 1024;
        MapExactValue Axis(long slot, int minimum, int size, ref MapGroundRandom choose)
        {
            long within = kind == 5
                ? (choose.Below(size + 2) - 1) * parts + choose.Below(17)
                : choose.Below(size * (int)parts + 1);
            long origin = checked(slot * 64 + minimum);
            MapExactValue value = new MapExactValue(checked(origin * parts + within), parts).Multiply(unit);
            return kind == 5 ? value : MapExactValue.FromSingle(value.ToSingle());
        }

        MapExactValue x = Axis(patch.Key.SlotX, patch.CellMinX, patch.Width, ref random);
        MapExactValue z = Axis(patch.Key.SlotZ, patch.CellMinZ, patch.Depth, ref random);
        return (x, _shape.Surface.Frame.RowDirection == MapRowDirection.NegativeZ ? z.Negate() : z);
    }
}
