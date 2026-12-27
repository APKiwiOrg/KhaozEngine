using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.TileWorld;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.PlacementOracle;
using Channel = KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterChannelOracle.Channel;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>What O's own <c>TileWorldInteriors.Collect</c> answers, and the frozen indoor fill.</summary>
internal static class InteriorOracle
{
    internal const uint First = 24100, CollectInteriors = 10, FillInterior = 11;
    private const int SeedWords = 3, Indoors = 2, Solid = 1, Wall = 2, Corner = 3, Diagonal = 4;
    private const int Last = int.MaxValue / 64, Least = int.MinValue / 64, Wrapping = 1 << 26;
    private const uint AbsentPlane = 2, ManagedOnlyInputs = 8;

    /// <summary>One mesh of a set. Its key is one UTF-16 unit.</summary>
    internal readonly record struct Shape(string Key, Vector3[] Positions, int[] Indices);

    /// <summary>The mesh source of one world. Its set changes between two windows, as a file does that is exported again.</summary>
    internal sealed class Meshes : ITileMeshGeometry
    {
        internal Shape[] Current = new Shape[0];

        public bool TryLoad(string meshRef, [NotNullWhen(true)] out ClearanceMesh? mesh, [NotNullWhen(false)] out string? error)
        {
            mesh = null;
            error = "unknown";
            for (int i = 0; i < Current.Length; i++)
                if (Current[i].Key == meshRef) mesh = new(Current[i].Positions, Current[i].Indices);
            return mesh is not null;
        }
    }

    /// <summary>What an archetype has besides the values of the placement steps. The record id and the mesh are keys too.</summary>
    private readonly record struct Kind(Archetype Row, int Collision, int Id, int Mesh);

    internal static TileCommand[] Cases() =>
    [
        Shapes(24100), Borders(24101), Storeys(24102), InnerEdges(24103), CornerWalls(24104), SharedEdges(24105), Diagonals(24106),
        Roofs(24107), UnreadableMeshes(24108), Footprints(24109), Heights(24110), Metres(24111), Orders(24112),
        Fills(24113), Caps(24114), Edges(24115), Ends(24116),
    ];

    /// <summary>One room, two that meet at a corner, an L and none. The windows meet each side of the first one and miss it by a cell.</summary>
    private static TileCommand Shapes(uint step)
    {
        uint[] Ground(params uint[][] low) => Filled(100, low);
        uint[][] room = Room(10, 10, 4, 3);
        uint[][] worlds =
        [
            Flat(Ground(At(14, 13, 40)), room), Flat(Ground(At(10, 10, 60), At(9, 10, 20), At(10, 9, 20)), room),
            Flat(Ground(At(15, 13, 20), At(14, 14, 20)), room), Flat(Ground(At(14, 14, 70)), Room(10, 10, 2, 2), Room(12, 12, 2, 2)),
            Flat(Ground(), Room(10, 10, 4, 2), Room(10, 12, 2, 2)), Flat(Ground(), Room(12, 10, 2, 2), Room(10, 12, 4, 2)), Flat(Ground()),
        ];
        return Windows(step, worlds, [Set()],
            Ask(0, 0f, -64f, 0.25f, 256), Ask(0, -6f, -20f, 0.25f, 64), Ask(0, -6.25f, -20f, 0.25f, 64), Ask(0, 14f, -20f, 0.25f, 64),
            Ask(0, 14.25f, -20f, 0.25f, 64), Ask(0, 0f, -29f, 0.25f, 64), Ask(0, 0f, -29.25f, 0.25f, 64), Ask(0, 0f, -10f, 0.25f, 64),
            Ask(0, 0f, -9.75f, 0.25f, 64));
    }

    /// <summary>Rooms over the borders of a region, one over all four around the origin and one in a region whose origin wraps to zero.</summary>
    private static TileCommand Borders(uint step)
    {
        uint[] ground = Filled(100);
        uint[] Of(int rx, int rz, params uint[][][] rooms) => Block(rx, rz, Storey(ground, rooms));
        uint[][] worlds =
        [
            World(1, 3f, 1f, [Of(1, 0, Room(0, 10, 2, 2)), Of(0, 0, Room(62, 10, 2, 2))], Kinds(), None(), None()),
            World(1, 3f, 1f, [Of(0, 1, Room(10, 0, 2, 2)), Of(0, 0, Room(10, 62, 2, 2))], Kinds(), None(), None()),
            World(1, 3f, 1f, [Of(0, 0, Room(0, 0, 2, 2)), Of(-1, 0, Room(60, 0, 4, 2)), Of(0, -1, Room(0, 60, 2, 4)), Of(-1, -1, Room(60, 60, 4, 4))],
                Kinds(), None(), None(), None(), None()),
            World(1, 3f, 1f, [Of(-2, -3, Room(5, 6, 3, 2))], Kinds(), None()),
            World(1, 3f, 1f, [Of(Wrapping, 0, Room(3, 4, 2, 2)), Of(0, 0, Room(5, 4, 2, 2))], Kinds(), None(), None()),
        ];
        return Windows(step, worlds, [Set()],
            Ask(0, -8f, -80f, 0.5f, 176), Ask(0, 64.5f, -80f, 0.25f, 128), Ask(0, -4f, -2f, 0.25f, 32), Ask(0, -130f, 128f, 0.5f, 128));
    }

