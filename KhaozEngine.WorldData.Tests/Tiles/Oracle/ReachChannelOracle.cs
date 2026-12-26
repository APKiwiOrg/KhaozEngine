using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.PlacementOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.WalkRowsOracle;
using Scene = KhaozEngine.Tests.WorldData.Tiles.Oracle.WalkRowsOracle.Scene;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen Walk channel rows from the frozen walk rows, and Reach channel rows from a scan of every resident region.</summary>
internal static class ReachChannelOracle
{
    internal const uint First = 23200, BuildWalk = 5, BuildReach = 6;
    internal const int QueryWords = 3, SurfaceFields = 27, SourceFields = 5;
    private const int Size = 64, AnchorX = 7, AnchorZ = 8, SizeX = 10, SizeZ = 11, MinX = 12, MaxX = 13, MinZ = 14, MaxZ = 15, LocalX = 16, LocalZ = 17, Cos = 23, Sin = 24, Valid = 26, FrozenValid = 12;

    /// <summary>The rows of one answer, each with its fields in declared order. Reach has no origin.</summary>
    internal readonly record struct Channel(TileRow[] Origin, TileRow[][] Rows);

    internal static TileCommand[] Cases()
    {
        uint[] low = Anchored(100), raised = Anchored(300), ground = Planed(0), upper = Planed(1), home = Ask(0, 0, 0);
        return
        [
            Slots(23200), Turned(23201), Wrapped(23202),
            Walk(23203, [low], home), Walk(23204, [low, raised], home),
            Edges(23205), Wide(23206), Long(23207), Stray(23208), Huge(23209), Shared(23210), Order(23211),
            Reach(23212, [ground], home), Reach(23213, [ground, upper], home),
            Endless(23214), Distant(23215), Ends(23216),
        ];
    }

    private static TileCommand Slots(uint step)
    {
        const int bridge = 0x6865;
        return Walk(step, [Join(
            Document(1, 1f, Block(0, 0, Bare(Filled(50, At(63, 5, 90), At(6, 5, -20)))), Block(1, 0, Bare(Filled(100, At(0, 5, 130))))),
            Rows(Row('p', 2, 1, 0f), Row(bridge, 1, 1, 0f, roof: true)),
            Objects(Put(11, bridge, 5, 5), Put(12, 'p', 62, 5), Put(13, bridge, 7, 9, 1)), Objects(Put(14, 'p', 70, 5)),
            List(Deck(1f, minX: -6f, maxX: 6f), Gap(), Deck(0.5f)), List(Deck(2f, minX: 1f, maxX: -1f), Deck(0.25f)))],
            Join(Ask(0, 0, 0), Ask(1, 0, 0)));
    }

    private static TileCommand Turned(uint step) => Walk(step, [Join(
        Document(1, 1.3f, Block(0, 0, Bare(Filled(50))), Block(1, -1, Bare(Filled(75, At(8, 62, 120))))), Rows(Row('a', 2, 3, 0f)),
        Objects(Put(1, 'a', 70, -3, 5), Put(2, 'a', 10, 20, -1)), Objects(Put(3, 'a', 90, -20, 5)), List(Deck(1.25f, minX: -2.5f)))],
        Join(Ask(0, 0, 0), Ask(1, -1, 0)));

    /// <summary>Two keys whose origins wrap to zero, one on each axis, with objects on two of three planes.</summary>
    private static TileCommand Wrapped(uint step)
    {
        const int wrapped = 1 << 26;
        uint[] flat = Bare(Unset());
        return Walk(step, [Join(
            Document(3, 1f, Block(wrapped, 0, flat, flat, flat), Block(0, 0, Bare(Filled(50, At(10, 10, 90), At(10, 20, 70))), flat, flat),
                Block(0, wrapped, flat, flat, flat)),
            Rows(Row('a', 1, 1, 0f)), Objects(Put(1, 'a', 10, 10, 0, 1), Put(2, 'a', 12, 10)), Objects(Put(3, 'a', 30, 30, 0, 1)),
            Objects(Put(4, 'a', 10, 20, 0, 1)), List(Deck(1f)))],
            Join(Ask(wrapped, 0, 1), Ask(0, wrapped, 1), Ask(wrapped, 0, 2)));
    }

