using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>A question to the shape or to the frame. "range" and "locate" take two whole numbers from Cell and Parent.</summary>
internal readonly record struct MapGroundQuery(string Kind, int Cell, int Parent, MapExactValue X, MapExactValue Z);

internal readonly record struct MapGroundDirectedCase(string Name, MapGroundCase Input, MapGroundQuery[] Queries);

/// <summary>Single cases that a reader can follow: one for each refusal and each border of the sources.</summary>
internal static class MapGroundDirected
{
    internal static MapGroundCase Flat(int width, int depth)
    {
        var made = new MapGroundCase
        {
            Width = width,
            Depth = depth,
            Heights = new int[(width + 1) * (depth + 1)],
            Cells = new byte[width * depth * 8],
            Presence = new ulong[(width * depth + 63) / 64],
        };
        for (int i = 0; i < width * depth; i++)
        {
            Cell(made, i, 1, 2);
            made.Presence[i / 64] |= 1UL << (i % 64);
        }
        return made;
    }

    private static void Cell(MapGroundCase made, int index, int underlay, int overlay, int cut = 0, int rotation = 0,
        int flags = 0, int topology = 0)
    {
        Span<byte> cell = made.Cells.AsSpan(index * 8, 8);
        BinaryPrimitives.WriteUInt16LittleEndian(cell, (ushort)underlay);
        BinaryPrimitives.WriteUInt16LittleEndian(cell[2..], (ushort)overlay);
        cell[4] = (byte)cut;
        cell[5] = (byte)rotation;
        cell[6] = (byte)flags;
        cell[7] = (byte)topology;
    }

    private static MapGroundCase Slope(int width, int depth)
    {
        var made = Flat(width, depth);
        for (int z = 0; z <= depth; z++)
            for (int x = 0; x <= width; x++)
                made.Heights[z * (width + 1) + x] = x * 100 + z * 30 + x * z * 7;
        return made;
    }

    private static MapGroundCase With(this MapGroundCase made, Action<MapGroundCase> change)
    {
        change(made);
        return made;
    }

    private static MapGroundCase Legacy(MapGroundCase made) => made.With(c => (c.Policy, c.Rows) = (1, 1));

