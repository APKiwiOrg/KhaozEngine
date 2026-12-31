using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen full bakes of TileCollisionBaker over worlds with raw archetypes and objects.</summary>
internal static class BakeOracle
{
    internal const uint First = 16200, BakeOperation = 5, FullMode = 0, AddAction = 2;
    internal const int NullKey = -1, EmptyKey = 0, Last = int.MaxValue / Size, Least = int.MinValue / Size;
    internal const int Solid = 1, Wall = 2;
    internal const ushort Blocked = 1;
    private const int Size = 64, Tiles = Size * Size, Wrap = 1 << 26;
    private const int None = 0, WallCorner = 3, Diagonal = 4, UnknownKind = 7, BlockedSetting = 1;
    private const byte W = 0, E = 1, S = 2, N = 3;
    private const ushort WallN = 2, WallE = 4, WallS = 8, WallW = 16,
        CornerNE = 32, CornerNW = 64, CornerSE = 128, CornerSW = 256;

    /// <summary>A key is one UTF-16 unit. An object can also hold EmptyKey or NullKey.</summary>
    internal readonly record struct Archetype(int Key, int Kind, int SizeX, int SizeZ);

    /// <summary>The five words of an object, or null for an empty slot, which fails at its first read.</summary>
    internal readonly record struct Placed(int[]? Words)
    {
        internal int Key => Words![0];
        internal int X => Words![1];
        internal int Z => Words![2];
        internal int Plane => Words![3];
        internal int Rotation => Words![4];
    }

    /// <summary>Objects are listed by the regions of the world.</summary>
    internal readonly record struct Scene(Cells World, Archetype[] Archetypes, Placed[][] Objects);

    internal readonly record struct Rect(int X, int Z, int Width, int Height)
    {
        internal int X1 => Edge(X, Width);
        internal int Z1 => Edge(Z, Height);
    }

    private readonly record struct Offset(int Dx, int Dz);

    private readonly record struct Corner(byte First, byte Second, ushort Own, ushort Mirror, int Dx, int Dz);

    internal readonly record struct Map(Dictionary<MapOracle.RegionCoord, ushort[][]> Regions, int PlaneCount)
    {
        internal void Or(int x, int z, int plane, ushort flags) => MapOracle.Or(Regions, x, z, plane, flags);
    }

    internal readonly record struct Site(uint[] Block, uint[] Objects);

    internal static TileCommand[] Cases()
    {
        uint[] shorter = Fence(2), longer = Fence(4), whole = Heap(Put('s', 3, 4)), broken = Heap(Put('s', 3, 4), Hole());
        return
        [
            PlaneCounts(16200), Limits(16201), Settings(16202), Failures(16203), Solids(16204), Edges(16205),
            Case(16206, shorter), Case(16207, shorter, longer),
            Case(16208, whole), Case(16209, whole, broken),
        ];
    }

    private static TileCommand PlaneCounts(uint step)
    {
        Site[] none = new Site[0];
        return Case(step, World(1, Archetypes(), none), World(0, Archetypes(), none), World(-1, Archetypes(), none),
            World(0, Archetypes(), Soiled(0, 0)));
    }

    private static TileCommand Limits(uint step)
    {
        Site column = Soiled(Last - 1, 0), row = Soiled(0, Last - 1), corner = Soiled(Least, Least);
        Site dotted = new(Block(0, 0, Tiled(Filled(Soil, At(5, 6, 0)), Unset())), Objects());
        Site wrapped = new(Block(Wrap, 0, Tiled(Unset(), Unset())), Objects()), stray = new(Block(Wrap, 3, Tiled(Unset(), Unset())), Objects());
        return Case(step,
            World(1, Archetypes(), column, row, corner),
            World(1, Archetypes(), column, row, corner, Soiled(Last, 0)),
            World(1, Archetypes(), column, row, corner, Soiled(0, Last)),
            World(1, Archetypes(), column, row, corner, wrapped, dotted, stray));
    }

