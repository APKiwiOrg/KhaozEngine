using System;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.GeometryOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>The payloads of the clearance rule steps, and the words that the report steps share with them.</summary>
internal static class ClearanceRulesCases
{
    /// <summary>Ids from 0 for @ to 26 for Z. The last 24 of them that .NET sorts go to its heap, at the depth limit of its partitions.</summary>
    private const string Deep = "@ZBXDYFXHZJZLXNYPXRZTZVCEGIKMOQSUWXYXZZXYXZZXYXA";

    internal readonly record struct Piece(char Key, string Id, string? Mesh, string[] Tags, float Yaw = 0f, int SizeX = 1, int SizeZ = 1);

    internal readonly record struct Thing(uint[] Placed, string[]? Tags);

    internal static TileCommand[] All() =>
    [
        Sorts(22400), Ties(22401), Buckets(22402), Edges(22403), Planes(22404), Pieces(22405), Failures(22406), Turns(22407),
        Case(22408, Waived(null)), Case(22409, Waived(null), Waived(["w"])),
        Case(22410, Lone(1, Dot(0f, 0.5f, 0f))), Case(22411, Lone(1, Dot(0f, 0.5f, 0f)), Lone(2, Dot(0f, 0.5f, 0f))),
        Case(22412, Lone(2, Dot(0f, 0.5f, 0f))), Case(22413, Lone(2, Dot(0f, 0.5f, 0f)), Lone(2, null)),
    ];

    private static TileCommand Sorts(uint step) => Command(step, ClearanceRulesOracle.SortOperation,
        Ids(Letters("", '0')), Ids(Letters("21", '0')), Ids(Letters("11", '0')), Ids(Letters("221", '0')),
        Ids(Letters("0120120120120120", '0')), Ids(Letters("01201201201201201", '0')), Ids(Letters("20221010201102120", '0')), Ids(Letters(Deep, '@')),
        Join([8], Wide(int.MaxValue, -1), Wide(1, 0), Wide(0, 1), Wide(0, 0), Wide(-1, -1), Wide(int.MinValue, 0), Wide(-1, 0), Wide(1, 1)));

    private static TileCommand Ties(uint step)
    {
        long[] ids = Letters("lalqaqllaqqalqalqlaq", 'h');
        var things = new Thing[2 * ids.Length + 2];
        for (int i = 0; i < ids.Length; i++)
        {
            things[i] = Put((int)ids[i], 'a', i, 0);
            things[ids.Length + i] = Put((int)ids[i], 'd', i, 0);
        }
        things[^2] = Put(1, 'b', 10, 0);
        things[^1] = Put(9, 'c', 10, 0);
        return Case(step, World(Document(1, 1f, Block(0, 0, Bare(Unset()))), 1f, null,
            [Of("a", "dot", "m"), Of("b", "ramp", "n"), Of("c", "dot", "p"), Of("d", "ramp", "q")],
            [Rule("subjects", ["m"], ["n"]), Rule("obstacles", ["p"], ["q"])],
            [
                Mesh("dot", Dot(0.25f, 0.5f, 0.25f)),
                Mesh("ramp", Shape([At(-16f, 0f, -4f), At(16f, 4f, -4f), At(-16f, 0f, 4f), At(16f, 4f, 4f), At(0f, -4f, 0f)], Faces(Face(0, 1, 2), Face(1, 3, 2)))),
            ], things));
    }