    /// <summary>Three storeys, a gap in the middle, tiles above the span, one of them excluded, a storey under the top plane, and spans that differ at one end.</summary>
    private static TileCommand Storeys(uint step)
    {
        uint[] none = Unset();
        uint[] block = Block(0, 0,
            Storey(Filled(100, At(12, 12, 40)), Room(10, 10, 2, 2), Room(20, 10, 2, 2), Room(40, 10, 2, 1), Room(50, 10, 1, 1), Room(54, 10, 2, 1)),
            Storey(none, Room(10, 10, 2, 2), Room(30, 10, 2, 2), Room(55, 10, 2, 1)),
            Storey(none, Room(10, 10, 2, 2), Room(20, 10, 2, 2), Room(30, 10, 2, 2), Room(41, 10, 1, 1), Room(50, 10, 1, 1)),
            Storey(none, Room(20, 10, 2, 2), Room(30, 10, 2, 2)), Storey(none, Room(30, 10, 2, 2)));
        uint[] world = World(5, 3f, 1f, [block], Kinds(Roof('a', 2, 2, 'm'), Edge('d', Diagonal)), Objects(
            Put(1, 'a', 10, 10, 0, 3), Put(2, 'a', 20, 10, 0, 1), Put(3, 'a', 40, 10, 0, 1), Put(4, 'a', 30, 10, 0, 4), Put(5, 'a', 10, 10, 0, 1),
            Put(6, 'a', 50, 10, 0, 1), Put(7, 'd', 50, 10, 0, 2)));
        return Windows(step, [world], [Set(Slab('m', 0.5f))], Ask(0, 0f, -64f, 0.25f, 256), Ask(0, 35f, -14f, 0.25f, 24));
    }

    /// <summary>For each turn a wall with its back to the outside and one with its back to the room. A turn counts modulo four.</summary>
    private static TileCommand InnerEdges(uint step)
    {
        uint[] rooms = Block(0, 0, Storey(Filled(100), Room(10, 10, 3, 3), Room(20, 10, 3, 3), Room(30, 10, 3, 3), Room(40, 10, 3, 3), Room(10, 20, 3, 1)));
        uint[] world = World(1, 3f, 1f, [rooms], Kinds(Edge('w', Wall), Edge('s', Solid), Edge('n', 0)), Objects(
            Put(1, 'w', 12, 11, 0), Put(2, 'w', 10, 11, 4), Put(3, 'w', 21, 10, 5), Put(4, 'w', 21, 12, 1), Put(5, 'w', 30, 11, -2), Put(6, 'w', 32, 11, 2),
            Put(7, 'w', 41, 12, 3), Put(8, 'w', 41, 10, -1),
            // The second wall is safe only by the stored tile that the first one takes away.
            Put(9, 'w', 12, 20, 1), Put(10, 'w', 11, 20, 0), Put(11, 's', 12, 10), Put(12, 'n', 12, 12), Put(13, 'q', 22, 11), Put(14, 'w', 50, 50)));
        return Windows(step, [world], [Set()], Ask(0, 0f, -64f, 0.25f, 256), Ask(0, 21f, -16f, 0.25f, 40));
    }

    /// <summary>A corner wall in each corner of a room, at each turn. It is safe in the one corner that it encloses.</summary>
    private static TileCommand CornerWalls(uint step)
    {
        var placed = new uint[16][];
        for (int turn = 0; turn < 4; turn++)
            for (int corner = 0; corner < 4; corner++)
                placed[4 * turn + corner] = Put(4 * turn + corner, 'c', 10 + 10 * turn + 4 * (corner % 2), 10 + 4 * (corner / 2), turn);
        uint[] rooms = Block(0, 0, Storey(Filled(100), Room(10, 10, 5, 5), Room(20, 10, 5, 5), Room(30, 10, 5, 5), Room(40, 10, 5, 5)));
        uint[] world = World(1, 3f, 1f, [rooms], Kinds(Edge('c', Corner)), Objects(placed));
        return Windows(step, [world], [Set()], Ask(0, 0f, -64f, 0.25f, 256), Ask(0, 30f, -13f, 0.25f, 16));
    }

    /// <summary>Rooms one tile wide, whose walls are safe only by one on the opposite side. It stands on the same tile, the next one or in the next region.</summary>
    private static TileCommand SharedEdges(uint step)
    {
        uint[] own = Block(0, 0,
            Storey(Filled(100), Room(10, 10, 1, 1), Room(12, 10, 1, 1), Room(20, 10, 1, 1), Room(30, 10, 1, 1), Room(63, 20, 1, 1), Room(40, 63, 1, 1),
                Room(50, 10, 1, 1),
                Room(20, 30, 1, 1), Room(30, 30, 1, 1), Room(15, 40, 2, 1), Room(0, 50, 1, 1), Room(45, 0, 1, 1)),
            Storey(Unset()));
        uint[] east = Block(1, 0, Storey(Filled(100)), Storey(Unset())), north = Block(0, 1, Storey(Filled(100)), Storey(Unset()));
        uint[] west = Block(-1, 0, Storey(Filled(100)), Storey(Unset())), south = Block(0, -1, Storey(Filled(100)), Storey(Unset()));
        uint[] world = World(2, 3f, 1f, [own, east, north, west, south], Kinds(Edge('w', Wall), Edge('c', Corner)),
            Objects(Put(1, 'w', 10, 10, 0), Put(2, 'w', 10, 10, 2), Put(3, 'w', 12, 10, 1), Put(4, 'w', 12, 10, 3), Put(5, 'w', 20, 10, 0),
                Put(6, 'w', 21, 10, 0),
                Put(7, 'w', 30, 10, 1), Put(8, 'w', 30, 9, 1), Put(9, 'w', 63, 20, 0), Put(10, 'w', 40, 63, 3), Put(11, 'w', 50, 10, 0),
                Put(12, 'w', 51, 10, 0, 1),
                Put(13, 'w', 20, 30, 2), Put(14, 'c', 19, 30, 1), Put(15, 'w', 30, 30, 3), Put(16, 'c', 30, 31, 2),
                // Two rooms back to back, each with its wall on the edge between them.
                Put(17, 'w', 15, 40, 2), Put(18, 'w', 16, 40, 0), Put(19, 'w', 0, 50, 2), Put(20, 'w', 45, 0, 1)),
            Objects(Put(21, 'w', 64, 20, 0)), Objects(Put(22, 'w', 40, 64, 3)), Objects(Put(23, 'w', -1, 50, 2)), Objects(Put(24, 'w', 45, -1, 1)));
        return Windows(step, [world], [Set()], Ask(0, 0f, -64f, 0.25f, 256), Ask(0, 14f, -41f, 0.25f, 8));
    }

