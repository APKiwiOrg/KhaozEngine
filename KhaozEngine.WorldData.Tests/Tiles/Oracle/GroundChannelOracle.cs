using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen Height and Ground channel rows, put together from the frozen corner and cell reads.</summary>
internal static class GroundChannelOracle
{
    internal const uint First = 23001, BuildHeight = 1, BuildGround = 2;
    internal const int QueryWords = 3, HeightHalo = 1, HeightStride = Size + 1 + 2 * HeightHalo, GroundHalo = 2, GroundStride = Size + 2 * GroundHalo;
    internal const int Offset = 8, Count = 9;
    private const int Size = 64, Walled = 1, Indoors = 2, Feather = 16;

    /// <summary>The rows of one answer, each with its fields in declared order. The grid holds corners or cells.</summary>
    internal readonly record struct Channel(int OriginX, int OriginZ, float TileSize, TileRow[][] Grid, TileRow[][]? Triangles);

    internal static TileCommand[] Cases()
    {
        uint[] low = NorthSeam(20), raised = NorthSeam(130), loaded = EastSeam(false), unloaded = EastSeam(true);
        uint[] overlaid = FarOverlay(Road), bare = FarOverlay(0), level = FarCorner(0), lifted = FarCorner(90);
        uint[] home = Ask(0, 0, 0);
        return
        [
            Neighbours(23001), Blocked(23002), UpperHeights(23003), FarHeights(23004),
            Case(23005, BuildHeight, [low], Join(home, Ask(0, 1, 0))), Case(23006, BuildHeight, [low, raised], Join(home, Ask(0, 1, 0))),
            Case(23007, BuildHeight, [loaded], home), Case(23008, BuildHeight, [loaded, unloaded], home),
            Cuts(23009), Undrawn(23010), Kept(23011), FarGround(23012), UpperGround(23013),
            Case(23014, BuildGround, [overlaid], home), Case(23015, BuildGround, [overlaid, bare], home),
            Case(23016, BuildGround, [level], home), Case(23017, BuildGround, [level, lifted], home),
            Wrapped(23018, BuildHeight), Wrapped(23019, BuildGround),
        ];
    }

    private static TileCommand Neighbours(uint step) => Case(step, BuildHeight,
        [Document(1, 1.3f, new uint[0][],
            Block(0, 0, Bare(Filled(10, At(0, 0, 11), At(63, 0, 12), At(0, 63, 13), At(63, 63, 14), At(7, 3, 157)))),
            Block(1, 0, Bare(Filled(100, At(0, 0, 101), At(1, 0, 102), At(0, 63, 103)))),
            Block(0, 1, Bare(Filled(200, At(0, 0, 201), At(0, 1, 202), At(63, 0, 203)))),
            Block(1, 1, Bare(Filled(300, At(0, 0, 301), At(1, 1, 302)))))],
        Join(Ask(0, 0, 0), Ask(1, 1, 0)));

    private static TileCommand Blocked(uint step) => Case(step, BuildHeight,
        [Document(1, 1f, [Pair(0, 0), Pair(-1, -1)],
            Block(-1, 0, Bare(Filled(200, At(0, 0, 201), At(63, 0, 263), At(63, 63, 264), At(0, 63, 265)))),
            Block(1, -1, Bare(Filled(300, At(0, 63, 363)))),
            Block(-2, -1, Bare(Filled(400, At(63, 63, 463)))))],
        Join(Ask(0, 0, 0), Ask(-1, 0, 0)));

    private static TileCommand UpperHeights(uint step) => Case(step, BuildHeight,
        [Document(2, 1f, new uint[0][],
            Block(0, 0, Bare(Filled(40, At(0, 0, 41), At(63, 63, -42), At(63, 0, 43))), Bare(Unset())),
            Block(1, 0, Bare(Filled(70, At(0, 0, 71))), Bare(Filled(450, At(0, 0, 451), At(0, 63, 452)))))],
        Ask(0, 0, 1));

    private static TileCommand FarHeights(uint step)
    {
        const int last = int.MaxValue / Size, least = int.MinValue / Size;
        return Case(step, BuildHeight,
            [Document(1, 1.3f, new uint[0][],
                Block(last, last, Bare(Filled(500, At(63, 0, 563), At(0, 63, 564), At(63, 63, 565)))),
                Block(least, least, Bare(Filled(600, At(0, 0, 601), At(1, 1, 602)))),
                Block(least, 0, Bare(Filled(700, At(0, 0, 701), At(0, 63, 763)))),
                Block(last, 1, Bare(Filled(800, At(63, 0, 863)))),
                Block(last, 0, Bare(Filled(900, At(63, 0, 963)))))],
            Join(Ask(last, last, 0), Ask(least, 0, 0), Ask(least, least, 0)));
    }

