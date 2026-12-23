using System;
using System.Collections.Generic;
using System.Numerics;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.PlacementOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen placement of single collision boxes, and of every box that the objects of a region place.</summary>
internal static class BoxesOracle
{
    internal const uint First = 20100, PlaceOperation = 2;
    internal const int SuppliedQuery = 0, AttachedQuery = 1, RegionQuery = 2, NoList = -1;
    private const int Unblocked = 0, Solid = 1, Wall = 2, WallCorner = 3, Diagonal = 4;
    // The first two offsets give the yaws of the W0c inputs, and two turns of half the first one add up to it.
    private const float W0cFirst = -53.3690071105957f, W0cSecond = 106.7380142211914f, W0cFirstHalf = W0cFirst / 2f;
    private const float NaN = float.NaN, Endless = float.PositiveInfinity, Most = float.MaxValue;

    /// <summary>One slot of a box list. An empty slot has only its flag.</summary>
    internal readonly record struct Box(bool Filled, float MinX, float MaxX, float MinY, float MaxY, float MinZ, float MaxZ, float Yaw);

    /// <summary>The collision kind and the box list of one archetype. Null is an archetype without a list.</summary>
    internal readonly record struct Shape(int Kind, Box[]? Boxes);

    internal readonly record struct Scene(PlacementOracle.Scene Placed, Shape[] Shapes);

    /// <summary>A supplied box with its placement, an object slot with a box slot, or the plane of a region.</summary>
    internal readonly record struct Query(int Mode, Key Region, int ObjectSlot, int BoxSlot, int Plane, Archetype Archetype, Placed Object, Box Box);

    private readonly record struct Source(Key Region, int Plane, int ObjectSlot, int BoxSlot, int Id);

    private readonly record struct PlacedBox(Vector3 Centre, Vector3 HalfExtents, float Bottom, float Top, Quaternion Orientation, float YawDegrees);

    internal static TileCommand[] Cases()
    {
        uint[] straight = Bench(0f), turned = Bench(W0cFirst), level = Rim(0), lowered = Rim(-150);
        uint[] benches = Join(Ask(0, 0, 0), Name(0, 0, 0, 1)), rims = Ask(0, 0, 0);
        return
        [
            Witnesses(20100), Slots(20101), Limits(20102), Lowered(20103), Sums(20104), Failures(20105),
            Case(20106, [straight], benches), Case(20107, [straight, turned], benches),
            Case(20108, [level], rims), Case(20109, [level, lowered], rims),
        ];
    }

    private static TileCommand Witnesses(uint step)
    {
        uint[] heights = Filled(0, At(4, 8, 100), At(5, 8, 300), At(4, 9, 200), At(5, 9, 400));
        uint[] world = Join(Document(1, 1f, Block(0, 0, Bare(heights))), None(), None());
        return Case(step, [world], Join(
            Give(W0cFirst, 0, 0f), Give(W0cSecond, 0, 0f), Give(0f, 0, 90f), Give(0f, 1, -90f), Give(W0cFirstHalf, 0, W0cFirstHalf),
            Give(W0cFirst, 0, -W0cFirst), Give(0f, 2, 0f), Give(0f, -1, 0f)));

        static uint[] Give(float offset, int rotation, float yaw) =>
            Supply(Row('w', 1, 1, offset), Put(0, 'w', 4, 8, rotation), Filling(-0.5f, 1.5f, 0.5f, 2f, 0.25f, 1.25f, yaw));
    }