    private static TileCommand Buckets(uint step)
    {
        const float far = 3e38f;
        uint[] flat = Document(1, 1f, Block(0, 0, Bare(Unset())));
        uint[][] rule = [Rule("near", ["s"], ["o"])];
        return Case(step,
            World(flat, 1f, null,
                [
                    Of("a", "a", "o"), Of("b", "b", "o"), Of("c", "c", "o"), Of("n", "n", "o"), Of("g", "g", "o"),
                    Of("p", "p", "s"), Of("r", "r", "s"), Of("w", "w", "s"), Of("f", "f", "s"),
                ],
                rule,
                [
                    Mesh("a", SolidOracle.Dots([At(-0.5f, -1f, 0f), At(16383.25f, -1f, 0f)], At(4f, 1f, 0f), At(16380f, 1f, 0f))),
                    Mesh("b", SolidOracle.Dots([At(-0.5f, -1f, 0f), At(16383.5f, -1f, 0f)], At(4f, 1f, 0f), At(16380f, 1f, 0f))),
                    Mesh("c", SolidOracle.Dots([At(-16383.5f, -1f, 0f), At(0.25f, -1f, 0f)], At(-4f, 1f, 0f), At(-16380f, 1f, 0f))),
                    Mesh("n", SolidOracle.Dots([At(-20f, -1f, -20f), At(20f, -1f, 20f)], At(0f, 1f, 0f))),
                    Mesh("g", SolidOracle.Dots([At(far, -1f, 0f)], At(far, 1f, 0f))),
                    Mesh("p", Dot(0f, 0.5f, 0f)),
                    Mesh("r", Dots(At(-5f, 0.5f, 0f), At(4f, 0.5f, 0f), At(-31f, 0.5f, -40f))),
                    Mesh("w", SolidOracle.Dots([At(-far, 0.5f, 0f), At(far, 0.5f, 0f)], At(0f, 0.5f, 0f))),
                    Mesh("f", Dot(far, 0f, 0f)),
                ],
                [
                    Put(30, 'a', 0, 0), Put(10, 'b', 0, 0), Put(20, 'c', -1, 0), Put(40, 'n', -31, 40), Put(50, 'g', 0, 0),
                    Put(1, 'p', 4, 0), Put(2, 'p', 16380, 0), Put(3, 'p', -5, 0), Put(4, 'p', -16381, 0),
                    Put(5, 'r', 0, 0), Put(6, 'w', 4, 0), Put(7, 'f', 0, 0),
                ]),
            World(Document(1, 1e38f, Block(0, 0, Bare(Unset()))), 1f, null,
                [Of("p", "p", "s") with { SizeX = 2, SizeZ = 2 }, Of("n", "n", "o") with { SizeX = 2, SizeZ = 2 }], rule,
                [Mesh("p", Dot(0f, 0.5f, 0f)), Mesh("n", Slab(1f, 0f, 1f))],
                [Put(1, 'p', -1, -1), Put(2, 'n', -1, -1), Put(3, 'p', 9, 0), Put(4, 'n', 9, 9)]));
    }

    private static TileCommand Edges(uint step)
    {
        float past = BitConverter.UInt32BitsToSingle(Bits(1f) + 1), under = BitConverter.UInt32BitsToSingle(Bits(0.25f) - 1);
        uint[][] dots =
        [
            Dot(-1f, 1f, 0f), Dot(1f, 1f, 0f), Dot(0f, 1f, -1f), Dot(0f, 1f, 1f),
            Dot(-past, 1f, 0f), Dot(past, 1f, 0f), Dot(0f, 1f, -past), Dot(0f, 1f, past),
        ];
        string[] names = ["a", "b", "c", "d", "e", "f", "g", "h"];
        var pieces = new Piece[dots.Length + 1];
        var sources = new uint[dots.Length + 1][];
        var things = new Thing[dots.Length + 1];
        for (int i = 0; i < dots.Length; i++)
        {
            pieces[i] = Of(names[i], names[i], "s");
            sources[i] = Mesh(names[i], dots[i]);
            things[i] = Put(i + 1, names[i][0], 0, 0);
        }
        pieces[^1] = Of("o", "o", "o");
        sources[^1] = Mesh("o", Slab(1f, 0f, 2f));
        things[^1] = Put(9, 'o', 0, 0);
        return Case(step, World(Document(1, 1f, Block(0, 0, Bare(Unset()))), 0.5f, null, pieces,
            [Rule("at", ["s"], ["o"], 0.25f), Rule("under", ["s"], ["o"], under)], sources, things));
    }

    private static TileCommand Planes(uint step) => Case(step, World(
        Document(3, 1f, Block(0, 0, Bare(Filled(125)), Bare(Unset()), Bare(Unset()))), 0.5f, null,
        [Of("o", "tower", "o"), Of("s", "dot", "s"), Of("b", "slab", "s", "o")], [Rule("near", ["s"], ["o"])],
        [Mesh("tower", Slab(2f, 0f, 10f)), Mesh("dot", Dot(0f, 0.5f, 0f)), Mesh("slab", Slab(1f, 0f, 1f))],
        [
            Put(1, 'o', 10, 10), Put(2, 's', 10, 10), Put(3, 's', 10, 10, plane: 1), Put(4, 's', 10, 10, plane: 2), Put(1, 's', 10, 10, plane: 1),
            Put(5, 'b', 11, 10, plane: 1), Put(5, 'b', 10, 10, plane: 1), Put(6, 'b', 10, 10, plane: 2),
        ]));

