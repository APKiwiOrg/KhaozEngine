using System;
using System.Collections.Generic;
using System.Numerics;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.BoxesOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.PlacementOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.WalkRowsOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen order and shapes of the authored boxes and walk decks that TileColliderBuilder makes for one region.</summary>
internal static class PhysicsRowsOracle
{
    internal const uint First = 20200, ReadRowsOperation = 3;
    private const int NoBoxes = -1, Unblocked = 0, Solid = 1, Wall = 2, Diagonal = 4, ObjectKind = 3, WalkSurfaceKind = 4;
    // The offsets give the yaws of the first two W0c inputs, the last one from an odd turn.
    private const float W0cFirst = -53.3690071105957f, W0cSecond = 106.7380142211914f, W0cSecondOn = 16.738014221191406f;

    /// <summary>The collision kind and box list follow the archetypes of a world with walk surfaces.</summary>
    internal readonly record struct Scene(WalkRowsOracle.Scene Walk, Shape[] Shapes);

    internal readonly record struct Query(Key Region, int Plane, float Thickness);

    private readonly record struct Source(int Kind, Key Region, Placed Object, int ObjectSlot, int PartSlot);

    internal static TileCommand[] Cases()
    {
        uint[] straight = Ramp(0f), turned = Ramp(W0cSecondOn);
        return
        [
            Regions(20200), Ties(20201), Exclusions(20202), Turns(20203), Overflows(20204), Failures(20205),
            Case(20206, [straight], Ask(0, 0, 0.3f)), Case(20207, [straight, turned], Ask(0, 0, 0.3f)),
            Case(20208, [turned], Ask(0, 0, 0.3f)), Case(20209, [turned], Ask(0, 0, 0.6f)),
        ];
    }

    private static TileCommand Regions(uint step)
    {
        uint[] world = Join(Document(1, 1f, Level(0, 0, 100), Level(1, 0, 200), Level(0, 1, 300)), Rows(Row('p', 1, 1, 0f)),
            Objects(Put(5, 'p', 10, 30), Put(9, 'p', 10, 20)), Objects(Put(3, 'p', 64, 20)), Objects(Put(4, 'p', 10, 70), Put(2, 'p', 8, 70)),
            List(Deck(1.25f)), Shaped(Solid, Crate(), Filling(-2f, 2f, 0f, 1f, -0.5f, 0.5f)));
        return Case(step, [world], Join(Ask(0, 1, 0.25f), Ask(1, 0, 0.25f), Ask(0, 0, 0.25f)));
    }

    private static TileCommand Ties(uint step)
    {
        uint[] world = Join(Document(1, 1f, Level(0, 0, 100)), Rows(Row('a', 1, 1, 0f), Row('b', 2, 1, 0f)),
            Objects(Put(7, 'a', 12, 10), Put(7, 'b', 12, 10), Put(3, 'a', 12, 10), Put(9, 'b', 5, 10), Put(1, 'a', 20, 4), Put(-2, 'b', 2, 30),
                Put(7, 'a', 12, 10)),
            List(Deck(1f)), List(Gap(), Deck(0.5f, maxX: 0.25f)), Shaped(Solid, Crate()), Unboxed(Unblocked));
        return Case(step, [world], Ask(0, 0, 0.25f));
    }

    private static TileCommand Exclusions(uint step)
    {
        uint[] reversed = Filling(1f, -1f, 0.25f, 1f, -0.5f, 0.5f), deck = List(Deck(1f));
        uint[] world = Join(Document(2, 1f, Block(0, 0, Bare(Filled(50)), Bare(Unset()))),
            Rows(Row('s', 1, 1, 0f), Row('d', 1, 1, 0f), Row('w', 1, 1, 0f), Row('n', 1, 1, 0f), Row('r', 1, 1, 0f, roof: true), Row('f', 1, 1, 0f),
                Row('e', 1, 1, 0f), Row('h', 1, 1, 0f)),
            Objects(Put(1, 's', 10, 20), Put(2, 'd', 10, 20), Put(3, 'w', 10, 20), Put(4, 'n', 10, 20), Put(5, 'r', 10, 20), Put(6, 'f', 10, 20),
                Put(7, 'e', 10, 20), Put(8, 'h', 10, 20), Put(9, 'q', 10, 20), Put(10, 'S', 10, 20), Put(11, EmptyKey, 10, 20),
                Put(12, NullKey, 10, 20), Put(13, 's', 10, 20, plane: 1)),
            List(Gap(), Deck(1f, minX: 1f, maxX: -1f), Deck(1f, minX: 0.5f, maxX: 0.5f), Deck(1f, minZ: float.NaN), Deck(1f)),
            None(), deck, deck, deck, deck, [Word(WalkRowsOracle.NoList)], List(Deck(1e9f)),
            Shaped(Solid, Gap(), reversed, Crate()), Shaped(Diagonal, Crate()), Shaped(Wall, Crate()), Unboxed(Unblocked),
            Shaped(Solid, Crate()), Unboxed(Solid), [Word(Solid), 0], Unboxed(Unblocked));
        return Case(step, [world], Join(Ask(0, 0, 0.25f), Ask(0, 0, 0f), Ask(0, 0, float.NaN)));
    }

