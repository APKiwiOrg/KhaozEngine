using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen ground cell cuts and lattice positions over worlds decoded from the command payload.</summary>
internal static class CellsOracle
{
    internal const uint DrawableOperation = 1, DescribeOperation = 2, PositionOperation = 3;
    internal const int MaxTriangles = 4, NoDraw = 8;
    internal const int Soil = 9, Road = 6, Half = 1, Quarter = 2, ThreeQuarter = 3, Unknown = 4;
    private const int Size = 64, Tiles = Size * Size;

    internal enum Point : byte { Sw, Se, Nw, Ne, MidS, MidE, MidN, MidW }

    internal readonly record struct Triangle(Point A, Point B, Point C, bool Overlay);

    /// <summary>The unsigned layers of one plane. Null is an unallocated layer.</summary>
    internal readonly record struct Ground(int[]? Underlay, int[]? Overlay, int[]? Shape, int[]? Rotation, int[]? Settings);

    /// <summary>Ground planes in the order of the regions that hold the heights.</summary>
    internal readonly record struct Cells(World Heights, Ground[][] Planes);

    private readonly record struct Fan(Point Corner, Point AlongX, Point AlongZ, Point Opposite, Point MidX, Point MidZ);

    internal readonly record struct Position(float X, float Y, float Z);

    internal readonly record struct Cell(int Shape, int Rotation, int Overlay, int Cut, bool SplitSwNe, int TriangleCount);

    internal static TileCommand[] Cases()
    {
        uint[] cut = Overlaid(Road), bare = Overlaid(0), drawn = Marked(0), hidden = Marked(NoDraw);
        uint[] edited = Join(AskCell(0, 3, 3, 0), AskCell(0, 5, 3, 0)), both = AskBoth(3, 3, 0);
        return
        [
            ShapeMatrix(15001, 0), ShapeMatrix(15002, 1), ShapeMatrix(15003, 2), ShapeMatrix(15004, 3),
            RawTurns(15005), SeamsAndExtremes(15006), Labels(15007), FarLabels(15008),
            ShortDrawable(15009), ShortCells(15010), ShortPositions(15011),
            Case(15012, DescribeOperation, [cut], edited),
            Case(15013, DescribeOperation, [cut, bare], edited),
            Case(15014, DescribeOperation, [drawn], both),
            Case(15015, DescribeOperation, [drawn, hidden], both),
        ];
    }

    private static TileCommand ShapeMatrix(uint step, int turn)
    {
        const int shapes = Unknown + 1, rows = 4;
        var heights = new uint[shapes * rows * 3][];
        var overlay = new uint[shapes * rows / 2][];
        var shape = new uint[shapes * rows][];
        var queries = new uint[shapes * rows][];
        for (int i = 0; i < queries.Length; i++)
        {
            int row = i / shapes, x = 2 * (i % shapes), z = 2 * row;
            heights[3 * i] = At(x + 1, z, 30);
            heights[3 * i + 1] = At(x, z + 1, -30);
            heights[3 * i + 2] = At(x + 1, z + 1, row % 2 == 0 ? 60 : 61);
            if (row < rows / 2) overlay[i] = At(x, z, Road);
            shape[i] = At(x, z, i % shapes);
            queries[i] = AskCell(0, x, z, 0);
        }
        uint[] plane = Plane(Filled(0, heights), Filled(Soil), Filled(0, overlay), Filled(0, shape), Filled(turn), Unset());
        return Case(step, DescribeOperation, [Document(1, 1f, Block(0, 0, plane))], Join(queries));
    }

    private static TileCommand RawTurns(uint step)
    {
        const int turns = 4, bare = 3;
        var overlay = new uint[turns * bare][];
        var shape = new uint[turns * (bare + 1)][];
        var rotation = new uint[shape.Length][];
        var queries = new uint[shape.Length][];
        for (int i = 0; i < queries.Length; i++)
        {
            int x = i % turns, z = i / turns;
            if (z < bare) overlay[i] = At(x, z, Road);
            shape[i] = At(x, z, z < bare ? Half + z : Half);
            rotation[i] = At(x, z, 60 + 65 * x);
            queries[i] = AskCell(0, x, z, 0);
        }
        uint[] plane = Plane(Unset(), Filled(Soil), Filled(0, overlay), Filled(0, shape), Filled(0, rotation), Unset());
        return Case(step, DescribeOperation, [Document(1, 1f, Block(0, 0, plane))], Join(queries));
    }

