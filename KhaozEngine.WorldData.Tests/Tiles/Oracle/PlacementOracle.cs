using System;
using System.Collections.Generic;
using System.Numerics;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen yaw, planar basis, anchor, matrix and orientation of supplied and attached objects.</summary>
internal static class PlacementOracle
{
    internal const uint PlaceOperation = 1;
    internal const int NullKey = -1, EmptyKey = 0;
    private const int Supplied = 0, Attached = 1;
    // Each pair of offsets gives the yaw of one W0c input, from no turn and from an odd one.
    private const float W0cFirst = -53.3690071105957f, W0cFirstBack = 36.6309928894043f;
    private const float W0cSecond = 106.7380142211914f, W0cSecondOn = 16.738014221191406f;

    internal readonly record struct Archetype(int Key, int SizeX, int SizeZ, float YawOffset, bool Roof);

    /// <summary>The six words of an object, or null for an empty slot, which fails at its first read.</summary>
    internal readonly record struct Placed(int[]? Words)
    {
        internal int Id => Words![0];
        internal int Key => Words![1];
        internal int X => Words![2];
        internal int Z => Words![3];
        internal int Plane => Words![4];
        internal int Rotation => Words![5];
    }

    /// <summary>Objects are listed by the regions of the world.</summary>
    internal readonly record struct Scene(Cells World, Archetype[] Archetypes, Placed[][] Objects);

    /// <summary>The slot of an attached object, or a supplied object with its own archetype, and the tile of the local origin.</summary>
    internal readonly record struct Query(bool Attached, Key Region, int Slot, Archetype Archetype, Placed Object, int OriginX, int OriginZ);

    private readonly record struct Pose(float Yaw, float Cos, float Sin, Vector3 Anchor, float LocalX, float LocalZ, Matrix4x4 Matrix, Quaternion Turn);

    internal static TileCommand[] Cases()
    {
        uint[] cardinal = Door(0f), turned = Door(W0cFirst);
        uint[] doors = Join(Ask(0, 0, 0, 0, 0), Ask(0, 0, 1, 0, 0), Give(Row('d', 2, 1, 0f), Put(0, 'd', 10, 10), 0, 0));
        return
        [
            W0c(18001, 0, W0cFirst, -1, W0cFirstBack), W0c(18002, 0, W0cSecond, 1, W0cSecondOn),
            W0c(18003, 0, 0f, 0, 0f), W0c(18004, 1, 0f, 1, 0f), W0c(18005, 2, 0f, 2, 0f), W0c(18006, -1, 0f, -1, 0f),
            HighTurns(18007), FarAnchors(18008), Fallbacks(18009),
            Case(18010, [cardinal], doors), Case(18011, [cardinal, turned], doors),
        ];
    }

    private static TileCommand W0c(uint step, int rotation, float offset, int attachedRotation, float attachedOffset)
    {
        uint[] heights = Filled(0, At(4, 8, 100), At(5, 8, 300), At(4, 9, 200), At(5, 9, 400),
            At(11, 21, 50), At(12, 21, 90), At(11, 22, -30), At(12, 22, 10));
        uint[] world = Join(Document(1, 1f, Block(0, 0, Bare(heights))), Rows(Row('a', 2, 3, attachedOffset)),
            Objects(Put(7, 'a', 10, 20, attachedRotation)));
        return Case(step, [world], Join(Give(Row('w', 1, 1, offset), Put(0, 'w', 4, 8, rotation), 0, 0), Ask(0, 0, 0, 8, 16)));
    }

    private static TileCommand HighTurns(uint step)
    {
        const float whole = 90f * 2147483648f, rounded = 90f * 16777216f, absorbed = 1e-6f, least = float.Epsilon;
        uint[] heights = Filled(0, At(11, 11, 120), At(12, 11, 40), At(11, 12, -60), At(12, 12, 80));
        uint[] rows = Rows(Row('a', 2, 3, -360f), Row('b', 2, 3, 360f), Row('c', 2, 3, whole), Row('d', 2, 3, -whole),
            Row('e', 2, 3, -rounded), Row('f', 2, 3, absorbed), Row('g', 2, 3, least));
        uint[] objects = Objects(
            Put(-1, 'a', 10, 10, 5), Put(2, 'b', 10, 10, -3), Put(3, 'c', 10, 10, int.MinValue), Put(4, 'd', 10, 10, int.MaxValue),
            Put(5, 'e', 10, 10, 16777217), Put(6, 'f', 10, 10, 2), Put(int.MaxValue, 'g', 10, 10));
        var queries = new uint[8][];
        for (int slot = 0; slot < 7; slot++) queries[slot] = Ask(0, 0, slot, 0, 0);
        queries[7] = Give(Row('a', 3, 2, -360f), Put(0, 'a', 10, 10, 5), 0, 0);
        return Case(step, [Join(Document(1, 1f, Block(0, 0, Bare(heights))), rows, objects)], Join(queries));
    }