    /// <summary>A diagonal wall needs the room on all four sides, and no wall closes one for it.</summary>
    private static TileCommand Diagonals(uint step)
    {
        uint[] rooms = Block(0, 0, Storey(Filled(100), Room(10, 10, 3, 3), Room(20, 10, 3, 3), Room(30, 10, 3, 3), Room(40, 10, 3, 3),
            Room(50, 10, 3, 3), Room(10, 30, 1, 1)));
        uint[] world = World(1, 3f, 1f, [rooms], Kinds(Edge('d', Diagonal), Edge('c', Corner)), Objects(
            Put(1, 'd', 11, 11, 1), Put(2, 'd', 20, 11), Put(3, 'd', 32, 11, 2), Put(4, 'd', 41, 10), Put(5, 'd', 51, 12, 3),
            Put(6, 'd', 10, 30), Put(7, 'c', 10, 30, 0), Put(8, 'c', 10, 30, 2)));
        return Windows(step, [world], [Set()], Ask(0, 0f, -64f, 0.25f, 256), Ask(0, 23f, -16f, 0.25f, 40));
    }

    /// <summary>Roofs over one room and two, beside each side, on the wrong plane and far above. The highest one over a room lies outside the second window.</summary>
    private static TileCommand Roofs(uint step)
    {
        uint[] ground = Filled(100, At(12, 12, 250), At(40, 41, 900));
        uint[][][] rooms = [Room(10, 10, 4, 3), Room(16, 10, 2, 2), Room(40, 40, 1, 1)];
        Kind[] kinds = Kinds(Roof('a', 4, 3, 'm'), Roof('b', 8, 2, 'm'), Roof('h', 1, 1, 'n'), Roof('o', 1, 1, 'o'));
        uint[][] placed =
        [
            Put(9, 'a', 10, 10, 0, 1), Put(2, 'b', 11, 11, 0, 1), Put(3, 'a', 10, 10, 0, 2), Put(4, 'a', 10, 10), Put(5, 'o', 50, 50, 0, 1),
            Put(6, 'o', 40, 40, 0, 2), Put(7, 'a', 14, 9, 0, 1), Put(8, 'a', 6, 10, 0, 1), Put(1, 'a', 10, 13, 0, 1), Put(10, 'a', 10, 7, 0, 1),
            Put(11, 'a', 8, 8, 1, 1), Put(12, 'b', 17, 4, 3, 1),
        ];
        uint[] block = Block(0, 0, Storey(ground, rooms), Storey(Unset()), Storey(Unset()));
        uint[][] worlds =
        [
            World(3, 3f, 1f, [block], kinds, Objects(placed)),
            World(3, 3f, 1f, [block], kinds, Join([[(uint)placed.Length + 1], Join(placed), Put(13, 'h', 40, 40, 0, 1)])),
        ];
        return Windows(step, worlds, [Set(Slab('m', 0.5f), Slab('n', 700f), Slab('o', 900f))], Ask(0, 0f, -64f, 0.25f, 256), Ask(0, 0f, -14f, 0.25f, 60));
    }

