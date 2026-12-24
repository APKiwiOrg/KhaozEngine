using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverSampleOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;
using Ground = KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverSampleOracle.Ground;
using Material = KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterOracle.Material;
using Model = KhaozEngine.Tests.WorldData.Tiles.Oracle.PlacementOracle.Archetype;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen foliage samples over worlds decoded from the command payload. Tile z runs north, so a point has its world z negated.</summary>
internal static class CoverOracle
{
    internal const uint First = 24001, SampleOperation = 1;
    private const int Size = 64, Full = 0, Diagonal = CellsOracle.Half, WaterKey = 4, Unlisted = 7, Indoors = 2, SolidKind = 1;
    /// <summary>A sample reads the cells and corners of 16 tiles.</summary>
    private const int TapSide = 4;
    private const int Last = int.MaxValue / Size, Least = int.MinValue / Size;
    private const float Edge = 2147483648f;

    /// <summary>A world of the placement steps, then what the other steps do not ask for. Tags go by archetype, and by region and slot.</summary>
    internal readonly record struct Scene(PlacementOracle.Scene Placed, int[] Collisions, string?[]?[] ModelTags, string?[]?[][] ObjectTags,
        Material[] Materials, Key[] Unloaded, Layer[] Layers);

    /// <summary>The region is the one that a native reader collects the objects for.</summary>
    internal readonly record struct Query(Key Region, int Layer, bool Smooth, float X, float Z);

    /// <summary>A model has a key of one letter.</summary>
    internal readonly record struct Kind(char Key, int SizeX, int SizeZ, int Collision, bool Roof, string?[]? Tags);

    internal readonly record struct Item(char Key, int X, int Z, int Rotation, int Plane, string?[]? Tags);

    private readonly record struct Spot(float X, float North);

    private readonly record struct Cut(int Shape, int Turn);

    internal static TileCommand[] Cases() =>
    [
        EveryReason(24001), NeighbouringReasons(24002), RulesSwitchedOff(24003), Normals(24004), Shapes(24005, 1), Shapes(24006, 0),
        BesideTheCut(24007), BareShapes(24008), Raster(24009), Borders(24010), Fades(24011), CoveredNeighbours(24012), Doors(24013),
        Roofs(24014), Reaching(24015), Ends(24016), BroadTiles(24017), WithoutGround(24018), TinyTiles(24019), PastTheLastTile(24020),
    ];

    private static TileCommand EveryReason(uint step) => Rules(step,
        Ask(0, 10.5f, 10.5f), Ask(1, 10.5f, 10.5f), Ask(2, 70.5f, 10.5f), Ask(2, 12.5f, 10.5f), Ask(0, 14.5f, 10.5f), Ask(0, 16.5f, 10.5f),
        Ask(0, 18.5f, 10.5f), Ask(0, 20.5f, 10.5f), Ask(0, 22.5f, 10.5f), Ask(0, 26.5f, 10.5f), Ask(0, 13f, 10.5f), Ask(0, 30.5f, 10.5f),
        Ask(0, 32.5f, 10.5f));

    /// <summary>Each point has two reasons that follow each other, and the first one answers.</summary>
    private static TileCommand NeighbouringReasons(uint step) => Rules(step,
        Ask(1, 70.5f, 10.5f), Ask(0, 70.5f, 10.5f), Ask(0, 12.5f, 10.5f), Ask(3, 16.5f, 10.5f), Ask(0, 36.5f, 14.5f), Ask(0, 38.5f, 14.5f),
        Ask(0, 40.5f, 14.5f), Ask(0, 42.5f, 14.5f), Ask(0, 13f, 14.5f));

    private static TileCommand RulesSwitchedOff(uint step) => Rules(step,
        Ask(2, 14.5f, 10.5f), Ask(2, 16.5f, 10.5f), Ask(2, 34.5f, 10.5f), Ask(4, 18.5f, 10.5f), Ask(4, 22.5f, 10.5f), Ask(4, 38.5f, 14.5f),
        Ask(5, 20.5f, 10.5f), Ask(5, 40.5f, 14.5f), Ask(6, 26.5f, 10.5f), Ask(6, 13f, 14.5f), Ask(7, 13f, 10.5f), Ask(7, 13f, 14.5f));

    /// <summary>Row 10 has each rule on a tile of its own, and row 14 has two of them on one tile.</summary>
    private static TileCommand Rules(uint step, params uint[][] queries)
    {
        uint[] ground = Plane(Filled(50, At(15, 11, 90)),
            Filled(Soil, At(12, 10, 0), At(14, 10, Road), At(16, 10, WaterKey), At(34, 10, Unlisted), At(12, 14, 0), At(36, 14, WaterKey)),
            Unset(), Unset(), Unset(), Filled(0, At(18, 10, Indoors), At(30, 10, NoDraw), At(32, 10, NoDraw | Indoors), At(36, 14, Indoors),
                At(38, 14, Indoors)));
        Layer all = Everywhere() with { DoorClearance = 0.75f, EdgeFade = 0.25f };
        return Case(step, World(Document(2, 1f, Block(0, 0, ground, Bare(Unset()))), Usual(),
            [[Put('s', 20, 10), Put('r', 22, 10, 0, 1), Put('d', 26, 10), Put('d', 13, 14), Put('s', 38, 14), Put('s', 40, 14), Put('r', 40, 14, 0, 1),
                Put('r', 42, 14, 0, 1), Put('d', 42, 14)]],
            all, all with { Density = new byte[9] }, all with { AllowedUnderlays = new int[0] }, all with { AllowedUnderlays = [Soil] },
            all with { ExcludeIndoors = false }, all with { ExcludeSolidObjects = false }, all with { DoorClearance = 0f },
            all with { EdgeFade = 0f }), queries);
    }

