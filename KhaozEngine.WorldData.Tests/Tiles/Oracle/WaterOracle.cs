using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen TileWaterBodies water test and clipped bodies over the worlds of the cell steps with a material table.</summary>
internal static class WaterOracle
{
    internal const uint First = 21100, TileOperation = 2, CollectOperation = 3;
    private const int Size = 64, Water = 4, GroundKind = 0, WaterKind = 1;
    private const float SurfaceDropMetres = 0.02f;

    internal readonly record struct Material(int Key, int Id, int Kind);

    /// <summary>The unloaded keys are for the replays. No legacy corner read looks at them.</summary>
    internal readonly record struct Scene(Cells World, Material[] Materials, Key[] Unloaded);

    internal static TileCommand[] Cases()
    {
        uint[] alone = Rim(loaded: false, unloaded: false), joined = Rim(loaded: true, unloaded: false), left = Rim(loaded: false, unloaded: true);
        uint[] home = Ask(0, 0, 0);
        return
        [
            Keys(21100), Replacements(21101), Pools(21102), Seams(21103), Limits(21104), Failures(21105),
            Case(21106, CollectOperation, [alone], home), Case(21107, CollectOperation, [alone, joined], home),
            Case(21108, CollectOperation, [joined], home), Case(21109, CollectOperation, [joined, left], home),
        ];
    }

    private static TileCommand Keys(uint step)
    {
        const int renamed = 5, ground = 6, unknown = 8, missing = 260, otherFlags = 23;
        uint[] tiles = Plane(Unset(),
            Filled(0, At(1, 3, Water), At(2, 3, Soil), At(3, 3, Soil), At(4, 3, Water), At(5, 3, Water), At(6, 3, Water), At(7, 3, renamed),
                At(8, 3, ground), At(9, 3, unknown), At(10, 3, missing)),
            Filled(0, At(3, 3, Water), At(4, 3, Soil), At(11, 3, Water)), Unset(), Unset(), Filled(0, At(5, 3, NoDraw), At(6, 3, otherFlags)));
        uint[] upper = Plane(Unset(), Filled(0, At(12, 3, Water)), Unset(), Unset(), Unset(), Unset());
        uint[] cut = Join([Word(5), Word(Water), Word(2)], At(1, 0, Soil), At(3, 0, 0));
        uint[] world = Join(
            Document(2, 1f, Block(0, 0, tiles, upper), Block(2, 0, Plane(Unset(), cut, Unset(), Unset(), Unset(), Layer(1, 0)))),
            Materials(Row(Water, Water, WaterKind), Row(Soil, Soil, GroundKind), Row(renamed, Soil, WaterKind), Row(ground, Water, GroundKind),
                Row(unknown, unknown, 65537)),
            Unloaded());
        var queries = new uint[23][];
        for (int x = 1; x <= 12; x++) queries[x - 1] = Ask(x, 3, 0);
        queries[12] = Ask(12, 3, 1);
        queries[13] = Ask(1, 3, 1);
        queries[14] = Ask(65, 3, 0);
        for (int x = 0; x <= 3; x++) queries[15 + x] = Ask(128 + x, 0, 0);
        queries[19] = Ask(133, 0, 0);
        queries[20] = Ask(128, 0, 1);
        queries[21] = Ask(65, 3, 2);
        queries[22] = Ask(1, 3, -1);
        return Case(step, TileOperation, [world], Join(queries));
    }

    private static TileCommand Replacements(uint step)
    {
        uint[] tiles = Filled(0, At(10, 10, Water), At(11, 10, Water), At(10, 11, Water), At(20, 5, Soil), At(20, 6, Soil));
        return Case(step, CollectOperation,
            [Replaced(tiles, WaterKind, GroundKind), Replaced(tiles, GroundKind, WaterKind), Replaced(Filled(0, At(30, 40, Soil)), GroundKind, WaterKind)],
            Ask(0, 0, 0));
    }

    private static uint[] Replaced(uint[] underlay, int waterKind, int soilKind) => Join(
        Document(1, 1f, Block(0, 0, Plane(Filled(100), underlay, Unset(), Unset(), Unset(), Unset()))),
        Materials(Row(Water, Water, waterKind), Row(Soil, Soil, soilKind)), Unloaded());

    private static TileCommand Pools(uint step)
    {
        uint[] heights = Filled(-200, At(12, 4, 61), At(23, 12, 40), At(20, 9, 500), At(19, 10, 500), At(24, 12, 500), At(23, 13, 500),
            At(31, 32, -20), At(32, 32, 900), At(40, 50, 2));
        uint[] underlay = Flooded(Soil,
            Patch(10, 2, 2, 1), Patch(10, 3, 1, 1), Patch(10, 4, 2, 1), Patch(12, 3, 1, 1), Patch(20, 10, 3, 2),
            Patch(30, 30, 4, 1), Patch(30, 31, 1, 2), Patch(33, 31, 1, 2), Patch(30, 33, 4, 1), Patch(40, 50, 1, 1));
        uint[] world = Join(Document(1, 1.3f, Block(0, 0, Plane(heights, underlay, Unset(), Unset(), Unset(), Unset()))), Usual(), Unloaded());
        return Case(step, CollectOperation, [world], Ask(0, 0, 0));
    }