    /// <summary>Every reason for a roof without samples, near and distant, at both sides of each window edge. The third window finds a mesh that was exported again.</summary>
    private static TileCommand UnreadableMeshes(uint step)
    {
        const float sharp = float.NaN;
        Kind[] kinds = Kinds(Roof('a', 2, 2, 'm'), Roof('b', 2, 2, NullKey), Roof('c', 2, 2, EmptyKey), Roof('d', 2, 2, ' '), Roof('e', 2, 2, 'x'),
            Roof('f', 2, 2, 'p'),
            Roof('g', 2, 2, 'z'), Roof('h', 2, 2, 'q'), Roof('i', 2, 2, 'r'), Roof('j', 1, 1, 'x') with { Id = 'J' }, Roof('k', 1, 1, 'x') with { Id = 'J' },
            Roof('l', 1, 1, 'x') with { Id = NullKey }, Roof('o', 1, 1, 'x') with { Id = NullKey }, Roof('1', 1, 1, 'x'), Roof('2', 1, 1, 'x'),
            Roof('3', 1, 1, 'x'), Roof('4', 1, 1, 'x'),
            Roof('5', 1, 1, 'x'), Roof('6', 1, 1, 'x'), Roof('7', 1, 1, 'x'), Roof('8', 1, 1, 'x'));
        uint[] world = World(2, 3f, 1f, [Block(0, 0, Storey(Filled(100), Room(20, 20, 16, 2)), Storey(Unset()))], kinds, Objects(
            Put(1, 'a', 20, 20, 0, 1), Put(2, 'b', 22, 20, 0, 1), Put(3, 'c', 24, 20, 0, 1), Put(4, 'd', 26, 20, 0, 1), Put(6, 'e', 28, 20, 0, 1),
            Put(7, 'f', 30, 20, 0, 1),
            Put(8, 'g', 32, 20, 0, 1), Put(9, 'h', 34, 20, 0, 1), Put(10, 'i', 20, 21, 0, 1), Put(5, 'e', 60, 60), Put(11, 'e', 29, 21, 0, 1),
            Put(12, 'j', 21, 21, 0, 1),
            Put(13, 'k', 22, 21), Put(14, 'l', 23, 21), Put(15, 'o', 24, 21),
            Put(16, '1', 15, 20), Put(17, '2', 14, 20), Put(18, '3', 40, 20), Put(19, '4', 41, 20), Put(20, '5', 20, 7), Put(21, '6', 20, 6),
            Put(22, '7', 20, 32), Put(23, '8', 20, 33)));
        uint[][] corner = [GeometryOracle.At(0f, 0f, 0f), GeometryOracle.At(1f, 0f, 0f), GeometryOracle.At(0f, 0f, 1f)];
        uint[] broken = Join(Named('p', corner, Join(GeometryOracle.Face(0, 1, 2), GeometryOracle.Index(0))), Named('z', corner, new uint[0]),
            Named('q', [GeometryOracle.At(0f, sharp, 0f), corner[1], corner[2]], GeometryOracle.Face(0, 1, 2)),
            Named('r', corner, GeometryOracle.Face(0, 1, 3)), Slab(' ', 1f));
        uint[] first = Join([Word(6)], Slab('m', 0.5f), broken), second = Join([Word(7)], Slab('m', 760f), Slab('x', 1f), broken);
        return Windows(step, [world], [first, second], Ask(0, 0f, -64f, 0.25f, 256), Ask(0, 16f, -32f, 0.25f, 96), Ask(1, 16f, -32f, 0.25f, 96),
            Ask(0, 16f, -32f, 0.25f, 96), Ask(1, 20f, -21f, 0.015f, 40), Ask(1, 16f, -32f, 2f, 12));
    }

    /// <summary>Footprints of zero and below at each turn, readable ones that no room gets and unreadable ones at the edges of a window.</summary>
    private static TileCommand Footprints(uint step)
    {
        int[] sizes = new int[10];
        sizes[1] = 3;
        sizes[2] = 3;
        sizes[4] = sizes[8] = -2;
        sizes[5] = 3;
        sizes[6] = 3;
        sizes[7] = -2;
        sizes[9] = -3;
        var kinds = new Kind[11];
        var placed = new uint[41][];
        for (int i = 0; i < 5; i++)
        {
            kinds[i] = Roof('a' + i, sizes[2 * i], sizes[2 * i + 1], 'm');
            kinds[5 + i] = Roof('A' + i, sizes[2 * i], sizes[2 * i + 1], 'x');
            for (int turn = 0; turn < 4; turn++)
            {
                placed[8 * i + turn] = Put(8 * i + turn, 'a' + i, 12, 12, turn, 1);
                placed[8 * i + 4 + turn] = Put(8 * i + 4 + turn, 'A' + i, turn % 2 == 0 ? 40 : 20, turn < 2 ? 40 : 20, turn, 1);
            }
        }
        kinds[10] = Roof('z', 1, 1, 'm');
        placed[40] = Put(40, 'z', 11, 11, 0, 1);
        uint[] world = World(2, 3f, 1f, [Block(0, 0, Storey(Filled(100), Room(8, 8, 8, 8)), Storey(Unset()))], kinds, Objects(placed));
        return Windows(step, [world], [Set(Slab('m', 0.5f))], Ask(0, 0f, -64f, 0.25f, 256), Ask(0, 0f, -18f, 0.25f, 72), Ask(0, 38f, -44f, 0.25f, 16),
            Ask(0, 41f, -39f, 0.25f, 64), Ask(0, 23.25f, -30f, 0.25f, 32));
    }

    /// <summary>A higher ceiling without a roof, a room under the top plane, and ranges at and past the last one with steps of a centimetre.</summary>
    private static TileCommand Heights(uint step)
    {
        uint[] upper = Filled(500, At(12, 11, 420), At(41, 41, 2000), At(40, 40, 2000), At(41, 40, 2000), At(40, 41, 2000));
        uint[] two = World(2, 3f, 1f, [Block(0, 0, Storey(Filled(100), Room(10, 10, 2, 2), Room(40, 40, 1, 1)),
            Storey(upper, Room(20, 20, 2, 2)))], Kinds(), None());
        uint[] Top(float planeHeight) => World(1, planeHeight, 1f,
            [Block(0, 0, Storey(Filled(0, At(40, 40, -200), At(41, 40, 100)), Room(10, 10, 2, 2), Room(40, 40, 1, 1)))], Kinds(), None());
        return Windows(step, [two, Top(653.35f), Top(653.36f), Top(3000f)], [Set()], Ask(0, 0f, -64f, 0.25f, 256), Ask(0, 0f, -14f, 0.25f, 60));
    }