    /// <summary>Level, tilted, folded each way and very steep ground, then the lifted plane over it.</summary>
    private static TileCommand Normals(uint step)
    {
        var heights = new uint[21][];
        for (int i = 0; i < 16; i++) heights[i] = At(19 + i % 4, 19 + i / 4, 50 + 30 * (i % 4) + 12 * (i / 4));
        heights[16] = At(31, 20, 130);
        heights[17] = At(36, 20, 130);
        heights[18] = At(44, 20, short.MaxValue);
        heights[19] = At(45, 21, short.MinValue);
        heights[20] = At(12, 12, 1);
        Spot[] tiles = [new(10f, 10f), new(20f, 20f), new(30f, 20f), new(36f, 20f), new(44f, 20f)];
        Spot[] points = [new(0.25f, 0.5f), new(0.75f, 0.5f), new(0.5f, 0.25f), new(0.5f, 0.75f), new(0.5f, 0.5f), new(0.3f, 0.3f), new(0f, 0f)];
        var queries = new uint[2 * tiles.Length * points.Length + 2][];
        for (int i = 0; i < queries.Length - 2; i++)
        {
            Spot tile = tiles[i / 2 / points.Length], point = points[i / 2 % points.Length];
            queries[i] = Ask(0, tile.X + point.X, tile.North + point.North, (uint)(i % 2));
        }
        queries[^2] = Ask(1, 20.3f, 20.6f, 0);
        queries[^1] = Ask(1, 20.3f, 20.6f, 1);
        return Case(step, World(Document(2, 1f, Block(0, 0, Earth(Filled(50, heights)), Bare(Unset()))), new Kind[0], [new Item[0]],
            Everywhere(), Everywhere() with { Plane = 1 }), queries);
    }

    /// <summary>Every shape at every turn, over heights of both splits, at points on both sides of each cut and on it.</summary>
    private static TileCommand Shapes(uint step, uint smooth)
    {
        Spot[] points =
        [
            new(0.125f, 0.125f), new(0.875f, 0.125f), new(0.125f, 0.875f), new(0.875f, 0.875f), new(0.5f, 0.125f), new(0.875f, 0.5f),
            new(0.5f, 0.875f), new(0.125f, 0.5f), new(0.5f, 0.5f), new(0.25f, 0.25f), new(0.75f, 0.25f), new(0.25f, 0.75f), new(0.75f, 0.75f),
        ];
        var queries = new uint[20 * points.Length][];
        for (int i = 0; i < queries.Length; i++)
        {
            Spot point = points[i % points.Length];
            int tile = i / points.Length;
            queries[i] = Ask(0, 2 * (tile % 5) + point.X, 2 * (tile / 5) + point.North, smooth);
        }
        return Case(step, World(Document(1, 1f, Block(0, 0, Matrix(Soil, Road))), new Kind[0], [new Item[0]], Open()), queries);
    }

    /// <summary>The shapes run east and the turns run north, each on a tile of its own.</summary>
    private static uint[] Matrix(int underlay, int overlay)
    {
        const int shapes = Unknown + 1, turns = 4;
        var heights = new uint[shapes * turns * 3][];
        var over = new uint[shapes * turns][];
        var shape = new uint[shapes * turns][];
        var turn = new uint[shapes * turns][];
        for (int i = 0; i < over.Length; i++)
        {
            int x = 2 * (i % shapes), z = 2 * (i / shapes);
            heights[3 * i] = At(x + 1, z, 30);
            heights[3 * i + 1] = At(x, z + 1, -30);
            heights[3 * i + 2] = At(x + 1, z + 1, z % 4 == 0 ? 60 : 61);
            over[i] = At(x, z, overlay);
            shape[i] = At(x, z, i % shapes);
            turn[i] = At(x, z, i / shapes);
        }
        return Plane(Filled(0, heights), Filled(underlay), Filled(0, over), Filled(0, shape), Filled(0, turn), Unset());
    }

    /// <summary>A point within a rounding step of the cut still belongs to the first triangle.</summary>
    private static TileCommand BesideTheCut(uint step)
    {
        const int steps = 5;
        var queries = new uint[4 * steps][];
        for (int i = 0; i < steps; i++)
        {
            float off = i switch { 0 => -3e-5f, 1 => -4e-6f, 2 => 0f, 3 => 4e-6f, _ => 3e-5f };
            queries[4 * i] = Ask(0, 0.5f, 0.5f + off);
            queries[4 * i + 1] = Ask(0, 2.25f + off, 0.25f);
            queries[4 * i + 2] = Ask(0, 4.25f, 0.25f + off);
            queries[4 * i + 3] = Ask(0, 0.5f + off, 2.5f);
        }
        uint[] ground = Plane(Filled(0, At(1, 1, 40)), Filled(Soil), Filled(Road),
            Filled(Full, At(0, 0, Diagonal), At(2, 0, Quarter), At(4, 0, ThreeQuarter), At(0, 2, Diagonal)), Filled(0, At(0, 2, 1)), Unset());
        return Case(step, World(Document(1, 1f, Block(0, 0, ground)), new Kind[0], [new Item[0]], Open()), queries);
    }

