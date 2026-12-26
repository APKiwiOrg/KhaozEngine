using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.PlacementOracle;
using Channel = KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterChannelOracle.Channel;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen Objects rows from the frozen placement of each object, and frozen Archetypes and world description rows from the values of the catalog and the document.</summary>
internal static class ObjectChannelOracle
{
    internal const uint First = 23300, BuildObjects = 7, BuildArchetypes = 8, DescribeWorld = 9;
    private const int Size = 64, Last = int.MaxValue / Size, Least = int.MinValue / Size, Wrapping = 1 << 26;
    private const int Grin = 0x1F600, Smile = 0x1F601;
    // One turn back from this offset is the first W0c angle. The frozen sines know only those and the quarter turns.
    private const float W0cFirstBack = 36.6309928894043f;

    /// <summary>One entry of a catalog, with the values that a row takes and the record id that it leaves out.</summary>
    internal readonly record struct Archetype(string Key, string? Id, string? Mesh, string? LodMesh, int SizeX, int SizeZ, float YawOffset,
        int Collision, bool Roof, string?[]? Tags, string SourceName, bool IsFile);

    /// <summary>What a document tells about its regions. The residents come in its own order.</summary>
    internal readonly record struct Regions(int PlaneCount, float TileSize, float PlaneHeight, Key[] Resident, Key[] Unloaded);

    internal static TileCommand[] Cases()
    {
        uint[] low = Anchored(100), raised = Anchored(300), small = Footprint(1), large = Footprint(4), home = Ask(0, 0, 0);
        uint[] four = World(1, 1f, 3f, [new(1, 0), new(0, 0), new(1, 1), new(0, 1)], new Key[0]);
        uint[] moved = World(1, 1f, 3f, [new(1, 0), new(1, 1), new(0, 1), new(-1, 0)], new Key[0]);
        return
        [
            Objects(23300, [Layered()], home), Objects(23301, [Layered()], Join(Ask(0, 0, 1), Ask(0, 0, 2))),
            Turned(23302), Objects(23303, [low], home), Objects(23304, [low, raised], home), Astray(23305), Keyed(23306),
            Objects(23307, [small], home), Objects(23308, [small, large], home),
            Catalogs(23309, Catalog(new Archetype[0]), Catalog(Plain("bare") with { Id = null, Mesh = null })),
            Tagged(23310), Named(23311), Sized(23312),
            Worlds(23313, World(3, 1.3f, 2.5f, [new(5, -3), new(-4, 2), new(Last, 2), new(Least, -3), new(0, Last), new(0, Least), new(-4, -3)],
                [new(-4, 9), new(5, -7)])),
            Worlds(23314, four), Worlds(23315, four, moved), Worlds(23316, World(2, 1f, 3f, new Key[0], [new(3, -2)])),
            Halved(23317),
        ];
    }

    /// <summary>Slot 1 stands on plane 1 and slot 2 names nothing.</summary>
    private static uint[] Layered() => Join(
        Document(3, 1f, Block(0, 0, Bare(Filled(50, At(11, 11, 90), At(41, 10, -30))), Bare(Unset()), Bare(Unset()))),
        Rows(Row('a', 1, 1, 0f), Row('r', 2, 1, 0f, roof: true)),
        PlacementOracle.Objects(Put(11, 'a', 10, 10), Put(12, 'r', 20, 10, 1, 1), Put(13, 'q', 30, 10, 3), Put(-14, 'r', 40, 10, 2)));

    private static TileCommand Turned(uint step) => Objects(step, [Join(
        Document(1, 1.3f, Block(0, 0, Bare(Filled(50, At(11, 21, 90), At(11, 22, -30), At(31, 21, 120))))),
        Rows(Row('a', 3, 2, -270f), Row('b', 3, 2, W0cFirstBack)),
        PlacementOracle.Objects(Put(1, 'a', 10, 20, 5), Put(2, 'b', 30, 20, -1)))], Ask(0, 0, 0));

