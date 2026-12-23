using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.PlacementOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>The placement of every walk surface slot of a region, and the frozen reach of TileWalkSurfaces.</summary>
internal static class WalkRowsOracle
{
    internal const uint ReadOperation = 1;
    internal const int RowsQuery = 0, ReachQuery = 1, NoList = -1;
    private const int Size = 64, MaxReachTiles = 4096, Bridge = 0x6865;
    private const int HasMinX = 1, HasMaxX = 2, HasMinZ = 4, HasMaxZ = 8;
    // Each offset gives the yaw of one W0c input, from no turn and from one.
    internal const float W0cFirst = -53.3690071105957f;
    private const float W0cSecondOn = 16.738014221191406f;

    /// <summary>One slot of a surface list. An empty slot has only its flag, and a null extent takes half the unturned footprint.</summary>
    internal readonly record struct Surface(bool Filled, float Height, float? MinX, float? MaxX, float? MinZ, float? MaxZ);

    /// <summary>Surface lists follow the archetypes. Null is an archetype without a list.</summary>
    internal readonly record struct Scene(PlacementOracle.Scene Placed, Surface[]?[] Surfaces);

    internal static TileCommand[] Cases()
    {
        uint[] near = Unplaced(2f), far = Unplaced(9.5f), low = Sloped(100), raised = Sloped(300);
        uint[] spread = Join(Reach(), Ask(0, 0, 0)), tops = Ask(0, 0, 0);
        return
        [
            Turns(19001), Extents(19002), Slots(19003), Overhangs(19004), Failures(19005),
            Case(19006, [near], spread), Case(19007, [near, far], spread),
            Case(19008, [low], tops), Case(19009, [low, raised], tops),
        ];
    }

    private static TileCommand Turns(uint step)
    {
        uint[] world = Join(Document(1, 1.3f, Block(0, 0, Bare(Filled(50)))), Rows(Row('a', 2, 3, 0f)),
            Objects(Put(1, 'a', 10, 20), Put(2, 'a', 10, 20, 1), Put(3, 'a', 10, 20, 2), Put(4, 'a', 10, 20, -1)),
            List(Deck(1.25f)));
        return Case(step, [world], Join(Ask(0, 0, 0), Reach()));
    }

    private static TileCommand Extents(uint step)
    {
        uint[] world = Join(Document(1, 1f, Block(0, 0, Bare(Filled(50)))),
            Rows(Row(Bridge, 3, 2, W0cFirst, roof: true), Row('d', 1, 2, W0cSecondOn)),
            Objects(Put(5, Bridge, 10, 20), Put(6, 'd', 30, 20, 1)),
            List(Deck(2f, -2.5f, 0.25f, -0.75f, 4f), Deck(-0.25f, minX: -0.5f), Deck(0.5f, maxZ: 0f)),
            List(Deck(1f, maxX: 3f, minZ: -3f)));
        return Case(step, [world], Join(Ask(0, 0, 0), Reach()));
    }

    private static TileCommand Slots(uint step)
    {
        uint[] world = Join(Document(2, 1f, Block(0, 0, Bare(Filled(50)), Bare(Unset()))),
            Rows(Row('h', 2, 1, 0f), Row('n', -1, 2, 0f), Row('g', 1, 5, 0f), Row('e', 1, 1, 0f), Row('u', 1, 1, 0f)),
            Objects(Put(7, 'h', 10, 20), Put(7, 'h', 10, 20, 1, 1), Put(1, 'u', 3, 3), Put(2, 'e', 3, 3), Put(3, 'q', 3, 3),
                Put(4, 'H', 3, 3), Put(5, EmptyKey, 3, 3), Put(6, NullKey, 3, 3), Put(8, 'n', 12, 22), Put(9, 'g', 14, 22),
                Put(7, 'h', 10, 20)),
            List(Gap(), Deck(1f), Deck(1f, minX: 1f, maxX: -1f), Deck(1f, minZ: 1f, maxZ: -1f), Deck(1f, minX: float.NaN),
                Deck(2f, minX: 0.5f, maxX: 0.5f), Gap()),
            List(Deck(1f)), List(Gap(), Gap()), None(), [Word(NoList)]);
        return Case(step, [world], Join(Ask(0, 0, 0), Ask(0, 0, 1), Reach()));
    }

