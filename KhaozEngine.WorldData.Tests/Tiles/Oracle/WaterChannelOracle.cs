using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen Materials and Water channel rows, from the values of the catalog and from the frozen water collection.</summary>
internal static class WaterChannelOracle
{
    internal const uint First = 23100, BuildMaterials = 3, BuildWater = 4;
    private const int Size = 64, WaterKey = 4, GroundKind = 0, WaterKind = 1;
    private const int Last = int.MaxValue / Size, Least = int.MinValue / Size, Wrapping = 1 << 26;

    /// <summary>One entry of a catalog, with the fields of a material row in their declared order.</summary>
    internal readonly record struct Material(int Key, int Id, int Kind, string? Name, string? Color, string? Texture, string? NormalTexture,
        string? RoughnessTexture, string? HeightTexture, string SourceName, bool IsFile, float? TilesPerMetre, float? HeightBlendSharpness,
        bool HasFeather, float? WidthMetres, float? Breakup, int Tiling, bool HasSteep, int SteepKey, float? FromDegrees, float? ToDegrees);

    /// <summary>One answer: its origin, which materials do not have, then the rows of each table with their fields in declared order.</summary>
    internal readonly record struct Channel(TileRow[] Origin, TileRow[][][] Tables);

    internal static TileCommand[] Cases()
    {
        uint[] five = Companion(5), seven = Companion(7);
        uint[] alone = Pool(WaterKind, joined: false), joined = Pool(WaterKind, joined: true), dry = Pool(GroundKind, joined: false);
        uint[] home = Ask(0, 0);
        return
        [
            Catalogs(23100, Catalog(new Material[0]), Catalog(Plain(3, "") with { Name = null, Color = null })),
            Complete(23101), Blank(23102), Unusual(23103), Falling(23104), Catalogs(23105, five), Catalogs(23106, five, seven),
            Again(23107, 21103, new uint[0]), Again(23108, 21104, Ask(-Wrapping, Wrapping)), NextDoor(23109),
            Worlds(23110, [alone], home), Worlds(23111, [alone, joined], home), Worlds(23112, [dry], home), Worlds(23113, [dry, alone], home),
            WestEnd(23114),
        ];
    }

    private static TileCommand Complete(uint step) => Catalogs(step, Catalog(
        new(3, 3, GroundKind, "turf", "#4d8a3a", "turf.png", "turf-n.png", "turf-r.png", "turf-h.png", "base", false, 0.25f, 8f,
            true, 0.5f, 0.75f, 1, true, 7, 30f, 45.5f),
        Plain(7, "rock") with { SourceName = "rock.json", IsFile = true, Tiling = 2 }));

    private static TileCommand Blank(uint step) => Catalogs(step, Catalog(
        new(3, 3, GroundKind, "", "", "", "", "", "", "", false, null, null, true, null, null, 0, true, 0, null, null),
        Plain(5, "scree") with { Color = "", Texture = "scree.png", RoughnessTexture = "", HeightTexture = "scree-h.png" },
        Plain(7, "moss") with { TilesPerMetre = 0f, HasFeather = true, Breakup = 0f, Tiling = 65537, HasSteep = true, SteepKey = 3, ToDegrees = 0f },
        Plain(9, "peat") with { HeightBlendSharpness = 0f, HasFeather = true, WidthMetres = 0f, HasSteep = true, SteepKey = 3, FromDegrees = 0f }));

    private static TileCommand Unusual(uint step) => Catalogs(step, Catalog(Plain(3, "snow \U0001F600."), Plain(5, "snow \ud83d"),
        Plain(7, "soil") with { Texture = "b\u00f6den/\u5730\u9762.png" }));

    private static TileCommand Falling(uint step) => Catalogs(step, Catalog(
        Plain(ushort.MaxValue, "last") with { Id = 2 }, Plain(40, "fourth") with { Id = 77 }, Plain(12, "third") with { Id = 77 },
        Plain(5, "second") with { Id = 40, Kind = 65537 }, Plain(1, "first") with { Id = ushort.MaxValue }));

    /// <summary>Each of the two companions has the key of the other one as its id.</summary>
    private static uint[] Companion(int key) => Catalog(Plain(3, "slope") with { HasSteep = true, SteepKey = key },
        Plain(5, "scree") with { Id = 7 }, Plain(7, "cliff") with { Id = 5 });