    /// <summary>The middle of the footprint is the corner at 65, 65, in the region to the northeast.</summary>
    private static uint[] Anchored(int heightCm) => Join(
        Document(1, 1f, Block(0, 0, Bare(Filled(50))), Block(1, 1, Bare(Filled(0, At(1, 1, heightCm))))),
        Rows(Row('a', 10, 10, 0f)), PlacementOracle.Objects(Put(1, 'a', 60, 60)), None());

    private static uint[] Footprint(int side) => Join(
        Document(1, 1f, Block(0, 0, Bare(Filled(50, At(10, 10, 90), At(12, 12, 250))))),
        Rows(Row('a', side, side, 0f)), PlacementOracle.Objects(Put(1, 'a', 10, 10)));

    /// <summary>One region holds an object of another one. The origins of the others wrap to zero, past each end of each axis.</summary>
    private static TileCommand Astray(uint step)
    {
        uint[] flat = Bare(Unset());
        return Objects(step, [Join(
            Document(1, 1f, Block(0, 0, Bare(Filled(50, At(20, 30, 110), At(10, 10, 90), At(12, 10, 70), At(14, 10, 130), At(16, 10, 30)))),
                Block(5, 5, flat), Block(Wrapping, 0, flat), Block(0, Wrapping, flat), Block(-Wrapping, 0, flat), Block(0, -Wrapping, flat)),
            Rows(Row('a', 1, 1, 0f)), None(), PlacementOracle.Objects(Put(1, 'a', 20, 30)), PlacementOracle.Objects(Put(2, 'a', 10, 10)),
            PlacementOracle.Objects(Put(3, 'a', 12, 10)), PlacementOracle.Objects(Put(4, 'a', 14, 10)), PlacementOracle.Objects(Put(5, 'a', 16, 10)))],
            Join(Ask(5, 5, 0), Ask(Wrapping, 0, 0), Ask(0, Wrapping, 0), Ask(-Wrapping, 0, 0), Ask(0, -Wrapping, 0)));
    }

    private static TileCommand Keyed(uint step) => Objects(step, [Join(
        Document(1, 1f, Block(0, 0, Bare(Filled(50)))), Rows(Row('a', 1, 1, 0f), Row(Grin, 2, 1, 0f, roof: true)),
        PlacementOracle.Objects(Put(1, NullKey, 10, 10), Put(2, EmptyKey, 11, 10), Put(3, 'A', 12, 10), Put(4, Grin, 13, 10), Put(5, Smile, 15, 10),
            Put(6, 'a', 16, 10)))], Ask(0, 0, 0));

    private static TileCommand Tagged(uint step) => Catalogs(step, Catalog(
        Plain("a"), Plain("b") with { Tags = new string[0] }, Plain("c") with { Tags = ["wood", null, "old oak"] },
        Plain("d") with { Tags = [""] }, Plain("e")));

    /// <summary>Each id would sort its row to another place, and the unit order puts the pair before the replacement character.</summary>
    private static TileCommand Named(uint step) => Catalogs(step, Catalog(
        Plain("\ufffd") with { Id = "a" }, Plain("oak") with { Id = null }, Plain("") with { Id = "none" }, Plain("\U0001F600") with { Id = "z" },
        Plain("elm") with { Id = "Yew" }, Plain("Oak") with { Id = "zz" }, Plain("oaken") with { Id = "" }));

    private static TileCommand Sized(uint step) => Catalogs(step, Catalog(
        new("hall", "hall", "hall.glb", "hall-lod.glb", 1_000_000_000, 1_000_000_000, W0cFirstBack, 4, true, ["stone"], "kit.json", true),
        Plain("flat") with { SizeX = 0, SizeZ = -3, YawOffset = -0f, Collision = 65537 }, Plain("low") with { SizeX = -3, SizeZ = 0, Collision = -1 }));