    private static TileCommand Settings(uint step)
    {
        uint[] settings = Filled(0, At(1, 0, BlockedSetting), At(2, 0, NoDraw), At(3, 0, NoDraw | BlockedSetting),
            At(4, 0, 0xff & ~BlockedSetting), At(5, 0, BlockedSetting), At(6, 0, NoDraw));
        uint[] marked = Tiled(Filled(Soil, At(5, 0, 0), At(6, 0, 0), At(7, 0, 0), At(63, 63, ushort.MaxValue)), settings);
        return Case(step, World(2, Archetypes(),
            new(Block(2, 0, marked, Tiled(Unset(), Filled(0))), Objects()),
            new(Block(-1, -1, Tiled(Filled(0), Layer(0, 0)), Tiled(Filled(Soil), Unset())), Objects()),
            new(Block(0, 0, Tiled(Layer(Tiles + 1, Soil), Layer(Tiles + 1, BlockedSetting)),
                Tiled(Filled(0, At(0, 0, Soil)), Layer(1, NoDraw))), Objects())));
    }

    private static TileCommand Failures(uint step)
    {
        uint[] soil = Tiled(Filled(Soil), Unset()), catalog = Archetypes(Row('b', Solid, 2, 3));
        uint[] farColumn = Put('b', int.MaxValue, 0), farRow = Put('b', 0, int.MaxValue - 1);
        Site hollow = new(Block(0, 0, soil), Objects(Hole()));
        return Case(step,
            World(1, catalog, new Site(Block(0, 0, Tiled(Filled(Soil), Layer(3, 0))), Objects())),
            World(1, catalog, new Site(Block(0, 0, Tiled(Layer(5, Soil), Unset())), Objects())),
            World(2, catalog, new Site(Block(0, 0, soil), Objects(Hole()))),
            World(1, catalog, hollow, new Site(Block(1, 0, Tiled(Layer(5, Soil), Unset())), Objects())),
            World(1, catalog, new Site(Block(0, 0, soil), Objects(farColumn, Hole())), Soiled(1, 0)),
            World(1, catalog, new Site(Block(0, 0, soil), Objects(farRow, Hole())), Soiled(1, 0)),
            World(1, catalog, hollow, new Site(Block(1, 0, soil), Objects(farColumn))));
    }

    private static TileCommand Solids(uint step)
    {
        uint[] soil = Tiled(Filled(Soil), Unset());
        uint[] catalog = Archetypes(Row('b', Solid, 2, 3), Row('d', Diagonal, 2, 2), Row('n', None, 2, 2), Row('u', UnknownKind, 2, 2),
            Row('r', Solid, 2, 0), Row('c', Solid, 0, 2));
        uint[] near = Objects(
            Put('b', 10, 10), Put('b', 20, 10, 1), Put('b', 30, 10, 2), Put('b', 40, 10, 3),
            Put('b', 10, 20, 5), Put('b', 20, 20, -1), Put('b', 30, 20, 6), Put('b', 40, 20, int.MinValue),
            Put('b', 62, 30, 1), Put('b', 5, 62), Put('b', 7, 40, 0, 1), Put('b', 11, 11),
            Put('d', 12, 40), Put('n', 16, 40), Put('u', 20, 40),
            Put('q', 24, 40), Put('B', 28, 40), Put(EmptyKey, 32, 40), Put(NullKey, 36, 40),
            Put('b', 40, 40, 0, 2), Put('b', 44, 40, 0, -1), Put('r', int.MaxValue, 40), Put('c', 48, 40),
            Put('b', 70, 50));
        return Case(step, World(2, catalog, new Site(Block(1, 0, soil, soil), Objects()), new Site(Block(0, 0, soil, soil), near)));
    }