    internal static List<MapGroundDirectedCase> Cases()
    {
        var rows = new List<MapGroundDirectedCase>();
        void Add(string name, MapGroundCase input, params MapGroundQuery[] queries) => rows.Add(new(name, input, queries));

        Add("flat-floor-rows-up", Flat(2, 2));
        Add("flat-floor-rows-down", Flat(2, 2).With(c => c.Rows = 1));
        Add("flat-ceiling-rows-up", Flat(2, 2).With(c => c.Role = 1));
        Add("flat-ceiling-rows-down", Flat(2, 2).With(c => (c.Role, c.Rows) = (1, 1)));
        Add("slope-auto-split", Slope(3, 2));
        Add("slope-tie-split", Flat(1, 1).With(c => c.Heights = [0, 50, 50, 0]));
        for (int cut = 1; cut <= 3; cut++)
            for (int rotation = 0; rotation < 4; rotation++)
            {
                var (shape, turn) = (cut, rotation);
                Add(string.Create(CultureInfo.InvariantCulture, $"cut-{shape}-rotation-{turn}"),
                    Slope(1, 1).With(c => Cell(c, 0, 3, 4, shape, turn)));
            }
        Add("cut-without-overlay-is-full", Slope(1, 1).With(c => Cell(c, 0, 3, 0, 2, 1)));
        Add("forced-south-west-split", Slope(1, 1).With(c => Cell(c, 0, 3, 4, topology: 1)));
        Add("forced-north-west-split", Slope(1, 1).With(c => Cell(c, 0, 3, 4, topology: 2)));
        Add("absent-cell", Slope(2, 1).With(c => c.Presence[0] = 2));
        Add("no-present-cell", Slope(2, 1).With(c => c.Presence[0] = 0));
        Add("feather", Slope(1, 1).With(c => Cell(c, 0, 3, 4, flags: 16)));
        Add("masked-cell", Slope(3, 3).With(c => { c.Mask = new ulong[64]; c.Mask[1] = 2; }));
        Add("legacy-floats", Legacy(Slope(2, 2)));
        // Heights that binary32 cannot hold and that cancel in a fan centre, so the float places of the old ground
        // differ from the exact ones.
        Add("legacy-fan", Legacy(Slope(1, 1)).With(c =>
        {
            c.Heights = [3, 33554434, 0, -50331651];
            Cell(c, 0, 3, 4, 3, 2);
            c.Edges.Add(new(0, 0, 1, 3));
        }));
        Add("legacy-fallback-no-draw", Legacy(Slope(2, 1)).With(c => Cell(c, 1, 3, 4, flags: 8)));
        Add("legacy-fallback-underlay-zero", Legacy(Slope(2, 1)).With(c => Cell(c, 0, 0, 4)));
        Add("legacy-logical-keeps-fallback", Legacy(Slope(2, 1)).With(c => { Cell(c, 0, 0, 4); c.Logical = true; }));
        Add("one-edge-in-two", Slope(1, 1).With(c => c.Edges.Add(new(0, 0, 0, 2))));
        Add("four-edges-in-64", Slope(1, 1).With(c => { for (int e = 0; e < 4; e++) c.Edges.Add(new(0, 0, e, 64)); }));
        Add("fan-on-ceiling", Slope(1, 1).With(c => { (c.Role, c.Rows) = (1, 1); c.Edges.Add(new(0, 0, 2, 3)); }));
        Add("halves-meet-inserted-points", Slope(1, 1).With(c => { Cell(c, 0, 3, 4, 2, 0); c.Edges.Add(new(0, 0, 0, 4)); }));
        Add("shared-middle-of-two-cuts", Slope(2, 1).With(c => { Cell(c, 0, 3, 4, 2, 3); Cell(c, 1, 3, 4, 2, 0); }));

        Add("paint-priority-misplaced", Flat(1, 1).With(c => c.Priority = -2));
        Add("surface-id-mismatch", Flat(1, 1).With(c => c.Id = "other"));
        Add("surface-id-before-role", Flat(1, 1).With(c => (c.Id, c.Role) = ("other", 3)));
        Add("role-unsupported", Flat(1, 1).With(c => c.Role = 3));
        Add("policy-unsupported", Flat(1, 1).With(c => c.Policy = 2));
        Add("legacy-needs-imported-frame", Legacy(Flat(1, 1)).With(c => c.Rows = 0));
        Add("native-refuses-no-draw", Flat(2, 2).With(c => Cell(c, 3, 1, 2, flags: 8)));
        Add("forced-topology-conflict", Flat(1, 1).With(c => Cell(c, 0, 1, 2, 1, 0, topology: 2)));
        Add("face-budget", Flat(2, 1).With(c => c.MaxFaces = 3));
        Add("face-budget-at-limit", Flat(2, 1).With(c => c.MaxFaces = 4));
        Add("paint-override", Flat(1, 1).With(c => (c.Role, c.Priority) = (2, 5)));
        Add("paint-override-over-budget", Flat(1, 1).With(c => (c.Role, c.MaxFaces) = (2, 1)));
        Add("rows-unsupported", Flat(1, 1).With(c => c.Rows = 2));
        Add("datum-unsupported", Flat(1, 1).With(c => c.Datum = 1));
        Add("cell-unit-unset", Flat(1, 1).With(c => (c.CellTop, c.CellBottom) = (0, 0)));
        Add("height-unit-unset", Flat(1, 1).With(c => (c.HeightTop, c.HeightBottom) = (0, 0)));

        Add("priority-before-surface-id", Flat(1, 1).With(c => (c.Id, c.Priority) = ("other", 1)));
        Add("role-before-policy", Flat(1, 1).With(c => (c.Role, c.Policy) = (3, 2)));
        Add("no-draw-before-topology", Flat(1, 1).With(c => Cell(c, 0, 1, 2, 1, 0, 8, 2)));
        Add("first-bad-cell-in-row-order", Flat(2, 2).With(c => { Cell(c, 1, 1, 2, flags: 8); Cell(c, 2, 1, 2, flags: 8); }));
        Add("legacy-frame-before-cells", Legacy(Flat(1, 1)).With(c => { c.Rows = 0; Cell(c, 0, 1, 2, 1, 0, topology: 2); }));
        Add("unit-before-rows", Flat(1, 1).With(c => (c.CellTop, c.CellBottom, c.Rows) = (0, 0, 2)));
        Add("rows-before-datum", Flat(1, 1).With(c => (c.Rows, c.Datum) = (2, 1)));
        Add("face-budget-before-overflow", Flat(1, 1).With(c => (c.SlotX, c.MaxFaces) = (long.MaxValue, 1)));
        Add("paint-override-before-overflow", Flat(1, 1).With(c => (c.SlotX, c.Role) = (long.MaxValue, 2)));

        Add("overflow-corner-slot", Flat(1, 1).With(c => c.SlotX = long.MaxValue));
        Add("overflow-cell-unit", Flat(1, 1).With(c => { c.SlotX = 1L << 27; c.CellTop = int.MaxValue; }));
        // Only the far corner reaches 2^63, which does not fit before the sign turns.
        Add("overflow-turned-z-at-two-to-the-63",
            Flat(1, 1).With(c => (c.SlotZ, c.MinZ, c.Rows, c.CellTop) = ((1L << 56) - 1, 63, 1, 2)));
        Add("turned-z-below-two-to-the-63", Flat(1, 1).With(c => (c.SlotZ, c.Rows, c.CellTop) = ((1L << 56) - 1, 1, 2)));
        Add("overflow-legacy-anchor-x", Legacy(Flat(1, 1)).With(c => c.SlotX = 1L << 57));
        Add("overflow-legacy-anchor-z", Legacy(Flat(1, 1)).With(c => c.SlotZ = 1L << 57));
        // No cell is present, so only the anchor can refuse.
        Add("overflow-legacy-anchor-x-of-an-empty-patch",
            Legacy(Flat(1, 1)).With(c => (c.SlotX, c.Presence[0]) = (1L << 57, 0)));
        Add("overflow-legacy-anchor-z-of-an-empty-patch",
            Legacy(Flat(1, 1)).With(c => (c.SlotZ, c.Presence[0]) = (-(1L << 57), 0)));
        Add("overflow-anchor-x-of-an-empty-patch", Flat(1, 1).With(c => (c.SlotX, c.Presence[0]) = (1L << 57, 0)));
        Add("overflow-anchor-z-of-an-empty-patch", Flat(1, 1).With(c => (c.SlotZ, c.Presence[0]) = (1L << 57, 0)));
        Add("normal-without-area", Flat(1, 1).With(c => (c.CellBottom, c.Rows) = (int.MaxValue, 1)));

        AddPointCases(Add);
        AddFrameCases(Add);
        AddLegacyCases(Add);
        return rows;
    }