    /// <summary>Shapes without an overlay, which still pick the split, then raw turns and an unknown shape under an overlay.</summary>
    private static TileCommand BareShapes(uint step)
    {
        const int rows = 3, columns = 4;
        Cut[] cuts =
        [
            new(Diagonal, 1), new(Quarter, 1), new(ThreeQuarter, 2), new(Unknown, 3), new(Quarter, 5), new(Quarter, 254), new(Diagonal, 63),
            new(Diagonal, 128), new(200, 0), new(255, 1), new(Diagonal, 0), new(ThreeQuarter, 255),
        ];
        var heights = new uint[rows * columns][];
        var over = new uint[rows * columns - columns][];
        var shape = new uint[rows * columns][];
        var turn = new uint[rows * columns][];
        var queries = new uint[4 * cuts.Length][];
        for (int i = 0; i < cuts.Length; i++)
        {
            int x = 2 * (i % columns), z = 2 * (i / columns);
            heights[i] = At(x + 1, z + 1, 60);
            if (i >= columns) over[i - columns] = At(x, z, Road);
            shape[i] = At(x, z, cuts[i].Shape);
            turn[i] = At(x, z, cuts[i].Turn);
            queries[4 * i] = Ask(0, x + 0.25f, z + 0.125f);
            queries[4 * i + 1] = Ask(0, x + 0.125f, z + 0.75f);
            queries[4 * i + 2] = Ask(0, x + 0.75f, z + 0.875f);
            queries[4 * i + 3] = Ask(0, x + 0.875f, z + 0.25f);
        }
        uint[] ground = Plane(Filled(0, heights), Filled(Soil), Filled(0, over), Filled(0, shape), Filled(0, turn), Unset());
        return Case(step, World(Document(1, 1f, Block(0, 0, ground)), new Kind[0], [new Item[0]], Open()), queries);
    }

    /// <summary>Points on the samples of each row and column, between them, on the last one and one float outside.</summary>
    private static TileCommand Raster(uint step)
    {
        const float west = 3f, east = 8f, south = -20f, north = -17.5f, x = 10f, z = -10f;
        Layer raster = Open() with { OriginX = west, OriginZ = south, CellSize = 2.5f, Width = 3, Height = 2, Density = Mixed() };
        Layer one = raster with { OriginX = x, OriginZ = z, Width = 1, Height = 1, Density = [255] };
        return Case(step, World(Document(1, 1f, Block(0, 0, Earth(Filled(20, At(5, 18, 70))))), new Kind[0], [new Item[0]],
                raster, one, one with { Density = [1] }, one with { Height = 2, Density = [255, 1] }),
            Point(0, west, south), Point(0, east, south), Point(0, west, north), Point(0, east, north), Point(0, 5.5f, south), Point(0, 5.5f, north),
            Point(0, 4.25f, -19f), Point(0, 6.75f, -18.25f), Point(0, west, -18.75f), Point(0, east, -18.75f), Point(0, 4.25f, south),
            Point(0, 6.75f, north), Point(0, Nearer(west), south), Point(0, Further(east), south), Point(0, west, Further(south)),
            Point(0, east, Nearer(north)), Point(1, x, z), Point(2, x, z), Point(1, Nearer(x), z), Point(1, Further(x), z), Point(1, x, Further(z)),
            Point(1, x, Nearer(z)), Point(3, x, z), Point(3, x, -9f), Point(3, x, -7.5f), Point(3, x, Nearer(-7.5f)));
    }

    /// <summary>Points on each side of the borders of a region with a neighbour to every side.</summary>
    private static TileCommand Borders(uint step)
    {
        uint[] road = Plane(Filled(90), Filled(Road), Unset(), Unset(), Unset(), Unset());
        uint[] world = World(Document(1, 1f, Block(0, 0, Earth(Filled(50, At(63, 63, 80), At(0, 63, 20)))), Block(1, 0, road),
                Block(0, 1, Earth(Filled(130))), Block(-1, 0, Earth(Filled(-40, At(63, 0, 10)))), Block(0, -1, Earth(Filled(-90))), Block(1, 1, road)),
            new Kind[0], [new Item[0], new Item[0], new Item[0], new Item[0], new Item[0], new Item[0]],
            Everywhere() with { AllowedUnderlays = [Soil], EdgeFade = 0.75f });
        Spot[] points =
        [
            new(63.5f, 20.5f), new(64f, 20.5f), new(Nearer(64f), 20.5f), new(20.5f, 63.5f), new(20.5f, 64f), new(20.5f, Nearer(64f)),
            new(63.5f, 63.75f), new(64.5f, 64.5f), new(0f, 20.5f), new(Nearer(-0f), 20.5f), new(-0.5f, 20.25f), new(20.5f, 0f), new(20.5f, -0.25f),
            new(0f, 0f), new(-0.5f, -0.5f), new(-64f, 0.5f), new(Further(-64f), 0.5f), new(0.5f, -64f), new(0.5f, Further(-64f)), new(1f, 1f),
            new(11f, 11f),
        ];
        var queries = new uint[2 * points.Length][];
        for (int i = 0; i < queries.Length; i++) queries[i] = Ask(0, points[i / 2].X, points[i / 2].North, (uint)(i % 2));
        return Case(step, world, queries);
    }