    private static TileCommand Turns(uint step)
    {
        uint[] world = Join(Document(1, 1.3f, Level(0, 0, 70)), Rows(Row('f', 3, 2, W0cFirst), Row('s', 2, 1, W0cSecond), Row('q', 1, 2, 0f)),
            Objects(Put(1, 'f', 10, 20), Put(2, 's', 10, 20), Put(3, 'q', 30, 20, 1), Put(4, 'q', 30, 24, 2), Put(5, 'q', 30, 28, -1)),
            List(Deck(1.25f, -2.3f, 0.7f, -0.9f, 1.9f)), List(Deck(1.25f, 0.1f, 2.3f, -0.7f, 0.6f)), List(Deck(1.25f), Deck(1f, -0.25f, 1f, -1.5f, 0.5f)),
            Shaped(Solid, Filling(-0.5f, 1.5f, 0.5f, 2f, 0.25f, 1.25f)), Unboxed(Unblocked),
            Shaped(Solid, Filling(-0.5f, 1.5f, 0.5f, 2f, 0.25f, 1.25f, -90f)));
        return Case(step, [world], Ask(0, 0, 0.3f));
    }

    private static TileCommand Overflows(uint step)
    {
        uint[] world = Join(Document(1, 2e37f, Level(0, -1, 100), Level(-1, -1, 100)), Rows(Row('t', 1, 1, W0cFirst), Row('u', 1, 1, 0f)),
            Objects(Put(1, 't', 10, -12), Put(2, 'u', 0, -1)), Objects(Put(3, 't', -12, -12)),
            List(Deck(0.5f, 2.75e38f, 3.15e38f, -3.1e38f, -2.75e38f), Deck(0.5f, 2.9e38f, 3.2e38f, 2.8e38f, 3.15e38f)),
            List(Deck(0.5f, 2e38f, 3.2e38f), Deck(0.5f, -3e38f, 3.1e38f)), Unboxed(Unblocked), Unboxed(Unblocked));
        return Case(step, [world], Join(Ask(0, -1, 0.25f), Ask(-1, -1, 0.25f)));
    }

    private static TileCommand Failures(uint step)
    {
        uint[] cut = Bare(Layer(66, 25));
        uint[] world = Join(Document(1, 1f, Block(0, 0, cut), Level(2, 0, 25), Level(4, 0, 25), Block(6, 0, cut)),
            Rows(Row('a', 1, 1, 0f), Row('n', 1, 1, 0f), Row('r', 1, 1, 0f, roof: true), Row('f', 1, 1, 0f)),
            Objects(Put(1, 'a', 0, 0), Put(2, 'n', 1, 0)), Objects(Put(3, 'n', 129, 0)), Objects(Put(4, 'a', 257, 0), Hole()),
            Objects(Put(5, 'r', 385, 0), Put(6, 'f', 385, 0), Put(7, 'q', 385, 0), Put(8, 'a', 385, 0, plane: 1)),
            List(Deck(1f)), List(Gap(), Deck(1f, minX: 1f, maxX: -1f)), List(Deck(1f)), None(),
            Shaped(Solid, Crate()), Unboxed(Unblocked), Unboxed(Unblocked), Unboxed(Solid));
        return Case(step, [world], Join(Ask(0, 0, 0.25f), Ask(2, 0, 0.25f), Ask(4, 0, 0.25f), Ask(6, 0, 0.25f)));
    }