    private static TileCommand Edges(uint step)
    {
        uint[] soil = Tiled(Filled(Soil), Unset()), catalog = Archetypes(Row('w', Wall, 2, 3), Row('k', WallCorner, 2, 3));
        uint[] near = Objects(
            Put('w', 10, 10), Put('w', 20, 10, 1), Put('w', 30, 10, 2), Put('w', 40, 10, 3),
            Put('w', 10, 20, 4), Put('w', 20, 20, 257), Put('w', 30, 20, -2), Put('w', 40, 20, -1),
            Put('k', 10, 30), Put('k', 20, 30, 1), Put('k', 30, 30, 2), Put('k', 40, 30, 3),
            Put('k', 10, 40, 4), Put('k', 20, 40, 257), Put('k', 30, 40, -2), Put('k', 40, 40, -1),
            Put('w', 63, 50, 2), Put('k', 63, 55, 1), Put('w', 0, 50), Put('k', 0, 0, 3),
            Put('w', 50, 10, 1, 1), Put('k', 50, 20, 2, 1), Put('w', 50, 30, 0, 2), Put('k', 50, 40, 0, -1),
            Put('w', 5, 5, 0), Put('w', 5, 5, 1),
            Put('w', int.MaxValue, 7, 2), Put('k', int.MaxValue, int.MaxValue, 1));
        return Case(step, World(2, catalog,
            new Site(Block(0, 0, soil, soil), near), new Site(Block(1, 0, soil, soil), Objects()),
            new Site(Block(Least, 0, soil, soil), Objects()), new Site(Block(Least, Least, soil, soil), Objects())));
    }

    private static uint[] Fence(int length) => World(1, Archetypes(Row('f', Solid, length, 1), Row('s', Solid, 1, 1)),
        new Site(Block(0, 0, Tiled(Filled(Soil), Unset())), Objects(Put('f', 3, 4), Put('f', 20, 4, 1), Put('s', 9, 9))));