    private static TileCommand Pieces(uint step)
    {
        const string order = "klihgfedcbaj";
        var things = new Thing[order.Length];
        for (int i = 0; i < things.Length; i++) things[i] = Put(i + 1, order[i], 0, 0);
        return Case(step, World(Document(1, 1f, Block(0, 0, Bare(Unset()))), 1f, null,
            [
                Of("a", " ", "s"), Of("b", "none", "s"), Of("c", "null", "o"), Of("d", "bad", "s", "o"), Of("e", "torn", "o"),
                Of("f", "big", "s"), Of("g", "big", "o"), Of("h", "big", "s", "o"), Of("i", "big", "s"),
                Of("j", "dot", "s"), Of("k", "slab", "o"), Of("l", "none", "t"),
            ],
            [Rule("lost", ["y"], ["o"]), Rule("near", ["s"], ["o"]), Rule("gone", ["y"], ["z"])],
            [
                Refused("none", ClearanceRulesOracle.Missing), Refused("null", ClearanceRulesOracle.NullSuccess),
                Refused("bad", ClearanceRulesOracle.ArgumentFailure), Mesh("torn", Shape([At(0f, 0f, 0f)], Face(0, 0, 1))),
                Mesh("big", Dots(At(0f, 0.5f, 0f), At(4194304.5f, 0.5f, 0f))),
                Mesh("dot", Dot(0f, 0.25f, 0f)), Mesh("slab", Slab(1f, 0f, 2f)),
            ], things));
    }

    private static TileCommand Failures(uint step)
    {
        uint[] first = Block(0, 0, Bare(Filled(0)), Bare(Unset())), plain = Document(2, 1f, first);
        uint[] torn = Document(2, 1f, first, Block(1, 0, Bare(Layer(1, 0)), Bare(Unset())), Block(3, 0, Bare(Unset())));
        var none = new Thing[0];
        return Case(step,
            Failing(torn, [Put(1, 'o', 65, 0), Put(2, 's', 0, 0, plane: -1)], none, none),
            Failing(plain, [Put(2, 's', 0, 0, plane: 2), Put(1, 's', 0, 0, plane: 3), Put(3, 'o', 0, 0)]),
            Failing(plain, [Put(1, 's', 0, 0), Put(2, 'o', 0, 0), Put(3, 't', 0, 0), Put(4, 'u', 0, 0, plane: 2)]),
            Failing(torn, [Put(1, 'o', 65, 0)], none, none), Failing(torn, [Put(1, 's', 192, 0, plane: 1)], none, none));

        static uint[] Failing(uint[] document, params Thing[][] regions) => World(document, 1f, null,
            [Of("s", "dot", "s"), Of("o", "slab", "o"), Of("t", "dot", "t"), Of("u", "slab", "u")],
            [Rule("near", ["s"], ["o"]), Rule("late", ["t"], ["u"])],
            [Mesh("dot", Dot(0f, 0.5f, 0f)), Mesh("slab", Slab(1f, 0f, 2f))], regions);
    }

    /// <summary>Depths that come out equal in every form of the arithmetic.</summary>
    private static TileCommand Turns(uint step)
    {
        const float turned = -53.3690071105957f, back = 36.6309928894043f, second = 106.7380142211914f, secondOn = 16.738014221191406f;
        uint[] ground = Filled(40, At(6, 5, 130), At(7, 5, -20), At(5, 6, 15), At(6, 6, 75), At(7, 6, 210));
        return Case(step, World(Document(2, 1.3f, Block(-1, 0, Bare(Unset()), Bare(Unset())), Block(0, 0, Bare(ground), Bare(Unset()))), 0.5f, null,
            [
                new('p', "x", "beam", ["o"], turned, 2, 3), Of("q", "a", "s") with { Id = "x" }, Of("a", "a", "s") with { Yaw = second, SizeX = 3 },
                Of("b", "b", "s") with { Yaw = secondOn, SizeZ = 2 }, Of("c", "c", "s"), Of("d", "d", "s") with { Yaw = back },
            ],
            [Rule("near", ["s"], ["o"])],
            [
                Mesh("beam", Slab(3.5f, 3f, -2.5f, 1.5f)), Mesh("a", Dots(At(1.4f, 0.4f, -0.7f), At(0.9f, 0.3f, -1f))),
                Mesh("b", Dots(At(-1.5f, 0.3f, 0.1f), At(0.7f, 0.9f, -1.4f))), Mesh("c", Dots(At(-0.3f, 0.8f, 0.3f), At(-1.4f, 0f, 1.2f))),
                Mesh("d", Dots(At(-1.4f, 0.9f, -0.5f), At(-1.5f, 0.7f, 0.1f))),
            ],
            [Put(1, 'p', 5, 4), Put(2, 'a', 6, 5), Put(3, 'c', 6, 5, 2)],
            [Put(4, 'q', -2, 4), Put(5, 'b', 6, 5, 1), Put(6, 'c', -2, 5, 1), Put(7, 'c', -2, 5, -1), Put(8, 'd', -2, 5, -1)]));
    }

    private static uint[] Waived(string[]? tags) => World(Document(1, 1f, Block(0, 0, Bare(Unset()))), 1f, "w",
        [Of("s", "dot", "s"), Of("o", "slab", "o")], [Rule("near", ["s"], ["o"])],
        [Mesh("dot", Dot(0f, 0.5f, 0f)), Mesh("slab", Slab(1f, 0f, 2f))],
        [Put(1, 's', 0, 0) with { Tags = tags }, Put(2, 's', 1, 0), Put(3, 'o', 0, 0)]);