    private static TileCommand SeamsAndExtremes(uint step)
    {
        uint[] heights = Filled(0, At(5, 63, 40),
            At(10, 10, short.MaxValue), At(11, 10, short.MaxValue), At(10, 11, short.MinValue), At(11, 11, short.MinValue),
            At(20, 10, short.MaxValue), At(21, 10, short.MaxValue - 1), At(20, 11, short.MinValue), At(21, 11, short.MinValue));
        uint[] world = Document(1, 1f,
            Block(0, 0, Plane(heights, Filled(Soil), Unset(), Unset(), Filled(255), Unset())),
            Block(1, 0, Plane(Filled(0, At(0, 6, 80)), Unset(), Unset(), Unset(), Unset(), Unset())));
        return Case(step, DescribeOperation, [world],
            Join(AskCell(0, 63, 5, 0), AskCell(0, 5, 63, 0), AskCell(0, 10, 10, 0), AskCell(0, 20, 10, 0)));
    }

    private static TileCommand Labels(uint step)
    {
        uint[] heights = Filled(0, At(3, 5, 13), At(4, 5, 157), At(3, 6, 211), At(4, 6, 187));
        var queries = new uint[11][];
        for (int label = 0; label < 9; label++) queries[label] = AskPoint((uint)label, 3, 5, 0, 0, 0);
        queries[9] = AskPoint((uint)Point.Sw, 0, 0, 0, 0, 0);
        queries[10] = AskPoint((uint)Point.MidS, 0, 0, 0, 0, 0);
        return Case(step, PositionOperation, [Document(1, 1.3f, Block(0, 0, Bare(heights)))], Join(queries));
    }

    private static TileCommand FarLabels(uint step)
    {
        const int last = int.MaxValue / Size, least = int.MinValue / Size, x = last * Size, z = int.MinValue;
        uint[] heights = Filled(0, At(11, 7, 157), At(11, 8, 187), At(63, 7, 90), At(63, 8, -35));
        return Case(step, PositionOperation, [Document(1, 1.3f, Block(last, least, Bare(heights)))], Join(
            AskPoint((uint)Point.Ne, x + 10, z + 7, 0, x, z), AskPoint((uint)Point.Nw, x + 11, z + 7, 0, x, z),
            AskPoint((uint)Point.MidE, x + 10, z + 7, 0, x, z), AskPoint((uint)Point.MidW, x + 11, z + 7, 0, x, z),
            AskPoint((uint)Point.Se, int.MaxValue, z + 7, 0, x, z), AskPoint((uint)Point.MidE, int.MaxValue, z + 7, 0, x, z),
            AskPoint((uint)Point.Sw, 0, 0, 0, int.MinValue, 1), AskPoint((uint)Point.Sw, x, z, 0, -1, int.MaxValue)));
    }

    private static TileCommand ShortDrawable(uint step)
    {
        uint[] world = Document(2, 1f,
            Block(0, 0, Plane(Unset(), Layer(1, Soil), Unset(), Unset(), Unset(), Unset())),
            Block(1, 0, Plane(Unset(), Filled(Soil), Unset(), Unset(), Unset(), Layer(1, NoDraw))),
            Block(2, 0, Plane(Unset(), Filled(Soil, At(1, 0, 0)), Unset(), Unset(), Unset(), Layer(1, 0))),
            Block(3, 0, Bare(Unset())),
            Block(4, 0, Plane(Unset(), Filled(Soil), Unset(), Unset(), Unset(), Unset())));
        return Case(step, DrawableOperation, [world], Join(
            AskTile(0, 0, 0), AskTile(1, 0, 0), AskTile(64, 0, 0), AskTile(65, 0, 0), AskTile(128, 0, 0), AskTile(129, 0, 0),
            AskTile(192, 0, 0), AskTile(256, 0, 0), AskTile(320, 0, 0), AskTile(256, 0, 1), AskTile(256, 0, 2), AskTile(256, 0, -1)));
    }