    private static uint[] Anchored(int heightCm) => Join(
        Document(1, 1f, Block(0, 0, Bare(Filled(50))), Block(1, 0, Bare(Filled(0, At(1, 10, heightCm))))),
        Rows(Row('a', 4, 1, 0f)), Objects(Put(1, 'a', 63, 10)), None(), List(Deck(1f)));

    /// <summary>One archetype is turned towards the region from each side. Its first slot ends on the edge, its second a tile before it.</summary>
    private static TileCommand Edges(uint step) => Reach(step, [Join(
        Flat([0, 0], [1, 0], [0, -1], [-1, 0], [0, 1]),
        Rows(Row('o', 2, 1, 0f), Row('e', 1, 1, 0f)),
        Objects(Put(1, 'o', 62, 5), Put(2, 'e', 30, 30)), Objects(Put(3, 'e', 69, 10)), Objects(Put(4, 'e', 20, -6, 1)),
        Objects(Put(5, 'e', -6, 20, 2)), Objects(Put(6, 'e', 40, 69, 3)),
        List(Deck(1f, minX: -6f, maxX: 6f)), List(Deck(1f, minX: -5.5f), Deck(1f, minX: -4.5f), Deck(1f, minX: 1f, maxX: -70f)))],
        Join(Ask(0, 0, 0), Ask(1, 0, 0)));

    /// <summary>The last deck runs past the southeast corner. Only the box around it meets the region.</summary>
    private static TileCommand Wide(uint step)
    {
        uint[] small = List(Deck(1f, minX: -0.5f, maxX: 0.5f, minZ: -0.5f, maxZ: 0.5f));
        return Reach(step, [Join(
            Flat([0, 0], [2, 0], [0, 2], [1, 0]),
            Rows(Row('x', -256, 1, W0cFirst), Row('z', 1, -256, W0cFirst), Row('d', 1, 1, W0cFirst)),
            None(), Objects(Put(1, 'x', 138, 10)), Objects(Put(2, 'z', 10, 138)), Objects(Put(3, 'd', 100, 40)),
            small, small, List(Deck(1f, minX: -62f, maxX: 0f, minZ: -0.1f, maxZ: 0.1f)))],
            Join(Ask(0, 0, 0), Ask(2, 0, 0), Ask(0, 2, 0)));
    }

    private static TileCommand Long(uint step) => Reach(step, [Join(
        Flat([0, 0], [0, 1], [40, 0], [78, 0], [0, 78]),
        Rows(Row('l', 1, 1, 0f)), None(), None(), None(), Objects(Put(1, 'l', 4992, 10)), Objects(Put(2, 'l', 10, 4992, 3)),
        List(Deck(1f, minX: -5000f, maxX: 0f, minZ: -0.5f, maxZ: 0.5f)))],
        Join(Ask(0, 0, 0), Ask(0, 1, 0), Ask(40, 0, 0)));

    private static TileCommand Stray(uint step) => Reach(step, [Join(
        Flat([0, 0], [5, 5]), Rows(Row('a', 1, 1, 0f)), None(), Objects(Put(1, 'a', 20, 30)), List(Deck(1f)))],
        Join(Ask(0, 0, 0), Ask(5, 5, 0)));

    /// <summary>A small deck about the middle and one over the whole footprint, along each axis.</summary>
    private static TileCommand Huge(uint step)
    {
        const int side = 1_000_000_000, middle = side / 2 / Size;
        return Reach(step, [Join(
            Flat([0, 0], [-1, 0], [middle, 0], [0, middle]),
            Rows(Row('b', side, 1, 0f)), Objects(Put(1, 'b', 10, 10), Put(2, 'b', 20, 12, 1)), None(), None(), None(),
            List(Deck(1f, minX: -0.5f, maxX: 0.5f), Deck(1f)))],
            Join(Ask(0, 0, 0), Ask(-1, 0, 0), Ask(middle, 0, 0), Ask(0, middle, 0)));
    }

    private static TileCommand Shared(uint step)
    {
        const int wrapped = 1 << 26;
        return Reach(step, [Join(
            Flat([wrapped, 0], [0, 0], [0, wrapped]), Rows(Row('a', 1, 1, 0f)),
            Objects(Put(1, 'a', 10, 10)), Objects(Put(2, 'a', 10, 10)), Objects(Put(3, 'a', 10, 10)), List(Deck(1f)))],
            Join(Ask(0, 0, 0), Ask(wrapped, 0, 0), Ask(0, wrapped, 0)));
    }