    private static TileCommand Slots(uint step)
    {
        uint[] post = Filling(-0.5f, 0.5f, 0.25f, 1f, -0.5f, 0.5f), sunk = Filling(0f, 1f, -0.25f, 0.5f, -0.25f, 0.25f);
        uint[] world = Join(Document(2, 1f, Block(0, 0, Bare(Filled(50)), Bare(Unset()))),
            Rows(Row('s', 1, 1, 0f), Row('d', 2, 1, 0f), Row('w', 1, 1, 0f), Row('c', 1, 1, 0f), Row('n', 1, 1, 0f),
                Row('r', 1, 1, 0f, roof: true), Row('e', 1, 1, 0f), Row('u', 1, 1, 0f)),
            Objects(Put(7, 'w', 3, 3), Put(7, 's', 10, 20), Put(7, 's', 10, 20, 1, 1), Put(1, 'c', 3, 3), Put(2, 'n', 3, 3),
                Put(3, 'r', 3, 3), Put(4, 'e', 3, 3), Put(5, 'u', 3, 3), Put(6, 'q', 3, 3), Put(8, 'S', 3, 3), Put(9, EmptyKey, 3, 3),
                Put(10, NullKey, 3, 3), Put(-3, 'd', 12, 22, -1), Put(7, 's', 10, 20)),
            Shaped(Solid, Gap(), post, Filling(1f, -1f, 0.25f, 1f, -0.5f, 0.5f), Filling(-0.5f, 0.5f, 1f, 1f, -0.5f, 0.5f),
                Filling(-0.5f, 0.5f, 0.25f, 1f, NaN, 0.5f), Filling(-0.5f, 0.5f, 0.25f, 1f, -0.5f, 0.5f, Endless), sunk, Gap()),
            Shaped(Diagonal, Gap(), Filling(-1f, 1f, 0.25f, 1f, -0.25f, 0.25f, 90f)), Shaped(Wall, post), Shaped(WallCorner, post),
            Shaped(Unblocked, post), Shaped(Solid, post), [Solid, 0], [Solid, Word(NoList)]);
        return Case(step, [world], Join(Ask(0, 0, 0), Ask(0, 0, 1), Ask(1, 0, 0), Name(0, 0, 1, 6), Name(0, 0, 1, 0), Name(0, 0, 1, 2),
            Name(0, 0, 0, 0), Name(0, 0, 5, 0), Name(0, 0, 8, 0), Name(1, 0, 1, 1)));
    }

    private static TileCommand Limits(uint step)
    {
        float below = BitConverter.UInt32BitsToSingle(Bits(Most) - 1), above = BitConverter.UInt32BitsToSingle(Bits(0.5f) + 1);
        uint[] world = Join(Document(1, 1f, Block(0, 0, Bare(Filled(100)))), None(), None());
        return Case(step, [world], Join(
            Give(-below, below, 0.5f, 1f), Give(-Most, Most, 0.5f, 1f), Give(3e38f, 3.4e38f, 0.5f, 1f),
            Give(-0.5f, Endless, 0.5f, 1f), Give(-0.5f, 0.5f, float.NegativeInfinity, 1f), Give(-0.5f, 0.5f, 0.5f, Endless),
            Give(-0.5f, 0.5f, 0.5f, above), Give(-0.5f, 0.5f, 0.5f, 0.5000002f), Give(0f, float.Epsilon, 0.5f, 1f),
            Turn(3e38f), Turn(3.35e38f)));

        static uint[] Give(float minX, float maxX, float minY, float maxY) =>
            Supply(Row('b', 1, 1, 0f), Put(0, 'b', 10, 20), Filling(minX, maxX, minY, maxY, -0.5f, 0.5f));
        static uint[] Turn(float half) =>
            Supply(Row('b', 1, 1, 0f), Put(0, 'b', 10, 20), Filling(-half, half, 0.5f, 1f, -1e38f, 1e38f, W0cFirst));
    }