    /// <summary>An overlap, and an object on this plane whose rule has nothing on its other side.</summary>
    private static uint[] Lone(int plane, uint[]? mesh) => World(Document(2, 1f, Block(0, 0, Bare(Unset()), Bare(Unset()))), 1f, null,
        [Of("s", "dot", "s"), Of("o", "slab", "o"), Of("t", "lone", "t"), Of("u", "slab", "u")],
        [Rule("near", ["s"], ["o"]), Rule("late", ["t"], ["u"])],
        [
            Mesh("dot", Dot(0f, 0.5f, 0f)), Mesh("slab", Slab(1f, 0f, 2f)),
            mesh is null ? Refused("lone", ClearanceRulesOracle.Missing) : Mesh("lone", mesh),
        ],
        [Put(1, 's', 0, 0), Put(2, 'o', 0, 0), Put(3, 't', 0, 0, plane: plane)]);

    internal static Piece Of(string id, string mesh, params string[] tags) => new(id[0], id, mesh, tags);

    internal static Thing Put(int id, char key, int x, int z, int rotation = 0, int plane = 0) =>
        new(PlacementOracle.Put(id, key, x, z, rotation, plane), null);

    internal static uint[] Rule(string name, string[] subjects, string[] obstacles, float tolerance = 0f) =>
        Join(PlanOracle.Text(name), PlanOracle.Tags(subjects), PlanOracle.Tags(obstacles), [Bits(tolerance)]);

    internal static uint[] Mesh(string reference, uint[] shape) => Join(Refused(reference, ClearanceRulesOracle.Loaded), shape);

    internal static uint[] Refused(string reference, int outcome) => Join(PlanOracle.Text(reference), [Word(outcome)]);

    internal static uint[] Dots(params uint[][] dots) => SolidOracle.Dots(new uint[0][], dots);

    internal static uint[] Dot(float x, float y, float z) => Dots(At(x, y, z));

    /// <summary>A flat top over the lowest height, twice as wide and deep as these.</summary>
    private static uint[] Slab(float halfX, float halfZ, float lowest, float top) => Shape(
        [At(-halfX, top, -halfZ), At(halfX, top, -halfZ), At(-halfX, top, halfZ), At(halfX, top, halfZ), At(0f, lowest, 0f)],
        Faces(Face(0, 1, 2), Face(1, 3, 2)));

    internal static uint[] Slab(float half, float lowest, float top) => Slab(half, half, lowest, top);

    internal static uint[] World(uint[] document, float cellSize, string? waiver, Piece[] pieces, uint[][] rules, uint[][] sources,
        params Thing[][] regions)
    {
        var archetypes = new PlacementOracle.Archetype[pieces.Length];
        var kinds = new uint[pieces.Length][];
        for (int i = 0; i < pieces.Length; i++)
        {
            archetypes[i] = PlacementOracle.Row(pieces[i].Key, pieces[i].SizeX, pieces[i].SizeZ, pieces[i].Yaw);
            kinds[i] = Join(PlanOracle.Text(pieces[i].Id), PlanOracle.Text(pieces[i].Mesh), PlanOracle.Tags(pieces[i].Tags));
        }
        var placed = new uint[regions.Length][];
        var tags = new uint[regions.Length][];
        for (int region = 0; region < regions.Length; region++)
        {
            var objects = new uint[regions[region].Length][];
            var lists = new uint[objects.Length][];
            for (int i = 0; i < objects.Length; i++) (objects[i], lists[i]) = (regions[region][i].Placed, PlanOracle.Tags(regions[region][i].Tags));
            placed[region] = PlacementOracle.Objects(objects);
            tags[region] = Join(lists);
        }
        return Join(document, PlacementOracle.Rows(archetypes), Join(placed), [Bits(cellSize)], PlanOracle.Text(waiver), MapOracle.Counted(rules),
            Join(kinds), Join(tags), MapOracle.Counted(sources));
    }

    private static long[] Letters(string text, char zero)
    {
        var ids = new long[text.Length];
        for (int i = 0; i < ids.Length; i++) ids[i] = text[i] - zero;
        return ids;
    }

    private static uint[] Ids(long[] ids)
    {
        var words = new uint[ids.Length][];
        for (int i = 0; i < words.Length; i++) words[i] = Wide((int)(ids[i] >> 32), (int)ids[i]);
        return MapOracle.Counted(words);
    }

    private static uint[] Wide(int high, int low) => [Word(low), Word(high)];

    private static TileCommand Case(uint step, params uint[][] worlds) => Command(step, ClearanceRulesOracle.CheckOperation, worlds);

    internal static TileCommand Command(uint step, int operation, params uint[][] blocks) =>
        TileOracleInput.Clearance(step, Payload((uint)operation, blocks, new uint[0]));
}