    private static TileCommand FarAnchors(uint step)
    {
        const int east = 1000003, south = -1000005, eastRegion = 15625, southRegion = -15626, last = int.MaxValue / 64, first = int.MinValue / 64;
        uint[] world = Join(Document(2, 1.3f,
                Block(eastRegion, southRegion, Bare(Filled(30, At(4, 60, 157), At(4, 61, -42), At(5, 60, 211), At(5, 61, 13)))),
                Block(-1, -1, Bare(Filled(20, At(58, 56, 90), At(59, 56, -35), At(58, 57, 70), At(59, 57, 10))), Bare(Unset())),
                Block(last, first, Bare(Filled(45)))),
            Rows(Row('b', 1, 1, 0f)), None(), Objects(Put(9, 'b', -7, -9, -1)), None());
        return Case(step, [world], Join(
            Give(Row('b', 2, 3, W0cSecondOn), Put(0, 'b', east, south, 1), 1000000, -1000064),
            Give(Row('b', 2, 3, W0cFirstBack), Put(0, 'b', -7, -9, -1), -64, -64), Ask(-1, -1, 0, -64, -64),
            Give(Row('b', 2, 3, 0f), Put(0, 'b', -7, -9, 2, 1), -64, -64),
            Give(Row('b', 1, 1, 0f), Put(0, 'b', int.MaxValue, int.MinValue), int.MaxValue, int.MinValue),
            Give(Row('b', 1, 1, 0f), Put(0, 'b', int.MaxValue, int.MinValue, 1), int.MinValue, int.MaxValue),
            Give(Row('b', int.MaxValue, -1, W0cSecond), Put(0, 'b', 5, 6), 0, 0)));
    }

    private static TileCommand Fallbacks(uint step)
    {
        uint[] world = Join(
            Document(2, 1f, Block(0, 0, Bare(Layer(66, 25))), Block(2, 0, Bare(Filled(40)), Bare(Unset()))),
            Rows(Row('a', 1, 1, 0f), Row('r', 2, 1, 0f, roof: true)),
            Objects(Put(1, 'a', 0, 0), Hole(), Put(3, 'q', 0, 0), Put(4, 'A', 0, 0), Put(5, EmptyKey, 0, 0, 1), Put(6, NullKey, 0, 0, 2),
                Put(7, 'q', 0, 0, 0, 2), Put(8, 'a', 0, 0, 0, 2), Put(9, 'r', 130, 5, 1, 1)),
            None());
        Archetype plain = Row('a', 1, 1, 0f);
        return Case(step, [world], Join(
            Give(plain, Put(0, 'a', 100000, -100000), 0, 0), Give(plain, Put(0, 'a', 100000, -100000, 0, 1), 0, 0),
            Give(plain, Put(0, 'a', 100000, -100000, 0, 2), 0, 0), Give(plain, Put(0, 'a', 100000, -100000, 0, -1), 0, 0),
            Give(plain, Put(0, 'a', 0, 0, 0, 1), 0, 0), Give(plain, Put(0, 'a', 1, 0), 0, 0),
            Ask(0, 0, 0, 0, 0), Ask(0, 0, 1, 0, 0), Ask(0, 0, 2, 0, 0), Ask(0, 0, 3, 0, 0), Ask(0, 0, 4, 0, 0), Ask(0, 0, 5, 0, 0),
            Ask(0, 0, 6, 0, 0), Ask(0, 0, 7, 0, 0), Ask(0, 0, 8, 128, 0)));
    }