    /// <summary>One room near zero, one far away and one so far that a float cannot count the cells. The edges lie on the cell lattice.</summary>
    private static TileCommand Metres(uint step)
    {
        uint[] Sized(float tileSize) => World(2, 3f, tileSize,
            [
                Block(0, 0, Storey(Filled(100), Room(9, 11, 5, 3)), Storey(Unset())),
                Block(3001, -2003, Storey(Filled(200), Room(7, 9, 3, 5)), Storey(Unset())),
                Block(500000, -500000, Storey(Filled(300), Room(3, 5, 41, 31)), Storey(Unset())),
            ], Kinds(Roof('a', 3, 2, 'm', 0f), Roof('b', 3, 2, 'x', 0f)),
            Objects(Put(1, 'a', 9, 11, 1, 1), Put(2, 'b', 9, 11, 0, 1)), Objects(Put(3, 'a', 192071, -128183, 0, 1),
                Put(4, 'b', 192071, -128183, 1, 1)), None());
        return Windows(step, [Sized(1f), Sized(1.2f), Sized(0.3f), Sized(2.5f)], [Set(Slab('m', 0.5f))],
            Ask(0, 0f, -48f, 0.25f, 192), Ask(0, 16.8f, -16.8f, 0.24f, 70), Ask(0, 192060f, 128170f, 0.25f, 100), Ask(0, 230400f, 153760f, 0.24f, 500),
            Ask(0, 57600f, 38400f, 0.15f, 700), Ask(0, 480150f, 320400f, 0.25f, 400), Ask(0, 1.1f, -40.3f, 0.7f, 60),
            Ask(0, 38399992f, 38399900f, 0.24f, 500), Ask(0, 9599998f, 9599990f, 0.15f, 200));
    }

    /// <summary>Objects with equal ids in two regions, whose order is that of the document, and keys that resolve to nothing or to a record with another id.</summary>
    private static TileCommand Orders(uint step)
    {
        uint[] own = Block(0, 0, Storey(Filled(100), Room(62, 10, 2, 2), Room(62, 20, 1, 1)), Storey(Unset()));
        uint[] east = Block(1, 0, Storey(Filled(200), Room(0, 10, 2, 2), Room(5, 20, 1, 1)), Storey(Unset()));
        Kind[] kinds = Kinds(Roof('a', 1, 1, 'm') with { Id = 'A' }, Roof('b', 1, 1, 'm') with { Id = 'a' }, Edge('w', Wall),
            Roof('x', 1, 1, 'y') with { Id = 'X' });
        uint[] ownObjects = Objects(Put(5, 'a', 62, 10, 0, 1), Put(5, 'b', 63, 10, 0, 1), Put(-3, 'a', 63, 11, 0, 1), Put(6, 'w', 62, 20),
            Put(8, 'x', 62, 11, 0, 1));
        uint[] eastObjects = Objects(Put(5, 'b', 64, 10, 0, 1), Put(4, NullKey, 65, 10, 0, 1), Put(4, EmptyKey, 65, 10, 0, 1), Put(4, 'A', 65, 10, 0, 1),
            Put(6, 'w', 69, 20), Put(5, 'a', 65, 11, 0, 1), Put(8, 'x', 64, 11, 0, 1));
        return Windows(step,
            [World(2, 3f, 1f, [east, own], kinds, eastObjects, ownObjects), World(2, 3f, 1f, [own, east], kinds, ownObjects, eastObjects)],
            [Set(Slab('m', 0.5f))], Ask(0, 32f, -64f, 0.25f, 256), Ask(0, 63.5f, -12f, 0.25f, 8));
    }

    /// <summary>Rooms with a corner contact, over the borders around the origin and on the upper plane, and seeds that find none.</summary>
    private static TileCommand Fills(uint step)
    {
        uint[] none = Unset();
        uint[] world = Document(2, 1f,
            Block(0, 0, Storey(none, Room(10, 10, 4, 2), Room(10, 12, 2, 2), Room(14, 12, 2, 2), Room(0, 0, 2, 3)), Storey(none, Room(10, 10, 1, 1))),
            Block(-1, 0, Storey(none, Room(61, 0, 3, 1)), Storey(none)), Block(0, -1, Storey(none, Room(1, 60, 1, 4)), Storey(none)),
            Block(-1, -1, Storey(none, Room(61, 63, 1, 1)), Storey(none)));
        return Seeds(step, [world], Seed(10, 10, 0), Seed(11, 13, 0), Seed(15, 13, 0), Seed(1, 1, 0), Seed(-3, -1, 0), Seed(10, 10, 1),
            Seed(30, 30, 0), Seed(12, 12, 0),
            Seed(10, 11, 1), Seed(10, 10, 2), Seed(10, 10, -1), Seed(500, 500, 0), Seed(500, 500, 2));
    }

    /// <summary>A room of exactly the cap, one tile more on each side, and far more than the cap from a corner and from the middle.</summary>
    private static TileCommand Caps(uint step)
    {
        uint[] full = Plane(Unset(), Unset(), Unset(), Unset(), Unset(), Filled(Indoors)), none = Unset();
        uint[][] worlds =
        [
            Document(1, 1f, Block(0, 0, full)), Document(1, 1f, Block(0, 0, full), Block(1, 0, Storey(none, Room(0, 63, 1, 1)))),
            Document(1, 1f, Block(0, 0, full), Block(-1, 0, Storey(none, Room(63, 0, 1, 1)))),
            Document(1, 1f, Block(0, 0, full), Block(0, 1, Storey(none, Room(30, 0, 1, 1)))),
            Document(1, 1f, Block(0, 0, full), Block(0, -1, Storey(none, Room(30, 63, 1, 1)))),
            Document(1, 1f, Block(0, 0, full), Block(1, 0, full), Block(0, 1, full), Block(1, 1, full)),
        ];
        return Seeds(step, worlds, Seed(0, 0, 0), Seed(63, 63, 0), Seed(64, 60, 0));
    }

