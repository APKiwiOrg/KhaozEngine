using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.BakeOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen rebakes of TileCollisionBaker over worlds and separate maps with raw flags.</summary>
internal static class RebakeOracle
{
    internal const uint First = 16300, RebakeOperation = 6, RemoveAction = 1;
    private const int Size = 64;

    /// <summary>One region of a prior map with the flags of each plane.</summary>
    internal readonly record struct Stored(MapOracle.RegionCoord Key, int[][] Planes);

    /// <summary>A prior map. Its dictionary has no free slot, because the regions are only ever added.</summary>
    internal readonly record struct Prior(int PlaneCount, Stored[] Regions);

    /// <summary>One rebake of a listed prior map.</summary>
    internal readonly record struct Query(int Map, int X, int Z, int Width, int Height, int Plane);

    internal static TileCommand[] Cases()
    {
        uint[] east = World(2, Archetypes(), Voided(0, 0), Voided(1, 0)), south = World(2, Archetypes(), Voided(0, 0), Voided(0, -1));
        uint[] marked = Maps(MapOf(2, Marked(1, 0), Marked(0, 0)));
        return
        [
            EmptyRectangles(16300), Margins(16301), CustomFlags(16302), Changes(16303), Failures(16304),
            Case(16305, [east], marked, Ask(0, 63, 0, 0)), Case(16306, [east, south], marked, Ask(0, 63, 0, 0)),
            Case(16307, [World(2, Archetypes(), Voided(0, 0))], marked, Ask(0, 63, 5, 2), Ask(0, 63, 5, -1), Ask(0, 63, 5, 1)),
            Case(16308, [World(2, Archetypes(), Voided(Least, 0))], Maps(MapOf(2, Marked(Least, -1), Marked(Least, 0))),
                Ask(0, int.MinValue + 1, 0, 0), Ask(0, int.MinValue + 3, 0, 0)),
        ];
    }

    private static TileCommand EmptyRectangles(uint step)
    {
        uint[] soil = Tiled(Filled(Soil), Unset());
        uint[] world = World(2, Archetypes(Row('s', Solid, 1, 1)),
            new(Block(0, 0, soil, soil), Objects(Put('s', 5, 5))), new(Block(1, 0, soil, soil), Objects()));
        uint[] maps = Maps(
            MapOf(2, Painted(0, 0, Filled(0, At(5, 6, 0x8002)), Filled(Blocked)), Painted(-1, 0, Filled(0), Filled(0x0100))),
            MapOf(3));
        return Case(step, [world], maps, Ask(0, 5, 5, 0, 0, 3), Ask(0, 60, 5, 2, 8, 0), Ask(0, -1, -1, -1, -4, 2),
            Ask(0, int.MinValue, int.MinValue, 0, 1, 0), Ask(1, 0, 0, 3, 0, 0), Ask(0, 200, 200, 1));
    }

    private static TileCommand Margins(uint step)
    {
        var bare = new Site(Block(1, 0, Tiled(Filled(Soil), Unset())), Objects(Hole()));
        return Case(step,
            [
                World(1, Archetypes(), Soiled(0, 0), bare), World(1, Archetypes(Row('u', Solid, 1, 5)), Soiled(0, 0), bare),
                World(1, Archetypes(Row('u', Solid, -5, -7)), Soiled(0, 0), bare),
                World(1, Archetypes(Row('u', Solid, int.MaxValue, 1)), Soiled(0, 0), bare),
            ],
            Maps(MapOf(1, Painted(0, 0, Filled(0)), Painted(1, 0, Filled(0)))),
            Ask(0, 57, 5, 0), Ask(0, 58, 5, 0), Ask(0, 60, 5, 0), Ask(0, 61, 5, 0));
    }