    /// <summary>Of the two meshes one is absent, or one is empty. The last row has both, one with a lone surrogate.</summary>
    private static TileCommand Halved(uint step) => Catalogs(step, Catalog(
        Plain("a") with { Mesh = null, LodMesh = "a-lod.glb" }, Plain("b") with { Mesh = "", SourceName = "b.json", IsFile = true },
        Plain("c") with { LodMesh = "" }, Plain("d") with { Mesh = null, LodMesh = "", SourceName = "" },
        Plain("e") with { Mesh = "\ud83d.glb", LodMesh = "b\u00f6den/\u5730\u9762.glb" }));

    private static Archetype Plain(string key) => new(key, key, key + ".glb", null, 1, 1, 0f, 0, false, null, "base", false);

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

    /// <summary>All rows of every answer, world by world and query by query, or catalog by catalog.</summary>
    internal static Channel[] Read(in TileCommand input) => input.Word(0) switch
    {
        BuildObjects => Placed(input),
        BuildArchetypes => Listed(ReadCatalogs(input)),
        DescribeWorld => Described(ReadWorlds(input)),
        _ => throw new InvalidOperationException(),
    };

    private static Channel[] Placed(in TileCommand input)
    {
        int at = 1;
        var worlds = new uint[Next(input, ref at)][];
        var scenes = new Scene[worlds.Length];
        for (int i = 0; i < worlds.Length; i++)
        {
            int start = at;
            scenes[i] = ReadScene(input, ref at);
            worlds[i] = new uint[at - start];
            for (int word = 0; word < worlds[i].Length; word++) worlds[i][word] = input.Word(sizeof(uint) * (start + word));
        }
        int count = (input.Payload.Length / sizeof(uint) - at) / GroundChannelOracle.QueryWords;
        var answers = new Channel[worlds.Length * count];
        for (int i = 0; i < answers.Length; i++)
        {
            GroundChannelOracle.ReadQuery(input, at + GroundChannelOracle.QueryWords * (i % count), out Key region, out int plane);
            Scene scene = scenes[i / count];
            answers[i] = new(WaterChannelOracle.OriginRow(region.Rx * Size, region.Rz * Size, scene.World.Heights.TileSize),
                [Objects(scene, worlds[i / count], region, plane)]);
        }
        return answers;
    }

    private static TileRow[][] Objects(Scene scene, uint[] world, Key region, int plane)
    {
        var rows = new List<TileRow[]>();
        for (int at = 0; at < scene.Objects.Length; at++)
            for (int slot = 0; slot < scene.Objects[at].Length; slot++)
                if (Same(scene.World.Heights.Regions[at].Coord, region) && scene.Objects[at][slot].Plane == plane)
                    rows.Add(ObjectRow(Place(world, region, slot), Text(scene.Objects[at][slot].Key)));
        return rows.ToArray();
    }

    /// <summary>Asks the frozen placement for the object in one slot, with the wrapped origin of its region.</summary>
    private static TileRow[] Place(uint[] world, Key region, int slot)
    {
        const uint attached = 1;
        uint[] query = [attached, Word(region.Rx), Word(region.Rz), Word(slot), Word(region.Rx * Size), Word(region.Rz * Size)];
        return PlacementOracle.Evaluate(TileOracleInput.Placement(First, Payload(PlaceOperation, [world], query)));
    }

    /// <summary>The fields of a frozen placement that a row of the channel has. Those of an unresolved object go in as zero.</summary>
    internal static TileRow[] ObjectRow(TileRow[] found, string? key) =>
    [
        Field(140, found[3]), Field(141, found[4]), Units(142, key), Field(143, found[5]), Field(144, found[6]), Field(145, found[7]),
        Field(146, found[8]), Field(147, found[0]), Field(148, found[11]), Field(149, found[9]), Field(150, found[10]),
        Field(151, found[18]), Field(152, found[19]), Field(153, found[16]), Field(154, found[12]),
    ];

    private static TileRow Field(uint id, TileRow from) => new(id, from.Type, from.Present ? from.Bits : 0);