    /// <summary>The second world has an archetype of 121 tiles, so its regions come in the order of the document.</summary>
    private static TileCommand Order(uint step)
    {
        uint[] Falling(int side) => Join(
            Flat([1, 1], [1, 0], [0, 1], [0, 0], [0, -1], [-1, 1], [-1, 0]),
            Rows(Row('t', 1, 1, 0f), Row('u', side, 1, 0f)),
            Objects(Put(7, 't', 65, 65), Put(3, 't', 64, 64)), Objects(Put(7, 't', 65, 20)), Objects(Put(9, 't', 20, 65)), Objects(Put(5, 't', 30, 30)),
            Objects(Put(4, 't', 20, -2)), Objects(Put(2, 't', -2, 65)), Objects(Put(1, 't', -2, 20)),
            List(Deck(1f, minX: -3f, maxX: 3f, minZ: -3f, maxZ: 3f), Deck(2f, minX: -4f, maxX: 4f, minZ: -4f, maxZ: 4f),
                Deck(3f, minX: -5f, maxX: 5f, minZ: -5f, maxZ: 5f)), [Word(NoList)]);
        return Reach(step, [Falling(1), Falling(121)], Ask(0, 0, 0));
    }

    private static uint[] Planed(int plane) => Join(Document(2, 1f, Block(0, 0, Bare(Unset()), Bare(Unset()))),
        Rows(Row('a', 1, 1, 0f)), Objects(Put(1, 'a', 10, 10, 0, plane)), List(Deck(1f)));

    /// <summary>A deck without ends along each axis, and one that ends at its anchor.</summary>
    private static TileCommand Endless(uint step)
    {
        const float end = float.PositiveInfinity;
        return Reach(step, [Join(
            Flat([0, 0], [3, 0], [5, 0], [3, 5]),
            Rows(Row('i', 1, 1, 0f), Row('h', 1, 1, 0f)),
            None(), Objects(Put(1, 'i', 200, 10), Put(2, 'h', 201, 50)), None(), Objects(Put(3, 'i', 210, 330, 1)),
            List(Deck(1f, minX: -end, maxX: end)), List(Deck(1f, minX: -end, maxX: 0f)))],
            Join(Ask(0, 0, 0), Ask(3, 0, 0), Ask(5, 0, 0), Ask(3, 5, 0)));
    }

    /// <summary>Two decks without a width at 1.1 metres per tile. The far end of each is less than 1e-7 tiles inside, and in doubles it comes out 2.4e-7 tiles outside.</summary>
    private static TileCommand Distant(uint step)
    {
        const int east = 1470034898, north = 1977168347, west = -1471787950, south = -1979526160;
        const float before = -2.5929434f, behind = 1.9472383f;
        return Reach(step, [Join(
            Document(1, 1.1f, Block(0, 0, Bare(Unset())), Block(east >> 6, north >> 6, Bare(Unset())), Block(west >> 6, south >> 6, Bare(Unset()))),
            Rows(Row('n', 1, 1, W0cFirst), Row('s', 1, 1, W0cFirst)), None(), Objects(Put(1, 'n', east, north)), Objects(Put(2, 's', west, south)),
            List(Deck(1f, minX: -2710154752f, maxX: 0f, minZ: before, maxZ: before)), List(Deck(1f, minX: 0f, maxX: 2713386752f, minZ: behind, maxZ: behind)))],
            Ask(0, 0, 0));
    }