    private static MapGroundQuery At(MapExactValue x, MapExactValue z) => new("at", 0, 0, x, z);
    private static MapGroundQuery InCell(int cell, MapExactValue x, MapExactValue z) => new("cell", cell, 0, x, z);
    private static MapGroundQuery Child(int cell, int parent, MapExactValue x, MapExactValue z) => new("child", cell, parent, x, z);
    private static MapGroundQuery Meets(MapExactValue low, MapExactValue high) => new("meets", 0, 0, low, high);

    private static MapGroundQuery Ask(string kind, MapExactValue x, MapExactValue z, int cell = 0, int parent = 0) =>
        new(kind, cell, parent, x, z);

    private delegate void Adder(string name, MapGroundCase input, params MapGroundQuery[] queries);

    /// <summary>One row for each choice among the faces: the cell, the side of the inside test, the child.</summary>
    private static void AddPointCases(Adder add)
    {
        MapExactValue zero = new(0, 1), half = new(1, 2), quarter = new(1, 4), one = new(1, 1), two = new(2, 1);
        MapExactValue tiny = new(1, 1L << 62), beside = new(1, 1L << 40);
        add("points-across-two-columns", Slope(2, 1), At(half, quarter), At(one, half), At(new(3, 2), quarter));
        add("points-across-two-rows", Slope(1, 2), At(half, one), At(quarter, one));
        add("points-on-a-corner-of-four-cells", Slope(2, 2), At(one, one));
        add("points-on-the-diagonal", Slope(1, 1), At(half, half));
        add("points-on-the-south-side", Slope(1, 1), At(half, zero));
        add("points-on-the-east-side", Slope(1, 1), At(one, half));
        add("points-on-the-west-side", Slope(1, 1), At(zero, half));
        add("points-on-the-north-side", Slope(1, 1), At(half, one));
        add("points-on-a-ceiling", Slope(1, 1).With(c => c.Role = 1), At(half, quarter), At(half, half), At(half, zero));
        add("points-with-rows-down", Slope(2, 2).With(c => c.Rows = 1), At(half, quarter.Negate()), At(one, half.Negate()),
            At(half, one.Negate()), At(one, one.Negate()));
        add("points-left-of-zero", Slope(1, 1).With(c => c.SlotX = -1), At(new(-127, 2), half), At(new(-64, 1), half),
            At(new(-63, 1), half));
        add("points-on-a-corner-without-the-first-cell", Slope(2, 2).With(c => c.Presence[0] &= ~1UL), At(one, one));
        add("points-outside", Slope(2, 1), At(new(9, 4), half), At(quarter.Negate(), half), At(half, two));
        add("points-beside-a-diagonal", Slope(1, 1), At(half.Add(beside), half), At(half.Subtract(beside), half),
            At(half, half.Add(beside)));
        add("points-height-overflow", Flat(1, 1).With(c => c.Heights = [0, 1, 0, 1]), At(tiny, half), At(quarter, half),
            InCell(0, tiny, half));
        add("child-of-a-whole-parent-at-an-overflow", Flat(1, 1).With(c => c.Heights = [0, 1, 0, 1]), Child(0, 0, tiny, zero));
        add("child-of-a-fan-at-an-overflow",
            Flat(1, 1).With(c => { c.Heights = [0, 1, 0, 1]; c.Edges.Add(new(0, 0, 3, 2)); }), Child(0, 1, tiny, half));
        add("faces-of-one-cell", Slope(2, 1), InCell(0, half, half), InCell(1, one, half), InCell(0, one, half),
            InCell(2, half, half), InCell(1, half, half));
        var fans = Slope(1, 1).With(c => { c.Edges.Add(new(0, 0, 0, 4)); c.Edges.Add(new(0, 0, 1, 3)); });
        add("child-at-a-fan-centre", fans, Child(0, 0, new(1, 3), new(1, 3)));
        add("child-that-no-face-holds", fans, Child(0, 0, two, two));
        add("child-of-each-parent", fans, Child(0, 0, new(7, 8), new(1, 8)), Child(0, 1, new(1, 8), new(7, 8)),
            Child(0, 2, half, half), Child(1, 0, half, half));
        add("band-at-the-highest-vertex", Slope(1, 1), Meets(new(137, 100), two));
        add("band-at-the-lowest-vertex", Slope(1, 1), Meets(one.Negate(), zero));
        add("band-beyond-the-vertices", Slope(1, 1), Meets(two, new(3, 1)), Meets(two.Negate(), one.Negate()));
    }