    private static TileCommand Overhangs(uint step)
    {
        const int east = 15625, south = -15626;
        uint[] world = Join(Document(1, 1.3f, Block(0, 0, Bare(Filled(50))), Block(1, 0, Bare(Filled(100))),
                Block(-1, -1, Bare(Filled(25))), Block(east, south, Bare(Filled(75)))),
            Rows(Row('l', 2, 1, 0f)), Objects(Put(1, 'l', 62, 5)), Objects(Put(2, 'l', 60, 9)), Objects(Put(3, 'l', -1, -1, 1)),
            Objects(Put(4, 'l', 1000003, -1000005)), List(Gap(), Deck(1f, minX: -6f, maxX: 6f)));
        return Case(step, [world], Join(Ask(0, 0, 0), Ask(1, 0, 0), Ask(-1, -1, 0), Ask(east, south, 0), Ask(2, 0, 0), Reach()));
    }

    private static TileCommand Failures(uint step)
    {
        uint[] document = Document(2, 1f, Block(0, 0, Bare(Layer(66, 25)), Bare(Unset())), Block(1, 0, Bare(Layer(66, 25)), Bare(Unset())),
            Block(2, 0, Bare(Filled(25)), Bare(Unset())), Block(3, 0, Bare(Filled(25))));
        uint[] objects = Join(Objects(Put(1, 'z', 1, 0), Put(2, 'a', 0, 0)), Objects(Put(3, 'a', 64, 0), Put(4, 'a', 65, 0)),
            Objects(Put(5, 'a', 128, 0), Hole()), Objects(Put(6, 'a', 192, 0, 0, 1), Put(7, 'a', 192, 0, 0, 2)));
        uint[] listed = Join(document, Rows(Row('a', 1, 1, 0f), Row('z', 1, 1, 0f)), objects,
            List(Deck(1f)), List(Gap(), Deck(1f, minX: 1f, maxX: -1f)));
        return Case(step, [listed, Join(document, None(), objects)], Join(Ask(0, 0, 0), Ask(1, 0, 0), Ask(2, 0, 0), Ask(2, 0, 1),
            Ask(3, 0, 1), Ask(3, 0, 2), Ask(2, 0, 2), Ask(2, 0, -1), Reach()));
    }

    private static uint[] Unplaced(float maxX) => Join(Document(1, 1f, Block(0, 0, Bare(Filled(50)))),
        Rows(Row('a', 1, 2, 0f), Row('u', 3, 1, 0f)), Objects(Put(1, 'a', 10, 20, 1)), List(Deck(1f)), List(Gap(), Deck(0.5f, maxX: maxX)));

