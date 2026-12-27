using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Valid patches of varied shape with all nine record types.</summary>
internal static class MapPatchRichInputs
{
    // Small pools, so that each sort key decides between entries that are equal before it.
    private static readonly string[] Surfaces = ["ground", "g", "g\uE000", "g\U00010000"];
    private static readonly string[] Slots = ["0", "1", "-1", "9223372036854775807", "-9223372036854775808"];
    private static readonly string[] Coordinates =
        ["-3", "-1", "0", "1", "2", "6", "-9223372036854775808", "9223372036854775807"];
    private static readonly string[] Denominators = ["1", "2", "3", "64"];
    private static readonly string[] Anchors = ["a", "b", "\uE000", "\U00010000"];
    private static readonly string[] Names =
        ["a", "b", "ab", "z", "A", "\u00e9", "\uE000", "\U00010000", "\uFFFF", "q", @"<&>'\""\\\/", "\uD7FF"];
    private static readonly string[] Floats =
    [
        "-0.0", "0", "1e-46", "1e-45", "3.4028235e38", "0.1", "1E2", "-1.5e-7", "16777217", "123456789.125", "1e15",
        "1e16", "1e-5", "0.0001", "8.5e-39",
    ];
    private static readonly string[] Types =
        ["seam", "chain", "strip", "portal", "opening", "link", "space", "prism", "footprint"];

    internal static byte[] Valid(uint seed) => Patch(new Dice(seed)).Serialize();

    internal static byte[] DamagedMembers(uint seed)
    {
        var roll = new Dice(seed);
        JsonTree patch = Patch(roll);
        int count = 1 + roll.Below(3);
        for (int i = 0; i < count; ++i) MapJsonDamage.Member(patch, roll, "records");
        return patch.Serialize();
    }

    internal static byte[] DamagedBytes(int kind, uint seed)
    {
        var roll = new Dice(seed);
        byte[] bytes = Patch(roll).Serialize();
        int count = 1 + roll.Below(3);
        for (int i = 0; i < count; ++i) bytes = MapJsonDamage.Bytes(bytes, roll, kind);
        return bytes;
    }

    private static JsonTree Patch(Dice roll)
    {
        bool strip = roll.Below(8) == 0;
        int width = strip ? 64 : 1 + roll.Below(6);
        int depth = strip ? 1 : 1 + roll.Below(6);
        int minX = roll.Below(65 - width);
        int minZ = roll.Below(65 - depth);
        byte[] heights = new byte[(width + 1) * (depth + 1) * 4];
        for (int i = 0; i < heights.Length; ++i) heights[i] = (byte)roll.Below(256);
        byte[] cells = new byte[width * depth * 8];
        for (int i = 0; i < cells.Length; i += 8)
        {
            for (int j = 0; j < 4; ++j) cells[i + j] = (byte)roll.Below(256);
            cells[i + 4] = (byte)roll.Below(4);
            cells[i + 5] = (byte)roll.Below(4);
            cells[i + 6] = (byte)roll.Below(32);
            cells[i + 7] = (byte)roll.Below(3);
        }
        bool[] present = new bool[width * depth];
        byte[] presence = new byte[(width * depth + 63) / 64 * 8];
        for (int i = 0; i < present.Length; ++i)
        {
            present[i] = roll.Below(2) == 0;
            if (present[i]) presence[i / 8] |= (byte)(1 << (i % 8));
        }
        JsonTree dependencies = Dependencies(roll, width, depth);
        JsonTree subdivisions = Subdivisions(roll, width, depth, present);
        var ids = Names.ToList();
        roll.Shuffle(ids);
        int count = roll.Below(6);
        ids.RemoveRange(count, ids.Count - count);
        JsonTree[] records = ids.Select(id => Record(roll, id)).ToArray();
        return JsonTree.Object(
            ("key", JsonTree.Object(("surfaceId", JsonTree.Text("ground")), ("slotX", JsonTree.Text("0")), ("slotZ", JsonTree.Text("0")))),
            ("cellMinX", JsonTree.Number(minX)),
            ("cellMinZ", JsonTree.Number(minZ)),
            ("width", JsonTree.Number(width)),
            ("depth", JsonTree.Number(depth)),
            ("heights", JsonTree.Text(Convert.ToBase64String(heights))),
            ("cells", JsonTree.Text(Convert.ToBase64String(cells))),
            ("presence", JsonTree.Text(Convert.ToBase64String(presence))),
            ("cornerDependencies", dependencies),
            ("edgeSubdivisions", subdivisions),
            ("records", JsonTree.Array(records)));
    }

    private static JsonTree List(Dice roll, int least, int most, Func<JsonTree> make)
    {
        int count = least + roll.Below(most - least + 1);
        var items = new List<JsonTree>(count);
        for (int i = 0; i < count; ++i) items.Add(make());
        return JsonTree.Array(items);
    }

    private static JsonTree Maybe(Dice roll, Func<JsonTree> make) => roll.Below(5) < 3 ? make() : JsonTree.Raw("null");
    private static JsonTree Word(Dice roll, string[] pool) => JsonTree.Text(roll.Pick(pool));
    private static JsonTree Key(Dice roll) =>
        JsonTree.Object(("surfaceId", Word(roll, Surfaces)), ("slotX", Word(roll, Slots)), ("slotZ", Word(roll, Slots)));
    private static JsonTree Address(Dice roll) =>
        JsonTree.Object(("x", Word(roll, Coordinates)), ("z", Word(roll, Coordinates)), ("d", JsonTree.Raw(roll.Pick(Denominators))));
    private static JsonTree Vertex(Dice roll) => JsonTree.Object(("surfaceId", Word(roll, Surfaces)), ("address", Address(roll)));
    private static JsonTree Ref(Dice roll) => JsonTree.Object(("id", Word(roll, Anchors)), ("anchor", Key(roll)));
    private static JsonTree OptionalRef(Dice roll) => Maybe(roll, () => Ref(roll));
    private static JsonTree Refs(Dice roll) => List(roll, 0, 5, () => Ref(roll));
    private static JsonTree Boundaries(Dice roll) =>
        List(roll, 0, 5, () => JsonTree.Object(("record", Ref(roll)), ("side", JsonTree.Number(roll.Below(2)))));
    private static JsonTree Edge(Dice roll) => JsonTree.Object(("patch", Key(roll)), ("from", Vertex(roll)), ("to", Vertex(roll)));

    private static JsonTree SlotCells(Dice roll)
    {
        int count = 1 + roll.Below(4);
        var cells = new List<JsonTree>(count);
        long cell = 0;
        for (int i = 0; i < count; ++i)
        {
            cell += 1 + roll.Below(1023);
            cells.Add(JsonTree.Number(cell - 1));
        }
        return JsonTree.Array(cells);
    }

    private static JsonTree Bound(Dice roll) => JsonTree.Object(
        ("kind", JsonTree.Number(roll.Below(5))),
        ("surfaceId", Maybe(roll, () => Word(roll, Surfaces))),
        ("opening", OptionalRef(roll)));

    private static JsonTree Unit(int numerator, int denominator) =>
        JsonTree.Object(("numerator", JsonTree.Number(numerator)), ("denominator", JsonTree.Number(denominator)));

    private static JsonTree Water(Dice roll)
    {
        int numerator = roll.Below(2) == 0 ? 1 : 3;
        int denominator = 1 + roll.Below(2);
        return JsonTree.Object(
            ("frame", JsonTree.Object(("cellUnitMetres", Unit(numerator, denominator)), ("heightUnitMetres", Unit(1, 100)),
                ("rowDirection", Word(roll, ["PositiveZ", "NegativeZ"])), ("datum", JsonTree.Text("WorldY0")))),
            ("rects", List(roll, 0, 2, () => JsonTree.Object(("minX", Word(roll, Slots)), ("minZ", JsonTree.Text("0")),
                ("maxX", JsonTree.Text("1")), ("maxZ", Word(roll, Slots))))),
            ("rings", List(roll, 0, 2, () => JsonTree.Object(("vertices", List(roll, 0, 3, () => Address(roll)))))));
    }

    private static (string, JsonTree)[] RecordMembers(Dice roll, string type) => type switch
    {
        "seam" => [("first", Edge(roll)), ("second", Edge(roll)),
            ("pairs", List(roll, 0, 6, () => JsonTree.Object(("first", Vertex(roll)), ("second", Vertex(roll)))))],
        "chain" => [("kind", JsonTree.Number(roll.Below(2))), ("sourcePatch", Maybe(roll, () => Key(roll))),
            ("vertices", List(roll, 2, 5, () => JsonTree.Object(("vertex", Vertex(roll)),
                ("heightUnits", Maybe(roll, () => JsonTree.Raw(roll.Pick(["0", "-2147483648", "2147483647"])))))))],
        "strip" => [("lowerChain", Ref(roll)), ("upperChain", Ref(roll)), ("facing", JsonTree.Number(roll.Below(3))),
            ("materialId", JsonTree.Number(roll.Below(2) == 0 ? 0 : 65535))],
        "portal" => [("fromSpace", Ref(roll)), ("toSpace", Ref(roll)), ("interval", List(roll, 0, 5, () => Vertex(roll))),
            ("bandBottom", Ref(roll)), ("bandTop", OptionalRef(roll))],
        "opening" => [("patch", Key(roll)), ("slotCells", SlotCells(roll))],
        "link" => [("upperSpace", Ref(roll)), ("lowerSpace", Ref(roll)), ("openings", Refs(roll)), ("portals", Refs(roll)),
            ("geometryOwners", Refs(roll))],
        "space" => [("kind", JsonTree.Number(roll.Below(3))), ("parent", OptionalRef(roll)), ("aliasOf", OptionalRef(roll)),
            ("domainTags", List(roll, 0, 4, () => Word(roll, Names))), ("walls", Boundaries(roll)),
            ("portals", Boundaries(roll)), ("links", Refs(roll))],
        "prism" => [("payloadVersion", JsonTree.Number(1)), ("space", Ref(roll)), ("parent", Ref(roll)),
            ("instanceId", Maybe(roll, () => Word(roll, Names))), ("storeyId", Word(roll, Names)), ("footprint", Water(roll)),
            ("lowerY", JsonTree.Raw(roll.Pick(Floats))), ("upperY", JsonTree.Raw(roll.Pick(Floats)))],
        _ => [("space", Ref(roll)), ("lattice", Key(roll)), ("slotCells", SlotCells(roll)), ("lower", Bound(roll)),
            ("upper", Bound(roll))],
    };

    private static JsonTree Record(Dice roll, string id)
    {
        string type = roll.Pick(Types);
        var members = new List<(string, JsonTree)> { ("type", JsonTree.Text(type)), ("id", JsonTree.Text(id)) };
        members.AddRange(RecordMembers(roll, type));
        return JsonTree.Object(members.ToArray());
    }

    private static JsonTree Dependencies(Dice roll, int width, int depth)
    {
        var corners = new List<(int X, int Z)>();
        for (int x = 0; x <= width; ++x)
            for (int z = 0; z <= depth; ++z) corners.Add((x, z));
        return JsonTree.Array(Some(roll, corners).Select(corner => JsonTree.Object(
            ("cornerX", JsonTree.Number(corner.X)), ("cornerZ", JsonTree.Number(corner.Z)),
            ("owner", JsonTree.Object(("patch", Key(roll)), ("address", Address(roll)))))).ToArray());
    }

    private static JsonTree Subdivisions(Dice roll, int width, int depth, bool[] present)
    {
        bool At(int x, int z) => present[z * width + x];
        var sides = new List<(int X, int Z, int Edge)>();
        for (int x = 0; x < width; ++x)
            for (int z = 0; z < depth; ++z)
            {
                if (!At(x, z)) continue;
                bool[] open =
                [
                    z == 0 || !At(x, z - 1), x + 1 == width || !At(x + 1, z),
                    z + 1 == depth || !At(x, z + 1), x == 0 || !At(x - 1, z),
                ];
                for (int edge = 0; edge < 4; ++edge)
                    if (open[edge]) sides.Add((x, z, edge));
            }
        return JsonTree.Array(Some(roll, sides).Select(side => JsonTree.Object(
            ("cellX", JsonTree.Number(side.X)), ("cellZ", JsonTree.Number(side.Z)), ("edge", JsonTree.Number(side.Edge)),
            ("segments", JsonTree.Number(2 + roll.Below(63))))).ToArray());
    }

    private static List<T> Some<T>(Dice roll, List<T> values)
    {
        roll.Shuffle(values);
        int count = roll.Below(Math.Min(6, values.Count) + 1);
        values.RemoveRange(count, values.Count - count);
        return values;
    }
}
