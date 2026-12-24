using System;
using System.Collections.Generic;
using System.Numerics;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.GroundRayOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.PlacementOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.WalkRowsOracle;
using Scene = KhaozEngine.Tests.WorldData.Tiles.Oracle.WalkRowsOracle.Scene;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen height and ray queries of TileWalkSurfaces without their two filters, over the worlds of the walk row steps.</summary>
internal static class WalkOracle
{
    internal const uint First = 19100, SampleOperation = 2, RaycastOperation = 3;
    private const int Size = 64;
    private const float MaxTileCoordinate = 1 << 28;

    internal static TileCommand[] Cases()
    {
        uint[] stacked = Join(Document(1, 1f, Block(0, 0, Bare(Filled(50)))), Rows(Row('l', 1, 1, 0f), Row('h', 1, 1, 0f)),
            Objects(Put(9, 'l', 10, 10), Put(2, 'h', 10, 10), Put(5, 'l', 30, 10)), List(Deck(1f)), List(Deck(3f)));
        uint[] covered = Bridged(Put(1, 'b', 10, 10), Put(2, 'h', 10, 10)), opened = Bridged(Put(1, 'b', 10, 10));
        uint[] low = Sloped(1.5f), raised = Sloped(2.25f);
        uint[] through = Join(Ask(new(9.5f, 4.5f, -10.5f), new(1f, -1f, 0f)), Ask(new(14.5f, 4.5f, -10.5f), Down));
        uint[] points = Join(AskAt(10.5f, -20.75f), AskAt(30.5f, -21.5f), AskAt(12.5f, -20.5f));
        return
        [
            Coverage(19100), Choice(19101), Reads(19102), Landings(19103), Limits(19104), Shadows(19105),
            Cast(19106, [stacked], Over(10f)), Cast(19107, [stacked], Over(float.PositiveInfinity)),
            Sample(19108, [low], points), Sample(19109, [low, raised], points),
            Cast(19110, [covered], through), Cast(19111, [covered, opened], through),
        ];
    }

    private static TileCommand Coverage(uint step)
    {
        uint[] world = Join(Document(1, 1f, Block(0, 0, Bare(Filled(50)))),
            Rows(Row('a', 3, 2, 0f), Row('b', 1, 1, 0f, roof: true), Row('c', 4, 1, W0cFirst)),
            Objects(Put(1, 'a', 10, 20), Put(2, 'a', 30, 20, 1), Put(3, 'b', 50, 20), Put(4, 'b', 50, 30, 1), Put(5, 'b', 50, 40, 2),
                Put(6, 'b', 50, 50, -1), Put(7, 'c', 30, 50)),
            List(Gap(), Deck(1.25f), Deck(9f, minX: 1f, maxX: -1f), Deck(8f, maxX: float.NaN)),
            List(Deck(2f, minX: 0.5f, maxX: 2.5f, minZ: -0.25f)), List(Deck(3f)));
        return Sample(step, [world], Join(EdgesAndNextFloats(10f, 13f, 20f, 22f), EdgesAndNextFloats(30f, 32f, 20f, 23f),
            AskAt(52f, -20.25f), AskAt(49f, -20.25f), AskAt(50.25f, -29f), AskAt(50.25f, -32f),
            AskAt(49f, -40.75f), AskAt(52f, -40.75f), AskAt(50.75f, -52f), AskAt(50.75f, -49f),
            AskAt(33.0625f, -51.9375f), AskAt(33.2f, -51.275978f), AskAt(33.75f, -50.5f), AskAt(33.0625f, -49.0625f)));

        static uint[] EdgesAndNextFloats(float west, float east, float south, float north)
        {
            float x = (west + east) / 2f, z = -(south + north) / 2f;
            return Join(AskAt(west, z), AskAt(Before(west), z), AskAt(east, z), AskAt(After(east), z),
                AskAt(x, -south), AskAt(x, -Before(south)), AskAt(x, -north), AskAt(x, -After(north)));
        }
    }