    private static uint[] Sloped(int southCm) => Join(Document(1, 1f, Block(0, 0, Bare(Filled(0, At(11, 20, southCm), At(11, 21, 200))))),
        Rows(Row('d', 2, 1, 0f, roof: true), Row('c', 1, 2, 0f)), Objects(Put(1, 'd', 10, 20), Put(2, 'c', 30, 20)),
        List(Deck(1.5f), Deck(-0.5f)), List(Deck(1f)));

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        if (input.Word(0) != ReadOperation) throw new InvalidOperationException();
        int at = 1;
        Scene[] scenes = Scenes(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < scenes.Length; i++)
            for (at = queries; at < end;)
            {
                TileRow[] result = Answer(scenes[i], input, ref at);
                for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
            }
        return rows.ToArray();
    }

    internal static Scene[] Scenes(in TileCommand input, ref int at)
    {
        var scenes = new Scene[Next(input, ref at)];
        for (int i = 0; i < scenes.Length; i++)
        {
            PlacementOracle.Scene placed = ReadScene(input, ref at);
            var surfaces = new Surface[]?[placed.Archetypes.Length];
            for (int list = 0; list < surfaces.Length; list++) surfaces[list] = ReadList(input, ref at);
            scenes[i] = new(placed, surfaces);
        }
        return scenes;
    }

    private static Surface[]? ReadList(in TileCommand input, ref int at)
    {
        int length = Next(input, ref at);
        if (length == NoList) return null;
        var slots = new Surface[length];
        for (int i = 0; i < slots.Length; i++)
        {
            if (Next(input, ref at) == 0) continue;
            float height = Real(input, ref at);
            int given = Next(input, ref at);
            slots[i] = new(true, height, Extent(input, ref at, given & HasMinX), Extent(input, ref at, given & HasMaxX),
                Extent(input, ref at, given & HasMinZ), Extent(input, ref at, given & HasMaxZ));
        }
        return slots;
    }

    private static float? Extent(in TileCommand input, ref int at, int given)
    {
        float value = Real(input, ref at);
        return given == 0 ? null : value;
    }

    private static TileRow[] Answer(Scene scene, in TileCommand input, ref int at)
    {
        if (Next(input, ref at) == ReachQuery) return [new(1, TileFieldType.I32, (uint)ReachTiles(scene))];
        Key region = Coord(input, ref at);
        int plane = Next(input, ref at);
        try
        {
            return Described(scene, region, plane);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    // O keeps no table. This walks its object and surface loops and records what each slot is placed by.
    private static TileRow[] Described(Scene scene, Key region, int plane)
    {
        World heights = scene.Placed.World.Heights;
        var rows = new List<TileRow>();
        uint count = 0;
        // O answers a plane outside the document, and a catalog without a surface, before it looks at an object.
        if ((uint)plane < (uint)heights.PlaneCount && AnySurface(scene))
            for (int i = 0; i < scene.Placed.Objects.Length; i++)
            {
                if (!Same(heights.Regions[i].Coord, region)) continue;
                Placed[] objects = scene.Placed.Objects[i];
                for (int slot = 0; slot < objects.Length; slot++)
                {
                    if (objects[slot].Plane != plane) continue;
                    int found = Resolve(scene.Placed.Archetypes, objects[slot].Key);
                    if (found < 0 || scene.Surfaces[found] is not { } surfaces) continue;
                    AddObject(rows, scene.Placed.Archetypes[found], surfaces, heights, region, slot, objects[slot]);
                    count += (uint)surfaces.Length;
                }
            }
        TileRow[] described = rows.ToArray();
        var table = new TileRow[described.Length + 1];
        table[0] = new(2, TileFieldType.U32, count);
        for (int i = 0; i < described.Length; i++) table[i + 1] = described[i];
        return table;
    }

    private static void AddObject(List<TileRow> rows, Archetype archetype, Surface[] surfaces, World heights, Key region, int slot, Placed o)
    {
        float tileSize = heights.TileSize;
        bool even = (o.Rotation & 1) == 0;
        int sizeX = even ? archetype.SizeX : archetype.SizeZ, sizeZ = even ? archetype.SizeZ : archetype.SizeX;
        float worldX = (o.X + sizeX / 2f) * tileSize, worldZ = -(o.Z + sizeZ / 2f) * tileSize;
        // O never rebases. The local anchor is the contract's own rule: the exact tile difference, then O's order.
        float localX = ((long)o.X - (long)region.Rx * Size + sizeX / 2f) * tileSize;
        float localZ = -((long)o.Z - (long)region.Rz * Size + sizeZ / 2f) * tileSize;
        float halfX = archetype.SizeX * tileSize * 0.5f, halfZ = archetype.SizeZ * tileSize * 0.5f;
        bool placed = false;
        float anchorY = 0f, cos = 0f, sin = 0f;
        for (int s = 0; s < surfaces.Length; s++)
        {
            Surface surface = surfaces[s];
            float minX = surface.MinX ?? -halfX, maxX = surface.MaxX ?? halfX;
            float minZ = surface.MinZ ?? -halfZ, maxZ = surface.MaxZ ?? halfZ;
            // No point satisfies O's inclusive test between unordered or NaN extents.
            bool valid = surface.Filled && minX <= maxX && minZ <= maxZ;
            if (valid && !placed)
            {
                anchorY = HeightAt(heights, worldX, worldZ, o.Plane);
                TileOracleWitness.PlanarBasis(o.Rotation * (double)TileOracleWitness.DegreesPerRotation + archetype.YawOffset,
                    TileOracleWitness.YawRadians(o.Rotation, archetype.YawOffset), out cos, out sin);
                placed = true;
            }
            Whole(3, region.Rx);
            Whole(4, region.Rz);
            Whole(5, o.Plane);
            rows.Add(new(6, TileFieldType.U32, (uint)slot));
            rows.Add(new(7, TileFieldType.U32, (uint)s));
            rows.Add(new(8, TileFieldType.I64, (ulong)(long)o.Id));
            rows.Add(TileRow.String(9, TileFieldType.RawUtf16LE, ((char)archetype.Key).ToString()));
            Whole(10, o.X);
            Whole(11, o.Z);
            Whole(12, o.Plane);
            Whole(13, sizeX);
            Whole(14, sizeZ);
            rows.Add(new(15, TileFieldType.Bool, valid ? 1u : 0u));
            Metres(16, minX, valid);
            Metres(17, maxX, valid);
            Metres(18, minZ, valid);
            Metres(19, maxZ, valid);
            Metres(20, localX, valid);
            Metres(21, localZ, valid);
            Metres(22, worldX, valid);
            Metres(23, worldZ, valid);
            Metres(24, anchorY, valid);
            Metres(25, surface.Height, valid);
            Metres(26, anchorY + surface.Height, valid);
            Metres(27, cos, valid);
            Metres(28, sin, valid);
            rows.Add(new(29, TileFieldType.Bool, archetype.Roof ? 1u : 0u, Present: valid));
        }

        void Whole(uint id, int value) => rows.Add(new(id, TileFieldType.I32, (uint)value));
        void Metres(uint id, float value, bool present) => rows.Add(new(id, TileFieldType.F32, Bits(value), Present: present));
    }

    private static bool AnySurface(Scene scene)
    {
        for (int i = 0; i < scene.Surfaces.Length; i++)
            if (scene.Surfaces[i] is { Length: > 0 }) return true;
        return false;
    }

    internal static int Resolve(Archetype[] archetypes, int key)
    {
        if (key is EmptyKey or NullKey) return -1;
        for (int i = 0; i < archetypes.Length; i++)
            if (archetypes[i].Key == key) return i;
        return -1;
    }

    internal static int ReachTiles(Scene scene)
    {
        float tileSize = scene.Placed.World.Heights.TileSize;
        bool any = false;
        int side = 0;
        float radius = 0f;
        for (int a = 0; a < scene.Surfaces.Length; a++)
        {
            Archetype archetype = scene.Placed.Archetypes[a];
            if (scene.Surfaces[a] is not { Length: > 0 } surfaces) continue;
            any = true;
            side = Math.Max(side, Math.Max(archetype.SizeX, archetype.SizeZ));
            float halfX = archetype.SizeX * tileSize * 0.5f, halfZ = archetype.SizeZ * tileSize * 0.5f;
            for (int i = 0; i < surfaces.Length; i++)
            {
                Surface s = surfaces[i];
                if (!s.Filled) continue;
                float x = MathF.Max(MathF.Abs(s.MinX ?? -halfX), MathF.Abs(s.MaxX ?? halfX));
                float z = MathF.Max(MathF.Abs(s.MinZ ?? -halfZ), MathF.Abs(s.MaxZ ?? halfZ));
                float corner = MathF.Sqrt(x * x + z * z);
                if (corner > radius) radius = corner;
            }
        }
        if (!any) return -1;
        double tiles = Math.Ceiling(radius / (double)tileSize) + side + 1;
        return tiles < MaxReachTiles ? (int)tiles : MaxReachTiles;
    }

    internal static uint[] List(params uint[][] slots) => MapOracle.Counted(slots);

    internal static uint[] Gap() => [0];

    internal static uint[] Deck(float height, float? minX = null, float? maxX = null, float? minZ = null, float? maxZ = null)
    {
        int given = (minX is null ? 0 : HasMinX) | (maxX is null ? 0 : HasMaxX) | (minZ is null ? 0 : HasMinZ) | (maxZ is null ? 0 : HasMaxZ);
        return [1, Bits(height), Word(given), Bits(minX ?? 0f), Bits(maxX ?? 0f), Bits(minZ ?? 0f), Bits(maxZ ?? 0f)];
    }

    private static uint[] Ask(int rx, int rz, int plane) => [Word(RowsQuery), Word(rx), Word(rz), Word(plane)];

    private static uint[] Reach() => [Word(ReachQuery)];

    private static TileCommand Case(uint step, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Walk(step, Payload(ReadOperation, worlds, queries));
}