    private static uint[] NorthSeam(int shared) => Document(1, 1f, new uint[0][],
        Block(0, 0, Bare(Filled(0))), Block(0, 1, Bare(Filled(0, At(30, 0, shared)))));

    private static uint[] EastSeam(bool unloaded)
    {
        uint[] home = Block(0, 0, Bare(Filled(50, At(63, 0, 51), At(63, 63, 52))));
        return unloaded ? Document(1, 1f, [Pair(1, 0)], home)
            : Document(1, 1f, new uint[0][], home, Block(1, 0, Bare(Filled(150, At(0, 0, 151), At(1, 0, 152), At(0, 63, 153)))));
    }

    /// <summary>Each of the five shapes in its four turns, from tile 1 to tile 20 along both sides of the seam.</summary>
    private static TileCommand Cuts(uint step)
    {
        const int turns = 4, cuts = 5 * turns;
        var layers = new uint[2][];
        for (int side = 0; side < layers.Length; side++)
        {
            int x = side == 0 ? Size - 1 : 0;
            uint[][] heights = new uint[cuts][], overlay = new uint[cuts][], shape = new uint[cuts][], rotation = new uint[cuts][];
            for (int i = 0; i < cuts; i++)
            {
                int cut = side == 0 ? i : cuts - 1 - i;
                heights[i] = At(x, i + 1, i * 37 % 91 - 40 * side);
                overlay[i] = At(x, i + 1, Road);
                shape[i] = At(x, i + 1, cut / turns);
                rotation[i] = At(x, i + 1, cut % turns + 4 * i);
            }
            layers[side] = Plane(Filled(0, heights), Filled(Soil), Filled(0, overlay), Filled(0, shape), Filled(0, rotation), Filled(Feather));
        }
        return Case(step, BuildGround, [Document(1, 1.3f, [Pair(0, 1)], Block(0, 0, layers[0]), Block(1, 0, layers[1]))], Ask(0, 0, 0));
    }

    private static TileCommand Undrawn(uint step) => Case(step, BuildGround,
        [Document(1, 1f, new uint[0][], Block(0, 0, Plane(
            Filled(0, At(6, 5, 30), At(5, 6, -30), At(6, 6, 60), At(11, 10, 25), At(12, 11, 80)), Filled(Soil),
            Filled(0, At(11, 10, Road)), Filled(0, At(5, 5, CellsOracle.Half), At(10, 10, Quarter), At(11, 10, ThreeQuarter)),
            Filled(0, At(5, 5, 1), At(11, 10, 1)), Filled(0, At(10, 10, NoDraw)))))],
        Ask(0, 0, 0));

    private static TileCommand Kept(uint step)
    {
        uint[] Keys(int x, int z) => Plane(Filled(10), Filled(Soil, At(x, z, 0)), Filled(0, At(x, z, Road), At(x + 1, z, 5)),
            Filled(0, At(x, z, ThreeQuarter), At(x + 1, z, Quarter)), Filled(0, At(x, z, 255), At(x + 1, z, 255)),
            Filled(0, At(x, z, Walled | Feather), At(x + 1, z, Indoors | NoDraw)));
        return Case(step, BuildGround, [Document(1, 1f, new uint[0][], Block(0, 0, Keys(20, 20)), Block(-1, 0, Keys(62, 30)))], Ask(0, 0, 0));
    }

    private static TileCommand FarGround(uint step)
    {
        const int last = int.MaxValue / Size, least = int.MinValue / Size;
        uint[] Soiled(int height) => Plane(Filled(height, At(0, 0, height + 7), At(63, 63, height + 55), At(0, 31, height - 60)),
            Filled(Soil), Unset(), Unset(), Unset(), Unset());
        return Case(step, BuildGround,
            [Document(1, 1.3f, new uint[0][], Block(last, last, Soiled(100)), Block(least, last, Soiled(200)), Block(least, least, Soiled(300)),
                Block(last, least, Soiled(400)))],
            Join(Ask(last, last, 0), Ask(least, least, 0)));
    }