    private static TileCommand ShortCells(uint step)
    {
        uint[] none = Layer(0, 0), one = Layer(1, 0), flat = Filled(0), soil = Filled(Soil);
        uint[] lone = Bare(Unset());
        uint[] world = Document(2, 1f,
            Block(0, 0, Plane(one, soil, Unset(), Unset(), Unset(), Unset())),
            Block(2, 0, Plane(flat, soil, Unset(), none, Unset(), Layer(Tiles + 1, 0))),
            Block(4, 0, Plane(flat, soil, Unset(), Unset(), one, Unset())),
            Block(6, 0, Plane(flat, soil, one, Unset(), Unset(), Unset())),
            Block(8, 0, Plane(flat, soil, Unset(), Unset(), Unset(), one)),
            Block(10, 0, Plane(one, Filled(Soil, At(1, 0, 0)), one, none, one, one)),
            Block(12, 0, Plane(one, soil, one, none, one, Filled(0, At(1, 0, NoDraw)))),
            Block(14, 0, Plane(Unset(), soil, Unset(), Unset(), Unset(), Unset())),
            Block(16, 0, lone, Plane(flat, soil, Unset(), none, Unset(), Unset())), Block(17, 0, lone),
            Block(18, 0, lone, Plane(one, soil, Unset(), none, Unset(), Unset())), Block(19, 0, lone));
        var queries = new uint[10][];
        for (int i = 0; i < 8; i++) queries[i] = AskBoth(2 * i * Size + 1, 0, 0);
        queries[8] = AskCell(0, 17 * Size - 1, 0, 1);
        queries[9] = AskCell(0, 19 * Size - 1, 0, 1);
        return Case(step, DescribeOperation, [world], Join(queries));
    }