    private static string? Text(int key) => key switch
    {
        NullKey => null,
        EmptyKey => "",
        > char.MaxValue => new string(new[] { (char)(0xd800 + ((key - 0x10000) >> 10)), (char)(0xdc00 + ((key - 0x10000) & 0x3ff)) }),
        _ => new string(new[] { (char)key }),
    };

    internal static Archetype[][] ReadCatalogs(in TileCommand input)
    {
        int at = 1;
        var catalogs = new Archetype[Next(input, ref at)][];
        for (int i = 0; i < catalogs.Length; i++)
        {
            catalogs[i] = new Archetype[Next(input, ref at)];
            for (int row = 0; row < catalogs[i].Length; row++)
                catalogs[i][row] = new(ReadText(input, ref at)!, ReadText(input, ref at), ReadText(input, ref at), ReadText(input, ref at),
                    Next(input, ref at), Next(input, ref at), Real(input, ref at), Next(input, ref at), Next(input, ref at) != 0,
                    ReadTags(input, ref at), ReadText(input, ref at)!, Next(input, ref at) != 0);
        }
        if (at * sizeof(uint) != input.Payload.Length) throw new InvalidOperationException();
        return catalogs;
    }

    private static string? ReadText(in TileCommand input, ref int at) => Next(input, ref at) != 0 ? PlanOracle.ReadText(input, ref at) : null;

    private static string?[]? ReadTags(in TileCommand input, ref int at)
    {
        if (Next(input, ref at) == 0) return null;
        var tags = new string?[Next(input, ref at)];
        for (int i = 0; i < tags.Length; i++) tags[i] = ReadText(input, ref at);
        return tags;
    }

    /// <summary>The entries with a key by ordinal comparison, which is the one of the live dictionary, and then their tags.</summary>
    private static Channel[] Listed(Archetype[][] catalogs)
    {
        var answers = new Channel[catalogs.Length];
        for (int i = 0; i < answers.Length; i++)
        {
            var sorted = new Archetype[catalogs[i].Length];
            int count = 0;
            for (int row = 0; row < sorted.Length; row++)
            {
                if (catalogs[i][row].Key.Length == 0) continue;
                int at = count++;
                for (; at > 0 && string.CompareOrdinal(sorted[at - 1].Key, catalogs[i][row].Key) > 0; at--) sorted[at] = sorted[at - 1];
                sorted[at] = catalogs[i][row];
            }
            answers[i] = ArchetypeRows(sorted, count);
        }
        return answers;
    }

    /// <summary>A row without tags has the offset where the next tags start.</summary>
    internal static Channel ArchetypeRows(Archetype[] sorted, int count)
    {
        var rows = new TileRow[count][];
        var tags = new List<TileRow[]>();
        for (int i = 0; i < rows.Length; i++)
        {
            Archetype row = sorted[i];
            int offset = tags.Count;
            for (int tag = 0; row.Tags is not null && tag < row.Tags.Length; tag++) tags.Add([Units(172, row.Tags[tag])]);
            rows[i] =
            [
                Units(160, row.Key), Units(161, row.Mesh), Units(162, row.LodMesh), Units(163, row.SourceName), Flag(164, row.IsFile), Flag(165, row.Roof),
                Whole(166, row.SizeX), Whole(167, row.SizeZ), TileRow.Float(168, row.YawOffset), Whole(169, row.Collision),
                new(170, TileFieldType.U32, (uint)offset), new(171, TileFieldType.U32, (uint)(tags.Count - offset)),
            ];
        }
        return new(new TileRow[0], [rows, tags.ToArray()]);
    }

    internal static Regions[] ReadWorlds(in TileCommand input)
    {
        int at = 1;
        var worlds = new Regions[Next(input, ref at)];
        for (int i = 0; i < worlds.Length; i++)
            worlds[i] = new(Next(input, ref at), Real(input, ref at), Real(input, ref at), ReadKeys(input, ref at), ReadKeys(input, ref at));
        if (at * sizeof(uint) != input.Payload.Length) throw new InvalidOperationException();
        return worlds;
    }