    // The first quaternion of O turns the box and stays. The second one turns the deck.
    private static uint[] Ramp(float offset) => Join(Document(1, 1.3f, Level(0, 0, 70)), Rows(Row('b', 1, 1, W0cFirst), Row('d', 2, 1, offset)),
        Objects(Put(1, 'b', 10, 20), Put(2, 'd', 20, 20, 1)), None(), List(Deck(1.25f, -2.3f, 0.7f, -0.9f, 1.9f)),
        Shaped(Solid, Crate()), Unboxed(Unblocked));

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        if (input.Word(0) != ReadRowsOperation) throw new InvalidOperationException();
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
        for (int i = 0; i < scenes.Length; i++)
        {
            WalkRowsOracle.Scene walk = ReadWalkScene(input, ref at);
            scenes[i] = new(walk, ReadShapes(input, ref at, walk.Surfaces.Length));
        }
        return scenes;
    }

    internal static Query ReadQuery(in TileCommand input, ref int at) =>
        new(Coord(input, ref at), Next(input, ref at), Real(input, ref at));

    private static TileRow[] Answer(Scene scene, Query query)
    {
        int region = IndexOf(scene.Walk.Placed, query.Region);
        if (region < 0) throw new InvalidOperationException();
        try
        {
            Placed[] objects = scene.Walk.Placed.Objects[region];
            int[] placed = PlacedObjects(objects, query.Plane);
            var boxes = new List<TileRow>();
            var decks = new List<TileRow>();
            uint boxCount = AddObjects(boxes, scene, query, objects, placed), deckCount = AddWalkSurfaces(decks, scene, query, objects, placed);
            return Table(boxCount, boxes.ToArray(), deckCount, decks.ToArray());
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    // OrderBy, ThenBy and ThenBy keep equal keys in list order, and so does this insertion.
    private static int[] PlacedObjects(Placed[] objects, int plane)
    {
        int count = 0;
        for (int i = 0; i < objects.Length; i++)
            if (objects[i].Plane == plane) count++;
        var sorted = new int[count];
        int next = 0;
        for (int slot = 0; slot < objects.Length; slot++)
        {
            if (objects[slot].Plane != plane) continue;
            int to = next++;
            for (; to > 0 && Before(objects[slot], objects[sorted[to - 1]]); to--) sorted[to] = sorted[to - 1];
            sorted[to] = slot;
        }
        return sorted;
    }

    private static bool Before(Placed left, Placed right) =>
        left.Z != right.Z ? left.Z < right.Z : left.X != right.X ? left.X < right.X : left.Id < right.Id;

    private static uint AddObjects(List<TileRow> rows, Scene scene, Query query, Placed[] objects, int[] placed)
    {
        uint count = 0;
        for (int i = 0; i < placed.Length; i++)
        {
            Placed o = objects[placed[i]];
            int found = Resolve(scene.Walk.Placed.Archetypes, o.Key);
            if (found < 0 || !Describes(scene.Walk.Placed.Archetypes[found], scene.Shapes[found])) continue;
            Box[] boxes = scene.Shapes[found].Boxes!;
            for (int slot = 0; slot < boxes.Length; slot++)
            {
                if (!TryPlace(scene.Walk.Placed.World.Heights, scene.Walk.Placed.Archetypes[found], o, boxes[slot], out PlacedBox box)) continue;
                AddFields(rows, new(ObjectKind, query.Region, o, placed[i], slot), box.Centre, box.HalfExtents, box.Orientation);
                count++;
            }
        }
        return count;
    }

    private static uint AddWalkSurfaces(List<TileRow> rows, Scene scene, Query query, Placed[] objects, int[] placed)
    {
        World document = scene.Walk.Placed.World.Heights;
        float tileSize = document.TileSize, thickness = query.Thickness;
        uint count = 0;
        for (int i = 0; i < placed.Length; i++)
        {
            Placed o = objects[placed[i]];
            int found = Resolve(scene.Walk.Placed.Archetypes, o.Key);
            if (found < 0 || scene.Walk.Placed.Archetypes[found].Roof || scene.Walk.Surfaces[found] is not { Length: > 0 } surfaces) continue;
            Archetype archetype = scene.Walk.Placed.Archetypes[found];

            bool even = (o.Rotation & 1) == 0;
            int sizeX = even ? archetype.SizeX : archetype.SizeZ, sizeZ = even ? archetype.SizeZ : archetype.SizeX;
            float anchorX = (o.X + sizeX / 2f) * tileSize, anchorZ = -(o.Z + sizeZ / 2f) * tileSize;
            float yaw = TileOracleWitness.YawRadians(o.Rotation, archetype.YawOffset);
            TileOracleWitness.PlanarBasis(o.Rotation * (double)TileOracleWitness.DegreesPerRotation + archetype.YawOffset, yaw,
                out float cos, out float sin);
            float anchorY = HeightAt(document, anchorX, anchorZ, o.Plane);
            float footX = archetype.SizeX * tileSize * 0.5f, footZ = archetype.SizeZ * tileSize * 0.5f;
            bool quarterTurn = (cos == 0f && MathF.Abs(sin) == 1f) || (sin == 0f && MathF.Abs(cos) == 1f);
            Quaternion orientation = quarterTurn ? Quaternion.Identity : TileOracleWitness.YawOrientation(yaw);

            for (int slot = 0; slot < surfaces.Length; slot++)
            {
                Surface surface = surfaces[slot];
                if (!surface.Filled) continue;
                float minX = surface.MinX ?? -footX, maxX = surface.MaxX ?? footX;
                float minZ = surface.MinZ ?? -footZ, maxZ = surface.MaxZ ?? footZ;
                if (!(minX < maxX && minZ < maxZ)) continue;

                double localX = ((double)minX + maxX) * 0.5, localZ = ((double)minZ + maxZ) * 0.5;
                float halfX = (float)(((double)maxX - minX) * 0.5), halfZ = (float)(((double)maxZ - minZ) * 0.5);
                float centreX = anchorX + (float)localX * cos + (float)localZ * sin;
                float centreZ = anchorZ + (float)localZ * cos - (float)localX * sin;
                if (!IsFinite(centreX)) centreX = (float)(anchorX + localX * cos + localZ * sin);
                if (!IsFinite(centreZ)) centreZ = (float)(anchorZ + localZ * cos - localX * sin);
                if (quarterTurn && sin != 0f) (halfX, halfZ) = (halfZ, halfX);

                float top = (float)((double)anchorY + surface.Height);
                float bottom = (float)((double)top - thickness);
                var centre = new Vector3(centreX, (float)((double)top - thickness * 0.5f), centreZ);
                var halfExtents = new Vector3(halfX, thickness * 0.5f, halfZ);
                if (!HoldsBox(centre, halfExtents, bottom, top, orientation)) continue;
                AddFields(rows, new(WalkSurfaceKind, query.Region, o, placed[i], slot), centre, halfExtents, orientation);
                count++;
            }
        }
        return count;
    }

    private static TileRow[] Table(uint boxCount, TileRow[] boxes, uint deckCount, TileRow[] decks)
    {
        var table = new TileRow[2 + boxes.Length + decks.Length];
        table[0] = new(1, TileFieldType.U32, boxCount);
        table[1] = new(2, TileFieldType.U32, deckCount);
        for (int i = 0; i < boxes.Length; i++) table[2 + i] = boxes[i];
        for (int i = 0; i < decks.Length; i++) table[2 + boxes.Length + i] = decks[i];
        return table;
    }

    private static void AddFields(List<TileRow> rows, Source source, Vector3 centre, Vector3 halfExtents, Quaternion orientation)
    {
        rows.Add(new(3, TileFieldType.U8, (uint)source.Kind));
        rows.Add(new(4, TileFieldType.I32, (uint)source.Region.Rx));
        rows.Add(new(5, TileFieldType.I32, (uint)source.Region.Rz));
        rows.Add(new(6, TileFieldType.I32, (uint)source.Object.Plane));
        rows.Add(new(7, TileFieldType.U32, (uint)source.ObjectSlot));
        rows.Add(new(8, TileFieldType.U32, (uint)source.PartSlot));
        rows.Add(new(9, TileFieldType.I64, (ulong)(long)source.Object.Id));
        Metres(10, centre.X);
        Metres(11, centre.Y);
        Metres(12, centre.Z);
        Metres(13, halfExtents.X);
        Metres(14, halfExtents.Y);
        Metres(15, halfExtents.Z);
        Metres(16, orientation.X);
        Metres(17, orientation.Y);
        Metres(18, orientation.Z);
        Metres(19, orientation.W);

        void Metres(uint id, float value) => rows.Add(new(id, TileFieldType.F32, Bits(value)));
    }

    private static uint[] Level(int rx, int rz, int cm) => Block(rx, rz, Bare(Filled(cm)));

    // Half a metre each way, from a quarter of a metre up to one metre.
    private static uint[] Crate() => Filling(-0.5f, 0.5f, 0.25f, 1f, -0.5f, 0.5f);

    private static uint[] Unboxed(int kind) => [Word(kind), Word(NoBoxes)];

    private static uint[] Ask(int rx, int rz, float thickness) => [Word(rx), Word(rz), 0, Bits(thickness)];

    private static TileCommand Case(uint step, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Boxes(step, Payload(ReadRowsOperation, worlds, queries));
}