    private static TileCommand UpperGround(uint step) => Case(step, BuildGround,
        [Document(2, 1.3f, new uint[0][], Block(0, 0,
            Plane(Filled(20, At(8, 9, 60), At(9, 10, -15), At(10, 9, 33)), Filled(Soil), Filled(5), Unset(), Unset(), Unset()),
            Plane(Unset(), Filled(0, At(8, 9, Soil), At(9, 9, Soil)), Filled(0, At(8, 9, Road)), Filled(0, At(8, 9, Quarter)),
                Filled(0, At(8, 9, 3)), Unset())))],
        Ask(0, 0, 1));

    private static uint[] FarOverlay(int overlay) => Document(1, 1f, new uint[0][],
        Block(0, 0, Plane(Filled(0), Filled(Soil), Unset(), Unset(), Unset(), Unset())),
        Block(0, -1, Plane(Filled(0, At(21, 62, 45), At(20, 63, -20)), Filled(Soil), Filled(0, At(20, 62, overlay)),
            Filled(0, At(20, 62, Quarter)), Filled(0, At(20, 62, 2)), Unset())));

    private static uint[] FarCorner(int height)
    {
        uint[] flat = Plane(Filled(0), Filled(Soil), Unset(), Unset(), Unset(), Unset());
        return Document(1, 1f, new uint[0][], Block(0, 0, flat), Block(1, 0, flat), Block(0, 1, flat),
            Block(1, 1, Plane(Filled(0, At(0, 0, height)), Filled(Soil), Unset(), Unset(), Unset(), Unset())));
    }