    private static TileCommand Lowered(uint step)
    {
        uint[] low = Filled(200, At(13, 10, 50), At(20, 13, 40), At(33, 33, 60), At(63, 21, -30));
        uint[] world = Join(Document(2, 1f, Block(0, 0, Bare(low), Bare(Unset())), Block(2, 0, Bare(Filled(300)), Bare(Unset()))),
            Rows(Row('l', 1, 1, 0f), Row('t', 1, 1, 0f), Row('f', 1, 1, W0cFirst), Row('k', 1, 1, 0f)),
            Objects(Put(1, 'l', 10, 10), Put(2, 't', 20, 10), Put(3, 't', 20, 10, 1), Put(4, 'f', 30, 30), Put(5, 'l', 62, 30),
                Put(6, 'l', 62, 30, 0, 1), Put(7, 'k', 64, 20)), None(),
            Shaped(Solid, Wide(0.25f), Wide(float.Epsilon), Wide(0f), Wide(-0f), Wide(-0.25f), Wide(-3f)),
            Shaped(Diagonal, Long(0f), Long(90f)), Shaped(Solid, Long(0f)), Shaped(Solid, Filling(-0.5f, 0.5f, 0f, 1f, -0.5f, 0.5f)));
        return Case(step, [world], Join(Ask(0, 0, 0), Ask(0, 0, 1)));

        static uint[] Wide(float minY) => Filling(-2f, 2f, minY, 1f, -0.5f, 0.5f);
        static uint[] Long(float yaw) => Filling(-0.25f, 0.25f, 0f, 1f, -3f, 3f, yaw);
    }

    private static TileCommand Sums(uint step)
    {
        const int odd = 372829;
        const float absorbed = 1e-6f, least = float.Epsilon, dropped = 3e-6f, rounded = 16.738016128540039f;
        uint[] world = Join(Document(1, 1f, Block(0, 0, Bare(Filled(100)))), None(), None());
        return Case(step, [world], Join(
            Give(0f, 2, 0f), Give(0f, 2, absorbed), Give(0f, 0, least), Give(0f, odd, 0f), Give(0f, odd - 1, 90f), Give(dropped, 1, rounded)));

        static uint[] Give(float offset, int rotation, float yaw) =>
            Supply(Row('b', 1, 1, offset), Put(0, 'b', 10, 20, rotation), Filling(-1f, 2f, 0.25f, 1f, -0.5f, 0.5f, yaw));
    }

    private static TileCommand Failures(uint step)
    {
        uint[] cut = Bare(Layer(66, 25)), whole = Bare(Filled(25)), lifted = Bare(Unset());
        uint[] near = Filling(-0.5f, 0.5f, 0.25f, 1f, -0.5f, 0.5f), wide = Filling(-0.5f, 1.5f, 0f, 1f, -0.5f, 0.5f);
        uint[] reversed = Filling(1f, -1f, 0.25f, 1f, -0.5f, 0.5f), endless = Filling(-0.5f, Endless, 0.25f, 1f, -0.5f, 0.5f);
        uint[] world = Join(
            Document(2, 1f, Block(0, 0, cut, lifted), Block(2, 0, cut, lifted), Block(4, 0, whole, lifted), Block(6, 0, whole)),
            Rows(Row('a', 1, 1, 0f), Row('b', 1, 1, 0f), Row('v', 1, 1, 0f), Row('i', 1, 1, 0f)),
            Objects(Put(1, 'a', 0, 0), Put(2, 'v', 1, 0), Put(3, 'i', 0, 0), Put(4, 'i', 1, 0), Put(5, 'a', 1, 0), Put(6, 'b', 0, 0)),
            Objects(Put(7, 'v', 129, 0), Put(8, 'v', 129, 0, 0, 2), Put(9, 'v', 129, 0, 0, -1)),
            Objects(Put(10, 'a', 256, 0), Hole(), Put(11, 'a', 256, 0)),
            Objects(Put(12, 'v', 384, 0, 0, 1), Put(13, 'a', 384, 0, 0, 2), Put(14, 'a', 384, 0, 0, 1)),
            Shaped(Solid, near), Shaped(Solid, near, wide), Shaped(Solid, reversed, Gap()), Shaped(Solid, endless));
        return Case(step, [world], Join(
            Name(0, 0, 0, 0), Name(0, 0, 1, 0), Name(0, 0, 2, 0), Name(0, 0, 3, 0), Name(0, 0, 4, 0), Name(0, 0, 5, 0), Name(0, 0, 5, 1),
            Ask(0, 0, 0), Ask(2, 0, 0), Ask(2, 0, 2), Ask(2, 0, -1), Name(4, 0, 0, 0), Name(4, 0, 1, 0), Ask(4, 0, 0), Ask(4, 0, 1),
            Name(6, 0, 0, 0), Name(6, 0, 1, 0), Name(6, 0, 2, 0), Ask(6, 0, 2), Ask(6, 0, 1), Ask(6, 0, 0)));
    }