    /// <summary>One void neighbour to each side, two at a corner, two across, and one that only touches the corner.</summary>
    private static TileCommand Fades(uint step)
    {
        uint[] ground = Plane(Filled(50), Filled(Soil, At(9, 10, 0), At(21, 10, 0), At(30, 9, 0), At(40, 11, 0), At(49, 10, 0), At(50, 9, 0),
            At(9, 20, 0), At(11, 20, 0), At(59, 9, 0)), Unset(), Unset(), Unset(), Unset());
        Layer layer = Everywhere() with { EdgeFade = 0.75f };
        return Case(step, World(Document(1, 1f, Block(0, 0, ground)), new Kind[0], [new Item[0]], layer, layer with { EdgeFade = 3f }),
            Ask(0, 10.2f, 10.5f), Ask(0, 20.8f, 10.5f), Ask(0, 30.5f, 10.2f), Ask(0, 40.5f, 10.8f), Ask(0, 10f, 10.5f), Ask(0, 30.5f, 10f),
            Ask(0, 10.75f, 10.5f), Ask(0, Nearer(10.75f), 10.5f), Ask(0, 20.25f, 10.5f), Ask(0, Further(20.25f), 10.5f), Ask(0, 30.5f, 10.75f),
            Ask(0, 30.5f, Nearer(10.75f)), Ask(0, 40.5f, 10.25f), Ask(0, 40.5f, Further(10.25f)), Ask(0, 10.9f, 10.5f),
            Ask(0, 50.2f, 10.4f), Ask(0, 50.4f, 10.2f), Ask(0, 10.3f, 20.5f), Ask(0, 10.7f, 20.5f), Ask(0, 59.9f, 9.9f), Ask(0, 60.1f, 10.1f),
            Ask(1, 10.5f, 10.5f), Ask(1, 20.75f, 10.5f), Ask(1, 30.5f, 10.5f), Ask(1, 40.5f, 10.5f), Ask(1, 50.4f, 10.2f), Ask(1, 60.1f, 10.1f));
    }

    /// <summary>West of each point lies one shape at one turn, over soil, over road and without an overlay. Its middle decides.</summary>
    private static TileCommand CoveredNeighbours(uint step)
    {
        const int tiles = 20;
        var queries = new uint[3 * tiles][];
        for (int i = 0; i < queries.Length; i++)
            queries[i] = Point(0, 64 * (i / tiles) + 2 * (i % 5) + 1.125f, -(2 * (i % tiles / 5) + 0.5f));
        uint[] world = World(Document(1, 1f, Block(0, 0, Matrix(Soil, Road)), Block(1, 0, Marked(Matrix(Road, Soil))), Block(2, 0, Matrix(Soil, 0))),
            new Kind[0], [new Item[0], new Item[0], new Item[0]],
            Everywhere() with { AllowedUnderlays = [Soil], EdgeFade = 0.5f });
        return Case(step, world, queries);
    }

    /// <summary>Soil on the odd columns, where the points of the covered neighbours lie. The heights end where the underlay layer starts.</summary>
    private static uint[] Marked(uint[] plane)
    {
        const int header = 3, tiles = 20;
        int at = header + 2 * (int)plane[header - 1];
        var odd = new uint[tiles][];
        for (int i = 0; i < tiles; i++) odd[i] = At(2 * (i % 5) + 1, 2 * (i / 5), Soil);
        uint[] before = new uint[at], after = new uint[plane.Length - at - header];
        for (int i = 0; i < before.Length; i++) before[i] = plane[i];
        for (int i = 0; i < after.Length; i++) after[i] = plane[at + header + i];
        return Join(before, Filled((int)plane[at + 1], odd), after);
    }

    private static TileCommand Doors(uint step)
    {
        const float fused = 2.855776786804199f;
        Kind[] kinds =
        [
            new('d', 1, 1, 0, false, null), new('e', 1, 1, 0, false, ["wall", null, "dOOR"]), new('f', 2, 1, 0, false, ["door"]),
            new('z', 0, 0, SolidKind, false, ["Door"]), new('n', 1, 1, 0, false, ["doors", "doo", "", null, "do\u00f6r", "\u0111oor"]),
        ];
        Layer near = Everywhere() with { DoorClearance = 3f };
        uint[] soil = Earth(Filled(50));
        return Case(step, World(Document(2, 1f, Block(0, 0, soil, soil), Block(1, 0, soil, soil)), kinds,
                [[Tagged('d', 20, 20, "window", "DoOr"), Put('e', 40, 20), Put('f', 20, 40, 1), Put('z', 40, 40), Tagged('n', 10, 50, "window"),
                    Tagged('d', 30, 50, "door") with { Plane = 1 }, Put('e', 43, 20), Put('q', 5, 5)], [Put('e', 64, 30)]],
                near, near with { DoorClearance = 5f }, near with { DoorClearance = fused }, near with { Plane = 1 }),
            Ask(0, 23.5f, 20.5f), Ask(0, Nearer(23.5f), 20.5f), Ask(0, 17.5f, 20.5f), Ask(0, Further(17.5f), 20.5f), Ask(0, 20.5f, 23.5f),
            Ask(0, 20.5f, Nearer(23.5f)), Ask(1, 23.5f, 24.5f), Ask(1, 23.5f, Nearer(24.5f)), Ask(2, 22.92724609375f, 22.004638671875f),
            Ask(0, 38f, 20.5f), Ask(0, 46f, 20.5f), Ask(0, 46.5f, 20.5f), Ask(0, 20.5f, 44f), Ask(0, 20.5f, Nearer(44f)), Ask(0, 23.5f, 41f),
            Ask(0, 43f, 40f), Ask(0, Nearer(43f), 40f), Ask(0, 40.5f, 40.5f), Ask(0, 10.5f, 50.5f), Ask(0, 30.5f, 50.5f), Ask(3, 30.5f, 50.5f),
            Ask(3, 20.5f, 20.5f), Ask(0, 62.5f, 30.5f), Ask(0, 61.5f, 30.5f), Ask(0, 5.5f, 5.5f));
    }