    /// <summary>A key whose origin wraps to zero, with a resident of its own that no tile belongs to.</summary>
    private static TileCommand Wrapped(uint step, uint operation)
    {
        const int wrapped = 1 << 26;
        uint[] Soiled(int height) => Plane(Filled(height, At(0, 0, height + 1), At(63, 63, height + 63)), Filled(Soil), Unset(), Unset(), Unset(), Unset());
        return Case(step, operation, [Document(1, 1.3f, new uint[0][], Block(0, 0, Soiled(100)), Block(-1, 0, Soiled(200)), Block(wrapped, 0, Soiled(900)))],
            Join(Ask(wrapped, 0, 0), Ask(0, wrapped, 0)));
    }

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        Channel[] answers = Read(input);
        var rows = new List<TileRow>();
        for (int i = 0; i < answers.Length; i++)
        {
            TileRow[] frame = Frame(input.Step, answers[i]);
            for (int row = 0; row < frame.Length; row++) rows.Add(frame[row]);
        }
        return rows.ToArray();
    }

    /// <summary>All rows of every answer, world by world and query by query.</summary>
    internal static Channel[] Read(in TileCommand input)
    {
        Cells[] worlds = ReadWorlds(input, out int queries);
        int count = (input.Payload.Length / sizeof(uint) - queries) / QueryWords;
        var answers = new Channel[worlds.Length * count];
        for (int i = 0; i < answers.Length; i++)
        {
            Cells world = worlds[i / count];
            ReadQuery(input, queries + QueryWords * (i % count), out Key region, out int plane);
            answers[i] = input.Word(0) switch
            {
                BuildHeight => Heights(world.Heights, region, plane),
                BuildGround => Cut(world, region, plane),
                _ => throw new InvalidOperationException(),
            };
        }
        return answers;
    }

    internal static Cells[] ReadWorlds(in TileCommand input, out int queries)
    {
        int at = 1;
        var worlds = new Cells[Next(input, ref at)];
        for (int i = 0; i < worlds.Length; i++) worlds[i] = ReadChannelWorld(input, ref at);
        queries = at;
        return worlds;
    }

    internal static void ReadQuery(in TileCommand input, int at, out Key region, out int plane)
    {
        region = Coord(input, ref at);
        plane = Next(input, ref at);
    }

    private static Cells ReadChannelWorld(in TileCommand input, ref int at)
    {
        int planeCount = Next(input, ref at);
        float planeHeight = Real(input, ref at), tileSize = Real(input, ref at);
        var unloaded = new Key[Next(input, ref at)];
        for (int i = 0; i < unloaded.Length; i++) unloaded[i] = Coord(input, ref at);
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
        return new(new(planeCount, planeHeight, tileSize, unloaded, regions), ground);
    }

    private static short[]? Centimetres(int[]? values)
    {
        if (values is null) return null;
        var heights = new short[values.Length];
        for (int i = 0; i < heights.Length; i++) heights[i] = (short)values[i];
        return heights;
    }

    /// <summary>Asks the frozen lattice for each corner in both modes, on the same heights.</summary>
    private static Channel Heights(World world, Key region, int plane)
    {
        const int corners = HeightStride * HeightStride, words = 4;
        int originX = region.Rx * Size, originZ = region.Rz * Size;
        var queries = new uint[2 * words * corners];
        for (int i = 0; i < 2 * corners; i++)
        {
            int corner = i / 2;
            queries[words * i] = i % 2 == 0 ? Legacy : Strict;
            queries[words * i + 1] = Word(originX + corner % HeightStride - HeightHalo);
            queries[words * i + 2] = Word(originZ + corner / HeightStride - HeightHalo);
            queries[words * i + 3] = Word(plane);
        }
        TileRow[] found = LatticeOracle.Evaluate(TileOracleInput.Coordinates(First, Payload(CornerOperation, [HeightWords(world)], queries)));

        var grid = new TileRow[corners][];
        int at = 0;
        for (int i = 0; i < corners; i++)
        {
            var row = new List<TileRow>();
            AddSample(row, 10, found, ref at);
            AddSample(row, 20, found, ref at);
            row.Add(Field(30, found[at++]));
            TileRow count = found[at++];
            for (ulong key = 0; key < 4; key++)
            {
                bool inspected = key < count.Bits;
                row.Add(inspected ? Field(31, found[at++]) : new(31, TileFieldType.I32));
                row.Add(inspected ? Field(32, found[at++]) : new(32, TileFieldType.I32));
            }
            row.Add(Field(33, count));
            row.Add(Field(34, found[at++]));
            row.Add(Field(35, found[at++]));
            grid[i] = row.ToArray();
        }
        if (at != found.Length) throw new InvalidOperationException();
        return new(originX, originZ, world.TileSize, grid, null);
    }

    private static void AddSample(List<TileRow> row, uint first, TileRow[] found, ref int at)
    {
        if (found[at].Id != 1) throw new InvalidOperationException();
        row.Add(Field(first, found[at++]));
        row.Add(Field(first + 1, found[at++]));
        row.Add(new(first + 2, TileFieldType.Bool, found[at].Present ? 1u : 0u));
        for (uint i = 3; i < 8; i++) row.Add(Field(first + i, found[at++]));
    }

    /// <summary>A field that the frozen read leaves absent goes in as zero.</summary>
    private static TileRow Field(uint id, TileRow found) => new(id, found.Type, found.Present ? found.Bits : 0);

    private static uint[] HeightWords(World world)
    {
        var unloaded = new uint[world.Unloaded.Length][];
        for (int i = 0; i < unloaded.Length; i++) unloaded[i] = Pair(world.Unloaded[i].Rx, world.Unloaded[i].Rz);
        var regions = new uint[world.Regions.Length][];
        for (int i = 0; i < regions.Length; i++)
        {
            Region region = world.Regions[i];
            var planes = new uint[region.Planes.Length][];
            for (int plane = 0; plane < planes.Length; plane++) planes[plane] = LayerWords(region.Planes[plane].Heights);
            regions[i] = Block(region.Coord.Rx, region.Coord.Rz, planes);
        }
        return Join([Word(world.PlaneCount), Bits(world.PlaneHeight), Bits(world.TileSize), Word(unloaded.Length)], Join(unloaded),
            [Word(regions.Length)], Join(regions));
    }

    private static uint[] LayerWords(short[]? heights)
    {
        if (heights is null) return Pair(-1, -1);
        var edits = new uint[heights.Length][];
        for (int i = 0; i < edits.Length; i++) edits[i] = Pair(i, heights[i]);
        return Join([Word(edits.Length), Word(0), Word(edits.Length)], Join(edits), [Word(-1)]);
    }

    private static Channel Cut(Cells world, Key region, int plane)
    {
        int originX = region.Rx * Size, originZ = region.Rz * Size;
        var grid = new TileRow[GroundStride * GroundStride][];
        var triangles = new List<TileRow[]>();
        var cut = new Triangle[MaxTriangles];
        for (int i = 0; i < grid.Length; i++)
        {
            long x = (long)originX + i % GroundStride - GroundHalo, z = (long)originZ + i / GroundStride - GroundHalo;
            if (x is < int.MinValue or > int.MaxValue || z is < int.MinValue or > int.MaxValue)
            {
                grid[i] = CellRow(0, 0, default, false, 0);
                continue;
            }
            int tileX = (int)x, tileZ = (int)z;
            bool drawn = TryDescribe(world, tileX, tileZ, plane, out Cell cell, cut, includeNoDraw: false);
            if (!drawn) cell = Stored(world, tileX, tileZ, plane);
            grid[i] = CellRow(GetUnderlay(world, tileX, tileZ, plane), GetSettings(world, tileX, tileZ, plane), cell, drawn, triangles.Count);
            for (int ordinal = 0; ordinal < cell.TriangleCount; ordinal++)
            {
                Triangle triangle = cut[ordinal];
                triangles.Add(TriangleRow(triangle, LatticePosition(world, tileX, tileZ, plane, triangle.A, originX, originZ),
                    LatticePosition(world, tileX, tileZ, plane, triangle.B, originX, originZ),
                    LatticePosition(world, tileX, tileZ, plane, triangle.C, originX, originZ), tileX, tileZ, plane, ordinal));
            }
        }
        return new(originX, originZ, world.Heights.TileSize, grid, triangles.ToArray());
    }

    /// <summary>The overlay key, shape and rotation of a cell that draws nothing, which the frozen cell leaves out.</summary>
    private static Cell Stored(Cells world, int x, int z, int plane)
    {
        for (int i = 0; i < world.Planes.Length; i++)
        {
            if (!Same(world.Heights.Regions[i].Coord, Of(x, z))) continue;
            Ground ground = world.Planes[i][plane];
            int index = FloorMod(z, Size) * Size + FloorMod(x, Size);
            return new(ValueAt(ground.Shape, index), ValueAt(ground.Rotation, index), ValueAt(ground.Overlay, index), 0, false, 0);
        }
        return default;
    }

    private static int ValueAt(int[]? layer, int index) => layer is null ? 0 : layer[index];

    internal static TileRow[] CellRow(int underlay, int settings, Cell cell, bool drawn, int offset) =>
    [
        new(40, TileFieldType.U16, (uint)underlay), new(41, TileFieldType.U16, (uint)cell.Overlay), new(42, TileFieldType.U8, (uint)settings),
        new(43, TileFieldType.U8, (uint)cell.Shape), new(44, TileFieldType.U8, (uint)cell.Rotation), new(45, TileFieldType.U8, (uint)cell.Cut),
        new(46, TileFieldType.Bool, cell.SplitSwNe ? 1u : 0u), new(47, TileFieldType.Bool, drawn ? 1u : 0u),
        new(48, TileFieldType.U32, drawn ? (uint)offset : 0), new(49, TileFieldType.U32, (uint)cell.TriangleCount),
    ];

    internal static TileRow[] TriangleRow(Triangle cut, Position a, Position b, Position c, int x, int z, int plane, int ordinal) =>
    [
        new(50, TileFieldType.U8, (uint)cut.A), TileRow.Float(51, a.X), TileRow.Float(52, a.Y), TileRow.Float(53, a.Z),
        new(50, TileFieldType.U8, (uint)cut.B), TileRow.Float(51, b.X), TileRow.Float(52, b.Y), TileRow.Float(53, b.Z),
        new(50, TileFieldType.U8, (uint)cut.C), TileRow.Float(51, c.X), TileRow.Float(52, c.Y), TileRow.Float(53, c.Z),
        new(54, TileFieldType.Bool, cut.Overlay ? 1u : 0u), new(55, TileFieldType.I32, (uint)x), new(56, TileFieldType.I32, (uint)z),
        new(57, TileFieldType.I32, (uint)plane), new(58, TileFieldType.U32, (uint)ordinal),
    ];

    /// <summary>The counts, the digest over all rows, the origin and the rows that the step shows in full.</summary>
    internal static TileRow[] Frame(uint step, Channel channel)
    {
        int halo = channel.Triangles is null ? HeightHalo : GroundHalo, stride = channel.Triangles is null ? HeightStride : GroundStride;
        TileRow[][] triangles = channel.Triangles ?? new TileRow[0][];
        var rows = new List<TileRow>();
        rows.Add(new(1, TileFieldType.U32, (uint)channel.Grid.Length));
        if (halo == GroundHalo) rows.Add(new(2, TileFieldType.U32, (uint)triangles.Length));
        rows.Add(new(3, TileFieldType.Sha256, Bytes: SHA256.HashData(Encode(channel.Grid, triangles))));
        rows.Add(new(4, TileFieldType.I32, (uint)channel.OriginX));
        rows.Add(new(5, TileFieldType.I32, (uint)channel.OriginZ));
        rows.Add(TileRow.Float(6, channel.TileSize));

        int[][] common = halo == HeightHalo ? Shown(HeightHalo, Size) : Shown(GroundHalo, Size - 1), own = Touched(step);
        for (int i = 0; i < common.Length + own.Length; i++)
        {
            int[] place = i < common.Length ? common[i] : own[i - common.Length];
            TileRow[] row = channel.Grid[(place[1] + halo) * stride + place[0] + halo];
            rows.Add(new(7, TileFieldType.I32, (uint)place[0]));
            rows.Add(new(8, TileFieldType.I32, (uint)place[1]));
            Add(rows, row);
            if (halo != GroundHalo) continue;
            for (ulong triangle = 0; triangle < row[Count].Bits; triangle++) Add(rows, triangles[row[Offset].Bits + triangle]);
        }
        return rows.ToArray();
    }

    private static void Add(List<TileRow> rows, TileRow[] row)
    {
        for (int i = 0; i < row.Length; i++) rows.Add(row[i]);
    }

    /// <summary>Each field in little-endian order at the width of its type.</summary>
    private static byte[] Encode(TileRow[][] grid, TileRow[][] triangles)
    {
        var bytes = new byte[Length(grid) + Length(triangles)];
        int at = 0;
        Write(bytes, grid, ref at);
        Write(bytes, triangles, ref at);
        return bytes;
    }

    private static int Length(TileRow[][] rows)
    {
        int length = 0;
        for (int i = 0; i < rows.Length; i++)
            for (int field = 0; field < rows[i].Length; field++) length += Width(rows[i][field].Type);
        return length;
    }

    private static void Write(byte[] bytes, TileRow[][] rows, ref int at)
    {
        for (int i = 0; i < rows.Length; i++)
            for (int field = 0; field < rows[i].Length; field++)
                for (int part = 0; part < Width(rows[i][field].Type); part++) bytes[at++] = (byte)(rows[i][field].Bits >> (8 * part));
    }

    private static int Width(TileFieldType type) => type switch
    {
        TileFieldType.Bool or TileFieldType.U8 => 1,
        TileFieldType.I16 or TileFieldType.U16 => 2,
        TileFieldType.I32 or TileFieldType.U32 or TileFieldType.F32 => 4,
        _ => throw new InvalidOperationException(),
    };

    /// <summary>The first and the last row, both ends of the core and a row on each seam.</summary>
    private static int[][] Shown(int halo, int inner) =>
        [Place(-halo, -halo), Place(0, 0), Place(inner, inner), Place(65, 65), Place(-1, 0), Place(64, 0), Place(0, -1), Place(0, 64)];

    /// <summary>The rows that the edit or the special case of a step touches, or one of each kind where it touches a whole seam.</summary>
    private static int[][] Touched(uint step) => step switch
    {
        23005 or 23006 => [Place(30, 64), Place(30, 0)],
        23007 or 23008 => [Place(65, 0), Place(64, 63), Place(65, 63), Place(65, 64)],
        23009 => SeamCells(),
        23010 => [Place(5, 5), Place(10, 10), Place(11, 10)],
        23011 => [Place(20, 20), Place(21, 20), Place(-2, 30), Place(-1, 30)],
        23012 => [Place(63, 0), Place(0, 63)],
        23013 => [Place(8, 9), Place(9, 9)],
        23014 or 23015 => [Place(20, -2)],
        23016 or 23017 => [Place(64, 63), Place(63, 64), Place(64, 64)],
        _ => new int[0][],
    };

    private static int[][] SeamCells()
    {
        var places = new int[40][];
        for (int i = 0; i < places.Length; i++) places[i] = Place(63 + i % 2, 1 + i / 2);
        return places;
    }

    private static int[] Place(int x, int z) => [x, z];

    private static uint[] Document(int planeCount, float tileSize, uint[][] unloaded, params uint[][] regions) =>
        Join([Word(planeCount), Bits(3f), Bits(tileSize), Word(unloaded.Length)], Join(unloaded), [Word(regions.Length)], Join(regions));

    private static uint[] Pair(int first, int second) => [Word(first), Word(second)];

    private static uint[] Ask(int rx, int rz, int plane) => [Word(rx), Word(rz), Word(plane)];

    private static TileCommand Case(uint step, uint operation, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Channels(step, Payload(operation, worlds, queries));
}