    /// <summary>A room that ends with the world on all sides, and layers that are short or missing, in reach of the room and out of it.</summary>
    private static TileCommand Edges(uint step)
    {
        uint[] none = Unset(), five = Layer(5 * 64, 0);
        uint[] Short(uint[] settings) => Plane(none, none, none, none, none, settings);
        uint[] band = Storey(none, Room(0, 4, 64, 2));
        return Seeds(step,
            [
                Document(2, 1f, Block(3, 3, band, band)), Document(2, 1f, Block(3, 3, band, band), Block(4, 3, Short(five), Short(Layer(6 * 64, 0)))),
                Document(2, 1f, Block(3, 3, band, band), Block(2, 3, Short(five), band)), Document(2, 1f, Block(3, 3, band, band), Block(4, 3, band)),
                Document(2, 1f, Block(3, 3, band, band), Block(3, 4, Short(five), Short(five))), Document(2, 1f, Block(3, 3, Short(five), band)),
            ],
            Seed(200, 197, 0), Seed(200, 196, 1), Seed(200, 200, 0), Seed(260, 197, 0));
    }

    /// <summary>Rooms on the last tile at each end of each axis. No region stands at the opposite end, so the managed walk finds nothing past them either.</summary>
    private static TileCommand Ends(uint step)
    {
        uint[] none = Unset();
        uint[][] worlds =
        [
            Document(1, 1f, Block(Last, 0, Storey(none, Room(60, 5, 4, 2)))), Document(1, 1f, Block(Least, 0, Storey(none, Room(0, 5, 4, 2)))),
            Document(1, 1f, Block(0, Last, Storey(none, Room(5, 60, 2, 4)))), Document(1, 1f, Block(0, Least, Storey(none, Room(5, 0, 2, 4)))),
        ];
        return Seeds(step, worlds, Seed(int.MaxValue, 5, 0), Seed(int.MinValue, 5, 0), Seed(5, int.MaxValue, 0), Seed(5, int.MinValue, 0));
    }

    private static uint[] Flat(uint[] heights, params uint[][][] rooms) => World(1, 3f, 1f, [Block(0, 0, Storey(heights, rooms))], Kinds(), None());

    /// <summary>One plane with its heights and its rooms.</summary>
    private static uint[] Storey(uint[] heights, params uint[][][] rooms) =>
        Plane(heights, Unset(), Unset(), Unset(), Unset(), rooms.Length == 0 ? Unset() : Filled(0, Flattened(rooms)));

    /// <summary>The indoor tiles of a rectangle, by their place in the region.</summary>
    private static uint[][] Room(int x, int z, int width, int height)
    {
        var tiles = new uint[width * height][];
        for (int i = 0; i < tiles.Length; i++) tiles[i] = At(x + i % width, z + i / width, Indoors);
        return tiles;
    }

    private static uint[][] Flattened(uint[][][] rooms)
    {
        int count = 0, next = 0;
        for (int i = 0; i < rooms.Length; i++) count += rooms[i].Length;
        var tiles = new uint[count][];
        for (int i = 0; i < rooms.Length; i++)
            for (int tile = 0; tile < rooms[i].Length; tile++) tiles[next++] = rooms[i][tile];
        return tiles;
    }

    /// <summary>A world of the placement steps, with the objects of each region, then the other three values of each kind.</summary>
    private static uint[] World(int planeCount, float planeHeight, float tileSize, uint[][] regions, Kind[] kinds, params uint[][] objects)
    {
        var rows = new uint[kinds.Length][];
        var others = new uint[kinds.Length][];
        for (int i = 0; i < kinds.Length; i++)
        {
            rows[i] = Words(kinds[i].Row);
            others[i] = [Word(kinds[i].Collision), Word(kinds[i].Id), Word(kinds[i].Mesh)];
        }
        return Join([Word(planeCount), Bits(planeHeight), Bits(tileSize), Word(regions.Length)], Join(regions), MapOracle.Counted(rows), Join(objects),
            Join(others));
    }

    private static Kind Roof(int key, int sizeX, int sizeZ, int mesh, float yaw = 0f) => new(Row(key, sizeX, sizeZ, yaw, roof: true), 0, key, mesh);

    private static Kind[] Kinds(params Kind[] kinds) => kinds;

    private static Kind Edge(int key, int collision) => new(Row(key, 1, 1, 0f), collision, key, NullKey);

    private static uint[] Set(params uint[][] shapes) => MapOracle.Counted(shapes);

    private static uint[] Named(int key, uint[][] positions, uint[] indices) => Join([Word(key)], GeometryOracle.Shape(positions, indices));

    /// <summary>A flat square of one metre around the anchor.</summary>
    private static uint[] Slab(int key, float height) => Named(key,
        [GeometryOracle.At(-0.5f, height, -0.5f), GeometryOracle.At(0.5f, height, -0.5f), GeometryOracle.At(-0.5f, height, 0.5f),
            GeometryOracle.At(0.5f, height, 0.5f)],
        Join(GeometryOracle.Face(0, 1, 2), GeometryOracle.Face(1, 3, 2)));

    private static uint[] Ask(int set, float x, float z, float cellMetres, int cells) => [Word(set), Bits(x), Bits(z), Bits(cellMetres), Word(cells)];

    private static uint[] Seed(int x, int z, int plane) => [Word(x), Word(z), Word(plane)];

    private static TileCommand Windows(uint step, uint[][] worlds, uint[][] sets, params uint[][] windows) =>
        TileOracleInput.Cover(step, Payload(CollectInteriors, worlds, Join([Word(sets.Length)], Join(sets), Join(windows))));