    private static TileCommand Choice(uint step)
    {
        uint[] level = Bare(Filled(50));
        uint[] world = Join(Document(1, 1f, Block(0, 1, level), Block(1, 0, level), Block(0, 0, level), Block(-1, -1, Bare(Filled(25)))),
            Rows(Row('l', 1, 1, 0f), Row('h', 1, 1, 0f), Row('m', 1, 1, 0f), Row('n', 1, 1, 0f), Row('o', 1, 1, 0f), Row('q', 1, 1, 0f), Row('w', 2, 1, 0f)),
            Objects(Put(1, 'l', 63, 63), Put(2, 'q', 63, 58)), Objects(Put(3, 'q', 63, 63), Put(4, 'l', 63, 58), Put(5, 'l', 60, 9)),
            Objects(Put(9, 'l', 20, 20), Put(2, 'h', 20, 20), Put(2, 'h', 23, 20), Put(9, 'l', 23, 20), Put(6, 'm', 26, 20), Put(7, 'n', 29, 20),
                Put(8, 'o', 32, 20), Put(10, 'w', 62, 5)),
            Objects(Put(11, 'w', -1, -1, 1)),
            List(Deck(1f)), List(Deck(3f)), List(Deck(1.5f), Deck(2.5f), Deck(2f)), List(Deck(float.NaN), Deck(2f)),
            List(Deck(2f), Deck(float.NaN)), List(Deck(float.NaN)), List(Deck(1f, minX: -6f, maxX: 6f)));
        return Sample(step, [world], Join(AskAt(20.5f, -20.5f), AskAt(23.5f, -20.5f), AskAt(26.5f, -20.5f), AskAt(29.5f, -20.5f),
            AskAt(32.5f, -20.5f), AskAt(63.5f, -63.5f), AskAt(63.5f, -58.5f), AskAt(68.5f, -5.5f), AskAt(60.5f, -9.5f),
            AskAt(-0.5f, 5.5f), AskAt(-0.5f, -5.5f)));
    }

    private static TileCommand Reads(uint step)
    {
        const int far = (1 << 28) - 16;
        uint[] placed = Join(
            Document(2, 1f, Block(0, 0, Bare(Layer(66, 25)), Bare(Unset())), Block(1, 0, Bare(Filled(25)), Bare(Unset())),
                Block(4, 0, Bare(Filled(25)), Bare(Unset())), Block(8, 0, Bare(Filled(25))), Block(far / Size, 0, Bare(Filled(25)), Bare(Unset()))),
            Rows(Row('a', 1, 1, 0f), Row('f', 1, 1, 0f), Row('s', -60, 1, 0f)),
            Objects(Put(1, 'a', 1, 0), Put(2, 'a', 0, 0), Put(3, 'a', 10, -10), Put(4, 'a', 10, -10, 0, 1)), Objects(Put(5, 's', 127, 9)),
            Objects(Put(6, 'a', 100, 9), Put(7, 'a', 257, 3), Hole()), Objects(Put(8, 'a', 520, 3, 0, 1)), Objects(Put(9, 'f', far, 5)));
        uint[] listed = Join(placed, List(Deck(1f)), List(Deck(1f, minX: -20f, maxX: 20f, minZ: 0f, maxZ: 0f)), List(Deck(1f, minX: -0.5f, maxX: 0.5f)));
        return Sample(step, [listed, Join(placed, NoSurfaces(3))], Join(
            AskAt(0.5f, -0.5f), AskAt(1.5f, -0.5f), AskAt(3.5f, -0.5f), AskAt(10.5f, 9.5f), AskAt(10.5f, 9.5f, 1), AskAt(97.5f, -9.5f),
            AskAt(100.5f, -9.5f), AskAt(257.5f, -3.5f), AskAt(234.5f, -3.5f), AskAt(233.5f, -3.5f), AskAt(257.5f, -3.5f, 1),
            AskAt(257.5f, -3.5f, 2), AskAt(257.5f, -3.5f, -1), AskAt(520.5f, -3.5f, 1), AskAt(far, -5.5f), AskAt(far + 16, -5.5f),
            AskAt(float.NaN, -3.5f), AskAt(257.5f, float.PositiveInfinity)));
    }