    /// <summary>The same model on each of the planes, seen from three of them.</summary>
    private static TileCommand Roofs(uint step)
    {
        uint[] soil = Earth(Filled(50));
        uint[] marked = Plane(Filled(350), Filled(Soil, At(26, 10, Road)), Unset(), Unset(), Unset(), Filled(0, At(24, 10, Indoors)));
        var queries = new uint[27][];
        for (int i = 0; i < queries.Length; i++) queries[i] = Ask(i / 9, 10.5f + 2 * (i % 9), 10.5f);
        Layer layer = Everywhere();
        return Case(step, World(Document(4, 1f, Block(0, 0, soil, marked, soil, soil)), Usual(),
            [[Put('r', 10, 10), Put('r', 12, 10, 0, 1), Put('r', 14, 10, 0, 2), Put('r', 16, 10, 0, 3), Put('s', 18, 10, 0, 1), Put('s', 20, 10),
                Put('s', 22, 10, 0, 3)]],
            layer, layer with { Plane = 1 }, layer with { Plane = 3 }), queries);
    }

    /// <summary>Footprints that reach in over each border and corner, turned ones, and the tiles right behind the north and east border.</summary>
    private static TileCommand Reaching(uint step)
    {
        uint[] soil = Earth(Filled(50));
        Kind[] kinds =
        [
            new('b', 3, 2, SolidKind, false, null), new('q', 2, 2, SolidKind, false, null), new('w', 2, 0, SolidKind, true, null),
            new('u', 3, 2, 0, true, null), new('v', -2, 3, SolidKind, false, null),
            new('x', 1, 1, SolidKind + 1, false, null),
        ];
        Layer layer = Everywhere() with { EdgeFade = 0.25f };
        return Case(step, World(Document(2, 1f, Block(0, 0, soil, soil), Block(-1, 0, soil, soil), Block(0, -1, soil, soil), Block(-1, -1, soil, soil),
                Block(1, 0, soil, soil), Block(0, 1, soil, soil)), kinds,
                [
                    [Put('b', 40, 40, 5), Put('b', 50, 40, -1), Put('b', 40, 50, 2), Put('w', 55, 50), Put('w', 57, 50, 0, 1),
                        Put('v', 55, 55), Put('x', 60, 60)],
                    [Put('b', -2, 10), Put('u', -2, 30, 0, 1)], [Put('b', 20, -1, 1)], [Put('b', -1, -1)], [Put('q', 64, 20)],
                    [Put('q', 30, 64), Put('b', 12, 65)],
                ], layer, layer with { EdgeFade = 2f }),
            Ask(0, 0.5f, 11.5f), Ask(0, 0.5f, 12.5f), Ask(0, 1.5f, 10.5f), Ask(0, 0.5f, 31.5f), Ask(0, 0.5f, 32.5f), Ask(0, 20.5f, 1.5f),
            Ask(0, 21.5f, 1.5f), Ask(0, 22.5f, 1.5f), Ask(0, 20.5f, 2.5f), Ask(0, 1.5f, 0.5f), Ask(0, 2.5f, 0.5f), Ask(0, 1.5f, 1.5f),
            Ask(0, 63.875f, 20.5f), Ask(0, 63.875f, 22.5f), Ask(0, 30.5f, 63.875f), Ask(0, 32.5f, 63.875f), Ask(0, 41.5f, 42.5f),
            Ask(0, 42.5f, 40.5f), Ask(0, 41.5f, 43.5f), Ask(0, 51.5f, 42.5f), Ask(0, 52.5f, 41.5f), Ask(0, 42.5f, 51.5f), Ask(0, 42.5f, 52.5f),
            Ask(0, 55.5f, 50.5f), Ask(0, 57.5f, 50.5f), Ask(0, 55.5f, 55.5f), Ask(0, 53.5f, 55.5f), Ask(0, 60.5f, 60.5f),
            Within(0, 0, 0, 30.5f, 64f), Within(0, 0, 1, 12.5f, 64f), Within(0, 0, 1, 11.5f, 64f));
    }

    /// <summary>Both ends of both axes. A point there lies on the last or first tile, whose neighbours are on the other side of the world.</summary>
    private static TileCommand Ends(uint step)
    {
        uint[] ground = Plane(Filled(50, At(62, 10, 80), At(0, 10, 20), At(1, 10, 35), At(10, 62, 80), At(10, 0, 20), At(10, 1, 35), At(63, 11, 65),
                At(11, 63, 65)),
            Filled(Soil, At(63, 16, 0), At(16, 63, 0), At(1, 18, 0), At(18, 1, 0)), Unset(), Unset(), Unset(), Unset());
        Item[] none = new Item[0];
        Item[][] items =
        [
            [Put('s', int.MaxValue - 1, 12), Put('d', int.MaxValue - 1, 20)], [Put('s', int.MinValue, 14), Put('r', int.MinValue, 22, 0, 1)],
            [Put('s', 12, int.MaxValue - 1), Put('d', 20, int.MaxValue - 1)], [Put('s', 14, int.MinValue), Put('r', 22, int.MinValue, 0, 1)],
            none, none,
        ];
        var queries = new uint[36][];
        for (int i = 0; i < queries.Length; i++)
        {
            float side = i / 9 % 2 == 0 ? Edge : -Edge, along = 10.5f + 2 * (i % 9);
            if (i % 9 == 7) along = 5.5f;
            if (i % 9 == 8) along = side;
            queries[i] = i < 18 ? Ask(0, side, along, (uint)(i % 9 == 7 ? 0 : 1)) : Ask(0, along, side, (uint)(i % 9 == 7 ? 0 : 1));
        }
        uint[] upper = Bare(Unset());
        return Case(step, World(Document(2, 1f, Block(Last, 0, ground, upper), Block(Least, 0, ground, upper), Block(0, Last, ground, upper),
                Block(0, Least, ground, upper), Block(Last, Last, ground, upper), Block(Least, Least, ground, upper)), Usual(), items,
            Everywhere() with { DoorClearance = 0.25f, EdgeFade = 2f }), queries);
    }

