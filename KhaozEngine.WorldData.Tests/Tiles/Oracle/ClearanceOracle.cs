using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.ClearanceRulesCases;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.GeometryOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>The clearance report steps, and the identifiers that the frozen TileWorldClearance.Check puts into its messages alone.</summary>
internal static class ClearanceOracle
{
    internal const uint First = 22500;
    private const string Pair = "\u00e9\ud83d\ude00", High = "\ud800", Low = "\udc00", Private = "\ue000", Hiragana = "\u3042";

    internal static TileCommand[] Cases() =>
    [
        Acquisitions(22500), Geometry(22501), RuleTexts(22502), PieceTexts(22503), Objects(22504), Failures(22505),
        Case(22506, Near(0, true)), Case(22507, Near(0, true), Near(0, false)),
        Case(22508, Near(2, true)), Case(22509, Near(2, true), Near(0, true)),
    ];

    private static TileCommand Acquisitions(uint step) => Case(step, Flat(
        [Of("a", "a", "s"), Of("b", "b", "s"), Of("c", "c", "s"), Of("d", "d", "s"), Of("o", "o", "o")], [Rule("near", ["s"], ["o"])],
        [
            Refused("a", ClearanceRulesOracle.Missing), Refused("b", ClearanceRulesOracle.NullSuccess),
            Refused("c", ClearanceRulesOracle.ArgumentFailure), Mesh("d", Dot(0f, 0.5f, 0f)), Mesh("o", Slab(1f, 0f, 2f)),
        ],
        Put(1, 'a', 0, 0), Put(2, 'b', 0, 0), Put(3, 'c', 0, 0), Put(4, 'd', 0, 0), Put(5, 'o', 0, 0)));

    private static TileCommand Geometry(uint step)
    {
        uint[][] corners = [At(0f, 0f, 0f), At(1f, 0f, 0f), At(0f, 0f, 1f)];
        return Case(step, Flat(
            [Of("a", "a", "s"), Of("b", "b", "s"), Of("c", "c", "s"), Of("d", "d", "s"), Of("o", "o", "o")], [Rule("near", ["s"], ["o"])],
            [
                Mesh("a", Shape(corners, [0, 1, 2, 0])), Mesh("b", Shape(corners, new uint[0])),
                Mesh("c", Shape([corners[0], At(1f, 0f, float.PositiveInfinity), At(0f, float.NaN, 1f)], Face(0, 1, 2))),
                Mesh("d", Shape(corners, Faces(Face(0, 1, 2), Face(0, 3, -1)))),
                Mesh("o", Dots(At(0f, 0f, 0f), At(4194304.5f, 0f, 0f))),
            ],
            Put(1, 'a', 0, 0), Put(2, 'b', 0, 0), Put(3, 'c', 0, 0), Put(4, 'd', 0, 0), Put(5, 'o', 0, 0)));
    }

    private static TileCommand RuleTexts(uint step) => Case(step, Flat([Of("o", "o", "o")],
        [Rule(Pair, ["y", High], ["o"]), Rule(Low, ["z"], ["q", Hiragana, "p"])], new uint[0][], Put(1, 'o', 0, 0)));

    private static TileCommand PieceTexts(uint step) => Case(step, Flat(
        [
            Texts('a', "", "k"), Texts('b', High, "K"), Texts('c', Private, "k "), Texts('d', "d", null), Texts('e', "e", ""),
            Texts('f', "f", " \u3000"), Texts('g', "\u00e9", Low), Of("o", "o", "o"),
        ],
        [Rule("near", ["s"], ["o"])],
        [
            Refused("k", ClearanceRulesOracle.Missing), Refused("K", ClearanceRulesOracle.NullSuccess),
            Refused("k ", ClearanceRulesOracle.ArgumentFailure), Refused(Low, ClearanceRulesOracle.Missing),
        ],
        Put(1, 'a', 0, 0), Put(2, 'b', 0, 0), Put(3, 'c', 0, 0), Put(4, 'd', 0, 0), Put(5, 'e', 0, 0), Put(6, 'f', 0, 0), Put(7, 'g', 0, 0)));