    private static TileCommand Seams(uint step)
    {
        uint[] world = Join(Document(1, 1f,
                Block(-1, -1, Pool(Filled(100), Patch(63, 10, 1, 1), Patch(20, 63, 1, 1), Patch(63, 63, 1, 1))),
                Block(0, -1, Pool(Filled(100, At(0, 11, 150), At(1, 10, 210)), Patch(0, 10, 1, 1))),
                Block(-1, 0, Bare(Filled(100, At(21, 0, 160)))),
                Block(0, 0, Bare(Filled(100, At(0, 0, 170)))),
                Block(3, 0, Pool(Filled(100), Patch(0, 63, 1, 1))),
                Block(2, 1, Bare(Filled(100, At(63, 0, 180))))),
            Usual(), Unloaded());
        return Case(step, CollectOperation, [world], Join(Ask(-1, -1, 0), Ask(0, -1, 0), Ask(3, 0, 0)));
    }

    private static TileCommand Limits(uint step)
    {
        const int last = int.MaxValue / Size, least = int.MinValue / Size, wrapped = 1 << 26;
        uint[] world = Join(Document(2, 1f,
                Block(0, 0, Pool(Filled(10, At(6, 6, 40)), Patch(5, 5, 1, 1)), Pool(Unset(), Patch(5, 5, 1, 1), Patch(9, 5, 1, 1))),
                Block(last, last, Pool(Filled(10), Patch(63, 63, 1, 1))),
                Block(least, least, Pool(Filled(10, At(0, 0, 300)), Patch(0, 0, 1, 1)))),
            Usual(), Unloaded());
        return Case(step, CollectOperation, [world],
            Join(Ask(last, last, 0), Ask(least, least, 0), Ask(wrapped, -wrapped, 0), Ask(0, 0, 1)));
    }

    private static TileCommand Failures(uint step)
    {
        uint[] lone = Bare(Unset());
        uint[] world = Join(Document(2, 1f,
                Block(0, 0, lone, Plane(Unset(), Join([Word(4000), Word(0), Word(1)], At(63, 0, Water)), Unset(), Unset(), Unset(), Unset())),
                Block(1, 0, lone),
                Block(3, 0, lone, Pool(Layer(15 * Size + 62, 25), Patch(62, 10, 2, 11))),
                Block(4, 0, lone),
                Block(6, 0, lone, Pool(Layer(15 * Size + 61, 25), Patch(61, 10, 1, 8), Patch(63, 10, 1, 8), Patch(62, 17, 1, 1))),
                Block(7, 0, lone),
                Block(9, 0, Pool(Layer(1000, 25), Patch(5, 0, 1, 1), Patch(5, 20, 1, 1))),
                Block(12, 0, Plane(Layer(0, 0), Filled(Soil), Unset(), Unset(), Unset(), Unset()))),
            Usual(), Unloaded());
        return Case(step, CollectOperation, [world], Join(Ask(0, 0, 1), Ask(3, 0, 1), Ask(6, 0, 1), Ask(9, 0, 0), Ask(12, 0, 0),
            Ask(20, 20, 1), Ask(20, 20, 2), Ask(20, 20, -1)));
    }