    /// <summary>A deck on the last and on the first tile of each axis. The other end of the world is not next door.</summary>
    private static TileCommand Ends(uint step)
    {
        const int last = int.MaxValue / Size, least = int.MinValue / Size;
        return Reach(step, [Join(
            Flat([last, 0], [least, 0], [0, last], [0, least]),
            Rows(Row('a', 1, 1, 0f)), Objects(Put(1, 'a', int.MaxValue, 10)), Objects(Put(2, 'a', int.MinValue, 20)),
            Objects(Put(3, 'a', 10, int.MaxValue)), Objects(Put(4, 'a', 20, int.MinValue)),
            List(Deck(1f, minX: -6f, maxX: 6f, minZ: -6f, maxZ: 6f)))],
            Join(Ask(last, 0, 0), Ask(least, 0, 0), Ask(0, last, 0), Ask(0, least, 0)));
    }

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        Channel[] answers = Read(input);
        var rows = new List<TileRow>();
        for (int i = 0; i < answers.Length; i++)
        {
            TileRow[] frame = Frame(answers[i]);
            for (int row = 0; row < frame.Length; row++) rows.Add(frame[row]);
        }
        return rows.ToArray();
    }

    /// <summary>All rows of every answer, world by world and query by query.</summary>
    internal static Channel[] Read(in TileCommand input)
    {
        int at = 1;
        var worlds = new uint[Next(input, ref at)][];
        var scenes = new Scene[worlds.Length];
        for (int i = 0; i < worlds.Length; i++)
        {
            int start = at;
            scenes[i] = ReadWalkScene(input, ref at);
            worlds[i] = new uint[at - start];
            for (int word = 0; word < worlds[i].Length; word++) worlds[i][word] = input.Word(sizeof(uint) * (start + word));
        }
        int queries = at, count = (input.Payload.Length / sizeof(uint) - queries) / QueryWords;
        var answers = new Channel[worlds.Length * count];
        for (int i = 0; i < answers.Length; i++)
        {
            at = queries + QueryWords * (i % count);
            Key region = Coord(input, ref at);
            int plane = Next(input, ref at), world = i / count;
            float tileSize = scenes[world].Placed.World.Heights.TileSize;
            answers[i] = input.Word(0) switch
            {
                BuildWalk => new(Origin(region.Rx * Size, region.Rz * Size, tileSize), Surfaces(worlds[world], region, plane, tileSize)),
                BuildReach => new(new TileRow[0], Sources(scenes[world], worlds[world], region, plane)),
                _ => throw new InvalidOperationException(),
            };
        }
        return answers;
    }

    internal static TileRow[] Origin(int x, int z, float tileSize) =>
        [new(4, TileFieldType.I32, (uint)x), new(5, TileFieldType.I32, (uint)z), TileRow.Float(6, tileSize)];

    /// <summary>Asks the frozen walk rows for one region. They measure the local anchor from a tile that never wraps, so it is taken again.</summary>
    private static TileRow[][] Surfaces(uint[] world, Key region, int plane, float tileSize)
    {
        uint[] query = [Word(RowsQuery), Word(region.Rx), Word(region.Rz), Word(plane)];
        TileRow[] found = WalkRowsOracle.Evaluate(TileOracleInput.Walk(First, Payload(ReadOperation, [world], query)));
        if (found[0].Id != 2 || found.Length != 1 + (int)found[0].Bits * SurfaceFields) throw new InvalidOperationException();
        var rows = new TileRow[(int)found[0].Bits][];
        for (int i = 0; i < rows.Length; i++)
        {
            var row = new TileRow[SurfaceFields];
            for (int field = 0; field < row.Length; field++) row[field] = found[1 + i * SurfaceFields + field];
            rows[i] = Declared(row);
            if (rows[i][Valid].Bits == 0) continue;
            rows[i][LocalX] = TileRow.Float(100 + LocalX, Local(rows[i][AnchorX], region.Rx * Size, rows[i][SizeX]) * tileSize);
            rows[i][LocalZ] = TileRow.Float(100 + LocalZ, -Local(rows[i][AnchorZ], region.Rz * Size, rows[i][SizeZ]) * tileSize);
        }
        return rows;
    }

    private static float Local(TileRow tile, int origin, TileRow size) => (long)(int)(uint)tile.Bits - origin + (int)(uint)size.Bits / 2f;

    /// <summary>A walk row in the declared order of the channel, where roof and validity come last. An absent field goes in as zero.</summary>
    internal static TileRow[] Declared(TileRow[] found)
    {
        var row = new TileRow[SurfaceFields];
        for (int field = 0; field < row.Length; field++)
        {
            TileRow from = found[field < FrozenValid ? field : field == Valid ? FrozenValid : field + 1];
            row[field] = new((uint)(100 + field), from.Type, from.Present ? from.Bits : 0, from.Text);
        }
        return row;
    }

    /// <summary>The valid decks of every resident region that meet the requested one. No list of regions decides where to look.</summary>
    private static TileRow[][] Sources(Scene scene, uint[] world, Key region, int plane)
    {
        World heights = scene.Placed.World.Heights;
        Key[] keys = Ascending(heights.Regions);
        var sources = new List<TileRow[]>();
        for (int i = 0; i < keys.Length; i++)
        {
            TileRow[][] rows = Surfaces(world, keys[i], plane, heights.TileSize);
            for (int row = 0; row < rows.Length; row++)
                if (Touches(rows[row], region.Rx * Size, region.Rz * Size, heights.TileSize)) sources.Add(Source(rows[row]));
        }
        return sources.ToArray();
    }

    internal static TileRow[] Source(TileRow[] row)
    {
        var source = new TileRow[SourceFields];
        for (int field = 0; field < source.Length; field++) source[field] = new((uint)(130 + field), row[field].Type, row[field].Bits);
        return source;
    }

    private static Key[] Ascending(Region[] regions)
    {
        var keys = new Key[regions.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            int at = i;
            for (Key next = regions[i].Coord; at > 0 && IsBefore(next, keys[at - 1]); at--) keys[at] = keys[at - 1];
            keys[at] = regions[i].Coord;
        }
        return keys;
    }

    private static bool IsBefore(Key left, Key right) => left.Rx != right.Rx ? left.Rx < right.Rx : left.Rz < right.Rz;

    /// <summary>Whether the box around a valid deck meets the 64 tiles from the origin on both axes.</summary>
    internal static bool Touches(TileRow[] row, int originX, int originZ, float tileSize)
    {
        if (row[Valid].Bits == 0) return false;
        double minX = Metres(row[MinX]), maxX = Metres(row[MaxX]), minZ = Metres(row[MinZ]), maxZ = Metres(row[MaxZ]);
        double cos = Metres(row[Cos]), sin = Metres(row[Sin]);
        double east = Centre(row[AnchorX], originX, row[SizeX]), north = Centre(row[AnchorZ], originZ, row[SizeZ]);
        // A corner is one end of the deck's x and one of its z, so each side of the box is the sum of the ends that lie that way.
        return Meets(east, (Low(minX, maxX, cos) + Low(minZ, maxZ, sin)) / tileSize, (High(minX, maxX, cos) + High(minZ, maxZ, sin)) / tileSize) &&
            Meets(north, (Low(minX, maxX, sin) - High(minZ, maxZ, cos)) / tileSize, (High(minX, maxX, sin) - Low(minZ, maxZ, cos)) / tileSize);
    }

    private static double Metres(TileRow field) => BitConverter.UInt32BitsToSingle((uint)field.Bits);

    private static double Centre(TileRow tile, int origin, TileRow size) => (long)(int)(uint)tile.Bits - origin + (int)(uint)size.Bits / 2d;

    // An endless deck that lies square to an axis has no width there. Zero times infinity would be no number.
    private static double Low(double min, double max, double axis) => axis == 0d ? 0d : Math.Min(min * axis, max * axis);

    private static double High(double min, double max, double axis) => axis == 0d ? 0d : Math.Max(min * axis, max * axis);

    // A rounded sum, divided and rounded again, is at most one double off. The way from the centre to an edge is a double, so the sum loses no deck.
    private static bool Meets(double centre, double low, double high) =>
        centre + Math.BitDecrement(low) <= Size && centre + Math.BitIncrement(high) >= 0d;

    /// <summary>The row count, the origin of a Walk channel, then every row in full.</summary>
    internal static TileRow[] Frame(Channel channel)
    {
        var rows = new List<TileRow>();
        rows.Add(new(1, TileFieldType.U32, (uint)channel.Rows.Length));
        Add(rows, channel.Origin);
        for (int i = 0; i < channel.Rows.Length; i++) Add(rows, channel.Rows[i]);
        return rows.ToArray();
    }

    private static void Add(List<TileRow> rows, TileRow[] row)
    {
        for (int i = 0; i < row.Length; i++) rows.Add(row[i]);
    }

    /// <summary>One plane without heights at a metre per tile.</summary>
    private static uint[] Flat(params int[][] regions)
    {
        var blocks = new uint[regions.Length][];
        for (int i = 0; i < blocks.Length; i++) blocks[i] = Block(regions[i][0], regions[i][1], Bare(Unset()));
        return Document(1, 1f, blocks);
    }

    private static uint[] Ask(int rx, int rz, int plane) => [Word(rx), Word(rz), Word(plane)];

    private static TileCommand Walk(uint step, uint[][] worlds, uint[] queries) => TileOracleInput.Channels(step, Payload(BuildWalk, worlds, queries));

    private static TileCommand Reach(uint step, uint[][] worlds, uint[] queries) => TileOracleInput.Channels(step, Payload(BuildReach, worlds, queries));
}