    private static uint[] Door(float offset) => Join(
        Document(1, 1f, Block(0, 0, Bare(Filled(0, At(11, 10, 100), At(11, 11, 200))))),
        Rows(Row('d', 2, 1, offset), Row('c', 1, 2, 0f)), Objects(Put(1, 'd', 10, 10), Put(2, 'c', 20, 10, 2)));

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        if (input.Word(0) != PlaceOperation) throw new InvalidOperationException();
        int at = 1;
        Scene[] scenes = Scenes(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < scenes.Length; i++)
            for (at = queries; at < end;)
            {
                TileRow[] result = Answer(scenes[i], ReadQuery(input, ref at));
                for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
            }
        return rows.ToArray();
    }

    internal static Scene[] Scenes(in TileCommand input, ref int at)
    {
        var scenes = new Scene[Next(input, ref at)];
        for (int i = 0; i < scenes.Length; i++) scenes[i] = ReadScene(input, ref at);
        return scenes;
    }

    internal static Scene ReadScene(in TileCommand input, ref int at)
    {
        Cells world = ReadWorld(input, ref at);
        var archetypes = new Archetype[Next(input, ref at)];
        for (int row = 0; row < archetypes.Length; row++) archetypes[row] = ReadArchetype(input, ref at);
        var objects = new Placed[world.Planes.Length][];
        for (int region = 0; region < objects.Length; region++)
        {
            objects[region] = new Placed[Next(input, ref at)];
            for (int slot = 0; slot < objects[region].Length; slot++)
                objects[region][slot] = Next(input, ref at) == 0 ? default : ReadPlaced(input, ref at);
        }
        return new(world, archetypes, objects);
    }

    internal static Query ReadQuery(in TileCommand input, ref int at)
    {
        if (Next(input, ref at) == Attached)
        {
            Key region = Coord(input, ref at);
            return new(true, region, Next(input, ref at), default, default, Next(input, ref at), Next(input, ref at));
        }
        Archetype archetype = ReadArchetype(input, ref at);
        return new(false, default, 0, archetype, ReadPlaced(input, ref at), Next(input, ref at), Next(input, ref at));
    }

    internal static Archetype ReadArchetype(in TileCommand input, ref int at) =>
        new(Next(input, ref at), Next(input, ref at), Next(input, ref at), Real(input, ref at), Next(input, ref at) != 0);

    internal static Placed ReadPlaced(in TileCommand input, ref int at) => new([Next(input, ref at), Next(input, ref at),
        Next(input, ref at), Next(input, ref at), Next(input, ref at), Next(input, ref at)]);

    private static TileRow[] Answer(Scene scene, Query query)
    {
        try
        {
            if (!query.Attached) return Fields(query, query.Object, query.Archetype, true, PlaceObject(scene, query.Archetype, query.Object, query));
            Placed o = ObjectAt(scene, query);
            return TryArchetype(scene.Archetypes, o.Key, out Archetype found)
                ? Fields(query, o, found, true, PlaceObject(scene, found, o, query)) : Fields(query, o, default, false, default);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static Placed ObjectAt(Scene scene, Query query)
    {
        for (int i = 0; i < scene.Objects.Length; i++)
            if (Same(scene.World.Heights.Regions[i].Coord, query.Region)) return scene.Objects[i][query.Slot];
        throw new InvalidOperationException();
    }

    private static bool TryArchetype(Archetype[] archetypes, int key, out Archetype found)
    {
        int at = Resolve(archetypes, key);
        found = at < 0 ? default : archetypes[at];
        return at >= 0;
    }

    internal static int Resolve(Archetype[] archetypes, int key)
    {
        if (key is EmptyKey or NullKey) return -1;
        for (int i = 0; i < archetypes.Length; i++)
            if (archetypes[i].Key == key) return i;
        return -1;
    }


    private static Pose PlaceObject(Scene scene, Archetype archetype, Placed o, Query query)
    {
        float yaw = TileOracleWitness.YawRadians(o.Rotation, archetype.YawOffset);
        TileOracleWitness.PlanarBasis(o.Rotation * (double)TileOracleWitness.DegreesPerRotation + archetype.YawOffset, yaw,
            out float cos, out float sin);
        bool even = (o.Rotation & 1) == 0;
        int sizeX = even ? archetype.SizeX : archetype.SizeZ, sizeZ = even ? archetype.SizeZ : archetype.SizeX;
        float tileSize = scene.World.Heights.TileSize;
        float worldX = (o.X + sizeX / 2f) * tileSize, worldZ = -(o.Z + sizeZ / 2f) * tileSize;
        var anchor = new Vector3(worldX, HeightAt(scene.World.Heights, worldX, worldZ, o.Plane), worldZ);
        // O never rebases. The local anchor is the contract's own rule: the exact tile difference, then O's order.
        float localX = ((long)o.X - query.OriginX + sizeX / 2f) * tileSize, localZ = -((long)o.Z - query.OriginZ + sizeZ / 2f) * tileSize;
        bool quarterTurn = (cos == 0f && MathF.Abs(sin) == 1f) || (sin == 0f && MathF.Abs(cos) == 1f);
        return new(yaw, cos, sin, anchor, localX, localZ, TileOracleWitness.LocalToWorld(yaw, anchor),
            quarterTurn ? Quaternion.Identity : TileOracleWitness.YawOrientation(yaw));
    }

    private static TileRow[] Fields(Query query, Placed o, Archetype archetype, bool resolved, Pose pose)
    {
        bool even = (o.Rotation & 1) == 0, attached = query.Attached;
        Matrix4x4 m = pose.Matrix;
        return
        [
            new(1, TileFieldType.Bool, resolved ? 1u : 0u),
            Whole(2, query.Region.Rx, attached), Whole(3, query.Region.Rz, attached),
            new(4, TileFieldType.U32, (uint)query.Slot, Present: attached), new(5, TileFieldType.I64, (ulong)(long)o.Id, Present: attached),
            Whole(6, o.X, true), Whole(7, o.Z, true), Whole(8, o.Plane, true), Whole(9, o.Rotation, true),
            Whole(10, even ? archetype.SizeX : archetype.SizeZ, resolved), Whole(11, even ? archetype.SizeZ : archetype.SizeX, resolved),
            new(12, TileFieldType.Bool, archetype.Roof ? 1u : 0u, Present: attached && resolved),
            Real(13, pose.Yaw), Real(14, pose.Cos), Real(15, pose.Sin),
            Real(16, pose.Anchor.X), Real(17, pose.Anchor.Y), Real(18, pose.Anchor.Z), Real(19, pose.LocalX), Real(20, pose.LocalZ),
            Real(21, m.M11), Real(22, m.M12), Real(23, m.M13), Real(24, m.M14),
            Real(25, m.M21), Real(26, m.M22), Real(27, m.M23), Real(28, m.M24),
            Real(29, m.M31), Real(30, m.M32), Real(31, m.M33), Real(32, m.M34),
            Real(33, m.M41), Real(34, m.M42), Real(35, m.M43), Real(36, m.M44),
            Real(37, pose.Turn.X), Real(38, pose.Turn.Y), Real(39, pose.Turn.Z), Real(40, pose.Turn.W),
        ];

        static TileRow Whole(uint id, int value, bool present) => new(id, TileFieldType.I32, (uint)value, Present: present);
        TileRow Real(uint id, float value) => new(id, TileFieldType.F32, Bits(value), Present: resolved);
    }

    internal static Archetype Row(int key, int sizeX, int sizeZ, float offset, bool roof = false) => new(key, sizeX, sizeZ, offset, roof);

    internal static uint[] Words(Archetype row) =>
        [Word(row.Key), Word(row.SizeX), Word(row.SizeZ), Bits(row.YawOffset), row.Roof ? 1u : 0u];

    internal static uint[] Rows(params Archetype[] rows)
    {
        var words = new uint[rows.Length][];
        for (int i = 0; i < rows.Length; i++) words[i] = Words(rows[i]);
        return MapOracle.Counted(words);
    }

    internal static uint[] Put(int id, int key, int x, int z, int rotation = 0, int plane = 0) =>
        [1, Word(id), Word(key), Word(x), Word(z), Word(plane), Word(rotation)];

    internal static uint[] Hole() => [0];

    internal static uint[] None() => [0];

    internal static uint[] Objects(params uint[][] objects) => MapOracle.Counted(objects);

    private static uint[] Ask(int rx, int rz, int slot, int originX, int originZ) =>
        [Attached, Word(rx), Word(rz), Word(slot), Word(originX), Word(originZ)];

    private static uint[] Give(Archetype archetype, uint[] placed, int originX, int originZ)
    {
        // A supplied object is never null, so it drops the presence word of a slot.
        var words = new uint[placed.Length - 1];
        for (int i = 0; i < words.Length; i++) words[i] = placed[i + 1];
        return Join([Supplied], Words(archetype), words, [Word(originX), Word(originZ)]);
    }

    private static TileCommand Case(uint step, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Placement(step, Payload(PlaceOperation, worlds, queries));
}