    private static TileCommand CustomFlags(uint step)
    {
        uint[] soil = Tiled(Filled(Soil), Unset());
        uint[] world = World(2, Archetypes(Row('b', Solid, 4, 1), Row('s', Solid, 1, 1), Row('w', Wall, 1, 1)),
            new(Block(0, 0, soil, soil),
                Objects(Put('s', 3, 10), Put('s', 4, 12), Put('w', 1, 9), Put('s', 1, 10, 0, 1))),
            new(Block(-1, 0, soil, soil), Objects(Put('b', -3, 10))));
        uint[] custom = MapOf(2,
            Painted(-1, 0, Filled(0, At(60, 10, 0x0400), At(61, 10, 0x0200)), Filled(0, At(63, 10, 0x1000))),
            Painted(0, 0, Filled(0, At(0, 10, 0x0200), At(2, 11, 0x0100), At(3, 10, 0x2000), At(50, 50, 0x4000)),
                Filled(0, At(1, 10, 0x0800))));
        uint[] baked = MapOf(2,
            Painted(0, 0,
                Filled(0, At(0, 9, 4), At(1, 9, 16), At(0, 10, Blocked), At(3, 10, Blocked), At(4, 12, Blocked)),
                Filled(0, At(1, 10, Blocked))),
            Painted(-1, 0, Filled(0, At(61, 10, Blocked), At(62, 10, Blocked), At(63, 10, Blocked)), Filled(0)));
        return Case(step, [world], Maps(custom, baked), Ask(0, 1, 10, 0), Ask(1, 1, 10, 0));
    }

    private static TileCommand Changes(uint step)
    {
        Site southwest = Voided(-1, -1), southeast = Voided(0, -1), northwest = Voided(-1, 0), northeast = Voided(0, 0);
        return Case(step,
            [
                World(2, Archetypes(), northeast, northwest, southeast, southwest), World(2, Archetypes(), Voided(5, 5)),
                World(2, Archetypes(), northeast, southwest),
            ],
            Maps(MapOf(2, Marked(5, 5)),
                MapOf(2, Marked(0, 0), Marked(-1, 0), Marked(5, 5), Marked(0, -1), Marked(-1, -1)),
                MapOf(2, Marked(0, -1), Marked(-1, 0), Marked(5, 5))),
            Ask(0, 0, 0, 0), Ask(1, 0, 0, 0), Ask(2, 0, 0, 0));
    }