    private static TileCommand ShortPositions(uint step)
    {
        uint[] world = Document(2, 1.3f, Block(0, 0, Bare(Layer(1, 130)), Bare(Unset())), Block(2, 0, Bare(Unset()), Bare(Unset())));
        return Case(step, PositionOperation, [world], Join(
            AskPoint((uint)Point.Sw, 0, 0, 0, 0, 0), AskPoint((uint)Point.Se, 0, 0, 0, 0, 0), AskPoint((uint)Point.MidW, 0, 0, 0, 0, 0),
            AskPoint((uint)Point.Sw, 0, 0, 1, 0, 0), AskPoint((uint)Point.MidS, 0, 0, 1, 0, 0),
            AskPoint((uint)Point.Se, 128, 0, 0, 128, 0), AskPoint((uint)Point.MidW, 128, 0, 1, 128, 0),
            AskPoint((uint)Point.Sw, 0, 0, 2, 0, 0)));
    }

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        uint operation = input.Word(0);
        if (operation is not (DrawableOperation or DescribeOperation or PositionOperation)) throw new InvalidOperationException();
        int at = 1;
        Cells[] worlds = Worlds(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < worlds.Length; i++)
        {
            for (at = queries; at < end;)
            {
                TileRow[] result = operation switch
                {
                    DrawableOperation => Drawable(worlds[i], input, ref at),
                    DescribeOperation => Described(worlds[i], input, ref at),
                    _ => Placed(worlds[i], input, ref at),
                };
                for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
            }
        }
        return rows.ToArray();
    }

    internal static Cells[] Worlds(in TileCommand input, ref int at)
    {
        var worlds = new Cells[Next(input, ref at)];
        for (int i = 0; i < worlds.Length; i++) worlds[i] = ReadWorld(input, ref at);
        return worlds;
    }

    internal static Cells ReadWorld(in TileCommand input, ref int at)
    {
        int planeCount = Next(input, ref at);
        float planeHeight = Real(input, ref at), tileSize = Real(input, ref at);
        var regions = new Region[Next(input, ref at)];
        var ground = new Ground[regions.Length][];
        for (int region = 0; region < regions.Length; region++)
        {
            Key coord = Coord(input, ref at);
            var heights = new Layers[Next(input, ref at)];
            ground[region] = new Ground[heights.Length];
            for (int plane = 0; plane < heights.Length; plane++)
            {
                heights[plane] = new(Centimetres(Values(input, ref at)), -1);
                ground[region][plane] = new(Values(input, ref at), Values(input, ref at), Values(input, ref at),
                    Values(input, ref at), Values(input, ref at));
            }
            regions[region] = new(coord, heights);
        }
        return new(new(planeCount, planeHeight, tileSize, new Key[0], regions), ground);
    }

    internal static int[]? Values(in TileCommand input, ref int at)
    {
        int length = Next(input, ref at);
        if (length < 0) return null;
        var values = new int[length];
        int fill = Next(input, ref at);
        for (int i = 0; i < length; i++) values[i] = fill;
        for (int edits = Next(input, ref at); edits > 0; edits--)
        {
            int index = Next(input, ref at);
            values[index] = Next(input, ref at);
        }
        return values;
    }

    private static short[]? Centimetres(int[]? values)
    {
        if (values is null) return null;
        var heights = new short[values.Length];
        for (int i = 0; i < heights.Length; i++) heights[i] = (short)values[i];
        return heights;
    }

    private static TileRow[] Drawable(Cells world, in TileCommand input, ref int at)
    {
        int x = Next(input, ref at), z = Next(input, ref at), plane = Next(input, ref at);
        try
        {
            return [new(1, TileFieldType.Bool, IsDrawable(world, x, z, plane) ? 1u : 0u)];
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] Described(Cells world, in TileCommand input, ref int at)
    {
        bool includeNoDraw = Next(input, ref at) != 0;
        int x = Next(input, ref at), z = Next(input, ref at), plane = Next(input, ref at);
        try
        {
            return CellRows(world, x, z, plane, includeNoDraw);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] Placed(Cells world, in TileCommand input, ref int at)
    {
        var point = (Point)Next(input, ref at);
        int x = Next(input, ref at), z = Next(input, ref at), plane = Next(input, ref at);
        int originX = Next(input, ref at), originZ = Next(input, ref at);
        try
        {
            Position position = LatticePosition(world, x, z, plane, point, originX, originZ);
            return [TileRow.Float(1, position.X), TileRow.Float(2, position.Y), TileRow.Float(3, position.Z)];
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] CellRows(Cells world, int x, int z, int plane, bool includeNoDraw)
    {
        var triangles = new Triangle[MaxTriangles];
        bool described = TryDescribe(world, x, z, plane, out Cell cell, triangles, includeNoDraw);
        int underlay = GetUnderlay(world, x, z, plane);
        int settings = underlay == 0 || includeNoDraw ? 0 : GetSettings(world, x, z, plane);
        var rows = new TileRow[9 + 4 * cell.TriangleCount];
        rows[0] = new(1, TileFieldType.Bool, described ? 1u : 0u);
        rows[1] = new(2, TileFieldType.U16, (uint)underlay);
        rows[2] = new(3, TileFieldType.U8, (uint)settings);
        rows[3] = new(4, TileFieldType.U8, (uint)cell.Shape);
        rows[4] = new(5, TileFieldType.U8, (uint)cell.Rotation);
        rows[5] = new(6, TileFieldType.U16, (uint)cell.Overlay);
        rows[6] = new(7, TileFieldType.U8, (uint)cell.Cut);
        rows[7] = new(8, TileFieldType.Bool, cell.SplitSwNe ? 1u : 0u);
        rows[8] = new(9, TileFieldType.U32, (uint)cell.TriangleCount);
        for (int i = 0; i < cell.TriangleCount; i++)
        {
            rows[9 + 4 * i] = new(10, TileFieldType.U8, (uint)triangles[i].A);
            rows[10 + 4 * i] = new(11, TileFieldType.U8, (uint)triangles[i].B);
            rows[11 + 4 * i] = new(12, TileFieldType.U8, (uint)triangles[i].C);
            rows[12 + 4 * i] = new(13, TileFieldType.Bool, triangles[i].Overlay ? 1u : 0u);
        }
        return rows;
    }

    private static Ground PlaneAt(Cells world, int x, int z, int plane)
    {
        RequirePlane(world.Heights, plane);
        for (int i = 0; i < world.Planes.Length; i++)
            if (Same(world.Heights.Regions[i].Coord, Of(x, z))) return PlaneOf(world.Planes[i], plane);
        return default;
    }

    private static Ground PlaneOf(Ground[] planes, int p)
    {
        if ((uint)p >= (uint)planes.Length) throw new ArgumentOutOfRangeException(nameof(p));
        return planes[p];
    }

    private static int ValueAt(int[]? layer, int x, int z) =>
        layer is null ? 0 : layer[FloorMod(z, Size) * Size + FloorMod(x, Size)];

    internal static int GetUnderlay(Cells world, int x, int z, int plane) => ValueAt(PlaneAt(world, x, z, plane).Underlay, x, z);

    internal static int GetOverlay(Cells world, int x, int z, int plane) => ValueAt(PlaneAt(world, x, z, plane).Overlay, x, z);

    internal static int GetOverlayShape(Cells world, int x, int z, int plane) => ValueAt(PlaneAt(world, x, z, plane).Shape, x, z);

    internal static int GetOverlayRotation(Cells world, int x, int z, int plane) => ValueAt(PlaneAt(world, x, z, plane).Rotation, x, z);

    internal static int GetSettings(Cells world, int x, int z, int plane) => ValueAt(PlaneAt(world, x, z, plane).Settings, x, z);

    internal static bool IsDrawable(Cells world, int x, int z, int plane) =>
        GetUnderlay(world, x, z, plane) != 0 && (GetSettings(world, x, z, plane) & NoDraw) == 0;

    internal static bool TryDescribe(Cells world, int x, int z, int plane, out Cell cell, Triangle[] triangles, bool includeNoDraw)
    {
        bool hasGround = includeNoDraw ? GetUnderlay(world, x, z, plane) != 0 : IsDrawable(world, x, z, plane);
        if (!hasGround)
        {
            cell = default;
            return false;
        }
        cell = Describe(world, x, z, plane,
            CornerHeightCm(world.Heights, x, z, plane), CornerHeightCm(world.Heights, x + 1, z, plane),
            CornerHeightCm(world.Heights, x, z + 1, plane), CornerHeightCm(world.Heights, x + 1, z + 1, plane), triangles);
        return true;
    }

    private static Cell Describe(Cells world, int x, int z, int plane, short h00, short h10, short h01, short h11, Triangle[] triangles)
    {
        int shape = GetOverlayShape(world, x, z, plane);
        int rotation = GetOverlayRotation(world, x, z, plane);
        bool splitSwNe = SplitSwNe(h00, h10, h01, h11, shape, rotation);
        int overlay = GetOverlay(world, x, z, plane);
        int cut = overlay == 0 ? 0 : shape;
        return new(shape, rotation, overlay, cut, splitSwNe, Triangulate(cut, rotation, splitSwNe, triangles));
    }

    private static bool SplitSwNe(short h00, short h10, short h01, short h11, int shape, int overlayRotation)
    {
        if (shape == Half) return (overlayRotation & 1) == 0;
        return Math.Abs(h00 - h11) <= Math.Abs(h10 - h01);
    }

    private static int Triangulate(int shape, int rotation, bool splitSwNe, Triangle[] into)
    {
        int count = shape switch
        {
            Half => DiagonalHalf(rotation, splitSwNe, into),
            Quarter => CornerCut(rotation, into, threeQuarter: false),
            ThreeQuarter => CornerCut(rotation, into, threeQuarter: true),
            _ => Full(splitSwNe, into),
        };
        for (int i = 0; i < count; i++) into[i] = Wound(into[i]);
        return count;
    }

    private static int Full(bool splitSwNe, Triangle[] into)
    {
        if (splitSwNe)
        {
            into[0] = new(Point.Sw, Point.Se, Point.Ne, true);
            into[1] = new(Point.Sw, Point.Ne, Point.Nw, true);
        }
        else
        {
            into[0] = new(Point.Sw, Point.Se, Point.Nw, true);
            into[1] = new(Point.Se, Point.Ne, Point.Nw, true);
        }
        return 2;
    }

    private static int DiagonalHalf(int rotation, bool splitSwNe, Triangle[] into)
    {
        if (splitSwNe)
        {
            bool southEast = (rotation & 3) == 2;
            into[0] = new(Point.Sw, Point.Se, Point.Ne, southEast);
            into[1] = new(Point.Sw, Point.Ne, Point.Nw, !southEast);
        }
        else
        {
            bool southWest = (rotation & 3) == 3;
            into[0] = new(Point.Sw, Point.Se, Point.Nw, southWest);
            into[1] = new(Point.Se, Point.Ne, Point.Nw, !southWest);
        }
        return 2;
    }

    private static int CornerCut(int rotation, Triangle[] into, bool threeQuarter)
    {
        Fan fan = (rotation & 3) switch
        {
            1 => new(Point.Nw, Point.Ne, Point.Sw, Point.Se, Point.MidN, Point.MidW),
            2 => new(Point.Ne, Point.Nw, Point.Se, Point.Sw, Point.MidN, Point.MidE),
            3 => new(Point.Se, Point.Sw, Point.Ne, Point.Nw, Point.MidS, Point.MidE),
            _ => new(Point.Sw, Point.Se, Point.Nw, Point.Ne, Point.MidS, Point.MidW),
        };
        into[0] = new(fan.Corner, fan.MidX, fan.MidZ, !threeQuarter);
        into[1] = new(fan.MidX, fan.AlongX, fan.Opposite, threeQuarter);
        into[2] = new(fan.MidX, fan.Opposite, fan.AlongZ, threeQuarter);
        into[3] = new(fan.MidX, fan.AlongZ, fan.MidZ, threeQuarter);
        return 4;
    }

    private static Triangle Wound(Triangle t) => SignedArea(t) < 0f ? new(t.A, t.C, t.B, t.Overlay) : t;

    private static float SignedArea(Triangle t) =>
        (LocalX(t.B) - LocalX(t.A)) * (LocalZ(t.C) - LocalZ(t.A)) - (LocalX(t.C) - LocalX(t.A)) * (LocalZ(t.B) - LocalZ(t.A));

    internal static float LocalX(Point point) => point switch
    {
        Point.Se or Point.Ne or Point.MidE => 1f,
        Point.MidS or Point.MidN => 0.5f,
        _ => 0f,
    };

    internal static float LocalZ(Point point) => point switch
    {
        Point.Nw or Point.Ne or Point.MidN => 1f,
        Point.MidE or Point.MidW => 0.5f,
        _ => 0f,
    };

    private static void Ends(Point point, out Point first, out Point second)
    {
        switch (point)
        {
            case Point.MidS: first = Point.Sw; second = Point.Se; break;
            case Point.MidE: first = Point.Se; second = Point.Ne; break;
            case Point.MidN: first = Point.Nw; second = Point.Ne; break;
            case Point.MidW: first = Point.Sw; second = Point.Nw; break;
            default: first = point; second = point; break;
        }
    }

    internal static Position LatticePosition(Cells world, int x, int z, int plane, Point point, int originX, int originZ)
    {
        Ends(point, out Point first, out Point second);
        Position a = CornerPosition(world.Heights, x, z, plane, first, originX, originZ);
        if (first == second) return a;
        Position b = CornerPosition(world.Heights, x, z, plane, second, originX, originZ);
        return new((a.X + b.X) * 0.5f, (a.Y + b.Y) * 0.5f, (a.Z + b.Z) * 0.5f);
    }

    private static Position CornerPosition(World world, int x, int z, int plane, Point corner, int originX, int originZ)
    {
        int cornerX = x + (corner is Point.Se or Point.Ne ? 1 : 0);
        int cornerZ = z + (corner is Point.Nw or Point.Ne ? 1 : 0);
        short heightCm = CornerHeightCm(world, cornerX, cornerZ, plane);
        float tileX = cornerX - originX, tileZ = cornerZ - originZ;
        return new(tileX * world.TileSize, heightCm * 0.01f, -tileZ * world.TileSize);
    }

    private static uint[] Overlaid(int road) => Document(1, 1f, Block(0, 0, Plane(Unset(), Filled(Soil),
        Filled(0, At(3, 3, road), At(5, 3, road)), Filled(0, At(3, 3, Half), At(5, 3, Quarter)),
        Filled(0, At(3, 3, 1), At(5, 3, 2)), Unset())));

    private static uint[] Marked(int settings) => Document(1, 1f, Block(0, 0, Plane(Unset(), Filled(Soil),
        Filled(0, At(3, 3, Road)), Filled(0, At(3, 3, ThreeQuarter)), Unset(), Filled(0, At(3, 3, settings)))));

    internal static uint[] Document(int planeCount, float tileSize, params uint[][] regions) =>
        Join([Word(planeCount), Bits(3f), Bits(tileSize), Word(regions.Length)], Join(regions));

    internal static uint[] Block(int rx, int rz, params uint[][] planes) => Join([Word(rx), Word(rz), Word(planes.Length)], Join(planes));

    internal static uint[] Plane(params uint[][] layers) => Join(layers);

    internal static uint[] Bare(uint[] heights) => Plane(heights, Unset(), Unset(), Unset(), Unset(), Unset());

    internal static uint[] Filled(int fill, params uint[][] edits) => Join([Word(Tiles), Word(fill), Word(edits.Length)], Join(edits));

    internal static uint[] Filled(int fill) => Layer(Tiles, fill);

    internal static uint[] Layer(int length, int fill) => [Word(length), Word(fill), Word(0)];

    internal static uint[] Unset() => [Word(-1)];

    private static uint[] AskTile(int x, int z, int plane) => [Word(x), Word(z), Word(plane)];

    private static uint[] AskCell(uint includeNoDraw, int x, int z, int plane) => [includeNoDraw, Word(x), Word(z), Word(plane)];

    private static uint[] AskBoth(int x, int z, int plane) => Join(AskCell(0, x, z, plane), AskCell(1, x, z, plane));

    private static uint[] AskPoint(uint point, int x, int z, int plane, int originX, int originZ) =>
        [point, Word(x), Word(z), Word(plane), Word(originX), Word(originZ)];

    private static TileCommand Case(uint step, uint operation, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Ground(step, Payload(operation, worlds, queries));
}