    /// <summary>With tiles of 1.2 metres the west end of region 15 is on the tile before it, and the last float of region 44 on the tile behind it.</summary>
    private static TileCommand BroadTiles(uint step)
    {
        const float west = 1152f, east = 3456f;
        uint[] slope = Earth(Filled(50, At(10, 10, 80), At(11, 11, 95), At(12, 10, 20)));
        Layer layer = Everywhere() with { DoorClearance = 3f, EdgeFade = 2.4f };
        return Case(step, World(Document(1, 1.2f, Block(0, 0, slope), Block(14, 0, slope), Block(15, 0, slope), Block(44, 0, slope), Block(45, 0, slope),
                Block(0, 14, slope), Block(0, 15, slope), Block(0, 44, slope), Block(0, 45, slope)), Usual(),
                [
                    [Put('d', 5, 5), Put('s', 20, 20)], [Put('s', 959, 5), Put('s', 958, 11)], [Put('s', 960, 8)], [Put('s', 2879, 11)],
                    [Put('s', 2880, 5), Put('s', 2881, 8)], [Put('s', 5, 959), Put('s', 11, 958)], [Put('s', 8, 960)], [Put('s', 11, 2879)],
                    [Put('s', 5, 2880), Put('s', 8, 2881)],
                ], layer),
            Point(0, 12.5f, -12.75f), Point(0, 12.5f, -12.75f, 0), Point(0, 14.25f, -13f), Point(0, 9.5f, -6.6f), Point(0, 9.7f, -6.6f),
            Point(0, 25.5f, -24.6f), Point(0, 24.6f, -23.7f), PointIn(15, 0, west, -6.5f), PointIn(15, 0, west, -10f), PointIn(15, 0, west, -13.7f),
            PointIn(15, 0, 1152.6f, -10f), PointIn(44, 0, east, -6.5f), PointIn(44, 0, east, -10f), PointIn(44, 0, east, -13.7f),
            PointIn(0, 15, 6.5f, -west), PointIn(0, 15, 10f, -west), PointIn(0, 15, 13.7f, -west),
            PointIn(0, 44, 6.5f, -east), PointIn(0, 44, 10f, -east), PointIn(0, 44, 13.7f, -east), PointIn(0, 44, 6.5f, Further(-east)));
    }

    /// <summary>A region without an underlay layer, one that is not loaded, one that is not there and one with a layer of a single tile.</summary>
    private static TileCommand WithoutGround(uint step)
    {
        uint[] cut = Plane(Filled(40), Layer(1, Soil), Unset(), Unset(), Unset(), Unset());
        uint[] world = World(Document(1, 1f, Block(0, 0, Bare(Unset())), Block(3, 0, Earth(Filled(120))), Block(1, 1, Earth(Filled(80))), Block(5, 0, cut)),
            Usual(), [new Item[0], new Item[0], new Item[0], new Item[0]], [new(1, 0)], Everywhere() with { EdgeFade = 0.5f });
        return Case(step, world, Ask(0, 10.5f, 10.5f), Ask(0, 70.5f, 10.5f), Ask(0, 130.5f, 10.5f), Ask(0, 191.5f, 10.5f), Ask(0, 192.125f, 10.5f),
            Ask(0, 70.5f, 64.125f), Ask(0, 70.5f, 63.5f), Ask(0, 64.25f, 70.5f), Ask(0, 325.5f, 0.5f));
    }

    /// <summary>The cross product of such a triangle is too short to be normalized, so its face looks up.</summary>
    private static TileCommand TinyTiles(uint step)
    {
        const float tile = 0.00005f;
        return Case(step, World(Document(1, tile, Block(0, 0, Earth(Filled(50, At(11, 10, 51), At(21, 10, 90))))), new Kind[0], [new Item[0]],
                Everywhere() with { EdgeFade = 0f }),
            PointIn(0, 0, 10.5f * tile, -10.25f * tile, 0), PointIn(0, 0, 10.5f * tile, -10.25f * tile), PointIn(0, 0, 20.5f * tile, -10.25f * tile, 0));
    }