    /// <summary>One row for each check and each border of the frame functions.</summary>
    private static void AddFrameCases(Adder add)
    {
        MapExactValue zero = new(0, 1), half = new(1, 2), one = new(1, 1), two = new(2, 1);
        var unit = Flat(1, 1);
        var down = Flat(1, 1).With(c => c.Rows = 1);
        add("address-at-the-finest-step", unit, Ask("address", new(1, 64), one));
        add("address-finer-than-the-step", unit, Ask("address", new(1, 65), one));
        add("address-with-a-shared-denominator", unit, Ask("address", new(3, 32), new(5, 64)));
        add("address-with-rows-down", down, Ask("address", new(7, 2), new(-9, 4)));
        add("rect-of-the-first-and-last-cell", unit, Ask("rect", zero, zero), Ask("rect", zero, zero, 4095));
        add("rect-with-rows-down", down, Ask("rect", zero, zero, 65));
        add("rect-below-the-first-cell", unit, Ask("rect", zero, zero, -1));
        add("rect-past-the-last-cell", unit, Ask("rect", zero, zero, 4096));
        add("rect-without-a-surface-id", Flat(1, 1).With(c => c.Id = ""), Ask("rect", zero, zero));
        add("rect-cell-before-frame", Flat(1, 1).With(c => c.Rows = 2), Ask("rect", zero, zero, -1));
        add("rect-slot-overflow-before-frame", Flat(1, 1).With(c => (c.SlotX, c.Rows) = (long.MaxValue, 2)), Ask("rect", zero, zero));
        add("rect-at-the-last-lattice-cell", Flat(1, 1).With(c => c.SlotX = long.MaxValue / 64), Ask("rect", zero, zero, 62),
            Ask("rect", zero, zero, 63));
        add("range-of-a-box", unit, Ask("range", half, half, 2, 1));
        add("range-with-rows-down", down, Ask("range", half, half, 2, 1));
        add("range-without-width", unit, Ask("range", two, half, 2, 1));
        add("range-without-depth", unit, Ask("range", half, one, 2, 1));
        add("range-with-crossed-x", unit, Ask("range", new(5, 2), half, 2, 1));
        add("range-with-crossed-z", unit, Ask("range", half, new(5, 2), 2, 1));
        add("cell-under-left-of-zero", unit, Ask("under", half.Negate(), new(-3, 2)));
        add("cell-under-with-rows-down", down, Ask("under", half, half));
        add("location-left-of-zero", unit, Ask("locate", new(-5, 4), new(7, 4), -2, 1));
        add("location-with-rows-down", down, Ask("locate", new(5, 4), new(7, 4), 1, -2));
    }