    private static Key[] ReadKeys(in TileCommand input, ref int at)
    {
        var keys = new Key[Next(input, ref at)];
        for (int i = 0; i < keys.Length; i++) keys[i] = Coord(input, ref at);
        return keys;
    }

    private static Channel[] Described(Regions[] worlds)
    {
        var answers = new Channel[worlds.Length];
        for (int i = 0; i < answers.Length; i++)
            answers[i] = WorldRows(worlds[i].PlaneCount, worlds[i].TileSize, Ascending(worlds[i].Resident), Ascending(worlds[i].Unloaded));
        return answers;
    }

    private static Key[] Ascending(Key[] keys)
    {
        var sorted = new Key[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            int at = i;
            for (; at > 0 && IsBefore(keys[i], sorted[at - 1]); at--) sorted[at] = sorted[at - 1];
            sorted[at] = keys[i];
        }
        return sorted;
    }

    private static bool IsBefore(Key left, Key right) => left.Rz != right.Rz ? left.Rz < right.Rz : left.Rx < right.Rx;

    internal static Channel WorldRows(int planeCount, float tileSize, Key[] resident, Key[] unloaded) =>
        new([Whole(180, planeCount), TileRow.Float(181, tileSize)], [RegionRows(182, resident), RegionRows(184, unloaded)]);

    private static TileRow[][] RegionRows(uint first, Key[] keys)
    {
        var rows = new TileRow[keys.Length][];
        for (int i = 0; i < rows.Length; i++) rows[i] = [Whole(first, keys[i].Rx), Whole(first + 1, keys[i].Rz)];
        return rows;
    }

    private static TileRow Units(uint id, string? text) => TileRow.String(id, TileFieldType.RawUtf16LE, text);

    private static TileRow Flag(uint id, bool value) => new(id, TileFieldType.Bool, value ? 1u : 0u);

    private static TileRow Whole(uint id, int value) => new(id, TileFieldType.I32, (uint)value);

    private static uint[] Catalog(params Archetype[] rows)
    {
        var words = new uint[rows.Length][];
        for (int i = 0; i < words.Length; i++) words[i] = Words(rows[i]);
        return MapOracle.Counted(words);
    }

    private static uint[] Words(Archetype row) => Join(Optional(row.Key), Optional(row.Id), Optional(row.Mesh), Optional(row.LodMesh),
        [Word(row.SizeX), Word(row.SizeZ), Bits(row.YawOffset), Word(row.Collision), row.Roof ? 1u : 0u], Optional(row.Tags), Optional(row.SourceName),
        [row.IsFile ? 1u : 0u]);

    private static uint[] Optional(string? text) => text is null ? [0] : Join([1], PlanOracle.Text(text));

    private static uint[] Optional(string?[]? tags)
    {
        if (tags is null) return [0];
        var words = new uint[tags.Length][];
        for (int i = 0; i < words.Length; i++) words[i] = Optional(tags[i]);
        return Join([1], MapOracle.Counted(words));
    }

    private static uint[] World(int planeCount, float tileSize, float planeHeight, Key[] resident, Key[] unloaded) =>
        Join([Word(planeCount), Bits(tileSize), Bits(planeHeight)], Keys(resident), Keys(unloaded));

    private static uint[] Keys(Key[] keys)
    {
        var words = new uint[keys.Length][];
        for (int i = 0; i < words.Length; i++) words[i] = [Word(keys[i].Rx), Word(keys[i].Rz)];
        return MapOracle.Counted(words);
    }

    private static uint[] Ask(int rx, int rz, int plane) => [Word(rx), Word(rz), Word(plane)];

    private static TileCommand Objects(uint step, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Channels(step, Payload(BuildObjects, worlds, queries));

    private static TileCommand Catalogs(uint step, params uint[][] catalogs) =>
        TileOracleInput.Channels(step, Payload(BuildArchetypes, catalogs, new uint[0]));

    private static TileCommand Worlds(uint step, params uint[][] worlds) =>
        TileOracleInput.Channels(step, Payload(DescribeWorld, worlds, new uint[0]));
}