    private static TileCommand Failures(uint step)
    {
        const int edge = Last * Size + 5;
        uint[] soil = Tiled(Filled(Soil), Unset());
        uint[] world = World(2, Archetypes(Row('s', Solid, 1, 1)),
            new(Block(0, 0, soil, Tiled(Layer(10 * Size + 10, Soil), Unset())), Objects()), new(Block(1, 0, soil), Objects()),
            new(Block(5, 0, soil, soil), Objects(Put('q', int.MaxValue, 5, 0, 1), Put('s', int.MaxValue, 5), Hole())),
            new(Block(Last, 0, soil, soil), Objects()));
        uint[] maps = Maps(
            MapOf(2, Painted(0, 0, Filled(0), Filled(0)), Painted(1, 0, Filled(0), Filled(0)), Painted(5, 0, Filled(0), Filled(0))),
            MapOf(2, Painted(Last, 0, Filled(0, At(5, 5, 0x0200)), Filled(0, At(5, 5, 0x0400)))));
        return Case(step, [world], maps,
            Ask(0, int.MinValue, 5, 0), Ask(0, 5, int.MaxValue - 1, 0), Ask(0, 5, 5, 0, int.MaxValue - 1, 1),
            Ask(0, 5, 5, 2), Ask(0, 5, 5, -1), Ask(0, 63, 9, 1), Ask(0, 62, 10, 1), Ask(0, 325, 5, 0), Ask(0, 325, 5, 1),
            Ask(0, edge, 5, 7), Ask(1, edge, 5, 0), Ask(1, int.MaxValue - 2, 5, 0));
    }

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        if (input.Word(0) != RebakeOperation) throw new InvalidOperationException();
        int at = 1;
        Scene[] scenes = Scenes(input, ref at);
        Prior[] maps = ReadPriors(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < scenes.Length; i++)
            for (at = queries; at < end;)
            {
                Query query = ReadQuery(input, ref at);
                TileRow[] result = Rebaked(scenes[i], maps[query.Map], query, out _);
                for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
            }
        return rows.ToArray();
    }

    internal static Prior[] ReadPriors(in TileCommand input, ref int at)
    {
        var maps = new Prior[Next(input, ref at)];
        for (int i = 0; i < maps.Length; i++)
        {
            int planeCount = Next(input, ref at);
            var regions = new Stored[Next(input, ref at)];
            for (int region = 0; region < regions.Length; region++)
            {
                Key key = Coord(input, ref at);
                var planes = new int[planeCount][];
                for (int plane = 0; plane < planeCount; plane++)
                    planes[plane] = Values(input, ref at) ?? throw new InvalidOperationException();
                regions[region] = new(new(key.Rx, key.Rz), planes);
            }
            maps[i] = new(planeCount, regions);
        }
        return maps;
    }

    internal static Query ReadQuery(in TileCommand input, ref int at) => new(Next(input, ref at),
        Next(input, ref at), Next(input, ref at), Next(input, ref at), Next(input, ref at), Next(input, ref at));

    /// <summary>The rows of one rebake, and the map with every change made until its end or its failure.</summary>
    internal static TileRow[] Rebaked(Scene scene, Prior prior, Query query, out TileRow[] reached)
    {
        Map map = NewMap(prior.PlaneCount);
        for (int i = 0; i < prior.Regions.Length; i++)
        {
            MapOracle.EnsureRegion(map.Regions, map.PlaneCount, prior.Regions[i].Key);
            ushort[][] planes = MapOracle.Storage(map.Regions, prior.Regions[i].Key);
            for (int plane = 0; plane < planes.Length; plane++)
                for (int tile = 0; tile < planes[plane].Length; tile++) planes[plane][tile] = (ushort)prior.Regions[i].Planes[plane][tile];
        }
        var operations = new List<TileRow>();
        try
        {
            Rebake(map, scene, new(query.X, query.Z, query.Width, query.Height), query.Plane, operations);
            return reached = MapRows(map, operations);
        }
        catch (Exception error)
        {
            reached = MapRows(map, operations);
            return TileOutcomeRows.Failure(error);
        }
    }

    internal static void Rebake(Map map, Scene scene, Rect dirty, int plane, List<TileRow> operations)
    {
        if (IsEmpty(dirty)) return;
        Rect clear = Expand(dirty, 1);
        MapOracle.RegionCoord lo = MapOracle.Of(clear.X, clear.Z), hi = MapOracle.Of(clear.X1 - 1, clear.Z1 - 1);
        for (int rz = lo.Rz; rz <= hi.Rz; rz++)
            for (int rx = lo.Rx; rx <= hi.Rx; rx++)
            {
                var c = new MapOracle.RegionCoord(rx, rz);
                if (!MapOracle.HasRegion(map.Regions, c) || Resident(scene, c) >= 0) continue;
                MapOracle.RemoveRegion(map.Regions, c);
                Record(operations, RemoveAction, c);
            }
        for (int rz = lo.Rz; rz <= hi.Rz; rz++)
            for (int rx = lo.Rx; rx <= hi.Rx; rx++)
            {
                var c = new MapOracle.RegionCoord(rx, rz);
                if (Resident(scene, c) >= 0 && !MapOracle.HasRegion(map.Regions, c))
                    AddRegionWithGround(map, scene.World, new(rx, rz), operations);
            }
        if ((uint)plane >= (uint)map.PlaneCount) throw new ArgumentOutOfRangeException(nameof(plane));
        for (int z = clear.Z; z < clear.Z1; z++)
            for (int x = clear.X; x < clear.X1; x++) MapOracle.Clear(map.Regions, x, z, plane);
        for (int z = clear.Z; z < clear.Z1; z++)
            for (int x = clear.X; x < clear.X1; x++)
            {
                if (Resident(scene, MapOracle.Of(x, z)) < 0) continue;
                if (IsGroundBlocked(scene.World, x, z, plane)) map.Or(x, z, plane, Blocked);
            }
        Rect gather = Expand(clear, Margin(scene.Archetypes));
        lo = MapOracle.Of(gather.X, gather.Z);
        hi = MapOracle.Of(gather.X1 - 1, gather.Z1 - 1);
        for (int rz = lo.Rz; rz <= hi.Rz; rz++)
            for (int rx = lo.Rx; rx <= hi.Rx; rx++)
            {
                int region = Resident(scene, new(rx, rz));
                if (region < 0) continue;
                for (int slot = 0; slot < scene.Objects[region].Length; slot++)
                {
                    Placed o = scene.Objects[region][slot];
                    if (o.Plane != plane || !TryArchetype(scene.Archetypes, o.Key, out Archetype a)) continue;
                    if (Intersects(Expand(Footprint(a, o), 1), clear)) ApplyObject(map, scene.Archetypes, o);
                }
            }
    }

    private static int Resident(Scene scene, MapOracle.RegionCoord c)
    {
        Region[] regions = scene.World.Heights.Regions;
        for (int i = 0; i < regions.Length; i++)
            if (regions[i].Coord.Rx == c.Rx && regions[i].Coord.Rz == c.Rz) return i;
        return -1;
    }

    private static int Margin(Archetype[] archetypes)
    {
        int margin = 2;
        for (int i = 0; i < archetypes.Length; i++)
            margin = Greater(margin, Greater(archetypes[i].SizeX, archetypes[i].SizeZ));
        return margin;
    }

    private static bool IsEmpty(Rect rect) => rect.Width <= 0 || rect.Height <= 0;

    private static Rect Expand(Rect rect, int n)
    {
        long x = (long)rect.X - n, z = (long)rect.Z - n, width = rect.Width + 2L * n, height = rect.Height + 2L * n;
        if (!Fits(x) || !Fits(z) || !Fits(width) || !Fits(height) || !Fits(x + width) || !Fits(z + height))
            throw new ArgumentOutOfRangeException(nameof(n));
        return new((int)x, (int)z, (int)width, (int)height);
    }

    private static bool Intersects(Rect rect, Rect o)
    {
        int x0 = Greater(rect.X, o.X), z0 = Greater(rect.Z, o.Z);
        int x1 = rect.X1 < o.X1 ? rect.X1 : o.X1, z1 = rect.Z1 < o.Z1 ? rect.Z1 : o.Z1;
        return x1 > x0 && z1 > z0;
    }

    private static bool Fits(long value) => value >= int.MinValue && value <= int.MaxValue;

    private static int Greater(int left, int right) => left > right ? left : right;

    /// <summary>A region with soil on its first plane, except for one void tile, and void on any other.</summary>
    private static Site Voided(int rx, int rz) =>
        new(Block(rx, rz, Tiled(Filled(Soil, At(7, 8, 0)), Unset()), Tiled(Unset(), Unset())), Objects());

    private static uint[] Marked(int rx, int rz) => Painted(rx, rz, Filled(0x0100), Filled(0x0200));

    private static uint[] Painted(int rx, int rz, params uint[][] planes) => Join([Word(rx), Word(rz)], Join(planes));

    private static uint[] MapOf(int planeCount, params uint[][] regions) => Join([Word(planeCount)], MapOracle.Counted(regions));

    private static uint[] Maps(params uint[][] maps) => MapOracle.Counted(maps);

    private static uint[] Ask(int map, int x, int z, int plane, int width = 1, int height = 1) =>
        [Word(map), Word(x), Word(z), Word(width), Word(height), Word(plane)];

    private static TileCommand Case(uint step, uint[][] worlds, uint[] maps, params uint[][] queries) =>
        TileOracleInput.Collision(step, Payload(RebakeOperation, worlds, Join(maps, Join(queries))));
}