    private static uint[] Heap(params uint[][] objects) => World(1, Archetypes(Row('s', Solid, 1, 1)),
        new Site(Block(0, 0, Plane(Filled(12), Filled(Soil), Unset(), Unset(), Unset(), Filled(0))), Objects(objects)));

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        if (input.Word(0) != BakeOperation) throw new InvalidOperationException();
        int at = 1;
        Scene[] scenes = Scenes(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < scenes.Length; i++)
            for (at = queries; at < end;)
            {
                if (Next(input, ref at) != FullMode) throw new InvalidOperationException();
                TileRow[] result = Baked(scenes[i]);
                for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
            }
        return rows.ToArray();
    }

    internal static Scene[] Scenes(in TileCommand input, ref int at)
    {
        var scenes = new Scene[Next(input, ref at)];
        for (int i = 0; i < scenes.Length; i++)
        {
            Cells world = ReadWorld(input, ref at);
            var archetypes = new Archetype[Next(input, ref at)];
            for (int row = 0; row < archetypes.Length; row++)
                archetypes[row] = new(Next(input, ref at), Next(input, ref at), Next(input, ref at), Next(input, ref at));
            var objects = new Placed[world.Planes.Length][];
            for (int region = 0; region < objects.Length; region++)
            {
                objects[region] = new Placed[Next(input, ref at)];
                for (int slot = 0; slot < objects[region].Length; slot++)
                    objects[region][slot] = new(Next(input, ref at) == 0 ? null
                        : [Next(input, ref at), Next(input, ref at), Next(input, ref at), Next(input, ref at), Next(input, ref at)]);
            }
            scenes[i] = new(world, archetypes, objects);
        }
        return scenes;
    }

    private static TileRow[] Baked(Scene scene)
    {
        try
        {
            var operations = new List<TileRow>();
            return MapRows(Bake(scene, operations), operations);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    internal static void Record(List<TileRow> operations, uint action, MapOracle.RegionCoord region)
    {
        operations.Add(new(8, TileFieldType.U8, action));
        operations.Add(new(9, TileFieldType.I32, (uint)region.Rx));
        operations.Add(new(10, TileFieldType.I32, (uint)region.Rz));
    }

    /// <summary>Every flag as runs of equal tiles by region, plane, Z and X, then the recorded operations.</summary>
    internal static TileRow[] MapRows(Map map, List<TileRow> operations)
    {
        MapOracle.RegionCoord[] keys = MapOracle.Keys(map.Regions);
        var rows = new List<TileRow>();
        rows.Add(new(1, TileFieldType.I32, (uint)map.PlaneCount));
        rows.Add(new(2, TileFieldType.U32, (uint)keys.Length));
        for (int i = 0; i < keys.Length; i++)
        {
            rows.Add(new(3, TileFieldType.I32, (uint)keys[i].Rx));
            rows.Add(new(4, TileFieldType.I32, (uint)keys[i].Rz));
            ushort[][] planes = MapOracle.Storage(map.Regions, keys[i]);
            int total = planes.Length * Tiles;
            for (int from = 0, to; from < total; from = to)
            {
                ushort bits = planes[from / Tiles][from % Tiles];
                for (to = from + 1; to < total && planes[to / Tiles][to % Tiles] == bits;) to++;
                rows.Add(new(5, TileFieldType.U32, (uint)(to - from)));
                rows.Add(new(6, TileFieldType.U16, bits));
            }
        }
        TileRow[] log = operations.ToArray();
        rows.Add(new(7, TileFieldType.U32, (uint)(log.Length / 3)));
        for (int i = 0; i < log.Length; i++) rows.Add(log[i]);
        return rows.ToArray();
    }

    internal static Map NewMap(int planeCount)
    {
        if (planeCount < 1) throw new ArgumentOutOfRangeException(nameof(planeCount));
        return new(new Dictionary<MapOracle.RegionCoord, ushort[][]>(), planeCount);
    }

    internal static Map Bake(Scene scene, List<TileRow> operations, bool gameRule = false)
    {
        Map map = NewMap(scene.World.Heights.PlaneCount);
        Region[] regions = scene.World.Heights.Regions;
        for (int i = 0; i < regions.Length; i++) AddRegionWithGround(map, scene.World, regions[i].Coord, operations, gameRule);
        for (int i = 0; i < regions.Length; i++)
            for (int slot = 0; slot < scene.Objects[i].Length; slot++) ApplyObject(map, scene.Archetypes, scene.Objects[i][slot]);
        return map;
    }

    /// <summary>A ground rule as a game can bring one. It asks nothing of the world.</summary>
    internal static bool GameBlocks(int x, int z, int plane) => ((x * 17 + z * 7 + plane * 13) & 31) < 9;

    internal static void AddRegionWithGround(Map map, Cells world, Key coord, List<TileRow> operations, bool gameRule = false)
    {
        var added = new MapOracle.RegionCoord(coord.Rx, coord.Rz);
        Record(operations, AddAction, added);
        MapOracle.EnsureRegion(map.Regions, map.PlaneCount, added);
        var rect = new Rect(added.Rx * Size, added.Rz * Size, Size, Size);
        for (int p = 0; p < world.Heights.PlaneCount; p++) BakeGround(map, world, rect, p, gameRule);
    }

    private static void BakeGround(Map map, Cells world, Rect rect, int plane, bool gameRule)
    {
        for (int z = rect.Z; z < rect.Z1; z++)
            for (int x = rect.X; x < rect.X1; x++)
                if (gameRule ? GameBlocks(x, z, plane) : IsGroundBlocked(world, x, z, plane)) map.Or(x, z, plane, Blocked);
    }

    internal static bool IsGroundBlocked(Cells world, int x, int z, int plane) =>
        GetUnderlay(world, x, z, plane) == 0 || (GetSettings(world, x, z, plane) & BlockedSetting) != 0;

    internal static bool TryArchetype(Archetype[] archetypes, int key, out Archetype found)
    {
        found = default;
        if (key is EmptyKey or NullKey) return false;
        for (int i = 0; i < archetypes.Length; i++)
        {
            if (archetypes[i].Key != key) continue;
            found = archetypes[i];
            return true;
        }
        return false;
    }

    internal static void ApplyObject(Map map, Archetype[] archetypes, Placed o)
    {
        if (!TryArchetype(archetypes, o.Key, out Archetype a) || (uint)o.Plane >= (uint)map.PlaneCount) return;
        switch (a.Kind)
        {
            case Solid:
                Rect fp = Footprint(a, o);
                for (int z = fp.Z; z < fp.Z1; z++)
                    for (int x = fp.X; x < fp.X1; x++) map.Or(x, z, o.Plane, Blocked);
                break;
            case Diagonal:
                map.Or(o.X, o.Z, o.Plane, Blocked);
                break;
            case Wall:
                ApplyEdge(map, o, WallFacing(o.Rotation));
                break;
            case WallCorner:
                ApplyCorner(map, o);
                break;
        }
    }

    internal static Rect Footprint(Archetype a, Placed o) =>
        (o.Rotation & 1) == 0 ? new(o.X, o.Z, a.SizeX, a.SizeZ) : new(o.X, o.Z, a.SizeZ, a.SizeX);

    private static int Edge(int origin, int size)
    {
        long edge = (long)origin + size;
        if (edge < int.MinValue || edge > int.MaxValue) throw new InvalidOperationException();
        return (int)edge;
    }

    private static void ApplyEdge(Map map, Placed o, byte facing)
    {
        map.Or(o.X, o.Z, o.Plane, EdgeFlag(facing));
        Offset delta = Delta(facing);
        map.Or(o.X + delta.Dx, o.Z + delta.Dz, o.Plane, EdgeFlag(Opposite(facing)));
    }

    private static void ApplyCorner(Map map, Placed o)
    {
        Corner corner = (o.Rotation & 3) switch
        {
            0 => new(W, N, CornerNW, CornerSE, -1, 1),
            1 => new(N, E, CornerNE, CornerSW, 1, 1),
            2 => new(E, S, CornerSE, CornerNW, 1, -1),
            _ => new(S, W, CornerSW, CornerNE, -1, -1),
        };
        ApplyEdge(map, o, corner.First);
        ApplyEdge(map, o, corner.Second);
        map.Or(o.X, o.Z, o.Plane, corner.Own);
        map.Or(o.X + corner.Dx, o.Z + corner.Dz, o.Plane, corner.Mirror);
    }

    private static byte WallFacing(int rotation) => (rotation & 3) switch
    {
        0 => W,
        1 => N,
        2 => E,
        _ => S,
    };

    private static ushort EdgeFlag(byte d) => d switch
    {
        W => WallW,
        N => WallN,
        E => WallE,
        S => WallS,
        _ => throw new ArgumentOutOfRangeException(nameof(d)),
    };

    private static byte Opposite(byte d) => d switch
    {
        W => E,
        E => W,
        N => S,
        S => N,
        _ => throw new ArgumentOutOfRangeException(nameof(d)),
    };

    private static Offset Delta(byte d) => d switch
    {
        W => new(-1, 0),
        E => new(1, 0),
        S => new(0, -1),
        N => new(0, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(d)),
    };

    internal static uint[] Tiled(uint[] underlay, uint[] settings) => Plane(Unset(), underlay, Unset(), Unset(), Unset(), settings);

    internal static Site Soiled(int rx, int rz) => new(Block(rx, rz, Tiled(Filled(Soil), Unset())), Objects());

    internal static uint[] World(int planeCount, uint[] archetypes, params Site[] sites)
    {
        var blocks = new uint[sites.Length][];
        var objects = new uint[sites.Length][];
        for (int i = 0; i < sites.Length; i++)
        {
            blocks[i] = sites[i].Block;
            objects[i] = sites[i].Objects;
        }
        return Join(Document(planeCount, 1f, blocks), archetypes, Join(objects));
    }

    internal static uint[] Archetypes(params uint[][] rows) => MapOracle.Counted(rows);

    internal static uint[] Row(int key, int kind, int sizeX, int sizeZ) => [Word(key), Word(kind), Word(sizeX), Word(sizeZ)];

    internal static uint[] Objects(params uint[][] objects) => MapOracle.Counted(objects);

    internal static uint[] Put(int key, int x, int z, int rotation = 0, int plane = 0) =>
        [1, Word(key), Word(x), Word(z), Word(plane), Word(rotation)];

    internal static uint[] Hole() => [0];

    private static TileCommand Case(uint step, params uint[][] worlds) =>
        TileOracleInput.Collision(step, Payload(BakeOperation, worlds, [FullMode]));
}