    /// <summary>One row for each check of the old tile height.</summary>
    private static void AddLegacyCases(Adder add)
    {
        MapExactValue half = new(1, 2), quarter = new(1, 4), one = new(1, 1), two = new(2, 1);
        MapGroundQuery inside = Ask("legacy", quarter, half.Negate());
        MapGroundCase Tile() => Legacy(Slope(2, 1));
        add("legacy-height", Tile(), inside, Ask("legacy", new(7, 4), quarter.Negate()));
        add("legacy-other-surface", Tile().With(c => c.Id = "other"), inside);
        add("legacy-native-policy", Tile().With(c => c.Policy = 0), inside);
        add("legacy-rows-up", Tile().With(c => c.Rows = 0), inside);
        add("legacy-other-cell-unit", Tile().With(c => c.CellTop = 2), inside);
        add("legacy-other-height-unit", Tile().With(c => c.HeightBottom = 1), inside);
        add("legacy-other-datum", Tile().With(c => c.Datum = 1), inside);
        add("legacy-left-of-the-patch", Tile(), Ask("legacy", quarter.Negate(), half.Negate()));
        add("legacy-right-of-the-patch", Tile(), Ask("legacy", two, half.Negate()));
        add("legacy-before-the-patch", Tile(), Ask("legacy", quarter, quarter));
        add("legacy-after-the-patch", Tile(), Ask("legacy", quarter, one.Negate().Subtract(quarter)));
        add("legacy-at-the-highest-height", Tile().With(c => Array.Fill(c.Heights, short.MaxValue)), inside);
        add("legacy-at-the-lowest-height", Tile().With(c => Array.Fill(c.Heights, short.MinValue)), inside);
        foreach (var (name, at) in new[] { ("south-west", 0), ("south-east", 1), ("north-west", 3), ("north-east", 4) })
            add("legacy-height-above-at-the-" + name, Tile().With(c => c.Heights[at] = short.MaxValue + 1), inside);
        add("legacy-height-below", Tile().With(c => c.Heights[0] = short.MinValue - 1), inside);
    }

    internal static string Surface(MapGroundCase c) => string.Create(CultureInfo.InvariantCulture,
        $"{c.Id} {c.CellTop} {c.CellBottom} {c.HeightTop} {c.HeightBottom} {c.Rows} {c.Datum} {c.Role} {c.Policy} {c.Priority}");

    internal static string Request(MapGroundCase c) => string.Create(CultureInfo.InvariantCulture,
        $"{c.MaxFaces} {(c.Logical ? 1 : 0)} {c.SlotX} {c.SlotZ} {(c.Mask is null ? "all" : string.Join('.', c.Mask.Select(w => w.ToString("x", CultureInfo.InvariantCulture))))}");

    internal static string Text(MapGroundQuery[] queries) => queries.Length == 0 ? "-" : string.Join(';',
        queries.Select(q => string.Create(CultureInfo.InvariantCulture, $"{q.Kind}:{q.Cell}:{q.Parent}@{q.X},{q.Z}")));

    /// <summary>The reply to the case and then to each of its queries.</summary>
    internal static string Result(MapGroundDirectedCase row, MapGroundWords words)
    {
        string reply = MapGroundTraceRow.Evaluate(row.Input, words);
        MapGroundShape? shape = null;
        MapGroundPointTrace? trace = null;
        foreach (MapGroundQuery query in row.Queries)
        {
            if (query.Kind is "at" or "cell" or "child" or "meets")
            {
                shape ??= MapGroundTraceRow.Compile(row.Input);
                trace ??= new MapGroundPointTrace(shape);
                reply += "|" + query.Kind + "=" + Answer(shape, trace, query);
            }
            else
            {
                reply += "|" + query.Kind + "=" + FrameAnswer(row.Input, query);
            }
        }
        return reply;
    }