    private static Material Plain(int key, string name) => new(key, key, GroundKind, name, "#ffffff", null, null, null, null, "base", false,
        null, null, false, null, null, 0, false, 0, null, null);

    /// <summary>The one world of a frozen water step and its queries, then more queries.</summary>
    private static TileCommand Again(uint step, uint source, uint[] queries)
    {
        TileCommand[] frozen = WaterOracle.Cases();
        int found = 0;
        while (frozen[found].Step != source) found++;
        int at = 2;
        var words = new uint[frozen[found].Payload.Length / sizeof(uint) - at];
        for (int i = 0; i < words.Length; i++) words[i] = Word(Next(frozen[found], ref at));
        return Worlds(step, [words], queries);
    }

    private static TileCommand NextDoor(uint step) => Worlds(step,
        [Scene(WaterKind, Document(1, 1.3f, Block(0, 0, Plane(Filled(40), Filled(Soil), Unset(), Unset(), Unset(), Unset())),
            Block(1, 0, Plane(Filled(60, At(9, 11, 75)), Filled(Soil, At(0, 10, WaterKey), At(8, 10, WaterKey)),
                Unset(), Unset(), Unset(), Unset()))))],
        Join(Ask(0, 0), Ask(1, 0)));

    private static TileCommand WestEnd(uint step) => Worlds(step,
        [Scene(WaterKind, Document(1, 1f, Block(Least, 0, NorthwestTile()), Block(Last, 1, Raised())))], Ask(Least, 0));

    private static uint[] Pool(int kind, bool joined)
    {
        uint[] home = Block(0, 0, NorthwestTile()), northwest = Block(-1, 1, Raised());
        return Scene(kind, joined ? Document(1, 1f, home, northwest, Block(0, 1, Bare(Filled(100)))) : Document(1, 1f, home, northwest));
    }

    /// <summary>Level ground whose northwest tile has the key of the water material, over void.</summary>
    private static uint[] NorthwestTile() =>
        Plane(Filled(100), Filled(0, At(0, 63, WaterKey)), Unset(), Unset(), Unset(), Unset());