    private static TileCommand Landings(uint step)
    {
        const float size = 1.3f;
        uint[] world = Join(Document(1, size, Block(-1, -1, Bare(Filled(50))), Block(0, 0, Bare(Filled(50)))),
            Rows(Row('l', 2, 2, 0f), Row('h', 2, 2, 0f), Row('s', 2, 2, 0f, roof: true), Row('y', 4, 1, W0cFirst)),
            Objects(Put(5, 'l', -1, -1, 1)),
            Objects(Put(9, 'l', 10, 10), Put(2, 'h', 10, 10), Put(2, 'h', 14, 10), Put(9, 'l', 14, 10), Put(8, 'l', 18, 10), Put(4, 'l', 18, 10),
                Put(6, 's', 22, 10), Put(7, 'y', 30, 20)),
            List(Deck(1f)), List(Deck(3f)), List(Gap(), Deck(0.5f), Deck(2.5f), Deck(4f, minX: 1f, maxX: -1f), Deck(float.NaN)), List(Deck(1.9f)));
        return Cast(step, [world], Join(
            Ask(At(11f, 6f, 11f), new(0f, -2f, 0f)), Ask(At(11f, 2f, 11f), Down), Ask(At(11f, 1f, 11f), Down), Ask(At(15f, 6f, 11f), Down),
            Ask(At(19f, 6f, 11f), Down), Ask(At(23f, 6f, 11f), Down),
            Ask(new(9.5f, 6f, -14.2f), new(0.35f, -0.35f, -0.05f)), Ask(new(10f, 6.2f, -17f), new(0.6f, -0.5f, 0.3f)),
            Ask(new(17.5f, 5.1f, -10.9f), new(-1.3f, -0.9f, -1.4f)),
            Ask(At(33.05f, 3.4f, 21.95f), Down), Ask(At(33.8f, 3.4f, 20.5f), Down),
            Ask(At(0.5f, 4f, 0.5f), Down), Ask(At(-2.3f, 4f, -1.6f), new(0.9f, -1.1f, -0.4f))));

        static Vector3 At(float tileX, float y, float tileZ) => new(tileX * size, y, -tileZ * size);
    }

    private static TileCommand Limits(uint step)
    {
        const float threshold = 1e-6f, distance = 3f;
        uint[] world = Join(Document(1, 1f, Block(0, 0, Bare(Filled(50))), Block(2, 0, Bare(Filled(50)))), Rows(Row('a', 1, 1, 0f)),
            Objects(Put(1, 'a', 10, 10)), Objects(Put(2, 'a', 130, 10), Hole()), List(Deck(1.5f)));
        // Only a ray that is refused early misses beside the empty slot.
        Vector3 above = new(10.5f, 5f, -10.5f), on = new(10.5f, 2f, -10.5f), beside = new(130.5f, 5f, -10.5f);
        return Cast(step, [world], Join(
            Ask(above, Down, distance), Ask(above, Down, Before(distance)), Ask(above, Down, float.PositiveInfinity), Ask(above, Down, 0f),
            Ask(above, Down, -1f), Ask(above, Down, float.NaN), Ask(above, Down, float.NegativeInfinity), Ask(on, Down, 0f), Ask(on, Down, -0f),
            Ask(new(10f, 5f, -10.5f), Down), Ask(new(Before(10f), 5f, -10.5f), Down),
            Ask(above, new(0f, -1e19f, 0f)), Ask(above, new(0f, -threshold, 0f)),
            Join(Ask(beside, Down), Ask(beside, default), Ask(beside, new(0f, -Before(threshold), 0f)), Ask(beside, new(0f, -2e19f, 0f)),
                Ask(beside, new(0f, float.NegativeInfinity, 0f)), Ask(beside, new(0f, float.NaN, 0f)), Ask(beside, new(1f, 0f, 0f)),
                Ask(beside, new(0f, 1f, 0f)), Ask(beside, Down, plane: 1), Ask(beside, Down, plane: -1)),
            Ask(new(float.NaN, 5f, -10.5f), Down), Ask(new(130.5f, float.PositiveInfinity, -10.5f), Down, float.PositiveInfinity),
            Ask(new(130.5f, 5f, float.NegativeInfinity), Down)));
    }