    private static TileCommand PastTheLastTile(uint step) => Case(step,
        World(Document(1, 1f, Block(0, 0, Earth(Filled(50)))), new Kind[0], [new Item[0]], Everywhere()),
        Ask(0, 3e9f, 10.5f), Ask(0, -3e9f, 10.5f), Ask(0, 10.5f, 3e9f), Ask(0, 10.5f, -3e9f), Ask(0, 10.5f, 10.5f));

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        TileRow[][] answers = Read(input);
        var rows = new List<TileRow>();
        for (int i = 0; i < answers.Length; i++)
            for (int row = 0; row < answers[i].Length; row++) rows.Add(answers[i][row]);
        return rows.ToArray();
    }

    /// <summary>One row for each answer, world by world and query by query.</summary>
    internal static TileRow[][] Read(in TileCommand input)
    {
        Scene[] scenes = ReadScenes(input, out Query[] queries);
        var answers = new TileRow[scenes.Length * queries.Length][];
        for (int i = 0; i < scenes.Length; i++)
        {
            Placed[] objects = Found(scenes[i]);
            for (int query = 0; query < queries.Length; query++)
                answers[i * queries.Length + query] = Answer(scenes[i], objects, queries[query]);
        }
        return answers;
    }

    internal static Scene[] ReadScenes(in TileCommand input, out Query[] queries)
    {
        if (input.Word(0) != SampleOperation) throw new InvalidOperationException();
        int at = 1;
        var scenes = new Scene[Next(input, ref at)];
        for (int i = 0; i < scenes.Length; i++) scenes[i] = ReadScene(input, ref at);
        const int words = 6;
        queries = new Query[(input.Payload.Length / sizeof(uint) - at) / words];
        for (int i = 0; i < queries.Length; i++)
            queries[i] = new(Coord(input, ref at), Next(input, ref at), Next(input, ref at) != 0, Real(input, ref at), Real(input, ref at));
        return scenes;
    }

    internal static Scene ReadScene(in TileCommand input, ref int at)
    {
        PlacementOracle.Scene placed = PlacementOracle.ReadScene(input, ref at);
        var collisions = new int[placed.Archetypes.Length];
        var models = new string?[]?[collisions.Length];
        for (int i = 0; i < models.Length; i++)
        {
            collisions[i] = Next(input, ref at);
            models[i] = PlanOracle.ReadTags(input, ref at);
        }
        var objects = new string?[]?[placed.Objects.Length][];
        for (int region = 0; region < objects.Length; region++)
        {
            objects[region] = new string?[]?[placed.Objects[region].Length];
            for (int slot = 0; slot < objects[region].Length; slot++) objects[region][slot] = PlanOracle.ReadTags(input, ref at);
        }
        Material[] materials = WaterOracle.ReadMaterials(input, ref at);
        Key[] unloaded = WaterOracle.ReadUnloaded(input, ref at);
        var layers = new Layer[Next(input, ref at)];
        for (int i = 0; i < layers.Length; i++) layers[i] = ReadLayer(input, ref at);
        return new(placed, collisions, models, objects, materials, unloaded, layers);
    }

    private static Layer ReadLayer(in TileCommand input, ref int at)
    {
        int plane = Next(input, ref at);
        float x = Real(input, ref at), z = Real(input, ref at), cell = Real(input, ref at);
        int width = Next(input, ref at), height = Next(input, ref at);
        var density = new byte[Next(input, ref at)];
        for (int i = 0; i < density.Length; i++) density[i] = (byte)Next(input, ref at);
        var allowed = new int[Next(input, ref at)];
        for (int i = 0; i < allowed.Length; i++) allowed[i] = Next(input, ref at);
        return new(plane, x, z, cell, width, height, density, allowed, Next(input, ref at) != 0, Next(input, ref at) != 0,
            Real(input, ref at), Real(input, ref at));
    }

    /// <summary>The objects of all regions whose key names an archetype.</summary>
    internal static Placed[] Found(Scene scene)
    {
        var found = new Placed[0];
        for (int region = 0; region < scene.ObjectTags.Length; region++)
            for (int slot = 0; slot < scene.ObjectTags[region].Length; slot++)
            {
                PlacementOracle.Placed o = scene.Placed.Objects[region][slot];
                for (int i = 0; i < scene.Collisions.Length; i++)
                {
                    Model model = scene.Placed.Archetypes[i];
                    if (model.Key != o.Key) continue;
                    var longer = new Placed[found.Length + 1];
                    for (int at = 0; at < found.Length; at++) longer[at] = found[at];
                    longer[found.Length] = new(o.X, o.Z, o.Rotation, o.Plane, model.SizeX, model.SizeZ, scene.Collisions[i], model.Roof,
                        scene.ObjectTags[region][slot], scene.ModelTags[i]);
                    found = longer;
                }
            }
        return found;
    }

    private static TileRow[] Answer(Scene scene, Placed[] objects, Query query)
    {
        try
        {
            Layer layer = scene.Layers[query.Layer];
            float tileSize = scene.Placed.World.Heights.TileSize;
            Ground ground = Around(scene, layer.Plane, (int)MathF.Floor(query.X / tileSize) - 1, (int)MathF.Floor(-query.Z / tileSize) - 1, TapSide);
            return Fields(SampleDetailed(new(ground, layer, objects, query.Smooth), query.X, query.Z));
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    /// <summary>The cells and corners of a square of tiles, whose far coordinates wrap.</summary>
    internal static Ground Around(Scene scene, int plane, int west, int south, int side)
    {
        Cells world = scene.Placed.World;
        var tiles = new Tile[side * side];
        for (int i = 0; i < tiles.Length; i++)
        {
            int x = west + i % side, z = south + i / side;
            tiles[i] = new(IsResident(world, Of(x, z)), GetUnderlay(world, x, z, plane), GetOverlay(world, x, z, plane),
                GetOverlayShape(world, x, z, plane), GetOverlayRotation(world, x, z, plane), GetSettings(world, x, z, plane),
                CornerHeightCm(world.Heights, x, z, plane));
        }
        int count = 0;
        for (int i = 0; i < scene.Materials.Length; i++)
            if (scene.Materials[i].Kind == 1) count++;
        var waters = new int[count];
        for (int i = scene.Materials.Length - 1; i >= 0; i--)
            if (scene.Materials[i].Kind == 1) waters[--count] = scene.Materials[i].Key;
        return new(world.Heights.TileSize, west, south, side, tiles, waters);
    }

    private static bool IsResident(Cells world, Key region)
    {
        for (int i = 0; i < world.Heights.Regions.Length; i++)
            if (Same(world.Heights.Regions[i].Coord, region)) return true;
        return false;
    }

    internal static TileRow[] Fields(Decision found) =>
    [
        TileRow.Float(1, found.Height), TileRow.Float(2, found.Normal.X), TileRow.Float(3, found.Normal.Y), TileRow.Float(4, found.Normal.Z),
        TileRow.Float(5, found.Density), new(6, TileFieldType.U8, (uint)found.Reason), new(7, TileFieldType.U16, (uint)found.VisibleMaterial),
    ];

    /// <summary>Full density over the whole world, for soil and water, with the two switches on.</summary>
    internal static Layer Everywhere() => new(0, -Edge, -Edge, Edge, 3, 3, Solid(9), [Soil, WaterKey], true, true, 0f, 0f);

    internal static byte[] Solid(int length)
    {
        var density = new byte[length];
        for (int i = 0; i < length; i++) density[i] = byte.MaxValue;
        return density;
    }

    /// <summary>Six samples, one of them empty. The oracle checker allows no array from a table of constants.</summary>
    private static byte[] Mixed()
    {
        byte[] density = Solid(6);
        density[1] = 1;
        density[2] = 128;
        density[3] = 0;
        density[4] = 64;
        density[5] = 200;
        return density;
    }

    private static Layer Open() => Everywhere() with { AllowedUnderlays = new int[0] };

    internal static Kind[] Usual() =>
        [new('s', 1, 1, SolidKind, false, null), new('r', 1, 1, 0, true, null), new('d', 1, 1, 0, false, ["door"])];

    internal static uint[] Earth(uint[] heights) => Plane(heights, Filled(Soil), Unset(), Unset(), Unset(), Unset());

    internal static Item Put(char key, int x, int z, int rotation = 0, int plane = 0) => new(key, x, z, rotation, plane, null);

    private static Item Tagged(char key, int x, int z, params string?[] tags) => new(key, x, z, 0, 0, tags);

    private static float Further(float value) => BitConverter.UInt32BitsToSingle(Bits(value) + 1);

    /// <summary>The next float on the way to zero, or the smallest one of the same sign from zero itself.</summary>
    private static float Nearer(float value) => value == 0f ? Further(value) : BitConverter.UInt32BitsToSingle(Bits(value) - 1);

    /// <summary>A point in tiles of one metre, in the region where it lies.</summary>
    private static uint[] Ask(int layer, float x, float north, uint smooth = 1) => Point(layer, x, -north, smooth);

    private static uint[] Within(int rx, int rz, int layer, float x, float north) => [Word(rx), Word(rz), Word(layer), 1, Bits(x), Bits(-north)];

    private static uint[] Point(int layer, float x, float z, uint smooth = 1)
    {
        Key region = Of((int)MathF.Floor(x), (int)MathF.Floor(-z));
        return [Word(region.Rx), Word(region.Rz), Word(layer), smooth, Bits(x), Bits(z)];
    }

    private static uint[] PointIn(int rx, int rz, float x, float z, uint smooth = 1) => [Word(rx), Word(rz), 0, smooth, Bits(x), Bits(z)];

    internal static uint[] World(uint[] document, Kind[] kinds, Item[][] items, params Layer[] layers) =>
        World(document, kinds, items, new Key[0], layers);

    private static uint[] World(uint[] document, Kind[] kinds, Item[][] items, Key[] unloaded, params Layer[] layers)
    {
        var rows = new Model[kinds.Length];
        var models = new uint[kinds.Length][];
        for (int i = 0; i < rows.Length; i++)
        {
            rows[i] = PlacementOracle.Row(kinds[i].Key, kinds[i].SizeX, kinds[i].SizeZ, 0f, kinds[i].Roof);
            models[i] = Join([Word(kinds[i].Collision)], PlanOracle.Tags(kinds[i].Tags));
        }
        var placed = new uint[items.Length][];
        var tags = new uint[items.Length][];
        for (int region = 0; region < items.Length; region++)
        {
            var objects = new uint[items[region].Length][];
            var lists = new uint[objects.Length][];
            for (int slot = 0; slot < objects.Length; slot++)
            {
                Item item = items[region][slot];
                objects[slot] = PlacementOracle.Put(slot + 1, item.Key, item.X, item.Z, item.Rotation, item.Plane);
                lists[slot] = PlanOracle.Tags(item.Tags);
            }
            placed[region] = PlacementOracle.Objects(objects);
            tags[region] = Join(lists);
        }
        Material[] listed = [new(Soil, Soil, 0), new(Road, Road, 0), new(WaterKey, Soil, 1)];
        var materials = new uint[listed.Length][];
        for (int i = 0; i < materials.Length; i++) materials[i] = [Word(listed[i].Key), Word(listed[i].Id), Word(listed[i].Kind)];
        var regions = new uint[unloaded.Length][];
        for (int i = 0; i < regions.Length; i++) regions[i] = [Word(unloaded[i].Rx), Word(unloaded[i].Rz)];
        var covers = new uint[layers.Length][];
        for (int i = 0; i < covers.Length; i++) covers[i] = Words(layers[i]);
        return Join(document, PlacementOracle.Rows(rows), Join(placed), Join(models), Join(tags),
            MapOracle.Counted(materials), MapOracle.Counted(regions), MapOracle.Counted(covers));
    }

    private static uint[] Words(Layer layer)
    {
        var density = new uint[layer.Density.Length];
        for (int i = 0; i < density.Length; i++) density[i] = layer.Density[i];
        var allowed = new uint[layer.AllowedUnderlays.Length];
        for (int i = 0; i < allowed.Length; i++) allowed[i] = Word(layer.AllowedUnderlays[i]);
        return Join([Word(layer.Plane), Bits(layer.OriginX), Bits(layer.OriginZ), Bits(layer.CellSize), Word(layer.Width), Word(layer.Height)],
            [Word(density.Length)], density, [Word(allowed.Length)], allowed,
            [layer.ExcludeIndoors ? 1u : 0u, layer.ExcludeSolidObjects ? 1u : 0u, Bits(layer.DoorClearance), Bits(layer.EdgeFade)]);
    }

    private static TileCommand Case(uint step, uint[] world, params uint[][] queries) =>
        TileOracleInput.Cover(step, Payload(SampleOperation, [world], Join(queries)));
}