    private static string FrameAnswer(MapGroundCase input, MapGroundQuery query)
    {
        try { return Frame(input, query); }
        catch (MapDocumentException error) { return MapGroundTraceRow.Refused(error); }
        catch (ArithmeticException) { return "overflow"; }
        catch (ArgumentException) { return "argument"; }
    }

    private static string Frame(MapGroundCase input, MapGroundQuery query)
    {
        var (kind, cell, parent, x, z) = query;
        MapLatticeFrame frame = input.Surface.Frame;
        var point = new MapExactXz(x, z);
        switch (kind)
        {
            case "address":
                MapLatticeAddress at = frame.AddressOf(x, z);
                return string.Create(CultureInfo.InvariantCulture, $"{at.X},{at.Z},{at.Denominator}");
            case "rect":
                return string.Join(',', MapLatticeRanges.CellRect(frame, new(input.Id, input.SlotX, input.SlotZ), cell)
                    .Select(c => $"{c.X},{c.Z}"));
            case "range":
                var box = MapLatticeRanges.CellRange(frame, point, new(new(cell, 1), new(parent, 1)));
                return string.Create(CultureInfo.InvariantCulture,
                    $"{box.MinX},{box.MinZ},{box.MaxXExclusive},{box.MaxZExclusive}");
            case "under":
                var (column, row) = MapSpaceGeometry.Cell(frame, point);
                return string.Create(CultureInfo.InvariantCulture, $"{column},{row}");
            case "locate":
                var grid = new MapFoliageSupportGrid(new("ground", frame, MapSurfaceRole.SupportFloor,
                    MapPresencePolicy.Native, null, null, ""), null);
                float worldX = x.ToSingle(), worldZ = z.ToSingle();
                var found = grid.Locate(worldX, worldZ);
                var (inX, inZ) = grid.LocalIn(worldX, worldZ, cell, parent);
                return string.Create(CultureInfo.InvariantCulture,
                    $"{found.Item1},{found.Item2},{Bits(found.Item3)},{Bits(found.Item4)},{Bits(inX)},{Bits(inZ)}");
            case "legacy":
                MapSurfacePatch patch = MapSurfacePatchCodec.Decode(input.Wire(), input.Key);
                return Bits(MapLegacyBilinear.HeightMetres(input.Surface, patch, point))
                    .ToString(CultureInfo.InvariantCulture);
            default:
                throw new ArgumentOutOfRangeException(nameof(query), kind, "kind");
        }
    }

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static string Answer(MapGroundShape shape, MapGroundPointTrace trace, MapGroundQuery query)
    {
        var (kind, cell, parent, x, z) = query;
        if (kind == "meets") return trace.Meets(x, z) ? "1" : "0";
        if (kind == "child")
        {
            var (found, chosen) = trace.Child(cell, (byte)parent, x, z);
            return found == 0 ? chosen.ToString(CultureInfo.InvariantCulture) : found == 1 ? "missing" : "overflow";
        }
        if (kind == "cell")
        {
            var holders = trace.Holders(cell, x, z);
            if (holders is null) return "overflow";
            return holders.Count == 0 ? "none" : string.Join(',', holders.Select(h => $"{h.Face}:{h.Height}"));
        }

        var (status, face, height) = trace.First(x, z);
        try
        {
            MapExactValue? direct = MapSurfaceCompiler.ExactHeight(shape.Surface, shape.Patch, x, z);
            if (status == 2 || (status == 0 ? direct != height : direct is not null))
                throw new InvalidOperationException("the face search disagrees with ExactHeight");
            return status == 0 ? $"{face}:{height}" : "none";
        }
        catch (MapDocumentException error) when (status == 2) { return MapGroundTraceRow.Refused(error); }
    }

    /// <summary>The refusal of a vertex that two producers place at different heights.</summary>
    internal static string SharedVertex()
    {
        var zero = new MapExactValue(0, 1);
        var expected = new MapExactPoint(new(3, 1), zero, new(5, 1));
        var vertex = new MapSurfaceVertex(MapLatticeAddress.Create(7, 9, 2), expected with { Y = new(1, 100) }, Vector3.Zero);
        try
        {
            MapSurfaceGeometryAdmission.RequireSharedVertexHeight(expected, vertex, new("ground", -1, 4));
            return "ok";
        }
        catch (MapDocumentException error) { return MapGroundTraceRow.Refused(error); }
    }
}