    // One corner of the east region is high, and nothing else changes between the worlds.
    private static uint[] Rim(bool loaded, bool unloaded)
    {
        uint[] home = Block(0, 0, Pool(Filled(100), Patch(63, 10, 1, 2), Patch(20, 30, 1, 1)));
        uint[] east = Block(1, 0, Bare(Filled(-100, At(0, 11, 187))));
        return Join(loaded ? Document(1, 1f, home, east) : Document(1, 1f, home), Usual(), unloaded ? Unloaded(Pair(1, 0)) : Unloaded());
    }

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        uint operation = input.Word(0);
        if (operation is not (TileOperation or CollectOperation)) throw new InvalidOperationException();
        int at = 1;
        Scene[] scenes = Scenes(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < scenes.Length; i++)
            for (at = queries; at < end;)
            {
                TileRow[] result = Answer(scenes[i], operation, input, ref at);
                for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
            }
        return rows.ToArray();
    }

    internal static Scene[] Scenes(in TileCommand input, ref int at)
    {
        var scenes = new Scene[Next(input, ref at)];
        for (int i = 0; i < scenes.Length; i++)
        {
            Cells world = ReadWorld(input, ref at);
            Material[] materials = ReadMaterials(input, ref at);
            scenes[i] = new(world, materials, ReadUnloaded(input, ref at));
        }
        return scenes;
    }

    internal static Material[] ReadMaterials(in TileCommand input, ref int at)
    {
        var materials = new Material[Next(input, ref at)];
        for (int row = 0; row < materials.Length; row++) materials[row] = new(Next(input, ref at), Next(input, ref at), Next(input, ref at));
        return materials;
    }

    internal static Key[] ReadUnloaded(in TileCommand input, ref int at)
    {
        var unloaded = new Key[Next(input, ref at)];
        for (int key = 0; key < unloaded.Length; key++) unloaded[key] = Coord(input, ref at);
        return unloaded;
    }

    private static TileRow[] Answer(Scene scene, uint operation, in TileCommand input, ref int at)
    {
        int x = Next(input, ref at), z = Next(input, ref at), plane = Next(input, ref at);
        try
        {
            return operation == TileOperation
                ? [new(1, TileFieldType.Bool, IsWater(scene, x, z, plane) ? 1u : 0u)]
                : Collect(scene, new(x, z), plane);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static bool IsWater(Scene scene, int worldX, int worldZ, int plane) =>
        IsDrawable(scene.World, worldX, worldZ, plane)
            && KindOf(scene.Materials, GetUnderlay(scene.World, worldX, worldZ, plane)) == WaterKind;

    private static int? KindOf(Material[] materials, int id)
    {
        for (int i = 0; i < materials.Length; i++)
            if (materials[i].Key == id) return materials[i].Kind;
        return null;
    }

    private static TileRow[] Collect(Scene scene, Key region, int plane)
    {
        int originX = region.Rx * Size, originZ = region.Rz * Size;
        var mask = new bool[Size, Size];
        for (int lz = 0; lz < Size; lz++)
            for (int lx = 0; lx < Size; lx++)
                if (IsWater(scene, originX + lx, originZ + lz, plane))
                    mask[lx, lz] = true;

        WaterMaskOracle.Rect[][] bodies = WaterMaskOracle.Components(mask);
        var surfaces = new float[bodies.Length];
        for (int body = 0; body < bodies.Length; body++)
        {
            surfaces[body] = RimHeight(scene.World.Heights, originX, originZ, plane, bodies[body]) - SurfaceDropMetres;
            for (int i = 0; i < bodies[body].Length; i++)
            {
                WaterMaskOracle.Rect local = bodies[body][i];
                bodies[body][i] = new(local.X + originX, local.Z + originZ, local.Width, local.Height);
            }
        }
        return BodyRows(bodies, surfaces);
    }

    private static float RimHeight(World document, int originX, int originZ, int plane, WaterMaskOracle.Rect[] body)
    {
        int rim = int.MinValue;
        for (int i = 0; i < body.Length; i++)
            for (int z = body[i].Z; z <= body[i].Z + body[i].Height; z++)
                for (int x = body[i].X; x <= body[i].X + body[i].Width; x++)
                    rim = Math.Max(rim, CornerHeightCm(document, originX + x, originZ + z, plane));
        return rim * 0.01f;
    }

    private static TileRow[] BodyRows(WaterMaskOracle.Rect[][] bodies, float[] surfaces)
    {
        var rows = new List<TileRow>();
        WaterMaskOracle.AddRectangles(rows, bodies);
        rows.Add(new(6, TileFieldType.U32, (uint)bodies.Length));
        for (int body = 0, offset = 0; body < bodies.Length; offset += bodies[body++].Length)
        {
            rows.Add(new(7, TileFieldType.U32, (uint)offset));
            rows.Add(new(8, TileFieldType.U32, (uint)bodies[body].Length));
            rows.Add(TileRow.Float(9, surfaces[body]));
        }
        return rows.ToArray();
    }

    private static uint[] Pool(uint[] heights, params int[][] patches) =>
        Plane(heights, Flooded(0, patches), Unset(), Unset(), Unset(), Unset());

    /// <summary>An underlay with water on the tiles of every patch.</summary>
    private static uint[] Flooded(int fill, params int[][] patches)
    {
        int tiles = 0, next = 0;
        for (int i = 0; i < patches.Length; i++) tiles += patches[i][2] * patches[i][3];
        var water = new uint[tiles][];
        for (int i = 0; i < patches.Length; i++)
            for (int tile = 0; tile < patches[i][2] * patches[i][3]; tile++)
                water[next++] = At(patches[i][0] + tile % patches[i][2], patches[i][1] + tile / patches[i][2], Water);
        return Filled(fill, water);
    }

    private static int[] Patch(int x, int z, int width, int height) => [x, z, width, height];

    private static uint[] Row(int key, int id, int kind) => [Word(key), Word(id), Word(kind)];

    private static uint[] Materials(params uint[][] rows) => Join([Word(rows.Length)], Join(rows));

    private static uint[] Usual() => Materials(Row(Water, Water, WaterKind), Row(Soil, Soil, GroundKind));

    private static uint[] Unloaded() => [Word(0)];

    private static uint[] Unloaded(params uint[][] keys) => Join([Word(keys.Length)], Join(keys));

    private static uint[] Pair(int rx, int rz) => [Word(rx), Word(rz)];

    private static uint[] Ask(int x, int z, int plane) => [Word(x), Word(z), Word(plane)];

    private static TileCommand Case(uint step, uint operation, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Water(step, Payload(operation, worlds, queries));
}