    private static TileCommand Seeds(uint step, uint[][] worlds, params uint[][] seeds) =>
        TileOracleInput.Cover(step, Payload(FillInterior, worlds, Join(seeds)));

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        Channel[] answers = Read(input);
        var rows = new List<TileRow>();
        for (int i = 0; i < answers.Length; i++)
        {
            TileRow[] frame = WaterChannelOracle.Frame(answers[i]);
            for (int row = 0; row < frame.Length; row++) rows.Add(frame[row]);
        }
        return rows.ToArray();
    }

    /// <summary>All rows of every answer, world by world and query by query.</summary>
    internal static Channel[] Read(in TileCommand input) => input.Word(0) switch
    {
        CollectInteriors => Collected(input),
        FillInterior => Spread(input),
        _ => throw new InvalidOperationException(),
    };

    private static Channel[] Collected(in TileCommand input)
    {
        int at = 1;
        var worlds = new TileWorldInteriors[Next(input, ref at)];
        var meshes = new Meshes[worlds.Length];
        var tileSizes = new float[worlds.Length];
        for (int i = 0; i < worlds.Length; i++)
        {
            Scene scene = ReadScene(input, ref at);
            tileSizes[i] = scene.World.Heights.TileSize;
            meshes[i] = new();
            worlds[i] = new(Live(scene), Catalogs(input, ref at, scene.Archetypes), meshes[i]);
        }
        var sets = new Shape[Next(input, ref at)][];
        for (int i = 0; i < sets.Length; i++) sets[i] = ReadShapes(input, ref at);
        int queries = at;
        var answers = new List<Channel>();
        for (int i = 0; i < worlds.Length; i++)
            for (at = queries; at * sizeof(uint) < input.Payload.Length;)
            {
                meshes[i].Current = sets[Next(input, ref at)];
                var least = new Vector2(Real(input, ref at), Real(input, ref at));
                var window = new InteriorWindow(least, Real(input, ref at), Next(input, ref at));
                answers.Add(Rows(TileWorldInteriors.CellSizeFor(tileSizes[i]), worlds[i].Collect(window), worlds[i].LastIssues));
            }
        return answers.ToArray();
    }

    private static TileWorldDocument Live(Scene scene)
    {
        World world = scene.World.Heights;
        var live = new TileWorldDocument { PlaneCount = world.PlaneCount, PlaneHeight = world.PlaneHeight, TileSize = world.TileSize };
        for (int i = 0; i < world.Regions.Length; i++)
        {
            Region from = world.Regions[i];
            TileRegion region = live.GetOrCreateRegion(new RegionCoord(from.Coord.Rx, from.Coord.Rz));
            for (int plane = 0; plane < from.Planes.Length; plane++)
            {
                region.Plane(plane).Heights = from.Planes[plane].Heights is { } heights ? new(heights) : null;
                region.Plane(plane).Settings = Bytes(scene.World.Planes[i][plane].Settings) is { } settings ? new(settings) : null;
            }
            for (int slot = 0; slot < scene.Objects[i].Length; slot++)
            {
                Placed placed = scene.Objects[i][slot];
                region.Objects.Add(new TileObject
                {
                    Id = placed.Id, ArchetypeId = Text(placed.Key)!, X = placed.X, Z = placed.Z, Plane = placed.Plane, Rotation = placed.Rotation,
                });
            }
        }
        return live;
    }

    private static TileWorldCatalogs Catalogs(in TileCommand input, ref int at, Archetype[] archetypes)
    {
        var rows = new TileCatalogRows.Archetype[archetypes.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            Archetype from = archetypes[i];
            rows[i] = new(Text(from.Key)!, "interiors", false, new TileObjectArchetype
            {
                SizeX = from.SizeX, SizeZ = from.SizeZ, YawOffsetDegrees = from.YawOffset, IsRoof = from.Roof,
                CollisionKind = (TileCollisionKind)Next(input, ref at), Id = Text(Next(input, ref at))!, MeshRef = Text(Next(input, ref at))!,
            });
        }
        return TileWorldCatalogs.FromRows(new(new TileCatalogRows.Material[0], rows));
    }

    private static Shape[] ReadShapes(in TileCommand input, ref int at)
    {
        var shapes = new Shape[Next(input, ref at)];
        for (int i = 0; i < shapes.Length; i++)
        {
            string key = Text(Next(input, ref at))!;
            Vector3[] positions = GeometryOracle.ReadPoints(input, ref at);
            var indices = new int[Next(input, ref at)];
            for (int index = 0; index < indices.Length; index++) indices[index] = Next(input, ref at);
            shapes[i] = new(key, positions, indices);
        }
        return shapes;
    }

    private static byte[]? Bytes(int[]? values)
    {
        if (values is null) return null;
        var bytes = new byte[values.Length];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)values[i];
        return bytes;
    }

    private static string? Text(int key) => key switch
    {
        NullKey => null,
        EmptyKey => "",
        _ => new string(new[] { (char)key }),
    };

    private static Channel Rows(float cellMetres, InteriorSourceResult cut, IReadOnlyList<TileWorldIssue> issues)
    {
        var rooms = new TileRow[cut.Volumes.Count][];
        var roofs = new List<TileRow[]>();
        for (int i = 0; i < rooms.Length; i++)
        {
            InteriorVolume room = cut.Volumes[i];
            rooms[i] = RoomRow(room);
            for (int roof = 0; roof < room.Roofs.Count; roof++) roofs.Add(RoofRow(room.Roofs[roof]));
        }
        var findings = new TileRow[issues.Count][];
        for (int i = 0; i < findings.Length; i++) findings[i] = FindingRow(issues[i]);
        return new([TileRow.Float(100, cellMetres), TileRow.Float(101, cut.Encoding.BaseY), TileRow.Float(102, cut.Encoding.StepY)],
            [rooms, roofs.ToArray(), findings]);
    }

    private static TileRow[] RoomRow(InteriorVolume room)
    {
        Vector2 southwest = room.Outline[0], southeast = room.Outline[1], northeast = room.Outline[2], northwest = room.Outline[3];
        return
        [
            TileRow.Float(103, southwest.X), TileRow.Float(104, southwest.Y), TileRow.Float(105, southeast.X), TileRow.Float(106, southeast.Y),
            TileRow.Float(107, northeast.X), TileRow.Float(108, northeast.Y), TileRow.Float(109, northwest.X), TileRow.Float(110, northwest.Y),
            TileRow.Float(111, room.FloorY), TileRow.Float(112, room.CeilingY), Count(113, room.Roofs.Count),
        ];
    }

    private static TileRow[] RoofRow(InteriorRoof roof)
    {
        Matrix4x4 m = roof.LocalToWorld;
        return
        [
            TileRow.Float(114, m.M11), TileRow.Float(115, m.M12), TileRow.Float(116, m.M13), TileRow.Float(117, m.M14),
            TileRow.Float(118, m.M21), TileRow.Float(119, m.M22), TileRow.Float(120, m.M23), TileRow.Float(121, m.M24),
            TileRow.Float(122, m.M31), TileRow.Float(123, m.M32), TileRow.Float(124, m.M33), TileRow.Float(125, m.M34),
            TileRow.Float(126, m.M41), TileRow.Float(127, m.M42), TileRow.Float(128, m.M43), TileRow.Float(129, m.M44),
            Count(130, roof.Samples.Points.Count),
        ];
    }

    /// <summary>The object comes out of the start of the message, because an issue has no field for it: "key #id at (".</summary>
    private static TileRow[] FindingRow(TileWorldIssue issue)
    {
        string? key = null;
        long id = 0;
        if (issue.Tile.HasValue)
        {
            int hash = issue.Message.IndexOf(" #", StringComparison.Ordinal), end = issue.Message.IndexOf(" at (", StringComparison.Ordinal);
            key = issue.Message.Substring(0, hash);
            id = long.Parse(issue.Message.Substring(hash + 2, end - hash - 2), CultureInfo.InvariantCulture);
        }
        TileCoord tile = issue.Tile.GetValueOrDefault();
        return
        [
            TileRow.String(131, TileFieldType.RawUtf16LE, issue.Code), new(132, TileFieldType.I64, (ulong)id),
            TileRow.String(133, TileFieldType.RawUtf16LE, key), Whole(134, tile.X), Whole(135, tile.Z), Whole(136, tile.Plane),
        ];
    }

    private static Channel[] Spread(in TileCommand input)
    {
        int queries = 1;
        Cells[] worlds = CellsOracle.Worlds(input, ref queries);
        int count = (input.Payload.Length / sizeof(uint) - queries) / SeedWords;
        var answers = new Channel[worlds.Length * count];
        for (int i = 0; i < answers.Length; i++)
        {
            Cells world = worlds[i / count];
            int at = queries + SeedWords * (i % count), x = Next(input, ref at), z = Next(input, ref at), plane = Next(input, ref at);
            answers[i] = FillRows(InteriorFillOracle.Rebuild(Rooms(world), world.Heights.PlaneCount, x, z, plane), plane);
        }
        return answers;
    }

    private static InteriorFillOracle.Rooms[] Rooms(Cells world)
    {
        var rooms = new InteriorFillOracle.Rooms[world.Planes.Length];
        for (int i = 0; i < rooms.Length; i++)
        {
            var settings = new byte[world.Planes[i].Length][];
            for (int plane = 0; plane < settings.Length; plane++) settings[plane] = Bytes(world.Planes[i][plane].Settings)!;
            rooms[i] = new(world.Heights.Regions[i].Coord.Rx, world.Heights.Regions[i].Coord.Rz, settings);
        }
        return rooms;
    }

    /// <summary>The tiles as runs along x. A stopped fill gives the reason of the native refusal and its region.</summary>
    private static Channel FillRows(InteriorFillOracle.Fill fill, int plane)
    {
        uint reason = fill.Stopped == InteriorFillOracle.Stop.None ? 0
            : fill.Stopped == InteriorFillOracle.Stop.DocumentPlane ? AbsentPlane : ManagedOnlyInputs;
        var runs = new List<TileRow[]>();
        for (int i = 0; i < fill.Tiles.Length;)
        {
            int length = 1;
            while (i + length < fill.Tiles.Length && fill.Tiles[i + length].Z == fill.Tiles[i].Z &&
                fill.Tiles[i + length].X == fill.Tiles[i].X + length) length++;
            runs.Add([Whole(150, fill.Tiles[i].X), Whole(151, fill.Tiles[i].Z), Count(152, length)]);
            i += length;
        }
        return new(
        [
            new(140, TileFieldType.U32, reason), Whole(141, fill.Rx), Whole(142, fill.Rz), Whole(143, plane), Count(144, fill.Tiles.Length),
            Whole(145, fill.X), Whole(146, fill.Z), Whole(147, fill.Width), Whole(148, fill.Height),
            new(149, TileFieldType.Bool, fill.Truncated ? 1u : 0u),
        ], [runs.ToArray()]);
    }

    private static TileRow Count(uint id, int value) => new(id, TileFieldType.U32, (uint)value);

    private static TileRow Whole(uint id, int value) => new(id, TileFieldType.I32, (uint)value);
}