    /// <summary>The corner that this region shares with the one to its southeast is the highest.</summary>
    private static uint[] Raised() => Bare(Filled(100, At(63, 0, 180)));

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        Channel[] answers = Read(input);
        var rows = new List<TileRow>();
        for (int i = 0; i < answers.Length; i++) Add(rows, Frame(answers[i]));
        return rows.ToArray();
    }

    /// <summary>All rows of every answer, catalog by catalog or world by world and query by query.</summary>
    internal static Channel[] Read(in TileCommand input) => input.Word(0) switch
    {
        BuildMaterials => Sorted(ReadCatalogs(input)),
        BuildWater => Collected(input),
        _ => throw new InvalidOperationException(),
    };

    internal static Material[][] ReadCatalogs(in TileCommand input)
    {
        int at = 1;
        var catalogs = new Material[Next(input, ref at)][];
        for (int i = 0; i < catalogs.Length; i++)
        {
            catalogs[i] = new Material[Next(input, ref at)];
            for (int row = 0; row < catalogs[i].Length; row++)
                catalogs[i][row] = new(Next(input, ref at), Next(input, ref at), Next(input, ref at), Text(input, ref at), Text(input, ref at),
                    Text(input, ref at), Text(input, ref at), Text(input, ref at), Text(input, ref at), Text(input, ref at)!, Set(input, ref at),
                    Scalar(input, ref at), Scalar(input, ref at), Set(input, ref at), Scalar(input, ref at), Scalar(input, ref at),
                    Next(input, ref at), Set(input, ref at), Next(input, ref at), Scalar(input, ref at), Scalar(input, ref at));
        }
        if (at * sizeof(uint) != input.Payload.Length) throw new InvalidOperationException();
        return catalogs;
    }

    private static bool Set(in TileCommand input, ref int at) => Next(input, ref at) != 0;

    private static string? Text(in TileCommand input, ref int at) => Set(input, ref at) ? PlanOracle.ReadText(input, ref at) : null;

    private static float? Scalar(in TileCommand input, ref int at) => Set(input, ref at) ? Real(input, ref at) : null;

    /// <summary>Worlds of the cell steps, each with its materials as key, id and kind and with its unloaded regions.</summary>
    internal static WaterOracle.Scene[] ReadScenes(in TileCommand input, out int queries)
    {
        int at = 1;
        var scenes = new WaterOracle.Scene[Next(input, ref at)];
        for (int i = 0; i < scenes.Length; i++)
        {
            Cells world = ReadWorld(input, ref at);
            var materials = new WaterOracle.Material[Next(input, ref at)];
            for (int row = 0; row < materials.Length; row++) materials[row] = new(Next(input, ref at), Next(input, ref at), Next(input, ref at));
            var unloaded = new Key[Next(input, ref at)];
            for (int key = 0; key < unloaded.Length; key++) unloaded[key] = Coord(input, ref at);
            scenes[i] = new(world, materials, unloaded);
        }
        queries = at;
        return scenes;
    }

    private static Channel[] Sorted(Material[][] catalogs)
    {
        var answers = new Channel[catalogs.Length];
        for (int i = 0; i < answers.Length; i++)
        {
            var rows = new TileRow[catalogs[i].Length][];
            int next = 0;
            for (int key = 0; key <= ushort.MaxValue; key++)
                for (int row = 0; row < rows.Length; row++)
                    if (catalogs[i][row].Key == key) rows[next++] = MaterialRow(catalogs[i][row]);
            answers[i] = new(new TileRow[0], [rows]);
        }
        return answers;
    }

    internal static TileRow[] MaterialRow(Material row) =>
    [
        new(70, TileFieldType.U16, (uint)row.Key), new(71, TileFieldType.U16, (uint)row.Id), new(72, TileFieldType.I32, (uint)row.Kind),
        Units(73, row.Name), Units(74, row.Color), Units(75, row.Texture), Units(76, row.NormalTexture), Units(77, row.RoughnessTexture),
        Units(78, row.HeightTexture), Units(79, row.SourceName), Flag(80, row.IsFile),
        Value(81, row.TilesPerMetre), Flag(82, row.TilesPerMetre is not null),
        Value(83, row.HeightBlendSharpness), Flag(84, row.HeightBlendSharpness is not null),
        Flag(85, row.HasFeather), Value(86, row.WidthMetres), Flag(87, row.WidthMetres is not null),
        Value(88, row.Breakup), Flag(89, row.Breakup is not null), new(90, TileFieldType.I32, (uint)row.Tiling),
        Flag(91, row.HasSteep), new(92, TileFieldType.U16, (uint)row.SteepKey),
        Value(93, row.FromDegrees), Flag(94, row.FromDegrees is not null), Value(95, row.ToDegrees), Flag(96, row.ToDegrees is not null),
    ];

    private static TileRow Units(uint id, string? text) => TileRow.String(id, TileFieldType.RawUtf16LE, text);

    private static TileRow Flag(uint id, bool value) => new(id, TileFieldType.Bool, value ? 1u : 0u);

    /// <summary>An absent scalar has the value zero.</summary>
    private static TileRow Value(uint id, float? value) => TileRow.Float(id, value.GetValueOrDefault());

    /// <summary>The frozen collection takes the same payload under its own operation. Its answers get their origin here.</summary>
    private static Channel[] Collected(in TileCommand input)
    {
        WaterOracle.Scene[] scenes = ReadScenes(input, out int queries);
        var payload = new byte[input.Payload.Length];
        for (int i = 0; i < payload.Length; i++) payload[i] = input.Payload[i];
        payload[0] = (byte)WaterOracle.CollectOperation;
        TileRow[] found = WaterOracle.Evaluate(TileOracleInput.Water(WaterOracle.First, payload));

        int count = (payload.Length / sizeof(uint) - queries) / GroundChannelOracle.QueryWords, at = 0;
        var answers = new Channel[scenes.Length * count];
        for (int i = 0; i < answers.Length; i++)
        {
            GroundChannelOracle.ReadQuery(input, queries + GroundChannelOracle.QueryWords * (i % count), out Key region, out _);
            if (found[at].Id != 1) throw new InvalidOperationException();
            var rectangles = new TileRow[found[at++].Bits][];
            for (int row = 0; row < rectangles.Length; row++, at += 4)
                rectangles[row] = RectangleRow(Signed(found[at]), Signed(found[at + 1]), Signed(found[at + 2]), Signed(found[at + 3]));
            var bodies = new TileRow[found[at++].Bits][];
            for (int row = 0; row < bodies.Length; row++, at += 3)
                bodies[row] = BodyRow(BitConverter.UInt32BitsToSingle((uint)found[at + 2].Bits), (uint)found[at].Bits, (uint)found[at + 1].Bits);
            answers[i] = new(OriginRow(region.Rx * Size, region.Rz * Size, scenes[i / count].World.Heights.TileSize), [bodies, rectangles]);
        }
        if (at != found.Length) throw new InvalidOperationException();
        return answers;
    }

    private static int Signed(TileRow field) => (int)(uint)field.Bits;

    internal static TileRow[] OriginRow(int x, int z, float tileSize) =>
        [new(4, TileFieldType.I32, (uint)x), new(5, TileFieldType.I32, (uint)z), TileRow.Float(6, tileSize)];

    internal static TileRow[] BodyRow(float surface, uint offset, uint count) =>
        [TileRow.Float(60, surface), new(61, TileFieldType.U32, offset), new(62, TileFieldType.U32, count)];

    internal static TileRow[] RectangleRow(int x, int z, int width, int height) =>
    [
        new(63, TileFieldType.I32, (uint)x), new(64, TileFieldType.I32, (uint)z),
        new(65, TileFieldType.I32, (uint)width), new(66, TileFieldType.I32, (uint)height),
    ];

    /// <summary>The row count of each table, the origin, then every row.</summary>
    internal static TileRow[] Frame(Channel channel)
    {
        var rows = new List<TileRow>();
        for (int table = 0; table < channel.Tables.Length; table++)
            rows.Add(new((uint)table + 1, TileFieldType.U32, (uint)channel.Tables[table].Length));
        Add(rows, channel.Origin);
        for (int table = 0; table < channel.Tables.Length; table++)
            for (int row = 0; row < channel.Tables[table].Length; row++) Add(rows, channel.Tables[table][row]);
        return rows.ToArray();
    }

    private static void Add(List<TileRow> rows, TileRow[] row)
    {
        for (int i = 0; i < row.Length; i++) rows.Add(row[i]);
    }

    private static uint[] Catalog(params Material[] rows)
    {
        var words = new uint[rows.Length][];
        for (int i = 0; i < words.Length; i++) words[i] = Words(rows[i]);
        return Join([Word(words.Length)], Join(words));
    }

    private static uint[] Words(Material row) => Join([Word(row.Key), Word(row.Id), Word(row.Kind)], Optional(row.Name), Optional(row.Color),
        Optional(row.Texture), Optional(row.NormalTexture), Optional(row.RoughnessTexture), Optional(row.HeightTexture), Optional(row.SourceName),
        Set(row.IsFile), Optional(row.TilesPerMetre), Optional(row.HeightBlendSharpness), Set(row.HasFeather), Optional(row.WidthMetres),
        Optional(row.Breakup), [Word(row.Tiling)], Set(row.HasSteep), [Word(row.SteepKey)], Optional(row.FromDegrees), Optional(row.ToDegrees));

    private static uint[] Set(bool value) => [value ? 1u : 0u];

    private static uint[] Optional(string? text) => text is null ? Set(false) : Join(Set(true), PlanOracle.Text(text));

    private static uint[] Optional(float? value) => value is null ? Set(false) : [1, Bits(value.GetValueOrDefault())];

    private static uint[] Scene(int kind, uint[] document) => Join(document,
        [Word(2), Word(WaterKey), Word(WaterKey), Word(kind), Word(Soil), Word(Soil), Word(GroundKind)], [Word(0)]);

    private static uint[] Ask(int rx, int rz) => [Word(rx), Word(rz), Word(0)];

    private static TileCommand Catalogs(uint step, params uint[][] catalogs) =>
        TileOracleInput.Channels(step, Payload(BuildMaterials, catalogs, new uint[0]));

    private static TileCommand Worlds(uint step, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Channels(step, Payload(BuildWater, worlds, queries));
}