    private static TileCommand Shadows(uint step)
    {
        // The reach is 3 tiles. The entry is the distance at which a ray from x 100 at 45 degrees comes that near to region 2 0.
        const int last = int.MaxValue;
        const float entry = 35.35534f, edge = 2147483648f;
        uint[] placed = Join(
            Document(2, 1f, Block(3, 0, Bare(Layer(66, 25)), Bare(Unset())), Block(2, 0, Bare(Filled(25)), Bare(Unset())),
                Block(0, 0, Bare(Layer(66, 25)), Bare(Unset())), Block(last / Size, 0, Bare(Filled(25)), Bare(Unset()))),
            Rows(Row('a', 1, 1, 0f), Row('g', 1, 1, 0f), Row('e', 1, 1, 0f), Row('s', -20, 1, 0f)),
            Objects(Put(1, 'a', 192, 1)), Objects(Put(2, 'a', 130, 40), Hole()),
            Objects(Put(3, 'a', 1, 1), Put(4, 'g', 1, 30), Put(5, 'e', 20, 40), Put(6, 'a', 300, 9), Put(7, 's', 30, 0), Put(9, 'a', 0, 0, 0, 1)),
            Objects(Put(8, 'a', last, 5)));
        uint[] listed = Join(placed, List(Deck(1f)), List(Gap()), NoSurfaces(1), List(Deck(1f, minX: -0.5f, maxX: 0.5f)));
        Vector3 east = new(1f, -1f, 0f), west = new(-1f, -1f, 0f), near = new(10f, 50f, -1f), aside = new(100f, 50f, -20.5f), outer = new(edge, 5f, -5.5f);
        return Cast(step, [listed, Join(placed, NoSurfaces(4))], Join(
            Ask(new(3.5f, 5f, -1.5f), Down), Ask(new(4f, 5f, -1f), Down), Ask(new(After(4f), 5f, -1f), Down), Ask(new(1.5f, 5f, -30.5f), Down),
            Ask(new(20.5f, 5f, -40.5f), Down), Ask(new(20f, 5f, -0.5f), Down), Ask(new(300.5f, 5f, -9.5f), Down),
            Ask(near, east), Ask(near, west, 5f), Ask(near, west), Ask(new(0.5f, 10f, -0.5f), Down, plane: 1),
            Ask(new(191f, 5f, -1.5f), Down), Ask(new(150f, 5f, -1.5f), Down), Ask(new(150f, 5f, -1.5f), Down, plane: 1),
            Ask(aside, east, entry), Ask(aside, east, Before(entry)), Ask(aside, west, 40f),
            Ask(outer, Down), Ask(outer, new(0.5f, -1f, 0f))));
    }

    private static uint[] Bridged(params uint[][] objects) => Join(Document(1, 1f, Block(0, 0, Bare(Filled(50)))),
        Rows(Row('b', 5, 1, 0f), Row('h', 1, 1, 0f)), Objects(objects), List(Deck(1f)), List(Deck(3f)));

    private static uint[] Over(float maxDistance) =>
        Join(Ask(new(10.5f, 10f, -10.5f), Down, maxDistance), Ask(new(30.5f, 10f, -10.5f), Down, maxDistance));