    private static TileCommand Objects(uint step) => Case(step, World(Document(2, 1f, Block(0, 0, Bare(Unset()), Bare(Unset()))), 1f, null,
        [Texts('\u00e9', "s", "s"), Of("o", "o", "o") with { Key = '\u3042' }], [Rule("near", ["s"], ["o"])],
        [Mesh("s", Dot(0f, 0.5f, 0f)), Mesh("o", Slab(2f, 0f, 10f))],
        [Put(7, '\u3042', 63, -2), Put(-3, '\u00e9', 64, -1, plane: 1)]));

    private static TileCommand Failures(uint step)
    {
        uint[] torn = Document(2, 1f, Block(0, 0, Bare(Unset()), Bare(Unset())), Block(1, 0, Bare(Layer(1, 0)), Bare(Unset())));
        return Case(step, Near(2, false), World(torn, 1f, null, Kinds(), [Rule("near", ["s"], ["o"])], Sources(true),
            [Put(1, 's', 0, 0)], [Put(3, 's', 0, 1), Put(2, 'o', 65, 0)]));
    }

    /// <summary>A dot s1 on this plane of two, with or without its mesh, over a slab o2 on plane 0.</summary>
    private static uint[] Near(int plane, bool loaded) => World(Document(2, 1f, Block(0, 0, Bare(Unset()), Bare(Unset()))), 1f, null,
        Kinds(), [Rule("near", ["s"], ["o"])], Sources(loaded), [Put(1, 's', 0, 0, plane: plane), Put(2, 'o', 0, 0)]);

    private static Piece[] Kinds() => [Of("s", "s", "s"), Of("o", "o", "o")];

    private static uint[][] Sources(bool loaded) =>
        [loaded ? Mesh("s", Dot(0f, 0.5f, 0f)) : Refused("s", ClearanceRulesOracle.Missing), Mesh("o", Slab(1f, 0f, 2f))];

    private static uint[] Flat(Piece[] pieces, uint[][] rules, uint[][] sources, params Thing[] things) =>
        World(Document(1, 1f, Block(0, 0, Bare(Unset()))), 1f, null, pieces, rules, sources, things);

    private static Piece Texts(char key, string id, string? mesh) => new(key, id, mesh, ["s"]);

    private static TileCommand Case(uint step, params uint[][] worlds) => Command(step, ClearanceRulesOracle.ReportOperation, worlds);

    internal static TileRow[] Evaluate(in TileCommand input) => ClearanceRulesOracle.Evaluate(input);

    /// <summary>The tags that the message of a rule issue lists.</summary>
    internal static void AddTags(List<TileRow> rows, string[] tags)
    {
        rows.Add(new(24, TileFieldType.U32, (uint)tags.Length));
        for (int i = 0; i < tags.Length; i++) rows.Add(TileRow.String(25, TileFieldType.RawUtf16LE, tags[i]));
    }

    /// <summary>How many other meshes Check asked for before the one of this piece, or nothing for a blank reference.</summary>
    internal static void AddResource(List<TileRow> rows, PlanOracle.Kind[] pieces, int[] order, int at)
    {
        string? mesh = pieces[order[at]].MeshRef;
        int ordinal = 0;
        for (int i = 0; i < at && pieces[order[i]].MeshRef != mesh; i++)
        {
            string? asked = pieces[order[i]].MeshRef;
            bool repeated = string.IsNullOrWhiteSpace(asked);
            for (int earlier = 0; earlier < i; earlier++) repeated |= pieces[order[earlier]].MeshRef == asked;
            if (!repeated) ordinal++;
        }
        rows.Add(new(26, TileFieldType.U32, (uint)ordinal, Present: !string.IsNullOrWhiteSpace(mesh)));
    }

    /// <summary>The keys of both objects and the tile of the obstacle, which the message of an overlap gives.</summary>
    internal static void AddObjects(List<TileRow> rows, PlacementOracle.Placed subject, PlacementOracle.Placed obstacle)
    {
        rows.Add(TileRow.String(27, TileFieldType.RawUtf16LE, new string(new[] { (char)subject.Key })));
        rows.Add(TileRow.String(28, TileFieldType.RawUtf16LE, new string(new[] { (char)obstacle.Key })));
        rows.Add(new(29, TileFieldType.I32, (uint)obstacle.X));
        rows.Add(new(30, TileFieldType.I32, (uint)obstacle.Z));
        rows.Add(new(31, TileFieldType.I32, (uint)obstacle.Plane));
    }
}