    private static uint[] Bench(float yaw) => Join(Document(1, 1f, Block(0, 0, Bare(Filled(50)))),
        Rows(Row('b', 2, 1, 0f), Row('c', 1, 1, 0f)), Objects(Put(1, 'b', 10, 10), Put(2, 'c', 20, 10, 1)),
        Shaped(Solid, Filling(-1f, 1f, 0.5f, 1f, -0.25f, 0.25f, 90f), Filling(-1f, 1f, 0.5f, 1f, -0.25f, 0.25f, yaw)),
        Shaped(Solid, Filling(-1f, 1f, 0.5f, 1f, -0.25f, 0.25f)));

    private static uint[] Rim(int cm) => Join(Document(1, 1.3f, Block(0, 0, Bare(Filled(0, At(13, 10, cm))))),
        Rows(Row('p', 1, 1, 0f)), Objects(Put(1, 'p', 10, 10)),
        Shaped(Solid, Filling(-2f, 2f, 0.5f, 1f, -0.5f, 0.5f), Filling(-2f, 2f, 0f, 1f, -0.5f, 0.5f)));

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
        for (int i = 0; i < scenes.Length; i++)
        {
            PlacementOracle.Scene placed = ReadScene(input, ref at);
            var shapes = new Shape[placed.Archetypes.Length];
            for (int shape = 0; shape < shapes.Length; shape++) shapes[shape] = new(Next(input, ref at), ReadList(input, ref at));
            scenes[i] = new(placed, shapes);
        }
        return scenes;
    }

    private static Box[]? ReadList(in TileCommand input, ref int at)
    {
        int length = Next(input, ref at);
        if (length == NoList) return null;
        var slots = new Box[length];
        for (int i = 0; i < slots.Length; i++)
            if (Next(input, ref at) != 0) slots[i] = ReadBox(input, ref at);
        return slots;
    }

    private static Box ReadBox(in TileCommand input, ref int at) => new(true, Real(input, ref at), Real(input, ref at),
        Real(input, ref at), Real(input, ref at), Real(input, ref at), Real(input, ref at), Real(input, ref at));

    internal static Query ReadQuery(in TileCommand input, ref int at)
    {
        int mode = Next(input, ref at);
        if (mode == SuppliedQuery) return new(mode, default, 0, 0, 0, ReadArchetype(input, ref at), ReadPlaced(input, ref at), ReadBox(input, ref at));
        Key region = Coord(input, ref at);
        return mode == AttachedQuery
            ? new(mode, region, Next(input, ref at), Next(input, ref at), 0, default, default, default)
            : new(mode, region, 0, 0, Next(input, ref at), default, default, default);
    }

    private static TileRow[] Answer(Scene scene, Query query)
    {
        World world = scene.Placed.World.Heights;
        var rows = new List<TileRow>();
        try
        {
            if (query.Mode == RegionQuery) return PlacedBoxes(scene, query.Region, query.Plane);
            Archetype archetype = query.Archetype;
            Placed o = query.Object;
            Box box = query.Box;
            bool attached = query.Mode == AttachedQuery;
            if (attached && !TryNamed(scene, query, out archetype, out o, out box))
            {
                rows.Add(new(2, TileFieldType.Bool, 0));
                AddFields(rows, default, default, false, false);
                return rows.ToArray();
            }
            bool found = TryPlace(world, archetype, o, box, out PlacedBox placed);
            rows.Add(new(2, TileFieldType.Bool, found ? 1u : 0u));
            Source source = found && attached ? new(query.Region, o.Plane, query.ObjectSlot, query.BoxSlot, o.Id) : default;
            AddFields(rows, source, placed, found && attached, found);
            return rows.ToArray();
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static bool TryNamed(Scene scene, Query query, out Archetype archetype, out Placed o, out Box box)
    {
        archetype = default;
        o = default;
        box = default;
        int region = IndexOf(scene, query.Region);
        if (region < 0) return false;
        o = scene.Placed.Objects[region][query.ObjectSlot];
        int found = Resolve(scene.Placed.Archetypes, o.Key);
        if (found < 0) return false;
        archetype = scene.Placed.Archetypes[found];
        box = scene.Shapes[found].Boxes![query.BoxSlot];
        return true;
    }

    // The object and box loops of AddObjects and AddBoxes, over the objects of one region and plane.
    private static TileRow[] PlacedBoxes(Scene scene, Key region, int plane)
    {
        var rows = new List<TileRow>();
        uint count = 0;
        int index = IndexOf(scene, region);
        Placed[] objects = index < 0 ? new Placed[0] : scene.Placed.Objects[index];
        for (int slot = 0; slot < objects.Length; slot++)
        {
            Placed o = objects[slot];
            if (o.Plane != plane) continue;
            int found = Resolve(scene.Placed.Archetypes, o.Key);
            if (found < 0 || !Describes(scene.Placed.Archetypes[found], scene.Shapes[found])) continue;
            Box[] boxes = scene.Shapes[found].Boxes!;
            for (int i = 0; i < boxes.Length; i++)
            {
                if (!TryPlace(scene.Placed.World.Heights, scene.Placed.Archetypes[found], o, boxes[i], out PlacedBox placed)) continue;
                AddFields(rows, new(region, plane, slot, i, o.Id), placed, true, true);
                count++;
            }
        }
        TileRow[] described = rows.ToArray();
        var table = new TileRow[described.Length + 1];
        table[0] = new(1, TileFieldType.U32, count);
        for (int i = 0; i < described.Length; i++) table[i + 1] = described[i];
        return table;
    }

    private static int IndexOf(Scene scene, Key region)
    {
        for (int i = 0; i < scene.Placed.Objects.Length; i++)
            if (Same(scene.Placed.World.Heights.Regions[i].Coord, region)) return i;
        return -1;
    }

    private static int Resolve(Archetype[] archetypes, int key)
    {
        if (key is EmptyKey or NullKey) return -1;
        for (int i = 0; i < archetypes.Length; i++)
            if (archetypes[i].Key == key) return i;
        return -1;
    }

    private static bool Describes(Archetype archetype, Shape shape) =>
        !archetype.Roof && shape.Boxes is { Length: > 0 } && shape.Kind is Solid or Diagonal;

    private static bool TryPlace(World document, Archetype archetype, Placed o, Box box, out PlacedBox placed)
    {
        placed = default;
        if (!box.Filled) return false;
        float minX = box.MinX, maxX = box.MaxX, minY = box.MinY, maxY = box.MaxY, minZ = box.MinZ, maxZ = box.MaxZ;
        float boxYaw = box.Yaw;
        if (!(minX < maxX && minY < maxY && minZ < maxZ) || !IsFinite(boxYaw)) return false;

        bool even = (o.Rotation & 1) == 0;
        int sizeX = even ? archetype.SizeX : archetype.SizeZ, sizeZ = even ? archetype.SizeZ : archetype.SizeX;
        float anchorX = (o.X + sizeX / 2f) * document.TileSize, anchorZ = -(o.Z + sizeZ / 2f) * document.TileSize;
        TileOracleWitness.PlanarBasis(o.Rotation * (double)TileOracleWitness.DegreesPerRotation + archetype.YawOffset,
            TileOracleWitness.YawRadians(o.Rotation, archetype.YawOffset), out float cos, out float sin);
        float standing = HeightAt(document, anchorX, anchorZ, o.Plane);

        double localX = ((double)minX + maxX) * 0.5, localZ = ((double)minZ + maxZ) * 0.5;
        double halfX = ((double)maxX - minX) * 0.5, halfZ = ((double)maxZ - minZ) * 0.5;
        double centreX = anchorX + localX * cos + localZ * sin;
        double centreZ = anchorZ + localZ * cos - localX * sin;

        double turnDegrees =
            o.Rotation * (double)TileOracleWitness.DegreesPerRotation + archetype.YawOffset + boxYaw;
        float turn = o.Rotation * TileOracleWitness.DegreesPerRotation + archetype.YawOffset + boxYaw;
        float yawRadians = -turn * (MathF.PI / 180f);
        TileOracleWitness.PlanarBasis(turnDegrees, yawRadians, out float boxCos, out float boxSin);
        bool quarterTurn = (boxCos == 0f && MathF.Abs(boxSin) == 1f) || (boxSin == 0f && MathF.Abs(boxCos) == 1f);

        double top = (double)standing + maxY;
        double bottom = (double)standing + minY;
        if (minY <= 0f)
        {
            double spanX = MathF.Abs(boxCos) * halfX + MathF.Abs(boxSin) * halfZ;
            double spanZ = MathF.Abs(boxSin) * halfX + MathF.Abs(boxCos) * halfZ;
            LowestOracle.Corners range = LowestOracle.CornersUnder(document,
                new(centreX - spanX, centreX + spanX, centreZ - spanZ, centreZ + spanZ));
            bottom = Math.Min(bottom, LowestOracle.LowestCornerCm(document, o.Plane, range.X0, range.X1, range.Z0, range.Z1, out _) * 0.01f);
        }

        if (quarterTurn && boxSin != 0f) (halfX, halfZ) = (halfZ, halfX);
        var centre = new Vector3((float)centreX, (float)((bottom + top) * 0.5), (float)centreZ);
        var halfExtents = new Vector3((float)halfX, (float)((top - bottom) * 0.5), (float)halfZ);
        Quaternion orientation = quarterTurn
            ? Quaternion.Identity
            : TileOracleWitness.YawOrientation(yawRadians);
        float bottomAt = (float)bottom, topAt = (float)top;
        if (!HoldsBox(centre, halfExtents, bottomAt, topAt, orientation)) return false;

        placed = new(centre, halfExtents, bottomAt, topAt, orientation, quarterTurn ? 0f : turn);
        return true;
    }

    private static bool HoldsBox(Vector3 centre, Vector3 halfExtents, float bottom, float top, Quaternion orientation)
    {
        if (!(Finite(centre) && Positive(halfExtents.X) && Positive(halfExtents.Y) && Positive(halfExtents.Z)
              && IsFinite(bottom) && IsFinite(top) && bottom < top
              && IsFinite(orientation.X) && IsFinite(orientation.Y) && IsFinite(orientation.Z)
              && IsFinite(orientation.W) && MathF.Abs(orientation.LengthSquared() - 1f) < 1e-3f))
            return false;
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
                for (int z = -1; z <= 1; z += 2)
                {
                    Vector3 absolute = Vector3.Transform(new Vector3(x, y, z) * halfExtents, orientation) + centre;
                    min = Vector3.Min(min, absolute);
                    max = Vector3.Max(max, absolute);
                }
        return IsFinite(Down(min.X)) && IsFinite(Down(min.Y)) && IsFinite(Down(min.Z))
            && IsFinite(Up(max.X)) && IsFinite(Up(max.Y)) && IsFinite(Up(max.Z));
    }

    private static bool Finite(Vector3 value) => IsFinite(value.X) && IsFinite(value.Y) && IsFinite(value.Z);

    private static bool Positive(float value) => value > 0f && IsFinite(value);

    private static bool IsFinite(float value) => (Bits(value) & 0x7FFFFFFFu) < 0x7F800000u;

    private static float Down(float x)
    {
        uint bits = Bits(x);
        if ((bits & 0x7FFFFFFFu) > 0x7F800000u || bits == 0xFF800000u) return x;
        return BitConverter.UInt32BitsToSingle(bits << 1 == 0u ? 0x80000001u : bits + ((bits >> 31) << 1) - 1u);
    }

    private static float Up(float x)
    {
        uint bits = Bits(x);
        if ((bits & 0x7FFFFFFFu) > 0x7F800000u || bits == 0x7F800000u) return x;
        return BitConverter.UInt32BitsToSingle(bits << 1 == 0u ? 0x00000001u : bits + 1u - ((bits >> 31) << 1));
    }

    private static void AddFields(List<TileRow> rows, Source source, PlacedBox box, bool sourced, bool found)
    {
        rows.Add(new(3, TileFieldType.I32, (uint)source.Region.Rx, Present: sourced));
        rows.Add(new(4, TileFieldType.I32, (uint)source.Region.Rz, Present: sourced));
        rows.Add(new(5, TileFieldType.I32, (uint)source.Plane, Present: sourced));
        rows.Add(new(6, TileFieldType.U32, (uint)source.ObjectSlot, Present: sourced));
        rows.Add(new(7, TileFieldType.U32, (uint)source.BoxSlot, Present: sourced));
        rows.Add(new(8, TileFieldType.I64, (ulong)(long)source.Id, Present: sourced));
        Metres(9, box.Centre.X);
        Metres(10, box.Centre.Y);
        Metres(11, box.Centre.Z);
        Metres(12, box.HalfExtents.X);
        Metres(13, box.HalfExtents.Y);
        Metres(14, box.HalfExtents.Z);
        Metres(15, box.Bottom);
        Metres(16, box.Top);
        Metres(17, box.YawDegrees);
        Metres(18, box.Orientation.X);
        Metres(19, box.Orientation.Y);
        Metres(20, box.Orientation.Z);
        Metres(21, box.Orientation.W);

        void Metres(uint id, float value) => rows.Add(new(id, TileFieldType.F32, Bits(value), Present: found));
    }

    private static uint[] Gap() => [0];

    private static uint[] Filling(float minX, float maxX, float minY, float maxY, float minZ, float maxZ, float yaw = 0f) =>
        [1, Bits(minX), Bits(maxX), Bits(minY), Bits(maxY), Bits(minZ), Bits(maxZ), Bits(yaw)];

    private static uint[] Shaped(int kind, params uint[][] slots) => Join([Word(kind)], MapOracle.Counted(slots));

    private static uint[] Ask(int rx, int rz, int plane) => [RegionQuery, Word(rx), Word(rz), Word(plane)];

    private static uint[] Name(int rx, int rz, int objectSlot, int boxSlot) =>
        [AttachedQuery, Word(rx), Word(rz), Word(objectSlot), Word(boxSlot)];

    // A supplied object and a supplied box are never null, so both drop the presence word of a slot.
    private static uint[] Supply(Archetype archetype, uint[] placed, uint[] box) =>
        Join([SuppliedQuery], Words(archetype), Unmarked(placed), Unmarked(box));

    private static uint[] Unmarked(uint[] slot)
    {
        var words = new uint[slot.Length - 1];
        for (int i = 0; i < words.Length; i++) words[i] = slot[i + 1];
        return words;
    }

    private static TileCommand Case(uint step, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Boxes(step, Payload(PlaceOperation, worlds, queries));
}