    private static uint[] Sloped(float deck) => Join(Document(1, 1f, Block(0, 0, Bare(Filled(0, At(11, 20, 100), At(11, 21, 200))))),
        Rows(Row('d', 2, 1, 0f), Row('c', 1, 2, 0f)), Objects(Put(1, 'd', 10, 20), Put(2, 'c', 30, 20)),
        List(Deck(deck), Deck(-0.5f)), List(Deck(1f)));

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        bool sample = input.Word(0) == SampleOperation;
        if (!sample && input.Word(0) != RaycastOperation) throw new InvalidOperationException();
        int at = 1;
        Scene[] scenes = WalkRowsOracle.Scenes(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < scenes.Length; i++)
            for (at = queries; at < end;)
            {
                TileRow[] result = sample ? HeightRows(scenes[i], input, ref at) : LandingRows(scenes[i], input, ref at);
                for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
            }
        return rows.ToArray();
    }

    private static TileRow[] HeightRows(Scene scene, in TileCommand input, ref int at)
    {
        float x = Real(input, ref at), z = Real(input, ref at);
        int plane = Next(input, ref at);
        try
        {
            bool found = TryHeightAt(scene, x, z, plane, out float height);
            return [new(1, TileFieldType.Bool, found ? 1u : 0u), TileRow.Float(2, height)];
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] LandingRows(Scene scene, in TileCommand input, ref int at)
    {
        Vector3 origin = Vector(input, ref at), direction = Vector(input, ref at);
        float maxDistance = Real(input, ref at);
        int plane = Next(input, ref at);
        try
        {
            bool found = Raycast(scene, plane, origin, direction, maxDistance, out Hit hit);
            return HitRows(found, hit);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static bool TryHeightAt(Scene scene, float worldX, float worldZ, int plane, out float height)
    {
        World world = scene.Placed.World.Heights;
        height = 0f;
        if ((uint)plane >= (uint)world.PlaneCount) return false;
        int reach = ReachTiles(scene);
        if (reach < 0) return false;

        float tileX = worldX / world.TileSize, tileZ = -worldZ / world.TileSize;
        if (!(MathF.Abs(tileX) < MaxTileCoordinate) || !(MathF.Abs(tileZ) < MaxTileCoordinate)) return false;

        int x0 = (int)MathF.Floor(tileX) - reach, x1 = (int)MathF.Floor(tileX) + reach;
        int z0 = (int)MathF.Floor(tileZ) - reach, z1 = (int)MathF.Floor(tileZ) + reach;
        Key lo = Of(x0, z0), hi = Of(x1, z1);

        bool found = false;
        float best = float.NegativeInfinity;
        for (int rz = lo.Rz; rz <= hi.Rz; rz++)
        {
            for (int rx = lo.Rx; rx <= hi.Rx; rx++)
            {
                int region = RegionAt(world, new(rx, rz));
                if (region < 0) continue;
                Placed[] objects = scene.Placed.Objects[region];
                for (int i = 0; i < objects.Length; i++)
                {
                    Placed o = objects[i];
                    if (o.Plane != plane || o.X < x0 || o.X > x1 || o.Z < z0 || o.Z > z1) continue;
                    int type = Resolve(scene.Placed.Archetypes, o.Key);
                    if (type < 0 || scene.Surfaces[type] is not { Length: > 0 } surfaces) continue;
                    if (!TryHighestCovering(world, scene.Placed.Archetypes[type], o, surfaces, worldX, worldZ, out float top)) continue;
                    if (!found || top > best) best = top;
                    found = true;
                }
            }
        }
        if (found) height = best;
        return found;
    }

    private static bool Raycast(Scene scene, int plane, Vector3 origin, Vector3 direction, float maxDistance, out Hit hit)
    {
        World world = scene.Placed.World.Heights;
        hit = default;
        float lengthSquared = direction.LengthSquared();
        if ((uint)plane >= (uint)world.PlaneCount || !(maxDistance >= 0f)
            || !(lengthSquared >= 1e-12f) || !float.IsFinite(lengthSquared)
            || !float.IsFinite(origin.X) || !float.IsFinite(origin.Y) || !float.IsFinite(origin.Z))
            return false;
        Vector3 ray = Vector3.Normalize(direction);
        if (!(ray.Y < 0f)) return false;
        int reach = ReachTiles(scene);
        if (reach < 0) return false;

        float tileSize = world.TileSize;
        float reachMetres = reach * tileSize;
        float bestDistance = float.PositiveInfinity;
        Vector3 bestPoint = default;
        for (int region = 0; region < world.Regions.Length; region++)
        {
            if (!ShadowTouchesRegion(world.Regions[region].Coord, tileSize, reachMetres, origin, ray, maxDistance)) continue;
            Placed[] objects = scene.Placed.Objects[region];
            for (int i = 0; i < objects.Length; i++)
            {
                Placed o = objects[i];
                if (o.Plane != plane) continue;
                if (!AnchorNearShadow(o, tileSize, reachMetres, origin, ray, maxDistance)) continue;
                int type = Resolve(scene.Placed.Archetypes, o.Key);
                if (type < 0 || scene.Surfaces[type] is not { Length: > 0 } surfaces) continue;

                Archetype archetype = scene.Placed.Archetypes[type];
                AnchorPlanar(tileSize, archetype, o, out float anchorX, out float anchorZ);
                PlanarBasis(archetype, o.Rotation, out float cos, out float sin);
                float anchorY = HeightAt(world, anchorX, anchorZ, o.Plane);
                float halfX = archetype.SizeX * tileSize * 0.5f, halfZ = archetype.SizeZ * tileSize * 0.5f;
                for (int s = 0; s < surfaces.Length; s++)
                {
                    Surface surface = surfaces[s];
                    if (!surface.Filled) continue;
                    float distance = (anchorY + surface.Height - origin.Y) / ray.Y;
                    if (!(distance >= 0f) || distance > maxDistance) continue;
                    Vector3 point = origin + ray * distance;
                    ToLocal(point.X - anchorX, point.Z - anchorZ, cos, sin, out float localX, out float localZ);
                    if (!Covers(surface, localX, localZ, halfX, halfZ)) continue;
                    if (!(distance < bestDistance)) continue;
                    bestDistance = distance;
                    bestPoint = point;
                }
            }
        }
        if (float.IsPositiveInfinity(bestDistance)) return false;
        int tileX = (int)MathF.Floor(bestPoint.X / tileSize), tileZ = (int)MathF.Floor(-bestPoint.Z / tileSize);
        hit = new(tileX, tileZ, plane, bestPoint, bestDistance);
        return true;
    }

    private static int RegionAt(World world, Key coord)
    {
        for (int i = 0; i < world.Regions.Length; i++)
            if (Same(world.Regions[i].Coord, coord)) return i;
        return -1;
    }

    private static bool TryHighestCovering(World world, Archetype archetype, Placed o, Surface[] surfaces, float worldX, float worldZ, out float top)
    {
        float tileSize = world.TileSize;
        AnchorPlanar(tileSize, archetype, o, out float anchorX, out float anchorZ);
        PlanarBasis(archetype, o.Rotation, out float cos, out float sin);
        ToLocal(worldX - anchorX, worldZ - anchorZ, cos, sin, out float localX, out float localZ);
        float halfX = archetype.SizeX * tileSize * 0.5f, halfZ = archetype.SizeZ * tileSize * 0.5f;

        bool covered = false;
        float highest = 0f;
        for (int i = 0; i < surfaces.Length; i++)
        {
            Surface surface = surfaces[i];
            if (!surface.Filled || !Covers(surface, localX, localZ, halfX, halfZ)) continue;
            if (!covered || surface.Height > highest) highest = surface.Height;
            covered = true;
        }
        top = covered ? HeightAt(world, anchorX, anchorZ, o.Plane) + highest : 0f;
        return covered;
    }

    private static void AnchorPlanar(float tileSize, Archetype archetype, Placed o, out float x, out float z)
    {
        bool even = (o.Rotation & 1) == 0;
        int sizeX = even ? archetype.SizeX : archetype.SizeZ, sizeZ = even ? archetype.SizeZ : archetype.SizeX;
        x = (o.X + sizeX / 2f) * tileSize;
        z = -(o.Z + sizeZ / 2f) * tileSize;
    }

    private static void PlanarBasis(Archetype archetype, int rotation, out float cos, out float sin) =>
        TileOracleWitness.PlanarBasis(rotation * (double)TileOracleWitness.DegreesPerRotation + archetype.YawOffset,
            TileOracleWitness.YawRadians(rotation, archetype.YawOffset), out cos, out sin);

    private static void ToLocal(float dx, float dz, float cos, float sin, out float localX, out float localZ)
    {
        localX = dx * cos - dz * sin;
        localZ = dx * sin + dz * cos;
    }

    private static bool Covers(Surface surface, float localX, float localZ, float halfX, float halfZ) =>
        localX >= (surface.MinX ?? -halfX) && localX <= (surface.MaxX ?? halfX)
        && localZ >= (surface.MinZ ?? -halfZ) && localZ <= (surface.MaxZ ?? halfZ);

    private static bool ShadowTouchesRegion(Key region, float tileSize, float reachMetres, Vector3 origin, Vector3 ray, float maxDistance)
    {
        int originX = region.Rx * Size, originZ = region.Rz * Size;
        var min = new Vector3(originX * tileSize - reachMetres, -float.MaxValue, -(float)(originZ + Size) * tileSize - reachMetres);
        var max = new Vector3((originX + Size) * tileSize + reachMetres, float.MaxValue, -(float)originZ * tileSize + reachMetres);
        return IntersectAabb(origin, ray, min, max, out float entry) && entry <= maxDistance;
    }

    private static bool AnchorNearShadow(Placed o, float tileSize, float reachMetres, Vector3 origin, Vector3 ray, float maxDistance)
    {
        float px = o.X * tileSize - origin.X;
        float pz = -(float)o.Z * tileSize - origin.Z;
        float shadowSquared = ray.X * ray.X + ray.Z * ray.Z;
        float along = shadowSquared > 0f ? Math.Clamp((px * ray.X + pz * ray.Z) / shadowSquared, 0f, maxDistance) : 0f;
        float ex = px - ray.X * along, ez = pz - ray.Z * along;
        return ex * ex + ez * ez <= reachMetres * reachMetres;
    }

    private static bool IntersectAabb(Vector3 origin, Vector3 direction, Vector3 min, Vector3 max, out float tNear)
    {
        float near = float.NegativeInfinity;
        float far = float.PositiveInfinity;

        if (!SlabAxis(origin.X, direction.X, min.X, max.X, ref near, ref far) ||
            !SlabAxis(origin.Y, direction.Y, min.Y, max.Y, ref near, ref far) ||
            !SlabAxis(origin.Z, direction.Z, min.Z, max.Z, ref near, ref far))
        {
            tNear = 0f;
            return false;
        }

        if (far < 0f || near > far)
        {
            tNear = 0f;
            return false;
        }

        tNear = near > 0f ? near : 0f;
        return true;
    }

    private static bool SlabAxis(float origin, float direction, float min, float max, ref float near, ref float far)
    {
        if (float.IsNaN(origin) || float.IsNaN(direction)) return false;
        if (direction == 0f) return origin >= min && origin <= max;

        float inverse = 1f / direction;
        float t1 = (min - origin) * inverse;
        float t2 = (max - origin) * inverse;
        if (t1 > t2) (t1, t2) = (t2, t1);
        if (t1 > near) near = t1;
        if (t2 < far) far = t2;
        return true;
    }

    private static uint[] NoSurfaces(int archetypes)
    {
        var lists = new uint[archetypes];
        for (int i = 0; i < lists.Length; i++) lists[i] = Word(NoList);
        return lists;
    }

    private static uint[] AskAt(float x, float z, int plane = 0) => [Bits(x), Bits(z), Word(plane)];

    private static TileCommand Sample(uint step, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Walk(step, Payload(SampleOperation, worlds, queries));

    private static TileCommand Cast(uint step, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Walk(step, Payload(RaycastOperation, worlds, queries));
}
